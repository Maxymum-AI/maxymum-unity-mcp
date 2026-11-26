// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Author splines from the optional com.unity.splines package through reflection.</summary>
    /// <remarks>Knot positions and tangents are Unity.Mathematics.float3.</remarks>
    [McpToolGroup("Splines")]
    internal static class SplinesTools
    {
        private const string Package = "com.unity.splines";
        private const string ContainerTypeName = "UnityEngine.Splines.SplineContainer";
        private const string KnotTypeName = "UnityEngine.Splines.BezierKnot";
        private const string SplineUtilityTypeName = "UnityEngine.Splines.SplineUtility";

        // Tools

        [McpTool("splines_create_container", "Add a SplineContainer to a GameObject. The container starts with one empty spline; add control points with splines_add_knot.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object CreateContainer(
            [McpDescription("GameObject to add the SplineContainer to")] string gameObjectPath)
        {
            var containerType = ToolHelpers.FindType(ContainerTypeName);
            if (containerType == null)
                return ToolError.MissingPackage(Package, hint: "Install Splines via Package Manager.");

            var go = ToolHelpers.FindGameObjectByPath(gameObjectPath);
            if (go == null)
                return ToolError.NotFound("GameObject", gameObjectPath, suggestion: ToolName.Of(typeof(GameObjectTools), nameof(GameObjectTools.Find)));

            var existing = go.GetComponent(containerType);
            var container = existing != null ? existing : Undo.AddComponent(go, containerType);
            if (container == null)
                return ToolError.UnityRefused($"Could not add SplineContainer to '{gameObjectPath}'");

            EditorUtility.SetDirty(container);
            return new
            {
                gameObjectPath = ToolHelpers.GameObjectToPath(go),
                alreadyPresent = existing != null,
                splineCount = SplineCount(container)
            };
        }

        [McpTool("splines_add_knot", "Append a control point (BezierKnot) to the SplineContainer's spline. Tangents default to zero (linear); set them with splines_set_tangent.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object AddKnot(
            [McpDescription("GameObject with a SplineContainer")] string gameObjectPath,
            [McpDescription("Knot position {x,y,z} (spline-local space)")] Vector3 position,
            [McpDescription("In tangent {x,y,z}. Omit for zero.")] Vector3? tangentIn = null,
            [McpDescription("Out tangent {x,y,z}. Omit for zero.")] Vector3? tangentOut = null,
            [McpDescription("Knot rotation (euler degrees). Omit for identity.")] Vector3? rotation = null)
        {
            if (!TryGetSpline(gameObjectPath, out var container, out var spline, out var err)) return err;

            var knotErr = BuildKnot(position, tangentIn, tangentOut, rotation, out var knot);
            if (knotErr != null) return knotErr;

            Undo.RecordObject(container, "Add spline knot");
            var add = spline.GetType().GetMethod("Add", new[] { knot.GetType() });
            if (add == null)
                return ToolError.UnsupportedVersion("Splines", "Spline.Add(BezierKnot) not found in this Splines version");
            add.Invoke(spline, new[] { knot });

            EditorUtility.SetDirty(container);
            return new
            {
                gameObjectPath = ToolHelpers.GameObjectToPath((container as Component)?.gameObject),
                knotCount = KnotCount(spline)
            };
        }

        [McpTool("splines_insert_knot", "Insert a control point at an index in the SplineContainer's spline, shifting later knots up.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object InsertKnot(
            [McpDescription("GameObject with a SplineContainer")] string gameObjectPath,
            [McpDescription("Index to insert at (0-based, 0..knotCount)")] int index,
            [McpDescription("Knot position {x,y,z} (spline-local space)")] Vector3 position,
            [McpDescription("In tangent {x,y,z}. Omit for zero.")] Vector3? tangentIn = null,
            [McpDescription("Out tangent {x,y,z}. Omit for zero.")] Vector3? tangentOut = null,
            [McpDescription("Knot rotation (euler degrees). Omit for identity.")] Vector3? rotation = null)
        {
            if (!TryGetSpline(gameObjectPath, out var container, out var spline, out var err)) return err;

            var count = KnotCount(spline);
            if (index < 0 || index > count)
                return ToolError.InvalidArgument("index", index,
                    hint: $"Spline has {count} knot(s); index must be in [0, {count}].");

            var knotErr = BuildKnot(position, tangentIn, tangentOut, rotation, out var knot);
            if (knotErr != null) return knotErr;

            Undo.RecordObject(container, "Insert spline knot");
            var insert = spline.GetType().GetMethod("Insert", new[] { typeof(int), knot.GetType() });
            if (insert == null)
                return ToolError.UnsupportedVersion("Splines", "Spline.Insert(int, BezierKnot) not found in this Splines version");
            insert.Invoke(spline, new[] { index, knot });

            EditorUtility.SetDirty(container);
            return new
            {
                gameObjectPath = ToolHelpers.GameObjectToPath((container as Component)?.gameObject),
                index,
                knotCount = KnotCount(spline)
            };
        }

        // Lost: the knot, its tangents and its rotation. Declared because the removal runs through reflection, which a source sweep cannot see.
        [McpTool("splines_remove_knot", "Remove the control point at an index from the SplineContainer's spline.",
            RequiresApproval = true, Undoable = true, SceneOnly = true,
            Effect = McpToolEffect.Mutates)]
        public static object RemoveKnot(
            [McpDescription("GameObject with a SplineContainer")] string gameObjectPath,
            [McpDescription("Index to remove (0-based)")] int index)
        {
            if (!TryGetSpline(gameObjectPath, out var container, out var spline, out var err)) return err;

            var count = KnotCount(spline);
            if (index < 0 || index >= count)
                return ToolError.InvalidArgument("index", index,
                    hint: $"Spline has {count} knot(s); index must be in [0, {count - 1}].");

            Undo.RecordObject(container, "Remove spline knot");
            var remove = spline.GetType().GetMethod("RemoveAt", new[] { typeof(int) });
            if (remove == null)
                return ToolError.UnsupportedVersion("Splines", "Spline.RemoveAt(int) not found in this Splines version");
            remove.Invoke(spline, new object[] { index });

            EditorUtility.SetDirty(container);
            return new
            {
                gameObjectPath = ToolHelpers.GameObjectToPath((container as Component)?.gameObject),
                index,
                knotCount = KnotCount(spline)
            };
        }

        [McpTool("splines_set_tangent", "Set the in/out tangent on a knot (boxed-struct read-modify-write). Omitted tangents stay unchanged. Returns the resulting tangents.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetTangent(
            [McpDescription("GameObject with a SplineContainer")] string gameObjectPath,
            [McpDescription("Knot index (0-based)")] int index,
            [McpDescription("New in tangent {x,y,z}. Omit to keep.")] Vector3? tangentIn = null,
            [McpDescription("New out tangent {x,y,z}. Omit to keep.")] Vector3? tangentOut = null)
        {
            if (!TryGetSpline(gameObjectPath, out var container, out var spline, out var err)) return err;

            var count = KnotCount(spline);
            if (index < 0 || index >= count)
                return ToolError.InvalidArgument("index", index,
                    hint: $"Spline has {count} knot(s); index must be in [0, {count - 1}].");

            // BezierKnot is a struct, so change the boxed copy and write it back through the indexer.
            var indexer = FindKnotIndexer(spline.GetType());
            if (indexer == null || !indexer.CanRead || !indexer.CanWrite)
                return ToolError.UnsupportedVersion("Splines", "Spline indexer (BezierKnot this[int]) not found in this Splines version");

            object knot = indexer.GetValue(spline, new object[] { index });
            if (knot == null)
                return ToolError.UnityRefused($"Knot at index {index} returned null");

            Undo.RecordObject(container, "Set spline tangent");

            if (tangentIn.HasValue)
            {
                var setErr = SetKnotFloat3(knot, "TangentIn", tangentIn.Value);
                if (setErr != null) return setErr;
            }
            if (tangentOut.HasValue)
            {
                var setErr = SetKnotFloat3(knot, "TangentOut", tangentOut.Value);
                if (setErr != null) return setErr;
            }

            indexer.SetValue(spline, knot, new object[] { index });
            EditorUtility.SetDirty(container);

            return new
            {
                index,
                tangentIn = ToolHelpers.SerializeVector3(ReadKnotVector3(knot, "TangentIn")),
                tangentOut = ToolHelpers.SerializeVector3(ReadKnotVector3(knot, "TangentOut"))
            };
        }

        [McpTool("splines_evaluate", "Evaluate the SplineContainer's spline at normalized t in [0,1], returning {position, tangent, up} in spline-local space.")]
        public static object Evaluate(
            [McpDescription("GameObject with a SplineContainer")] string gameObjectPath,
            [McpDescription("Normalized position along the spline, 0..1")] [McpRange(0f, 1f)] float t)
        {
            if (!TryGetSpline(gameObjectPath, out _, out var spline, out var err)) return err;

            if (KnotCount(spline) < 2)
                return ToolError.Conflict("Spline needs at least 2 knots to evaluate",
                    hint: "Add knots first with splines_add_knot.");

            var clamped = Mathf.Clamp01(t);

            var posErr = EvaluateSplineUtility("EvaluatePosition", spline, clamped, out var position);
            if (posErr != null) return posErr;
            var tanErr = EvaluateSplineUtility("EvaluateTangent", spline, clamped, out var tangent);
            if (tanErr != null) return tanErr;
            var upErr = EvaluateSplineUtility("EvaluateUpVector", spline, clamped, out var up);
            if (upErr != null) return upErr;

            return new
            {
                t = clamped,
                position = ToolHelpers.SerializeVector3(position),
                tangent = ToolHelpers.SerializeVector3(tangent),
                up = ToolHelpers.SerializeVector3(up)
            };
        }

        [McpTool("splines_close", "Set whether the SplineContainer's spline is closed (loops back to the first knot).",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object Close(
            [McpDescription("GameObject with a SplineContainer")] string gameObjectPath,
            [McpDescription("True to close the loop, false to open it")] bool closed)
        {
            if (!TryGetSpline(gameObjectPath, out var container, out var spline, out var err)) return err;

            var closedProp = spline.GetType().GetProperty("Closed");
            if (closedProp == null || !closedProp.CanWrite || closedProp.PropertyType != typeof(bool))
                return ToolError.UnsupportedVersion("Splines", "Spline.Closed (bool) not found in this Splines version");

            Undo.RecordObject(container, "Set spline closed");
            closedProp.SetValue(spline, closed);
            EditorUtility.SetDirty(container);

            return new
            {
                gameObjectPath = ToolHelpers.GameObjectToPath((container as Component)?.gameObject),
                closed = (bool)closedProp.GetValue(spline)
            };
        }

        [McpTool("splines_get_info", "Describe a SplineContainer: spline count, knot count of the active spline, closed flag, and each knot's position/tangents/rotation.")]
        public static object GetInfo(
            [McpDescription("GameObject with a SplineContainer")] string gameObjectPath)
        {
            if (!TryGetSpline(gameObjectPath, out var container, out var spline, out var err)) return err;

            var knots = new JArray();
            var indexer = FindKnotIndexer(spline.GetType());
            var count = KnotCount(spline);
            if (indexer != null && indexer.CanRead)
            {
                for (int i = 0; i < count; i++)
                {
                    var knot = indexer.GetValue(spline, new object[] { i });
                    if (knot == null) continue;
                    knots.Add(new JObject
                    {
                        ["index"] = i,
                        ["position"] = ToolHelpers.SerializeVector3(ReadKnotVector3(knot, "Position")),
                        ["tangentIn"] = ToolHelpers.SerializeVector3(ReadKnotVector3(knot, "TangentIn")),
                        ["tangentOut"] = ToolHelpers.SerializeVector3(ReadKnotVector3(knot, "TangentOut")),
                        ["rotation"] = ToolHelpers.SerializeQuaternion(ReadKnotQuaternion(knot, "Rotation"))
                    });
                }
            }

            var closedProp = spline.GetType().GetProperty("Closed");
            return new JObject
            {
                ["gameObjectPath"] = ToolHelpers.GameObjectToPath((container as Component)?.gameObject),
                ["splineCount"] = SplineCount(container),
                ["knotCount"] = count,
                ["closed"] = closedProp?.GetValue(spline) as bool? ?? false,
                ["knots"] = knots
            };
        }

        // Helpers

        private static bool TryGetSpline(string gameObjectPath, out Component container, out object spline, out McpToolResult err)
        {
            container = null;
            spline = null;
            err = null;

            var containerType = ToolHelpers.FindType(ContainerTypeName);
            if (containerType == null)
            {
                err = ToolError.MissingPackage(Package, hint: "Install Splines via Package Manager.");
                return false;
            }

            var go = ToolHelpers.FindGameObjectByPath(gameObjectPath);
            if (go == null)
            {
                err = ToolError.NotFound("GameObject", gameObjectPath, suggestion: ToolName.Of(typeof(GameObjectTools), nameof(GameObjectTools.Find)));
                return false;
            }

            container = go.GetComponent(containerType);
            if (container == null)
            {
                err = ToolError.MissingComponent("SplineContainer", gameObjectPath,
                    hint: $"Create one with {ToolName.Of(typeof(SplinesTools), nameof(SplinesTools.CreateContainer))}.");
                return false;
            }

            // SplineContainer.Spline is the first spline. A freshly added container always has one.
            spline = container.GetType().GetProperty("Spline")?.GetValue(container);
            if (spline == null)
            {
                err = ToolError.Conflict("SplineContainer has no active spline");
                return false;
            }
            return true;
        }

        // Tangents are set only when supplied.
        private static McpToolResult BuildKnot(Vector3 position, Vector3? tangentIn, Vector3? tangentOut, Vector3? rotation, out object knot)
        {
            knot = null;
            var knotType = ToolHelpers.FindType(KnotTypeName);
            if (knotType == null)
                return ToolError.UnsupportedVersion("Splines", $"Type '{KnotTypeName}' not found in this Splines version");

            knot = Activator.CreateInstance(knotType);

            var posErr = SetKnotFloat3(knot, "Position", position);
            if (posErr != null) { knot = null; return posErr; }

            if (tangentIn.HasValue)
            {
                var e = SetKnotFloat3(knot, "TangentIn", tangentIn.Value);
                if (e != null) { knot = null; return e; }
            }
            if (tangentOut.HasValue)
            {
                var e = SetKnotFloat3(knot, "TangentOut", tangentOut.Value);
                if (e != null) { knot = null; return e; }
            }
            // Always write a rotation. A default BezierKnot holds (0,0,0,0), which a save turns into identity.
            {
                var e = SetKnotQuaternion(knot, "Rotation",
                    rotation.HasValue ? Quaternion.Euler(rotation.Value) : Quaternion.identity);
                if (e != null) { knot = null; return e; }
            }
            return null;
        }

        // BezierKnot's position and tangents are public float3 fields.
        private static McpToolResult SetKnotFloat3(object boxedKnot, string memberName, Vector3 value)
        {
            var field = boxedKnot.GetType().GetField(memberName);
            if (field == null)
                return ToolError.UnsupportedVersion("Splines", $"BezierKnot member '{memberName}' not found");
            var converted = ToFloat3(field.FieldType, value);
            if (converted == null)
                return ToolError.UnsupportedVersion("Splines", $"Could not convert Vector3 to {field.FieldType.Name} for '{memberName}'");
            field.SetValue(boxedKnot, converted);
            return null;
        }

        // BezierKnot.Rotation is a Unity.Mathematics.quaternion, not a UnityEngine.Quaternion.
        private static McpToolResult SetKnotQuaternion(object boxedKnot, string memberName, Quaternion value)
        {
            var field = boxedKnot.GetType().GetField(memberName);
            if (field == null)
                return ToolError.UnsupportedVersion("Splines", $"BezierKnot member '{memberName}' not found");
            var converted = ToQuaternionStruct(field.FieldType, value);
            if (converted == null)
                return ToolError.UnsupportedVersion("Splines", $"Could not convert Quaternion to {field.FieldType.Name} for '{memberName}'");
            field.SetValue(boxedKnot, converted);
            return null;
        }

        private static Vector3 ReadKnotVector3(object knot, string memberName)
        {
            var field = knot.GetType().GetField(memberName);
            if (field == null) return Vector3.zero;
            return FromFloat3(field.GetValue(knot));
        }

        private static Quaternion ReadKnotQuaternion(object knot, string memberName)
        {
            var field = knot.GetType().GetField(memberName);
            if (field == null) return Quaternion.identity;
            return FromQuaternionStruct(field.GetValue(knot));
        }

        // Unity.Mathematics conversion
        // Unity.Mathematics may be absent, so float3 and quaternion are built through their public fields and constructors.

        private static object ToFloat3(Type float3Type, Vector3 v)
        {
            // Use the (float,float,float) constructor, which holds across versions, not the implicit Vector3 conversion.
            var ctor = float3Type.GetConstructor(new[] { typeof(float), typeof(float), typeof(float) });
            if (ctor != null)
                return ctor.Invoke(new object[] { v.x, v.y, v.z });

            var instance = Activator.CreateInstance(float3Type);
            var fx = float3Type.GetField("x");
            var fy = float3Type.GetField("y");
            var fz = float3Type.GetField("z");
            if (fx == null || fy == null || fz == null) return null;
            fx.SetValue(instance, v.x);
            fy.SetValue(instance, v.y);
            fz.SetValue(instance, v.z);
            return instance;
        }

        private static Vector3 FromFloat3(object float3)
        {
            if (float3 == null) return Vector3.zero;
            var t = float3.GetType();
            var x = t.GetField("x")?.GetValue(float3);
            var y = t.GetField("y")?.GetValue(float3);
            var z = t.GetField("z")?.GetValue(float3);
            return new Vector3(
                x is float fx ? fx : 0f,
                y is float fy ? fy : 0f,
                z is float fz ? fz : 0f);
        }

        private static object ToQuaternionStruct(Type quaternionType, Quaternion q)
        {
            // The four float constructor is the easiest to reach by reflection.
            var ctor = quaternionType.GetConstructor(new[] { typeof(float), typeof(float), typeof(float), typeof(float) });
            if (ctor != null)
                return ctor.Invoke(new object[] { q.x, q.y, q.z, q.w });

            var instance = Activator.CreateInstance(quaternionType);
            var valueField = quaternionType.GetField("value");
            if (valueField == null) return null;
            var float4 = Activator.CreateInstance(valueField.FieldType);
            var ft = float4.GetType();
            ft.GetField("x")?.SetValue(float4, q.x);
            ft.GetField("y")?.SetValue(float4, q.y);
            ft.GetField("z")?.SetValue(float4, q.z);
            ft.GetField("w")?.SetValue(float4, q.w);
            valueField.SetValue(instance, float4);
            return instance;
        }

        private static Quaternion FromQuaternionStruct(object quaternion)
        {
            if (quaternion == null) return Quaternion.identity;
            var valueField = quaternion.GetType().GetField("value");
            var float4 = valueField?.GetValue(quaternion);
            if (float4 == null) return Quaternion.identity;
            var ft = float4.GetType();
            var x = ft.GetField("x")?.GetValue(float4);
            var y = ft.GetField("y")?.GetValue(float4);
            var z = ft.GetField("z")?.GetValue(float4);
            var w = ft.GetField("w")?.GetValue(float4);
            return new Quaternion(
                x is float fx ? fx : 0f,
                y is float fy ? fy : 0f,
                z is float fz ? fz : 0f,
                w is float fw ? fw : 1f);
        }

        // SplineUtility evaluation

        // SplineUtility evaluate methods are generic over ISpline, so close the generic over the concrete Spline type.
        private static McpToolResult EvaluateSplineUtility(string methodName, object spline, float t, out Vector3 result)
        {
            result = Vector3.zero;
            var utilType = ToolHelpers.FindType(SplineUtilityTypeName);
            if (utilType == null)
                return ToolError.UnsupportedVersion("Splines", $"Type '{SplineUtilityTypeName}' not found in this Splines version");

            var method = utilType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == methodName
                    && m.IsGenericMethodDefinition
                    && m.GetParameters().Length == 2
                    && m.GetParameters()[1].ParameterType == typeof(float));
            if (method == null)
                return ToolError.UnsupportedVersion("Splines", $"SplineUtility.{methodName}<T>(T, float) not found in this Splines version");

            object value;
            try
            {
                var closed = method.MakeGenericMethod(spline.GetType());
                value = closed.Invoke(null, new[] { spline, (object)t });
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                return ToolError.UnityRefused($"SplineUtility.{methodName} threw: {ex.InnerException.Message}");
            }

            result = FromFloat3(value);
            return null;
        }

        // Member readers

        // Spline's knot indexer is `public BezierKnot this[int]`. The default name is "Item", but
        // resolve by signature (single int parameter) so an [IndexerName] rename in some Splines
        // version still works.
        private static PropertyInfo FindKnotIndexer(Type splineType)
        {
            var byName = splineType.GetProperty("Item");
            if (byName != null)
            {
                var p = byName.GetIndexParameters();
                if (p.Length == 1 && p[0].ParameterType == typeof(int)) return byName;
            }
            return splineType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(pi =>
                {
                    var ip = pi.GetIndexParameters();
                    return ip.Length == 1 && ip[0].ParameterType == typeof(int);
                });
        }

        private static int SplineCount(object container)
        {
            var splines = container.GetType().GetProperty("Splines")?.GetValue(container) as IEnumerable;
            if (splines == null) return 0;
            int count = 0;
            foreach (var _ in splines) count++;
            return count;
        }

        private static int KnotCount(object spline)
        {
            // Spline.Count is the knot count.
            var count = spline.GetType().GetProperty("Count")?.GetValue(spline);
            return count is int i ? i : 0;
        }
    }
}
