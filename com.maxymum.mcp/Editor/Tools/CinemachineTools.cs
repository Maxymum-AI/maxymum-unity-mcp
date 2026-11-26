// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Cinemachine 2 and 3 tools. Types resolve by reflection so the assembly compiles without the package.</summary>
    [McpToolGroup("Cinemachine")]
    internal static class CinemachineTools
    {
        // Tools

        [McpTool("List Cinemachine virtual cameras in the loaded scenes with priority, follow target, lookat target.")]
        public static object List()
        {
            var vcamType = FindVirtualCameraType(out _);
            if (vcamType == null)
                return ToolError.MissingPackage("com.unity.cinemachine",
                    hint: "Install Cinemachine via Package Manager.");

            var cameras = ObjectFindCompat.All(vcamType)
                .Select(component => new { component, go = (component as Component)?.gameObject })
                .Where(x => x.go != null)
                .Select(x => new
                {
                    gameObjectPath = ToolHelpers.GameObjectToPath(x.go),
                    typeName = x.component.GetType().Name,
                    priority = ReadInt(x.component, "Priority"),
                    follow = ReadTransformPath(x.component, "Follow"),
                    lookAt = ReadTransformPath(x.component, "LookAt")
                })
                .ToArray();
            return new
            {
                count = cameras.Length,
                cameras
            };
        }

        [McpTool("Set priority of a Cinemachine virtual camera.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetPriority(
            [McpDescription("GameObject with a Cinemachine virtual camera")] string gameObjectPath,
            [McpDescription("New priority")] int priority)
        {
            if (!TryFindVcam(gameObjectPath, out var vcam, out var err)) return err;
            UnityEditor.Undo.RecordObject(vcam, "Set Cinemachine priority");

            var applyErr = ApplyPriority(vcam, priority);
            if (applyErr != null) return applyErr;

            UnityEditor.EditorUtility.SetDirty(vcam);
            return $"Set priority of '{gameObjectPath}' to {priority}";
        }

        [McpTool("Set Follow or LookAt target on a Cinemachine virtual camera.",
                 RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetTarget(
            [McpDescription("GameObject with a virtual camera")] string gameObjectPath,
            [McpDescription("Target GameObject path. Empty to clear.")] string targetPath,
            [McpDescription("'Follow' or 'LookAt'")] string role = "Follow")
        {
            if (!TryFindVcam(gameObjectPath, out var vcam, out var err)) return err;
            UnityEditor.Undo.RecordObject(vcam, "Set Cinemachine target");

            if (string.Equals(role, "Follow", StringComparison.OrdinalIgnoreCase)) role = "Follow";
            else if (string.Equals(role, "LookAt", StringComparison.OrdinalIgnoreCase)) role = "LookAt";
            else return ToolError.InvalidArgument("role", role, allowed: new[] { "Follow", "LookAt" });

            Transform targetTransform = null;
            if (!string.IsNullOrEmpty(targetPath))
            {
                var targetGo = ToolHelpers.FindGameObjectByPath(targetPath);
                if (targetGo == null)
                    return ToolError.NotFound("Target GameObject", targetPath, suggestion: ToolName.Of(typeof(GameObjectTools), nameof(GameObjectTools.Find)));
                targetTransform = targetGo.transform;
            }

            var applyErr = ApplyTarget(vcam, role, targetTransform);
            if (applyErr != null) return applyErr;

            UnityEditor.EditorUtility.SetDirty(vcam);
            return $"Set {role} on '{gameObjectPath}' to {(targetPath ?? "<none>")}";
        }

        [McpTool("Create a Cinemachine virtual camera GameObject with priority and optional Follow/LookAt targets. Ensures a CinemachineBrain on the main camera. Add body/aim with cinemachine_add_follow / cinemachine_add_rotation_composer / cinemachine_add_component.",
                 RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object CreateVcam(
            [McpDescription("GameObject name for the new virtual camera")] string name = "VirtualCamera",
            [McpDescription("Follow target. Omit for none.")] GameObject follow = null,
            [McpDescription("LookAt target. Omit for none.")] GameObject lookAt = null,
            [McpDescription("Priority (higher wins)")] int priority = 10)
        {
            var vcamType = FindVirtualCameraType(out _);
            if (vcamType == null)
                return ToolError.MissingPackage("com.unity.cinemachine",
                    hint: "Install Cinemachine via Package Manager.");

            var go = new GameObject(name);
            UnityEditor.Undo.RegisterCreatedObjectUndo(go, $"Create virtual camera '{name}'");
            var vcam = go.AddComponent(vcamType);

            var err = ApplyPriority(vcam, priority)
                   ?? (follow != null ? ApplyTarget(vcam, "Follow", follow.transform) : null)
                   ?? (lookAt != null ? ApplyTarget(vcam, "LookAt", lookAt.transform) : null);
            if (err != null)
            {
                // A reflection miss must not leave a half configured camera behind.
                UnityEditor.Undo.DestroyObjectImmediate(go);
                return err;
            }

            // A virtual camera does nothing without a CinemachineBrain on the live camera.
            var brainAdded = EnsureBrainOnMainCamera(IsCm3(vcam));

            UnityEditor.EditorUtility.SetDirty(vcam);
            return new
            {
                path = ToolHelpers.GameObjectToPath(go),
                version = VersionLabel(vcam),
                brainAdded
            };
        }

        [McpTool("Set lens settings on a Cinemachine virtual camera. Omitted values unchanged. Returns resulting lens.",
                 RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetLens(
            [McpDescription("GameObject with a virtual camera")] string gameObjectPath,
            [McpDescription("Vertical field of view, degrees (perspective)")] float? fieldOfView = null,
            [McpDescription("Orthographic half-height (orthographic cameras)")] float? orthographicSize = null,
            [McpDescription("Near clip plane distance")] float? nearClipPlane = null,
            [McpDescription("Far clip plane distance")] float? farClipPlane = null,
            [McpDescription("Orthographic projection on/off. Skipped+reported if the lens struct has no such flag in this CM version.")] bool? orthographic = null)
        {
            if (!TryFindVcam(gameObjectPath, out var vcam, out var err)) return err;

            // CM3 names the lens field Lens and CM2 names it m_Lens.
            var type = vcam.GetType();
            var field = type.GetField("Lens") ?? type.GetField("m_Lens");
            var prop = field == null ? (type.GetProperty("Lens") ?? type.GetProperty("m_Lens")) : null;
            if (field == null && prop == null)
                return ToolError.UnsupportedVersion("Cinemachine", "Lens member ('Lens' or 'm_Lens') not found on this virtual camera type");

            var lens = field != null ? field.GetValue(vcam) : prop.GetValue(vcam);
            if (lens == null)
                return ToolError.UnsupportedVersion("Cinemachine", "Lens member returned null on this virtual camera");

            UnityEditor.Undo.RecordObject(vcam, "Set Cinemachine lens");

            // The lens is a boxed struct. Set members on the box, then write the box back.
            var setErr = SetLensMember(lens, "FieldOfView", fieldOfView)
                      ?? SetLensMember(lens, "OrthographicSize", orthographicSize)
                      ?? SetLensMember(lens, "NearClipPlane", nearClipPlane)
                      ?? SetLensMember(lens, "FarClipPlane", farClipPlane);
            if (setErr != null) return setErr;

            string orthographicResult = null;
            if (orthographic.HasValue)
                orthographicResult = TrySetLensBool(lens, "Orthographic", orthographic.Value);

            if (field != null) field.SetValue(vcam, lens);
            else
            {
                if (!prop.CanWrite)
                    return ToolError.UnsupportedVersion("Cinemachine", "Lens member is read-only on this virtual camera type");
                prop.SetValue(vcam, lens);
            }

            UnityEditor.EditorUtility.SetDirty(vcam);
            return new
            {
                fieldOfView = ReadLensFloat(lens, "FieldOfView"),
                orthographicSize = ReadLensFloat(lens, "OrthographicSize"),
                nearClipPlane = ReadLensFloat(lens, "NearClipPlane"),
                farClipPlane = ReadLensFloat(lens, "FarClipPlane"),
                orthographic = orthographicResult
            };
        }

        [McpTool("Add/configure position-following body on a virtual camera (CM3: CinemachineFollow component; CM2: Transposer). Sets follow offset and optional damping.",
                 RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object AddFollow(
            [McpDescription("GameObject with a virtual camera")] string gameObjectPath,
            [McpDescription("Camera offset from Follow target {x,y,z}. Omit to keep default.")] Vector3? followOffset = null,
            [McpDescription("Position damping applied to all axes, seconds. Omit to keep default.")] float? damping = null)
        {
            if (!TryFindVcam(gameObjectPath, out var vcam, out var err)) return err;

            object body;
            string version;
            if (IsCm3(vcam))
            {
                version = "CM3";
                var addErr = EnsureCm3PipelineComponent(vcam, "Unity.Cinemachine.CinemachineFollow", out var component);
                if (addErr != null) return addErr;
                body = component;
            }
            else
            {
                version = "CM2";
                var addErr = EnsureCm2PipelineComponent(vcam, "Cinemachine.CinemachineTransposer", out body);
                if (addErr != null) return addErr;
            }

            if (body is Object bodyObject)
                UnityEditor.Undo.RecordObject(bodyObject, "Configure Cinemachine follow");

            if (followOffset.HasValue)
            {
                var offsetField = body.GetType().GetField("FollowOffset") ?? body.GetType().GetField("m_FollowOffset");
                if (offsetField == null || offsetField.FieldType != typeof(Vector3))
                    return ToolError.UnsupportedVersion("Cinemachine", $"Follow offset field ('FollowOffset' or 'm_FollowOffset') not found on {body.GetType().Name}");
                offsetField.SetValue(body, followOffset.Value);
            }

            string dampingResult = null;
            if (damping.HasValue)
                dampingResult = TryApplyDamping(body, damping.Value);

            if (body is Object dirtyBody)
                UnityEditor.EditorUtility.SetDirty(dirtyBody);
            UnityEditor.EditorUtility.SetDirty(vcam);

            return new
            {
                componentType = body.GetType().Name,
                version,
                followOffset = ReadFollowOffset(body),
                damping = dampingResult
            };
        }

        [McpTool("Add rotation-composer aim to a virtual camera so it frames the LookAt target (CM3: CinemachineRotationComposer; CM2: Composer). No-op if already present.",
                 RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object AddRotationComposer(
            [McpDescription("GameObject with a virtual camera")] string gameObjectPath)
        {
            if (!TryFindVcam(gameObjectPath, out var vcam, out var err)) return err;

            object composer;
            string version;
            if (IsCm3(vcam))
            {
                version = "CM3";
                var addErr = EnsureCm3PipelineComponent(vcam, "Unity.Cinemachine.CinemachineRotationComposer", out var component);
                if (addErr != null) return addErr;
                composer = component;
            }
            else
            {
                version = "CM2";
                var addErr = EnsureCm2PipelineComponent(vcam, "Cinemachine.CinemachineComposer", out composer);
                if (addErr != null) return addErr;
            }

            if (composer is Object composerObject)
                UnityEditor.EditorUtility.SetDirty(composerObject);
            UnityEditor.EditorUtility.SetDirty(vcam);

            return new
            {
                composerType = composer.GetType().Name,
                version
            };
        }

        [McpTool("Add a Body/Aim/Noise pipeline component to a virtual camera by type name (e.g. 'CinemachineHardLockToTarget', 'CinemachineBasicMultiChannelPerlin'). CM3: adds the MonoBehaviour directly. CM2: routes through AddCinemachineComponent — if CM2's hidden pipeline can't be driven by reflection, returns Unsupported (configure CM2 components via the inspector instead). Use cinemachine_add_follow / cinemachine_add_rotation_composer for the common Body/Aim cases.",
                 RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object AddComponent(
            [McpDescription("GameObject with a virtual camera")] string gameObjectPath,
            [McpDescription("Pipeline stage the component belongs to: 'Body', 'Aim', or 'Noise'. Advisory — Cinemachine derives the actual stage from the component type.")] string stage,
            [McpDescription("Component type name, short or namespaced (e.g. 'CinemachineHardLockToTarget' or 'Unity.Cinemachine.CinemachineBasicMultiChannelPerlin').")] string componentType)
        {
            if (stage != "Body" && stage != "Aim" && stage != "Noise")
                return ToolError.InvalidArgument("stage", stage, allowed: new[] { "Body", "Aim", "Noise" });
            if (string.IsNullOrEmpty(componentType))
                return ToolError.InvalidArgument("componentType", componentType,
                    hint: "Pass a CinemachineComponentBase subclass name, e.g. 'CinemachineBasicMultiChannelPerlin'.");

            if (!TryFindVcam(gameObjectPath, out var vcam, out var err)) return err;

            object component;
            string version;
            if (IsCm3(vcam))
            {
                version = "CM3";
                // Resolve the type here so a short name works.
                var resolved = ToolHelpers.FindType(componentType);
                if (resolved == null)
                    return ToolError.NotFound("Cinemachine component type", componentType,
                        hint: "Pass the short class name (e.g. 'CinemachineBasicMultiChannelPerlin') or the Unity.Cinemachine.* full name.");
                var addErr = EnsureCm3PipelineComponent(vcam, resolved.FullName, out var added);
                if (addErr != null) return addErr;
                component = added;
            }
            else
            {
                version = "CM2";
                var resolved = ToolHelpers.FindType(componentType);
                if (resolved == null)
                    return ToolError.NotFound("Cinemachine component type", componentType,
                        hint: "Pass the short class name (e.g. 'CinemachineComposer') or the Cinemachine.* full name.");
                var addErr = EnsureCm2PipelineComponent(vcam, resolved.FullName, out component);
                if (addErr != null) return addErr;
            }

            if (component is Object componentObject)
                UnityEditor.EditorUtility.SetDirty(componentObject);
            UnityEditor.EditorUtility.SetDirty(vcam);

            return new
            {
                stage,
                componentType = component.GetType().Name,
                version
            };
        }

        // Helpers

        private static bool IsCm3(Component vcam) =>
            vcam.GetType().Namespace == "Unity.Cinemachine";

        private static string VersionLabel(Component vcam) => IsCm3(vcam) ? "CM3" : "CM2";

        // CM2 exposes Priority as an int property. CM3 exposes a PrioritySettings field whose Value setter also turns Enabled on.
        private static McpToolResult ApplyPriority(Component vcam, int priority)
        {
            var type = vcam.GetType();
            var prop = type.GetProperty("Priority");
            var field = prop == null ? type.GetField("Priority") : null;
            if (prop == null && field == null)
                return ToolError.UnsupportedVersion("Cinemachine", "Priority member not found on this virtual camera type");

            var memberType = prop != null ? prop.PropertyType : field.FieldType;
            if (memberType == typeof(int))
            {
                if (prop != null) prop.SetValue(vcam, priority);
                else field.SetValue(vcam, priority);
            }
            else
            {
                var current = prop != null ? prop.GetValue(vcam) : field.GetValue(vcam);
                if (current == null)
                    return ToolError.UnsupportedVersion("Cinemachine", "Priority member returned null on this virtual camera");

                var valueProp = current.GetType().GetProperty("Value");
                if (valueProp != null && valueProp.CanWrite)
                {
                    valueProp.SetValue(current, priority);
                }
                else
                {
                    var valueField = current.GetType().GetField("Value");
                    if (valueField == null)
                        return ToolError.UnsupportedVersion("Cinemachine", "Could not find a 'Value' member on the Priority struct");
                    valueField.SetValue(current, priority);
                }

                if (prop != null) prop.SetValue(vcam, current);
                else field.SetValue(vcam, current);
            }
            return null;
        }

        // Falls back to the CM2 serialized fields m_Follow and m_LookAt.
        private static McpToolResult ApplyTarget(Component vcam, string role, Transform target)
        {
            var prop = vcam.GetType().GetProperty(role);
            if (prop != null && prop.CanWrite)
            {
                prop.SetValue(vcam, target);
                return null;
            }
            var field = vcam.GetType().GetField("m_" + role);
            if (field != null && field.FieldType == typeof(Transform))
            {
                field.SetValue(vcam, target);
                return null;
            }
            return ToolError.UnsupportedVersion("Cinemachine", $"{role} property not found on virtual camera");
        }

        // A missing main camera or brain type must not fail vcam creation.
        private static string EnsureBrainOnMainCamera(bool cm3)
        {
            var cam = Camera.main;
            if (cam == null) return "no main camera (add a CinemachineBrain to your camera manually)";

            var brainType = cm3
                ? (ToolHelpers.FindType("Unity.Cinemachine.CinemachineBrain") ?? ToolHelpers.FindType("Cinemachine.CinemachineBrain"))
                : (ToolHelpers.FindType("Cinemachine.CinemachineBrain") ?? ToolHelpers.FindType("Unity.Cinemachine.CinemachineBrain"));
            if (brainType == null) return "CinemachineBrain type not found";

            if (cam.GetComponent(brainType) != null) return "already present";
            var brain = UnityEditor.Undo.AddComponent(cam.gameObject, brainType);
            return brain != null ? $"added to '{cam.name}'" : "add failed";
        }

        // CM3 derives orthographic from ModeOverride, so a missing flag is skipped and SetLens goes on.
        private static string TrySetLensBool(object boxedLens, string memberName, bool value)
        {
            var field = boxedLens.GetType().GetField(memberName);
            if (field != null && field.FieldType == typeof(bool))
            {
                field.SetValue(boxedLens, value);
                return "applied";
            }
            return $"skipped (no bool '{memberName}' on {boxedLens.GetType().Name} in this CM version)";
        }

        private static McpToolResult SetLensMember(object boxedLens, string memberName, float? value)
        {
            if (!value.HasValue) return null;
            var field = boxedLens.GetType().GetField(memberName);
            if (field == null || field.FieldType != typeof(float))
                return ToolError.UnsupportedVersion("Cinemachine", $"Lens member '{memberName}' not found on {boxedLens.GetType().Name}");
            field.SetValue(boxedLens, value.Value);
            return null;
        }

        private static float? ReadLensFloat(object boxedLens, string memberName)
        {
            var field = boxedLens.GetType().GetField(memberName);
            return field?.GetValue(boxedLens) as float?;
        }

        // CM3 marks each pipeline component with CameraPipelineAttribute. It is read by name so this compiles without Cinemachine.
        private static object PipelineStage(Type type)
        {
            var attribute = type.GetCustomAttributes(true).FirstOrDefault(a => a.GetType().Name == "CameraPipelineAttribute");
            return attribute?.GetType().GetProperty("Stage")?.GetValue(attribute);
        }

        private static McpToolResult EnsureCm3PipelineComponent(Component vcam, string typeName, out Component component)
        {
            component = null;
            var type = ToolHelpers.FindType(typeName);
            if (type == null)
                return ToolError.UnsupportedVersion("Cinemachine", $"Type '{typeName}' not found — Cinemachine 3.x expected but its components are missing");
            component = vcam.gameObject.GetComponent(type);
            if (component == null)
            {
                // Cinemachine ignores a second component for the same stage, so it is refused.
                var stage = PipelineStage(type);
                var rival = stage == null ? null : vcam.gameObject.GetComponents<Component>()
                    .FirstOrDefault(other => other != null && other.GetType() != type && Equals(PipelineStage(other.GetType()), stage));
                if (rival != null)
                {
                    component = null;
                    return ToolError.Conflict($"'{vcam.gameObject.name}' already has {rival.GetType().Name} as its {stage} component; a camera uses one.",
                        hint: $"remove it first (component_remove componentType:'{rival.GetType().Name}') to use {type.Name}, or configure the one it has. Nothing was added.");
                }
                component = UnityEditor.Undo.AddComponent(vcam.gameObject, type);
            }
            if (component == null)
                return ToolError.UnityRefused($"Could not add {type.Name} to '{vcam.gameObject.name}'");
            return null;
        }

        // CM2 keeps stage components on a hidden pipeline child. AddCinemachineComponent bypasses Undo, so undo here is partial.
        private static McpToolResult EnsureCm2PipelineComponent(Component vcam, string typeName, out object component)
        {
            component = null;
            var type = ToolHelpers.FindType(typeName);
            if (type == null)
                return ToolError.UnsupportedVersion("Cinemachine", $"Type '{typeName}' not found — Cinemachine 2.x expected but its components are missing");

            var vcamType = vcam.GetType();
            var get = vcamType.GetMethods()
                .FirstOrDefault(m => m.Name == "GetCinemachineComponent" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0);
            if (get != null)
                component = get.MakeGenericMethod(type).Invoke(vcam, null);
            if (component != null) return null;

            var add = vcamType.GetMethods()
                .FirstOrDefault(m => m.Name == "AddCinemachineComponent" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0);
            if (add == null)
                return ToolError.UnsupportedVersion("Cinemachine", "AddCinemachineComponent method not found on this virtual camera type");

            UnityEditor.Undo.RecordObject(vcam, $"Add {type.Name}");
            component = add.MakeGenericMethod(type).Invoke(vcam, null);
            if (component == null)
                return ToolError.UnityRefused($"AddCinemachineComponent<{type.Name}> returned null");
            return null;
        }

        // Damping members differ across Cinemachine releases, so a miss is reported as skipped.
        private static string TryApplyDamping(object body, float damping)
        {
            var bodyType = body.GetType();

            var trackerField = bodyType.GetField("TrackerSettings");
            var positionDamping = trackerField?.FieldType.GetField("PositionDamping");
            if (trackerField != null && positionDamping != null && positionDamping.FieldType == typeof(Vector3))
            {
                var tracker = trackerField.GetValue(body);
                positionDamping.SetValue(tracker, new Vector3(damping, damping, damping));
                trackerField.SetValue(body, tracker);
                return "applied";
            }

            var x = bodyType.GetField("m_XDamping");
            var y = bodyType.GetField("m_YDamping");
            var z = bodyType.GetField("m_ZDamping");
            if (x != null && y != null && z != null
                && x.FieldType == typeof(float) && y.FieldType == typeof(float) && z.FieldType == typeof(float))
            {
                x.SetValue(body, damping);
                y.SetValue(body, damping);
                z.SetValue(body, damping);
                return "applied";
            }

            return "skipped (no known damping members on " + bodyType.Name + ")";
        }

        private static object ReadFollowOffset(object body)
        {
            var field = body.GetType().GetField("FollowOffset") ?? body.GetType().GetField("m_FollowOffset");
            if (field == null || field.FieldType != typeof(Vector3)) return null;
            return ToolHelpers.SerializeVector3((Vector3)field.GetValue(body));
        }

        private static Type FindVirtualCameraType(out string namespaceUsed)
        {
            var candidates = new[]
            {
                "Unity.Cinemachine.CinemachineCamera",
                "Cinemachine.CinemachineVirtualCamera"
            };
            foreach (var name in candidates)
            {
                var t = ToolHelpers.FindType(name);
                if (t != null) { namespaceUsed = name; return t; }
            }
            namespaceUsed = null;
            return null;
        }

        private static bool TryFindVcam(string gameObjectPath, out Component vcam, out McpToolResult err)
        {
            vcam = null;
            err = null;
            var go = ToolHelpers.FindGameObjectByPath(gameObjectPath);
            if (go == null)
            {
                err = ToolError.NotFound("GameObject", gameObjectPath, suggestion: ToolName.Of(typeof(GameObjectTools), nameof(GameObjectTools.Find)));
                return false;
            }
            var vcamType = FindVirtualCameraType(out _);
            if (vcamType == null)
            {
                err = ToolError.MissingPackage("com.unity.cinemachine");
                return false;
            }
            vcam = go.GetComponent(vcamType);
            if (vcam == null)
            {
                err = ToolError.MissingComponent("Cinemachine camera", gameObjectPath,
                    hint: "Pass a GameObject with a CinemachineCamera (or a Cinemachine 2 virtual camera).");
                return false;
            }
            return true;
        }

        private static int? ReadInt(object source, string memberName)
        {
            var t = source.GetType();
            // CM3 exposes Priority as a field.
            var prop = t.GetProperty(memberName);
            var field = prop == null ? t.GetField(memberName) : null;
            if (prop == null && field == null) return null;
            try
            {
                var val = prop != null ? prop.GetValue(source) : field.GetValue(source);
                if (val == null) return null;
                if (val is int i) return i;
                // Cinemachine 3.x wraps Priority in a PrioritySettings struct with an int Value member.
                var inner = val.GetType().GetProperty("Value")?.GetValue(val)
                         ?? val.GetType().GetField("Value")?.GetValue(val);
                if (inner is int ii) return ii;
            }
            catch { }
            return null;
        }

        private static string ReadTransformPath(object source, string memberName)
        {
            var t = source.GetType().GetProperty(memberName);
            if (t == null) return null;
            try
            {
                var val = t.GetValue(source) as Transform;
                return val == null ? null : ToolHelpers.GameObjectToPath(val.gameObject);
            }
            catch { return null; }
        }
    }
}
