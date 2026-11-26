// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering; // GraphicsSettings only (CoreModule, always present)

namespace Maxymum.Mcp.Tools
{
    /// <summary>URP and HDRP Volume tools for profiles and post processing overrides.</summary>
    /// <remarks>Volume types live in the SRP Core package, so a typed reference would not compile in a Built-in project. Every type is resolved by reflection.</remarks>
    [McpToolGroup("Volume")]
    internal static class VolumeTools
    {
        [McpTool("volume_create_profile", "Create a VolumeProfile asset (URP/HDRP). Add overrides with volume_add_override.",
            RequiresApproval = true,
            Effect = McpToolEffect.MutatesAdditively)]
        public static object CreateProfile(
            [McpDescription("Asset path, e.g. 'Assets/PostFX/Main.asset'")] string path)
        {
            if (!TryGetCore(out _, out var profileType, out _, out var err)) return err;
            if (string.IsNullOrEmpty(path)) return ToolError.InvalidArgument("path is empty");
            if (!path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase)) path += ".asset";
            if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path) != null)
                return ToolError.Conflict($"Cannot create VolumeProfile '{path}' — an asset already exists at that path.",
                    hint: "pick a different path, or asset_delete the existing asset first.");

            var profile = ScriptableObject.CreateInstance(profileType);
            var missingFolder = AssetFolders.EnsureParentFolder(path);
            if (missingFolder != null) return missingFolder;
            AssetDatabase.CreateAsset(profile, path);
            AssetDatabase.SaveAssets();
            return new { path, guid = AssetDatabase.AssetPathToGUID(path) };
        }

        [McpTool("volume_create", "Add a Volume component to a new or existing GameObject. global=true affects the whole scene; global=false needs a trigger collider (auto-added).",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object CreateVolume(
            [McpDescription("VolumeProfile asset path to assign. Omit to leave empty.")] string profilePath = null,
            [McpDescription("Name for a NEW GameObject. Ignored if 'gameObject' is supplied.")] string name = "Volume",
            [McpDescription("Existing GameObject to add the Volume to. Omit to create a new one.")] GameObject gameObject = null,
            [McpDescription("Global volume (affects whole scene). False = local (needs a trigger collider).")] bool global = true,
            [McpDescription("Volume priority (higher wins overlaps)")] float priority = 0f,
            [McpDescription("Blend weight 0-1")] [McpRange(0f, 1f)] float weight = 1f,
            [McpDescription("Local-volume blend distance")] float blendDistance = 1f)
        {
            if (!TryGetCore(out var volumeType, out var profileType, out _, out var err)) return err;

            using (var scope = UndoScope.Begin("Create Volume"))
            {
                GameObject go;
                if (gameObject != null) go = gameObject;
                else
                {
                    go = new GameObject(string.IsNullOrEmpty(name) ? "Volume" : name);
                    Undo.RegisterCreatedObjectUndo(go, scope.Name);
                }

                var volume = Undo.AddComponent(go, volumeType);
                SetMember(volumeType, volume, "isGlobal", global);
                SetMember(volumeType, volume, "priority", priority);
                SetMember(volumeType, volume, "weight", weight);
                if (!global)
                {
                    SetMember(volumeType, volume, "blendDistance", blendDistance);
                    if (go.GetComponent<Collider>() == null)
                    {
                        var col = Undo.AddComponent<BoxCollider>(go);
                        col.isTrigger = true;
                    }
                }

                if (!string.IsNullOrEmpty(profilePath))
                {
                    var profileObj = AssetDatabase.LoadAssetAtPath(profilePath, profileType);
                    if (profileObj == null) return ToolError.NotFound("VolumeProfile", profilePath, suggestion: ToolName.Of(typeof(VolumeTools), nameof(VolumeTools.CreateProfile)));
                    SetMember(volumeType, volume, "sharedProfile", profileObj);
                }

                return ToolHelpers.SerializeGameObjectInfo(go);
            }
        }

        [McpTool("volume_add_override", "Add a post-processing override to a VolumeProfile by type name (Bloom, Vignette, ColorAdjustments, Tonemapping, DepthOfField, ...). Resolves against the active pipeline (URP/HDRP).",
            RequiresApproval = true,
            Effect = McpToolEffect.MutatesAdditively)]
        public static object AddOverride(
            [McpDescription("VolumeProfile asset path")] string profilePath,
            [McpDescription("Override type name, e.g. 'Bloom', 'Vignette', 'ColorAdjustments'")] string overrideType,
            [McpDescription("Enable all parameters' overrideState on add")] bool overrideAllParameters = false)
        {
            if (!TryGetCore(out _, out var profileType, out var vcType, out var err)) return err;
            var profile = AssetDatabase.LoadAssetAtPath(profilePath, profileType);
            if (profile == null) return ToolError.NotFound("VolumeProfile", profilePath, suggestion: ToolName.Of(typeof(VolumeTools), nameof(VolumeTools.CreateProfile)));

            var type = ResolveOverrideType(overrideType, vcType, out var rerr);
            if (type == null) return rerr;

            var hasMethod = profileType.GetMethod("Has", new[] { typeof(Type) });
            if (hasMethod != null && (bool)hasMethod.Invoke(profile, new object[] { type }))
                return ToolError.Conflict($"Profile already has a {type.Name} override.");

            var addMethod = profileType.GetMethod("Add", new[] { typeof(Type), typeof(bool) });
            if (addMethod == null) return ToolError.UnsupportedVersion("render pipeline (SRP Core)", "VolumeProfile.Add(Type,bool) not found on this SRP-core version.");
            addMethod.Invoke(profile, new object[] { type, overrideAllParameters });

            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssets();
            return new { profilePath, added = type.Name };
        }

        [McpTool("volume_set_override_property", "Set a parameter on a VolumeProfile override (e.g. Bloom.intensity). Enables overrideState so the value takes effect.",
            RequiresApproval = true)]
        public static object SetOverrideProperty(
            [McpDescription("VolumeProfile asset path")] string profilePath,
            [McpDescription("Override type name, e.g. 'Bloom'")] string overrideType,
            [McpDescription("Parameter name as serialized, e.g. 'intensity', 'threshold', 'color'")] string parameter,
            [McpDescription("JSON value matching the inner type. Scalars raw; Color {r,g,b,a}. Same rules as scriptableobject_set_property.")] JToken value,
            [McpDescription("Also enable the parameter's overrideState (default true)")] bool setOverrideState = true)
        {
            if (!TryGetCore(out _, out var profileType, out var vcType, out var err)) return err;
            var profile = AssetDatabase.LoadAssetAtPath(profilePath, profileType);
            if (profile == null) return ToolError.NotFound("VolumeProfile", profilePath, suggestion: ToolName.Of(typeof(VolumeTools), nameof(VolumeTools.CreateProfile)));

            var type = ResolveOverrideType(overrideType, vcType, out var rerr);
            if (type == null) return rerr;

            var vc = FindComponentInstance(profile, profileType, type);
            if (vc == null)
                return ToolError.NotFound($"{type.Name} override on profile", profilePath,
                    hint: "add it first with volume_add_override.");

            var so = new SerializedObject(vc);
            var prop = so.FindProperty(parameter);
            if (prop == null)
            {
                so.Dispose();
                return ToolError.NotFound("Parameter", parameter,
                    hint: "names: [" + string.Join(", ", ListParameterNames(vc)) + "]");
            }
            var valueProp = prop.FindPropertyRelative("m_Value");
            if (valueProp == null)
            {
                so.Dispose();
                return ToolError.UnsupportedVersion("render pipeline (SRP Core)", $"Parameter '{parameter}' has no settable m_Value (not a VolumeParameter<T>?).");
            }

            var applyErr = SerializedPropertyHelpers.ApplyValueToProperty(valueProp, value);
            if (applyErr != null) { so.Dispose(); return ToolError.InvalidArgument(applyErr); }

            if (setOverrideState)
            {
                var os = prop.FindPropertyRelative("m_OverrideState");
                if (os != null) os.boolValue = true;
            }
            so.ApplyModifiedProperties();
            so.Dispose();
            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssets();
            return $"Set {type.Name}.{parameter}";
        }

        [McpTool("volume_remove_override", "Remove an override (Bloom, Vignette, ...) from a VolumeProfile, the way the Inspector's Remove does: out of the list and out of the asset.",
            RequiresApproval = true)]
        public static object RemoveOverride(
            [McpDescription("VolumeProfile asset path")] string profilePath,
            [McpDescription("Override type name, e.g. 'Bloom'")] string overrideType)
        {
            // VolumeProfile.Remove leaves the component in the asset, so mirror SRP Core's RemoveComponent.
            if (!TryGetCore(out _, out var profileType, out var vcType, out var err)) return err;
            var profile = AssetDatabase.LoadAssetAtPath(profilePath, profileType);
            if (profile == null) return ToolError.NotFound("VolumeProfile", profilePath, suggestion: ToolName.Of(typeof(VolumeTools), nameof(VolumeTools.CreateProfile)));
            var type = ResolveOverrideType(overrideType, vcType, out var rerr);
            if (type == null) return rerr;

            using (var so = new SerializedObject(profile))
            {
                var list = so.FindProperty("components");
                if (list == null || !list.isArray)
                    return ToolError.UnsupportedVersion("render pipeline (SRP Core)", "VolumeProfile has no serialized 'components' list on this version.");
                for (int i = 0; i < list.arraySize; i++)
                {
                    var element = list.GetArrayElementAtIndex(i);
                    var component = element.objectReferenceValue;
                    if (component == null || component.GetType() != type) continue;
                    element.objectReferenceValue = null;
                    list.DeleteArrayElementAtIndex(i);
                    so.ApplyModifiedProperties();
                    Undo.DestroyObjectImmediate(component);
                    EditorUtility.SetDirty(profile);
                    AssetDatabase.SaveAssets();
                    return new { profilePath, removed = type.Name };
                }
            }
            return ToolError.NotFound($"{type.Name} override", profilePath,
                suggestion: ToolName.Of(typeof(VolumeTools), nameof(VolumeTools.ListOverrides)));
        }

        [McpTool("volume_list_overrides", "List the overrides on a VolumeProfile: each override's parameters with their current value and overrideState.")]
        public static object ListOverrides(
            [McpDescription("VolumeProfile asset path")] string profilePath)
        {
            if (!TryGetCore(out _, out var profileType, out _, out var err)) return err;
            var profile = AssetDatabase.LoadAssetAtPath(profilePath, profileType);
            if (profile == null) return ToolError.NotFound("VolumeProfile", profilePath, suggestion: ToolName.Of(typeof(VolumeTools), nameof(VolumeTools.CreateProfile)));

            var overrides = new List<object>();
            foreach (var vc in EnumerateComponents(profile, profileType))
            {
                if (vc == null) continue;
                overrides.Add(new { type = vc.GetType().Name, parameters = ListParameters(vc) });
            }
            return new { profilePath, count = overrides.Count, overrides };
        }

        [McpTool("volume_list_available_overrides", "List all VolumeComponent override types available in this project (grouped by namespace — URP vs HDRP).")]
        public static object ListAvailableOverrides()
        {
            if (!TryGetCore(out _, out _, out var vcType, out var err)) return err;
            var types = TypeCache.GetTypesDerivedFrom(vcType)
                .Where(t => !t.IsAbstract)
                .Select(t => new { name = t.Name, fullName = t.FullName, ns = t.Namespace })
                .OrderBy(t => t.name)
                .ToArray();
            return new { count = types.Length, overrides = types };
        }

        // Helpers

        private static bool TryGetCore(out Type volumeType, out Type profileType, out Type volumeComponentType, out McpToolResult err)
        {
            volumeType = ToolHelpers.FindType("UnityEngine.Rendering.Volume");
            profileType = ToolHelpers.FindType("UnityEngine.Rendering.VolumeProfile");
            volumeComponentType = ToolHelpers.FindType("UnityEngine.Rendering.VolumeComponent");
            err = null;
            if (volumeType != null && profileType != null && volumeComponentType != null) return true;

            // GraphicsSettings is always present, so it can tell Built-in from a missing package.
            if (GraphicsSettings.currentRenderPipeline == null)
                err = ToolError.Unsupported("Volumes require URP or HDRP — the active project uses the Built-in render pipeline.",
                    hint: "switch the render pipeline, or use Lighting/RenderSettings tools for Built-in effects.");
            else
                err = ToolError.MissingPackage("com.unity.render-pipelines.core",
                    hint: "the Volume framework types were not found in any loaded assembly.");
            return false;
        }

        private static Type ResolveOverrideType(string name, Type vcType, out McpToolResult err)
        {
            err = null;
            // Try the URP and HDRP namespaces first, then the bare name for user overrides.
            foreach (var candidate in new[]
                     {
                         "UnityEngine.Rendering.Universal." + name,
                         "UnityEngine.Rendering.HighDefinition." + name,
                         name
                     })
            {
                var t = ToolHelpers.FindType(candidate);
                if (t != null && !t.IsAbstract && vcType.IsAssignableFrom(t)) return t;
            }
            err = ToolError.NotFound("VolumeComponent override type", name, suggestion: ToolName.Of(typeof(VolumeTools), nameof(VolumeTools.ListAvailableOverrides)));
            return null;
        }

        private static IEnumerable EnumerateComponents(object profile, Type profileType)
        {
            var field = profileType.GetField("components");
            if (field?.GetValue(profile) is IEnumerable list) return list;
            return Array.Empty<object>();
        }

        private static UnityEngine.Object FindComponentInstance(object profile, Type profileType, Type overrideType)
        {
            foreach (var c in EnumerateComponents(profile, profileType))
                if (c != null && c.GetType() == overrideType)
                    return c as UnityEngine.Object;
            return null;
        }

        // List top level properties with m_Value and m_OverrideState, the VolumeParameter<T> shape.
        private static List<object> ListParameters(object vc)
        {
            var list = new List<object>();
            var so = new SerializedObject((UnityEngine.Object)vc);
            var iter = so.GetIterator();
            if (iter.NextVisible(true))
            {
                do
                {
                    if (iter.propertyPath == "m_Script") continue;
                    var overrideProp = iter.Copy().FindPropertyRelative("m_OverrideState");
                    var valueProp = iter.Copy().FindPropertyRelative("m_Value");
                    if (overrideProp != null && valueProp != null)
                        list.Add(new { name = iter.name, overrideState = overrideProp.boolValue, value = SerializedPropertyHelpers.ReadValue(valueProp) });
                } while (iter.NextVisible(false));
            }
            so.Dispose();
            return list;
        }

        private static IEnumerable<string> ListParameterNames(object vc)
        {
            foreach (var p in ListParameters(vc))
                yield return (string)p.GetType().GetProperty("name").GetValue(p);
        }

        private static void SetMember(Type t, object obj, string name, object value)
        {
            var p = t.GetProperty(name);
            if (p != null && p.CanWrite) { p.SetValue(obj, value); return; }
            var f = t.GetField(name);
            if (f != null) f.SetValue(obj, value);
        }
    }
}
