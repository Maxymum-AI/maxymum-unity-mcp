// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>
    /// Create ProBuilder primitives and run face operations on them.
    /// com.unity.probuilder is optional, so every ProBuilder type is reached by reflection.
    /// Verified against ProBuilder 6.0.9. CSG is left out because it is experimental in 6.x.
    /// </summary>
    [McpToolGroup("ProBuilder")]
    internal static class ProBuilderTools
    {
        const string k_Package = "com.unity.probuilder";
        const string k_MeshType = "UnityEngine.ProBuilder.ProBuilderMesh";

        // Tools

        [McpTool("probuilder_create_shape",
                 "Create an editable ProBuilder primitive as a new GameObject (cube, stair, curvedstair, prism, cylinder, plane, door, pipe, cone, sprite, arch, sphere, torus) with default parameters. Returns its path + face/vertex/edge counts.",
                 RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object CreateShape(
            [McpDescription("Shape to create: 'cube', 'stair', 'curvedstair', 'prism', 'cylinder', 'plane', 'door', 'pipe', 'cone', 'sprite', 'arch', 'sphere', 'torus'.")] string shapeType = "cube",
            [McpDescription("Optional name for the new GameObject. Omit to use the shape's name.")] string name = null)
        {
            var shapeGenType = ToolHelpers.FindType("UnityEngine.ProBuilder.ShapeGenerator");
            var shapeTypeEnum = ToolHelpers.FindType("UnityEngine.ProBuilder.ShapeType");
            var pivotEnum = ToolHelpers.FindType("UnityEngine.ProBuilder.PivotLocation");
            if (shapeGenType == null || shapeTypeEnum == null || pivotEnum == null)
                return ToolError.MissingPackage(k_Package);

            object shapeValue;
            try { shapeValue = Enum.Parse(shapeTypeEnum, shapeType, ignoreCase: true); }
            catch (ArgumentException)
            {
                return ToolError.InvalidArgument("shapeType", shapeType,
                    allowed: Enum.GetNames(shapeTypeEnum).Select(n => n.ToLowerInvariant()));
            }

            var create = shapeGenType.GetMethod("CreateShape", new[] { shapeTypeEnum, pivotEnum });
            if (create == null)
                return ToolError.UnsupportedVersion("ProBuilder", "ShapeGenerator.CreateShape(ShapeType, PivotLocation) not found in this ProBuilder version.");

            // Reflection must pass every argument, so pass PivotLocation.Center, which is 0.
            var pivotCenter = Enum.ToObject(pivotEnum, 0);
            var pbMesh = create.Invoke(null, new[] { shapeValue, pivotCenter }) as Component;
            if (pbMesh == null)
                return ToolError.UnityRefused($"ShapeGenerator.CreateShape returned no ProBuilderMesh for '{shapeType}'.");

            var go = pbMesh.gameObject;
            Undo.RegisterCreatedObjectUndo(go, $"Create ProBuilder {shapeType}");
            if (!string.IsNullOrEmpty(name))
                go.name = name;

            // Rebuild so the counts match the rendered mesh.
            Rebuild(pbMesh);
            EditorUtility.SetDirty(go);

            return ShapeInfo(go, pbMesh);
        }

        [McpTool("probuilder_get_info",
                 "Report whether a GameObject carries a ProBuilderMesh, and its face / vertex / edge / triangle counts.")]
        public static object GetInfo(
            [McpDescription("GameObject to inspect")] string gameObjectPath)
        {
            var go = ToolHelpers.FindGameObjectByPath(gameObjectPath);
            if (go == null)
                return ToolError.NotFound("GameObject", gameObjectPath, suggestion: ToolName.Of(typeof(GameObjectTools), nameof(GameObjectTools.Find)));

            var meshType = ToolHelpers.FindType(k_MeshType);
            if (meshType == null)
                return ToolError.MissingPackage(k_Package);

            var pbMesh = go.GetComponent(meshType);
            if (pbMesh == null)
                return new { gameObjectPath, isProBuilderMesh = false };

            return ShapeInfo(go, pbMesh);
        }

        [McpTool("probuilder_extrude",
                 "Extrude faces of a ProBuilderMesh outward by a distance. Each face is extruded individually along its own normal (shared edges split), so the operation always adds new side geometry. Operates on all faces by default, or a subset via faceIndices. Rebuilds the backing mesh.",
                 RequiresApproval = true, Undoable = true)]
        public static object Extrude(
            [McpDescription("GameObject with a ProBuilderMesh")] string gameObjectPath,
            [McpDescription("Extrude distance along the face normals")] float distance = 0.5f,
            [McpDescription("Face indices to extrude. Omit or empty to extrude every face.")] int[] faceIndices = null)
        {
            if (!TryGetMesh(gameObjectPath, out var go, out var pbMesh, out var meshType, out var err)) return err;

            var faces = SelectFaces(pbMesh, meshType, faceIndices, out var selectErr);
            if (selectErr != null) return selectErr;

            var extrudeType = ToolHelpers.FindType("UnityEngine.ProBuilder.MeshOperations.ExtrudeElements");
            var extrudeMethodEnum = ToolHelpers.FindType("UnityEngine.ProBuilder.ExtrudeMethod");
            var faceType = ToolHelpers.FindType("UnityEngine.ProBuilder.Face");
            if (extrudeType == null || extrudeMethodEnum == null || faceType == null)
                return ToolError.UnsupportedVersion("ProBuilder", "ProBuilder ExtrudeElements/ExtrudeMethod/Face types not found.");

            var faceEnumerable = MakeTypedList(faceType, faces);
            var enumerableFaceType = typeof(IEnumerable<>).MakeGenericType(faceType);
            var extrude = extrudeType.GetMethod("Extrude", BindingFlags.Public | BindingFlags.Static,
                null, new[] { meshType, enumerableFaceType, extrudeMethodEnum, typeof(float) }, null);
            if (extrude == null)
                return ToolError.UnsupportedVersion("ProBuilder", "ExtrudeElements.Extrude(mesh, IEnumerable<Face>, ExtrudeMethod, float) not found.");

            Undo.RegisterCompleteObjectUndo(pbMesh, "ProBuilder Extrude");
            // IndividualFaces is 0. A group extrude of a fully selected closed mesh has no boundary edges and adds no faces.
            var method = Enum.IsDefined(extrudeMethodEnum, "IndividualFaces")
                ? Enum.Parse(extrudeMethodEnum, "IndividualFaces")
                : Enum.ToObject(extrudeMethodEnum, 0);
            extrude.Invoke(null, new object[] { pbMesh, faceEnumerable, method, distance });

            Rebuild(pbMesh);
            EditorUtility.SetDirty(go);

            return ShapeInfo(go, pbMesh, "facesOperatedOn", faces.Count);
        }

        [McpTool("probuilder_subdivide",
                 "Subdivide faces of a ProBuilderMesh (insert a vertex at each face center and connect edge midpoints), increasing face/vertex counts. Operates on all faces by default, or a subset via faceIndices. Rebuilds the backing mesh.",
                 RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object Subdivide(
            [McpDescription("GameObject with a ProBuilderMesh")] string gameObjectPath,
            [McpDescription("Face indices to subdivide. Omit or empty to subdivide every face.")] int[] faceIndices = null)
        {
            if (!TryGetMesh(gameObjectPath, out var go, out var pbMesh, out var meshType, out var err)) return err;

            var faces = SelectFaces(pbMesh, meshType, faceIndices, out var selectErr);
            if (selectErr != null) return selectErr;

            // Subdivide(faces) is internal in ProBuilder 6.x and forwards to the public ConnectElements.Connect.
            var connectType = ToolHelpers.FindType("UnityEngine.ProBuilder.MeshOperations.ConnectElements");
            var faceType = ToolHelpers.FindType("UnityEngine.ProBuilder.Face");
            if (connectType == null || faceType == null)
                return ToolError.UnsupportedVersion("ProBuilder", "ProBuilder ConnectElements/Face types not found.");

            var faceEnumerable = MakeTypedList(faceType, faces);
            var enumerableFaceType = typeof(IEnumerable<>).MakeGenericType(faceType);
            var connect = connectType.GetMethod("Connect", BindingFlags.Public | BindingFlags.Static,
                null, new[] { meshType, enumerableFaceType }, null);
            if (connect == null)
                return ToolError.UnsupportedVersion("ProBuilder", "ConnectElements.Connect(mesh, IEnumerable<Face>) not found.");

            Undo.RegisterCompleteObjectUndo(pbMesh, "ProBuilder Subdivide");
            connect.Invoke(null, new object[] { pbMesh, faceEnumerable });

            Rebuild(pbMesh);
            EditorUtility.SetDirty(go);

            return ShapeInfo(go, pbMesh, "facesOperatedOn", faces.Count);
        }

        // Lost: the merged faces and their own face data.
        [McpTool("probuilder_merge_faces",
                 "Merge a set of faces of a ProBuilderMesh into a single face (Merge Faces action). Requires at least two faces. Rebuilds the backing mesh.",
                 RequiresApproval = true, Undoable = true, Effect = McpToolEffect.Mutates)]
        public static object MergeFaces(
            [McpDescription("GameObject with a ProBuilderMesh")] string gameObjectPath,
            [McpDescription("Face indices to merge into one face. At least two required.")] int[] faceIndices)
        {
            if (!TryGetMesh(gameObjectPath, out var go, out var pbMesh, out var meshType, out var err)) return err;

            if (faceIndices == null || faceIndices.Length < 2)
                return ToolError.InvalidArgument("faceIndices",
                    faceIndices == null ? "<null>" : string.Join(",", faceIndices),
                    hint: "Merge needs at least two face indices.");

            var faces = SelectFaces(pbMesh, meshType, faceIndices, out var selectErr);
            if (selectErr != null) return selectErr;

            var mergeType = ToolHelpers.FindType("UnityEngine.ProBuilder.MeshOperations.MergeElements");
            var faceType = ToolHelpers.FindType("UnityEngine.ProBuilder.Face");
            if (mergeType == null || faceType == null)
                return ToolError.UnsupportedVersion("ProBuilder", "ProBuilder MergeElements/Face types not found.");

            var faceEnumerable = MakeTypedList(faceType, faces);
            var enumerableFaceType = typeof(IEnumerable<>).MakeGenericType(faceType);
            var merge = mergeType.GetMethod("Merge", BindingFlags.Public | BindingFlags.Static,
                null, new[] { meshType, enumerableFaceType }, null);
            if (merge == null)
                return ToolError.UnsupportedVersion("ProBuilder", "MergeElements.Merge(mesh, IEnumerable<Face>) not found.");

            Undo.RegisterCompleteObjectUndo(pbMesh, "ProBuilder Merge Faces");
            merge.Invoke(null, new object[] { pbMesh, faceEnumerable });

            Rebuild(pbMesh);
            EditorUtility.SetDirty(go);

            return ShapeInfo(go, pbMesh, "facesMerged", faces.Count);
        }

        // Helpers

        private static bool TryGetMesh(string gameObjectPath, out GameObject go, out Component pbMesh,
            out Type meshType, out McpToolResult err)
        {
            go = null;
            pbMesh = null;
            err = null;
            meshType = ToolHelpers.FindType(k_MeshType);
            if (meshType == null)
            {
                err = ToolError.MissingPackage(k_Package);
                return false;
            }
            go = ToolHelpers.FindGameObjectByPath(gameObjectPath);
            if (go == null)
            {
                err = ToolError.NotFound("GameObject", gameObjectPath, suggestion: ToolName.Of(typeof(GameObjectTools), nameof(GameObjectTools.Find)));
                return false;
            }
            pbMesh = go.GetComponent(meshType);
            if (pbMesh == null)
            {
                err = ToolError.MissingComponent("ProBuilderMesh", gameObjectPath,
                    hint: $"It is not a ProBuilder mesh; create one with {ToolName.Of(typeof(ProBuilderTools), nameof(ProBuilderTools.CreateShape))}.");
                return false;
            }
            return true;
        }

        // Empty faceIndices selects every face.
        private static List<object> SelectFaces(Component pbMesh, Type meshType, int[] faceIndices, out McpToolResult err)
        {
            err = null;
            var allFaces = (meshType.GetProperty("faces")?.GetValue(pbMesh) as IEnumerable)?.Cast<object>().ToList()
                           ?? new List<object>();

            if (faceIndices == null || faceIndices.Length == 0)
                return allFaces;

            var selected = new List<object>(faceIndices.Length);
            foreach (var i in faceIndices)
            {
                if (i < 0 || i >= allFaces.Count)
                {
                    err = ToolError.InvalidArgument("faceIndices",
                        i, hint: $"Face index {i} is out of range; the mesh has {allFaces.Count} face(s) [0..{allFaces.Count - 1}].");
                    return null;
                }
                selected.Add(allFaces[i]);
            }
            return selected;
        }

        // The reflected op binds to IEnumerable<T>, which a List<object> does not satisfy.
        private static object MakeTypedList(Type elementType, IEnumerable<object> items)
        {
            var listType = typeof(List<>).MakeGenericType(elementType);
            var list = (IList)Activator.CreateInstance(listType);
            foreach (var item in items)
                list.Add(item);
            return list;
        }

        private static void Rebuild(Component pbMesh)
        {
            var t = pbMesh.GetType();

            // Find ToMesh by name and one enum parameter, which avoids binding MeshTopology into a signature array.
            var toMesh = t.GetMethods()
                .FirstOrDefault(m => m.Name == "ToMesh" && m.GetParameters().Length == 1
                                     && m.GetParameters()[0].ParameterType.IsEnum);
            if (toMesh != null)
            {
                var topologyType = toMesh.GetParameters()[0].ParameterType; // UnityEngine.MeshTopology
                // MeshTopology.Triangles is 0.
                toMesh.Invoke(pbMesh, new[] { Enum.ToObject(topologyType, 0) });
            }

            // Reflection must pass the optional mask, so pass RefreshMask.All.
            var refresh = t.GetMethods()
                .FirstOrDefault(m => m.Name == "Refresh" && m.GetParameters().Length == 1
                                     && m.GetParameters()[0].ParameterType.IsEnum);
            if (refresh != null)
            {
                var maskType = refresh.GetParameters()[0].ParameterType;
                var all = Enum.IsDefined(maskType, "All") ? Enum.Parse(maskType, "All") : Enum.ToObject(maskType, ~0);
                refresh.Invoke(pbMesh, new[] { all });
            }
        }

        private static int ReadIntMember(Component pbMesh, string member)
        {
            var prop = pbMesh.GetType().GetProperty(member);
            if (prop?.GetValue(pbMesh) is int i) return i;
            return 0;
        }

        // A JObject, not an anonymous type, so the extra key can be left out.
        private static JObject ShapeInfo(GameObject go, Component pbMesh, string extraKey = null, int extraValue = 0)
        {
            var path = ToolHelpers.GameObjectToPath(go);
            var info = new JObject
            {
                ["path"] = path,
                ["gameObjectPath"] = path,
                ["isProBuilderMesh"] = true,
                ["faceCount"] = ReadIntMember(pbMesh, "faceCount"),
                ["vertexCount"] = ReadIntMember(pbMesh, "vertexCount"),
                ["edgeCount"] = ReadIntMember(pbMesh, "edgeCount"),
                ["triangleCount"] = ReadIntMember(pbMesh, "triangleCount")
            };
            if (extraKey != null)
                info[extraKey] = extraValue;
            return info;
        }
    }
}
