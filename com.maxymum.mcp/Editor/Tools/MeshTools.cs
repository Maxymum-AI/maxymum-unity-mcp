// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System.Linq;
using Maxymum.Mcp;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Tools that build simple meshes from arrays and save them as assets.</summary>
    [McpToolGroup("Mesh")]
    internal static class MeshTools
    {
        // Tools

        [McpTool("Return vertex/triangle/submesh counts plus bounds for a mesh asset (.asset, .fbx submesh — pass main asset).")]
        public static object GetInfo(Mesh mesh)
        {
            var bounds = mesh.bounds;
            return new
            {
                assetPath = AssetDatabase.GetAssetPath(mesh),
                name = mesh.name,
                vertexCount = mesh.vertexCount,
                triangleCount = mesh.triangles.Length / 3,
                submeshCount = mesh.subMeshCount,
                hasNormals = mesh.normals.Length > 0,
                hasUVs = mesh.uv.Length > 0,
                hasColors = mesh.colors.Length > 0,
                hasTangents = mesh.tangents.Length > 0,
                bounds = new
                {
                    center = ToolHelpers.SerializeVector3(bounds.center),
                    size = ToolHelpers.SerializeVector3(bounds.size)
                }
            };
        }

        [McpTool("Create a simple unit quad mesh asset (2 triangles, 4 vertices, UVs filled). For billboards, decals, shader testing. If a mesh asset already exists at the path its contents are REPLACED, in place, keeping the GUID so existing references survive (the result reports replaced:true) — unlike the other *_create tools, which refuse an occupied path.",
            RequiresApproval = true)]
        public static object CreateQuad(
            [McpDescription("Asset path, e.g. 'Assets/Meshes/Quad.asset'")] string path,
            [McpDescription("Width along X")] float width = 1f,
            [McpDescription("Height along Y")] float height = 1f)
        {
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".asset", System.StringComparison.OrdinalIgnoreCase))
                return ToolError.InvalidArgument("path", path, hint: "must end with '.asset'");

            var mesh = new Mesh { name = System.IO.Path.GetFileNameWithoutExtension(path) };
            var hw = width / 2f;
            var hh = height / 2f;
            mesh.vertices = new[]
            {
                new Vector3(-hw, -hh, 0),
                new Vector3( hw, -hh, 0),
                new Vector3( hw,  hh, 0),
                new Vector3(-hw,  hh, 0)
            };
            mesh.uv = new[]
            {
                new Vector2(0, 0), new Vector2(1, 0),
                new Vector2(1, 1), new Vector2(0, 1)
            };
            mesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();

            return SaveMeshAsset(mesh, path);
        }

        [McpTool("Build a mesh from vertex/triangle/optional UV arrays and save as asset. Vertices: flat triples (x,y,z). Triangles: int triples (a,b,c). UVs: flat pairs. vertCount = vertices.Length/3; triangle indices must be valid. If a mesh asset already exists at the path its contents are REPLACED, in place, keeping the GUID so existing references survive (the result reports replaced:true) — unlike the other *_create tools, which refuse an occupied path.",
            RequiresApproval = true)]
        public static object CreateFromArrays(
            [McpDescription("Asset path, e.g. 'Assets/Meshes/Custom.asset'")] string path,
            [McpDescription("Flat vertex positions [x0,y0,z0, x1,y1,z1, …]. Length must be multiple of 3.")] float[] vertices,
            [McpDescription("Flat triangle indices [a0,b0,c0, …]. Length must be multiple of 3 and < 65536 unless 32-bit indexing.")] int[] triangles,
            [McpDescription("Optional flat UV array [u0,v0, …]. If present, length = 2× vertex count.")] float[] uvs = null,
            [McpDescription("Recalculate normals from triangles. False = zero normals.")] bool recalculateNormals = true,
            [McpDescription("Use 32-bit indices (allows >65k vertices).")] bool use32BitIndices = false)
        {
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".asset", System.StringComparison.OrdinalIgnoreCase))
                return ToolError.InvalidArgument("path", path, hint: "must end with '.asset'");
            if (vertices == null || vertices.Length == 0 || vertices.Length % 3 != 0)
                return ToolError.InvalidArgument("vertices", $"length={vertices?.Length}",
                    hint: "must be a non-empty array whose length is a multiple of 3");
            if (triangles == null || triangles.Length == 0 || triangles.Length % 3 != 0)
                return ToolError.InvalidArgument("triangles", $"length={triangles?.Length}",
                    hint: "must be a non-empty array whose length is a multiple of 3");

            int vertCount = vertices.Length / 3;
            if (uvs != null && uvs.Length != vertCount * 2)
                return ToolError.InvalidArgument("uvs",
                    $"length={uvs.Length} but expected {vertCount * 2} (2 floats per vertex)");

            foreach (var idx in triangles)
            {
                if (idx < 0 || idx >= vertCount)
                    return ToolError.InvalidArgument("triangles",
                        $"index {idx} out of range",
                        hint: $"valid index range 0..{vertCount - 1}");
            }

            if (vertCount > 65535 && !use32BitIndices)
                return ToolError.InvalidArgument("vertices",
                    $"vertex count {vertCount} > 65535",
                    hint: "set use32BitIndices=true for meshes with >65k vertices.");

            var verts = new Vector3[vertCount];
            for (int i = 0; i < vertCount; i++)
                verts[i] = new Vector3(vertices[i * 3], vertices[i * 3 + 1], vertices[i * 3 + 2]);

            var mesh = new Mesh { name = System.IO.Path.GetFileNameWithoutExtension(path) };
            if (use32BitIndices) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.vertices = verts;
            if (uvs != null)
            {
                var uvArr = new Vector2[vertCount];
                for (int i = 0; i < vertCount; i++)
                    uvArr[i] = new Vector2(uvs[i * 2], uvs[i * 2 + 1]);
                mesh.uv = uvArr;
            }
            mesh.triangles = triangles;
            if (recalculateNormals) mesh.RecalculateNormals();
            mesh.RecalculateBounds();

            return SaveMeshAsset(mesh, path);
        }

        // Helpers

        private static object SaveMeshAsset(Mesh mesh, string assetPath)
        {
            var dir = System.IO.Path.GetDirectoryName(assetPath);
            if (!string.IsNullOrEmpty(dir) && !AssetDatabase.IsValidFolder(dir))
            {
                var parts = dir.Split('/');
                var current = parts[0];
                for (int i = 1; i < parts.Length; i++)
                {
                    var next = current + "/" + parts[i];
                    if (!AssetDatabase.IsValidFolder(next))
                        AssetDatabase.CreateFolder(current, parts[i]);
                    current = next;
                }
            }

            // Copy into an existing mesh asset so its GUID and references survive.
            var existing = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
            if (existing != null)
            {
                EditorUtility.CopySerialized(mesh, existing);
                AssetDatabase.SaveAssets();
                return new
                {
                    assetPath,
                    replaced = true,
                    vertexCount = existing.vertexCount,
                    triangleCount = existing.triangles.Length / 3
                };
            }

            AssetDatabase.CreateAsset(mesh, assetPath);
            AssetDatabase.SaveAssets();
            return new
            {
                assetPath,
                replaced = false,
                vertexCount = mesh.vertexCount,
                triangleCount = mesh.triangles.Length / 3
            };
        }
    }
}
