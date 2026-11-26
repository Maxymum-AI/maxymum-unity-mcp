// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Inspect model assets for geometry stats, mesh quality and import settings.</summary>
    [McpToolGroup("Model")]
    internal static class ModelInspectionTools
    {
        // Model stats

        [McpTool("model_stats",
            "Report geometry stats for a model asset: vertex/triangle/submesh counts, UV channels, normals/tangents/colors, bounds, bones, blend shapes, materials, LODs. Aggregated totals + per-mesh detail.")]
        public static object Stats(GameObject model)
        {
            var assetPath = AssetDatabase.GetAssetPath(model);
            var meshFilters = model.GetComponentsInChildren<MeshFilter>(includeInactive: true);
            var skinned = model.GetComponentsInChildren<SkinnedMeshRenderer>(includeInactive: true);
            var renderers = model.GetComponentsInChildren<Renderer>(includeInactive: true);

            var meshes = new List<object>();
            int totalVerts = 0, totalTris = 0, totalSubmeshes = 0, totalBlendShapes = 0;
            bool anyNormals = false, anyTangents = false, anyColors = false;
            int maxUV = 0;

            foreach (var mf in meshFilters)
                if (mf.sharedMesh != null)
                    AppendMeshSummary(meshes, mf.sharedMesh, ToolHelpers.GameObjectToPath(mf.gameObject), null,
                        ref totalVerts, ref totalTris, ref totalSubmeshes, ref totalBlendShapes,
                        ref anyNormals, ref anyTangents, ref anyColors, ref maxUV);

            foreach (var smr in skinned)
                if (smr.sharedMesh != null)
                    AppendMeshSummary(meshes, smr.sharedMesh, ToolHelpers.GameObjectToPath(smr.gameObject), smr,
                        ref totalVerts, ref totalTris, ref totalSubmeshes, ref totalBlendShapes,
                        ref anyNormals, ref anyTangents, ref anyColors, ref maxUV);

            var aggregateBounds = ComputeWorldBounds(renderers);

            var materialSlots = renderers
                .SelectMany(r => r.sharedMaterials)
                .Where(m => m != null)
                .Select(m => m.name)
                .Distinct()
                .ToArray();

            var lodGroup = model.GetComponentInChildren<LODGroup>(true);
            object lodInfo = null;
            if (lodGroup != null)
            {
                lodInfo = new
                {
                    lodCount = lodGroup.lodCount,
                    fadeMode = lodGroup.fadeMode.ToString(),
                    levels = lodGroup.GetLODs().Select(lod => new
                    {
                        screenRelativeTransitionHeight = lod.screenRelativeTransitionHeight,
                        rendererCount = lod.renderers?.Length ?? 0
                    }).ToArray()
                };
            }

            return new
            {
                assetPath,
                name = model.name,
                bounds = SerializeBounds(aggregateBounds),
                meshCount = meshes.Count,
                rendererCount = renderers.Length,
                meshFilterCount = meshFilters.Length,
                skinnedMeshRendererCount = skinned.Length,
                totals = new
                {
                    vertices = totalVerts,
                    triangles = totalTris,
                    submeshes = totalSubmeshes,
                    blendShapes = totalBlendShapes,
                    maxUVChannels = maxUV,
                    anyMeshHasNormals = anyNormals,
                    anyMeshHasTangents = anyTangents,
                    anyMeshHasColors = anyColors
                },
                meshes,
                materialSlots,
                lodGroup = lodInfo
            };
        }

        static void AppendMeshSummary(List<object> meshes, Mesh mesh, string ownerPath, SkinnedMeshRenderer skinned,
            ref int totalVerts, ref int totalTris, ref int totalSubmeshes, ref int totalBlendShapes,
            ref bool anyNormals, ref bool anyTangents, ref bool anyColors, ref int maxUV)
        {
            var verts = mesh.vertexCount;
            var submeshes = new List<object>();
            var meshTris = 0;
            for (var s = 0; s < mesh.subMeshCount; s++)
            {
                var sub = mesh.GetSubMesh(s);
                var subTris = sub.topology == MeshTopology.Triangles ? sub.indexCount / 3 : 0;
                meshTris += subTris;
                submeshes.Add(new
                {
                    index = s,
                    topology = sub.topology.ToString(),
                    indexCount = sub.indexCount,
                    triangles = subTris,
                    baseVertex = sub.baseVertex,
                    firstVertex = sub.firstVertex,
                    vertexCount = sub.vertexCount
                });
            }

            var hasNormals = mesh.normals != null && mesh.normals.Length == verts;
            var hasTangents = mesh.tangents != null && mesh.tangents.Length == verts;
            var hasColors = mesh.colors != null && mesh.colors.Length > 0;
            var uvChannels = 0;
            for (var ch = 0; ch < 8; ch++)
            {
                var list = new List<Vector2>();
                mesh.GetUVs(ch, list);
                if (list.Count > 0) uvChannels = ch + 1;
            }

            totalVerts += verts;
            totalTris += meshTris;
            totalSubmeshes += mesh.subMeshCount;
            totalBlendShapes += mesh.blendShapeCount;
            if (hasNormals) anyNormals = true;
            if (hasTangents) anyTangents = true;
            if (hasColors) anyColors = true;
            if (uvChannels > maxUV) maxUV = uvChannels;

            meshes.Add(new
            {
                meshName = mesh.name,
                ownerPath,
                isSkinned = skinned != null,
                vertices = verts,
                triangles = meshTris,
                submeshes,
                uvChannels,
                hasNormals,
                hasTangents,
                hasColors,
                indexFormat = mesh.indexFormat.ToString(),
                blendShapeCount = mesh.blendShapeCount,
                boneCount = skinned != null ? skinned.bones.Length : (mesh.bindposes != null ? mesh.bindposes.Length : 0),
                isReadable = mesh.isReadable,
                bounds = SerializeBounds(mesh.bounds)
            });
        }

        // Model quality check

        [McpTool("model_quality_check",
            "Detect mesh quality issues across all meshes: degenerate/tiny triangles, duplicate-index triangles, non-manifold edges, boundary edges (holes), unused vertices, coincident-position vertices. Returns counts + sample indices.")]
        public static object QualityCheck(
            GameObject model,
            [McpDescription("Area threshold for 'tiny' triangles. Local-space units squared.")]
                [McpRange(0f, 1f)] float tinyAreaThreshold = 1e-8f,
            [McpDescription("Sample issues per category")]
                [McpRange(0, 64)] int sampleSize = 8)
        {
            var assetPath = AssetDatabase.GetAssetPath(model);
            var meshFilters = model.GetComponentsInChildren<MeshFilter>(true);
            var skinned = model.GetComponentsInChildren<SkinnedMeshRenderer>(true);

            var perMeshReports = new List<object>();
            var totals = new QualityTotals();

            foreach (var mf in meshFilters)
                if (mf.sharedMesh != null)
                    perMeshReports.Add(AnalyzeMesh(mf.sharedMesh, ToolHelpers.GameObjectToPath(mf.gameObject),
                        tinyAreaThreshold, sampleSize, totals));

            foreach (var smr in skinned)
                if (smr.sharedMesh != null)
                    perMeshReports.Add(AnalyzeMesh(smr.sharedMesh, ToolHelpers.GameObjectToPath(smr.gameObject),
                        tinyAreaThreshold, sampleSize, totals));

            return new
            {
                assetPath,
                tinyAreaThreshold,
                totals = new
                {
                    degenerateTriangles = totals.Degenerate,
                    tinyTriangles = totals.Tiny,
                    nonManifoldEdges = totals.NonManifold,
                    boundaryEdges = totals.Boundary,
                    holes = totals.Holes,
                    unusedVertices = totals.UnusedVerts,
                    coincidentPositionVertices = totals.Coincident,
                    isClosedManifold = totals.NonManifold == 0 && totals.Boundary == 0 && totals.Degenerate == 0
                },
                meshes = perMeshReports
            };
        }

        sealed class QualityTotals
        {
            public int Degenerate, Tiny, NonManifold, Boundary, Holes, UnusedVerts, Coincident;
        }

        static object AnalyzeMesh(Mesh mesh, string ownerPath, float tinyArea, int sampleSize, QualityTotals totals)
        {
            var verts = mesh.vertices;
            var tris = mesh.triangles; // flattened across submeshes for triangulated topology

            // Triangles per edge, keyed by both vertex indices packed into a long with the smaller one high.
            var edgeCounts = new Dictionary<long, int>(tris.Length);

            int degenerate = 0, tiny = 0;
            var degenerateSamples = new List<object>();
            var tinySamples = new List<object>();

            var vertUsed = new bool[verts.Length];

            for (var i = 0; i < tris.Length; i += 3)
            {
                int a = tris[i], b = tris[i + 1], c = tris[i + 2];
                if (a >= 0 && a < vertUsed.Length) vertUsed[a] = true;
                if (b >= 0 && b < vertUsed.Length) vertUsed[b] = true;
                if (c >= 0 && c < vertUsed.Length) vertUsed[c] = true;

                var triIndex = i / 3;

                if (a == b || b == c || a == c)
                {
                    degenerate++;
                    if (degenerateSamples.Count < sampleSize)
                        degenerateSamples.Add(new
                        {
                            triIndex,
                            reason = "duplicate vertex index",
                            indices = new[] { a, b, c }
                        });
                }
                else
                {
                    var area = 0.5f * Vector3.Cross(verts[b] - verts[a], verts[c] - verts[a]).magnitude;
                    if (area <= 0f)
                    {
                        degenerate++;
                        if (degenerateSamples.Count < sampleSize)
                            degenerateSamples.Add(new
                            {
                                triIndex,
                                reason = "zero area (collinear)",
                                area
                            });
                    }
                    else if (area < tinyArea)
                    {
                        tiny++;
                        if (tinySamples.Count < sampleSize)
                            tinySamples.Add(new
                            {
                                triIndex,
                                area
                            });
                    }
                }

                AddEdge(edgeCounts, a, b);
                AddEdge(edgeCounts, b, c);
                AddEdge(edgeCounts, c, a);
            }

            int nonManifold = 0, boundary = 0;
            var nonManifoldSamples = new List<object>();
            var boundaryEdgeKeys = new List<long>();
            foreach (var kv in edgeCounts)
            {
                if (kv.Value == 1)
                {
                    boundary++;
                    boundaryEdgeKeys.Add(kv.Key);
                }
                else if (kv.Value > 2)
                {
                    nonManifold++;
                    if (nonManifoldSamples.Count < sampleSize)
                    {
                        var (ea, eb) = UnpackEdge(kv.Key);
                        nonManifoldSamples.Add(new
                        {
                            v0 = ea,
                            v1 = eb,
                            triangleCount = kv.Value,
                            positionA = SerializeV3(verts[ea]),
                            positionB = SerializeV3(verts[eb])
                        });
                    }
                }
            }

            // Each connected component of the boundary edges is one hole.
            int holes = 0;
            var holeSamples = new List<object>();
            if (boundaryEdgeKeys.Count > 0)
            {
                var parent = new Dictionary<int, int>();
                int Find(int x)
                {
                    while (parent[x] != x)
                    {
                        parent[x] = parent[parent[x]];
                        x = parent[x];
                    }
                    return x;
                }
                foreach (var key in boundaryEdgeKeys)
                {
                    var (ea, eb) = UnpackEdge(key);
                    if (!parent.ContainsKey(ea)) parent[ea] = ea;
                    if (!parent.ContainsKey(eb)) parent[eb] = eb;
                    var ra = Find(ea);
                    var rb = Find(eb);
                    if (ra != rb) parent[ra] = rb;
                }
                var components = new Dictionary<int, (int edgeCount, int sampleVert)>();
                foreach (var key in boundaryEdgeKeys)
                {
                    var (ea, _) = UnpackEdge(key);
                    var root = Find(ea);
                    if (components.TryGetValue(root, out var c))
                        components[root] = (c.edgeCount + 1, c.sampleVert);
                    else
                        components[root] = (1, ea);
                }
                holes = components.Count;
                foreach (var c in components.Values.OrderByDescending(c => c.edgeCount))
                {
                    if (holeSamples.Count >= sampleSize) break;
                    holeSamples.Add(new
                    {
                        edgeCount = c.edgeCount,
                        samplePosition = SerializeV3(verts[c.sampleVert])
                    });
                }
            }

            int unused = 0;
            for (var i = 0; i < vertUsed.Length; i++) if (!vertUsed[i]) unused++;

            // Count vertices that share their position with at least one other.
            var positionGroups = new Dictionary<Vector3, int>();
            for (var i = 0; i < verts.Length; i++)
            {
                positionGroups.TryGetValue(verts[i], out var n);
                positionGroups[verts[i]] = n + 1;
            }
            var coincident = positionGroups.Values.Where(n => n > 1).Sum();
            var uniquePositions = positionGroups.Count;

            totals.Degenerate += degenerate;
            totals.Tiny += tiny;
            totals.NonManifold += nonManifold;
            totals.Boundary += boundary;
            totals.Holes += holes;
            totals.UnusedVerts += unused;
            totals.Coincident += coincident;

            return new
            {
                meshName = mesh.name,
                ownerPath,
                vertices = verts.Length,
                triangles = tris.Length / 3,
                uniquePositions,
                coincidentPositionVertices = coincident,
                unusedVertices = unused,
                degenerateTriangles = degenerate,
                tinyTriangles = tiny,
                nonManifoldEdges = nonManifold,
                boundaryEdges = boundary,
                holes,
                isClosedManifold = nonManifold == 0 && boundary == 0 && degenerate == 0,
                samples = new
                {
                    degenerateTriangles = degenerateSamples,
                    tinyTriangles = tinySamples,
                    nonManifoldEdges = nonManifoldSamples,
                    holes = holeSamples
                }
            };
        }

        static void AddEdge(Dictionary<long, int> counts, int a, int b)
        {
            if (a == b) return;
            var key = PackEdge(a, b);
            counts.TryGetValue(key, out var n);
            counts[key] = n + 1;
        }

        static long PackEdge(int a, int b)
        {
            int lo = a < b ? a : b;
            int hi = a < b ? b : a;
            return ((long)(uint)lo << 32) | (uint)hi;
        }

        static (int a, int b) UnpackEdge(long key) => ((int)(key >> 32), (int)(key & 0xFFFFFFFFL));

        // Import settings

        [McpTool("Report ModelImporter settings for a model asset (FBX/OBJ/etc.): scale, normals/tangents/UV import, smoothing angle, mesh compression, read/write, animation type, material import mode. Read-only.")]
        public static object GetImportSettings(
            [McpDescription("Model asset path, e.g. 'Assets/Models/Cube.fbx'")] string path)
        {
            if (string.IsNullOrEmpty(path))
                return ToolError.InvalidArgument("path", path, hint: "provide an Assets/... path");

            var importer = AssetImporter.GetAtPath(path) as ModelImporter;
            if (importer == null)
                return ToolError.WrongAssetType(path, "a model file (FBX, OBJ, DAE, BLEND, 3DS)",
                    hint: $"Pass the path of a model file; call {ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find))} with filter 't:Model' for the ones in the project.");

            return new
            {
                assetPath = path,
                scale = new
                {
                    globalScale = importer.globalScale,
                    useFileScale = importer.useFileScale,
                    fileScale = importer.fileScale
                },
                mesh = new
                {
                    isReadable = importer.isReadable,
                    meshCompression = importer.meshCompression,
                    optimizeMeshPolygons = importer.optimizeMeshPolygons,
                    optimizeMeshVertices = importer.optimizeMeshVertices,
                    weldVertices = importer.weldVertices,
                    addCollider = importer.addCollider,
                    keepQuads = importer.keepQuads,
                    preserveHierarchy = importer.preserveHierarchy,
                    sortHierarchyByName = importer.sortHierarchyByName,
                    bakeAxisConversion = importer.bakeAxisConversion,
                    importVisibility = importer.importVisibility,
                    importBlendShapes = importer.importBlendShapes,
                    importBlendShapeNormals = importer.importBlendShapeNormals,
                    importCameras = importer.importCameras,
                    importLights = importer.importLights
                },
                normalsAndTangents = new
                {
                    importNormals = importer.importNormals,
                    normalCalculationMode = importer.normalCalculationMode,
                    normalSmoothingAngle = importer.normalSmoothingAngle,
                    normalSmoothingSource = importer.normalSmoothingSource,
                    importTangents = importer.importTangents
                },
                uv = new
                {
                    generateSecondaryUV = importer.generateSecondaryUV,
                    secondaryUVAngleDistortion = importer.secondaryUVAngleDistortion,
                    secondaryUVAreaDistortion = importer.secondaryUVAreaDistortion,
                    secondaryUVHardAngle = importer.secondaryUVHardAngle,
                    secondaryUVPackMargin = importer.secondaryUVPackMargin,
                    swapUVChannels = importer.swapUVChannels
                },
                rig = new
                {
                    animationType = importer.animationType,
                    avatarSetup = importer.avatarSetup,
                    optimizeGameObjects = importer.optimizeGameObjects,
                    skinWeights = importer.skinWeights,
                    maxBonesPerVertex = importer.maxBonesPerVertex,
                    minBoneWeight = importer.minBoneWeight
                },
                animation = new
                {
                    importAnimation = importer.importAnimation,
                    animationCompression = importer.animationCompression,
                    animationPositionError = importer.animationPositionError,
                    animationRotationError = importer.animationRotationError,
                    animationScaleError = importer.animationScaleError,
                    clipCount = importer.clipAnimations?.Length ?? 0,
                    importConstraints = importer.importConstraints
                },
                materials = new
                {
                    materialImportMode = importer.materialImportMode,
                    materialLocation = importer.materialLocation,
                    materialName = importer.materialName,
                    materialSearch = importer.materialSearch
                }
            };
        }

        // Helpers

        static Bounds ComputeWorldBounds(Renderer[] renderers)
        {
            if (renderers == null || renderers.Length == 0) return new Bounds();
            var first = true;
            var b = new Bounds();
            foreach (var r in renderers)
            {
                if (r == null) continue;
                if (first) { b = r.bounds; first = false; }
                else b.Encapsulate(r.bounds);
            }
            return b;
        }

        static object SerializeBounds(Bounds b) => new
        {
            center = SerializeV3(b.center),
            size = SerializeV3(b.size),
            extents = SerializeV3(b.extents),
            min = SerializeV3(b.min),
            max = SerializeV3(b.max)
        };

        static object SerializeV3(Vector3 v) => new { x = v.x, y = v.y, z = v.z };
    }
}
