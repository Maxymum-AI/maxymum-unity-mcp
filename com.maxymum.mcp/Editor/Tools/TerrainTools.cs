// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Create and shape terrains procedurally so the model never streams raw float arrays.</summary>
    /// <remarks>TerrainData edits write to the asset, which Undo does not track, so those tools need approval and are not Undoable.</remarks>
    [McpToolGroup("Terrain")]
    [NoAutoStaticsCleanup]
    internal static partial class TerrainTools
    {
        static readonly int[] s_validHeightmapResolutions = { 33, 65, 129, 257, 513, 1025, 2049, 4097 };

        [McpTool("Create a Terrain: TerrainData asset + Terrain GameObject (with collider). Heightmap starts flat at 0 — shape it with terrain_set_heights.",
            RequiresApproval = true, SceneOnly = true,
            Effect = McpToolEffect.MutatesAdditively)]
        public static object Create(
            [McpDescription("TerrainData asset destination, e.g. 'Assets/Terrain/Main.asset'")] string terrainDataPath,
            [McpDescription("World width (X) in units")] float width = 500f,
            [McpDescription("World length (Z) in units")] float length = 500f,
            [McpDescription("Max height (Y) in units")] float height = 100f,
            [McpDescription("Heightmap resolution, 2^n+1: 33, 65, 129, 257, 513, 1025, 2049, 4097")] int heightmapResolution = 513,
            [McpDescription("Terrain GameObject name")] string name = "Terrain")
        {
            var resolutionError = EnsureHeightmapResolution(heightmapResolution);
            if (resolutionError != null) return resolutionError;

            if (string.IsNullOrEmpty(terrainDataPath))
                return ToolError.InvalidArgument("terrainDataPath is empty");
            if (!terrainDataPath.EndsWith(".asset", StringComparison.OrdinalIgnoreCase)) terrainDataPath += ".asset";
            if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(terrainDataPath) != null)
                return ToolError.Conflict($"Cannot create TerrainData '{terrainDataPath}' — an asset already exists at that path.",
                    hint: "pick a different path, or asset_delete the existing asset first.");

            // Set heightmapResolution before size, because assigning it resets size.
            var data = new TerrainData
            {
                heightmapResolution = heightmapResolution,
                size = new Vector3(width, height, length)
            };
            var missingFolder = AssetFolders.EnsureParentFolder(terrainDataPath);
            if (missingFolder != null) return missingFolder;
            AssetDatabase.CreateAsset(data, terrainDataPath);
            AssetDatabase.SaveAssets();

            var go = Terrain.CreateTerrainGameObject(data);
            go.name = string.IsNullOrEmpty(name) ? "Terrain" : name;
            Undo.RegisterCreatedObjectUndo(go, "Create terrain");

            return new
            {
                path = ToolHelpers.GameObjectToPath(go),
                terrainDataPath,
                size = new { x = data.size.x, y = data.size.y, z = data.size.z },
                heightmapResolution = data.heightmapResolution
            };
        }

        [McpTool("Reshape the terrain heightmap procedurally. Modes: 'Flat', 'Noise' (Perlin octaves), 'Island' (noise with radial falloff to 0 at edges), 'Slope'. Heights are normalized 0-1 of terrain max height.",
            RequiresApproval = true)]
        public static object SetHeights(
            Terrain terrain,
            [McpDescription("'Flat', 'Noise', 'Island', or 'Slope'")] string mode,
            [McpDescription("Flat: uniform height 0-1")] [McpRange(0f, 1f)] float flatHeight01 = 0f,
            [McpDescription("Noise/Island: peak amplitude 0-1")] [McpRange(0f, 1f)] float amplitude01 = 0.3f,
            [McpDescription("Noise/Island: world units per noise cell — larger = smoother hills")] float noiseScale = 50f,
            [McpDescription("Noise/Island: octave count")] [McpRange(1, 8)] int octaves = 4,
            [McpDescription("Noise/Island: seed for deterministic output")] int seed = 0,
            [McpDescription("Slope: start height 0-1")] [McpRange(0f, 1f)] float fromHeight01 = 0f,
            [McpDescription("Slope: end height 0-1")] [McpRange(0f, 1f)] float toHeight01 = 0.5f,
            [McpDescription("Slope: rising axis, 'X' or 'Z'")] string direction = "X")
        {
            var data = terrain.terrainData;
            var res = data.heightmapResolution;
            var size = data.size;
            var heights = new float[res, res];
            var step = 1f / Mathf.Max(1, res - 1);
            octaves = Mathf.Clamp(octaves, 1, 8);

            switch ((mode ?? "").Trim().ToLowerInvariant())
            {
                case "flat":
                    for (var row = 0; row < res; row++)
                        for (var col = 0; col < res; col++)
                            heights[row, col] = flatHeight01;
                    break;

                case "noise":
                case "island":
                    if (noiseScale <= 0f)
                        return ToolError.InvalidArgument("noiseScale", noiseScale, hint: "must be > 0 (world units per noise cell).");
                    var island = (mode ?? "").Trim().Equals("island", StringComparison.OrdinalIgnoreCase);
                    for (var row = 0; row < res; row++)
                    {
                        for (var col = 0; col < res; col++)
                        {
                            // In heights[row, col] the row runs along Z and the col along X.
                            var worldX = col * step * size.x;
                            var worldZ = row * step * size.z;
                            var value = amplitude01 * FractalNoise(worldX, worldZ, noiseScale, octaves, seed);
                            if (island)
                            {
                                var dx = col * step - 0.5f;
                                var dz = row * step - 0.5f;
                                var edgeDistance = Mathf.Sqrt(dx * dx + dz * dz) * 2f; // 0 at center, 1 at edge midpoints
                                var falloff = Mathf.Clamp01(1f - edgeDistance);
                                falloff = falloff * falloff * (3f - 2f * falloff); // smoothstep for a softer shoreline
                                value *= falloff;
                            }
                            heights[row, col] = Mathf.Clamp01(value);
                        }
                    }
                    break;

                case "slope":
                    bool alongX;
                    if (string.Equals(direction, "X", StringComparison.OrdinalIgnoreCase)) alongX = true;
                    else if (string.Equals(direction, "Z", StringComparison.OrdinalIgnoreCase)) alongX = false;
                    else return ToolError.InvalidArgument("direction", direction, allowed: new[] { "X", "Z" });
                    for (var row = 0; row < res; row++)
                        for (var col = 0; col < res; col++)
                            heights[row, col] = Mathf.Clamp01(Mathf.Lerp(fromHeight01, toHeight01, (alongX ? col : row) * step));
                    break;

                default:
                    return ToolError.InvalidArgument("mode", mode, allowed: new[] { "Flat", "Noise", "Island", "Slope" });
            }

            data.SetHeights(0, 0, heights);

            float min = 1f, max = 0f;
            for (var row = 0; row < res; row++)
                for (var col = 0; col < res; col++)
                {
                    var h = heights[row, col];
                    if (h < min) min = h;
                    if (h > max) max = h;
                }

            return new { mode, resolution = res, minHeight01 = min, maxHeight01 = max };
        }

        [McpTool("Create a TerrainLayer asset from a texture and append it to the terrain's layer list. Layer indices feed terrain_paint_by_rules.",
            RequiresApproval = true,
            Effect = McpToolEffect.MutatesAdditively)]
        public static object AddLayer(
            Terrain terrain,
            Texture2D diffuseTexture,
            [McpDescription("TerrainLayer asset destination, e.g. 'Assets/Terrain/Grass.terrainlayer'")] string layerAssetPath,
            [McpDescription("UV tile size in world units {x,y}. Omit for 15x15.")] Vector2? tileSize = null)
        {
            if (string.IsNullOrEmpty(layerAssetPath))
                return ToolError.InvalidArgument("layerAssetPath is empty");
            if (!layerAssetPath.EndsWith(".terrainlayer", StringComparison.OrdinalIgnoreCase) &&
                !layerAssetPath.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
                layerAssetPath += ".terrainlayer";
            if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(layerAssetPath) != null)
                return ToolError.Conflict($"Cannot create TerrainLayer '{layerAssetPath}' — an asset already exists at that path.",
                    hint: "pick a different path, or asset_delete the existing asset first.");

            var layer = new TerrainLayer
            {
                diffuseTexture = diffuseTexture,
                tileSize = tileSize ?? new Vector2(15f, 15f)
            };
            var missingFolder = AssetFolders.EnsureParentFolder(layerAssetPath);
            if (missingFolder != null) return missingFolder;
            AssetDatabase.CreateAsset(layer, layerAssetPath);
            AssetDatabase.SaveAssets();

            var data = terrain.terrainData;
            var existing = data.terrainLayers ?? Array.Empty<TerrainLayer>();
            var layers = new TerrainLayer[existing.Length + 1];
            Array.Copy(existing, layers, existing.Length);
            layers[existing.Length] = layer;
            data.terrainLayers = layers;

            return new { layerIndex = layers.Length - 1, layerAssetPath, layerCount = layers.Length };
        }

        [McpTool("Paint terrain layer weights from height/slope rules — procedural, no raw alphamap streaming. Each texel takes the weights of all matching rules (normalized to sum 1); texels matching no rule fall back to layer 0.",
            RequiresApproval = true)]
        public static object PaintByRules(
            Terrain terrain,
            [McpDescription("[{layerIndex, minHeight01=0, maxHeight01=1, minSlopeDegrees=0, maxSlopeDegrees=90, weight=1}]")] JArray rules)
        {
            var data = terrain.terrainData;
            var layerCount = data.terrainLayers?.Length ?? 0;
            if (layerCount == 0)
                return ToolError.Conflict("Terrain has no TerrainLayers to paint.",
                    hint: "add at least one with terrain_add_layer first.");
            if (rules == null || rules.Count == 0)
                return ToolError.InvalidArgument("rules", "empty",
                    hint: "pass [{layerIndex, minHeight01?, maxHeight01?, minSlopeDegrees?, maxSlopeDegrees?, weight?}] with >= 1 entry.");

            var parsed = new List<PaintRule>(rules.Count);
            for (var i = 0; i < rules.Count; i++)
            {
                if (!(rules[i] is JObject o))
                    return ToolError.InvalidArgument($"rules[{i}] must be {{layerIndex, minHeight01?, maxHeight01?, minSlopeDegrees?, maxSlopeDegrees?, weight?}}");
                var rule = new PaintRule
                {
                    LayerIndex = o["layerIndex"]?.Value<int>() ?? 0,
                    MinHeight01 = o["minHeight01"]?.Value<float>() ?? 0f,
                    MaxHeight01 = o["maxHeight01"]?.Value<float>() ?? 1f,
                    MinSlopeDegrees = o["minSlopeDegrees"]?.Value<float>() ?? 0f,
                    MaxSlopeDegrees = o["maxSlopeDegrees"]?.Value<float>() ?? 90f,
                    Weight = o["weight"]?.Value<float>() ?? 1f
                };
                if (rule.LayerIndex < 0 || rule.LayerIndex >= layerCount)
                    return ToolError.InvalidArgument($"rules[{i}].layerIndex", rule.LayerIndex,
                        hint: $"terrain has {layerCount} layer(s) — valid indices are 0..{layerCount - 1}.");
                if (rule.Weight <= 0f)
                    return ToolError.InvalidArgument($"rules[{i}].weight", rule.Weight, hint: "must be > 0.");
                parsed.Add(rule);
            }

            var res = data.alphamapResolution;
            var maps = new float[res, res, layerCount];
            var step = 1f / Mathf.Max(1, res - 1);
            var maxHeight = data.size.y;
            for (var row = 0; row < res; row++)
            {
                for (var col = 0; col < res; col++)
                {
                    // In maps[row, col, layer] the row runs along Z and the col along X.
                    var nx = col * step;
                    var nz = row * step;
                    var height01 = maxHeight > 0f ? data.GetInterpolatedHeight(nx, nz) / maxHeight : 0f;
                    var slopeDegrees = data.GetSteepness(nx, nz);

                    var total = 0f;
                    foreach (var rule in parsed)
                    {
                        if (height01 < rule.MinHeight01 || height01 > rule.MaxHeight01) continue;
                        if (slopeDegrees < rule.MinSlopeDegrees || slopeDegrees > rule.MaxSlopeDegrees) continue;
                        maps[row, col, rule.LayerIndex] += rule.Weight;
                        total += rule.Weight;
                    }

                    if (total <= 0f)
                    {
                        maps[row, col, 0] = 1f; // Base layer, since every texel's weights must sum to 1.
                    }
                    else
                    {
                        for (var layer = 0; layer < layerCount; layer++)
                            maps[row, col, layer] /= total;
                    }
                }
            }

            data.SetAlphamaps(0, 0, maps);
            return new { rulesApplied = parsed.Count, alphamapResolution = res, layerCount };
        }

        [McpTool("Scatter tree instances of a prefab across the terrain, constrained by height/slope. Deterministic per seed; appends to existing trees. Registers the prefab as a TreePrototype if absent.",
            RequiresApproval = true)]
        public static object ScatterTrees(
            Terrain terrain,
            GameObject treePrefab,
            [McpDescription("Target instance count")] int count = 100,
            [McpDescription("Seed for deterministic placement")] int seed = 0,
            [McpDescription("Min normalized height 0-1")] [McpRange(0f, 1f)] float minHeight01 = 0f,
            [McpDescription("Max normalized height 0-1")] [McpRange(0f, 1f)] float maxHeight01 = 1f,
            [McpDescription("Max slope in degrees")] [McpRange(0f, 90f)] float maxSlopeDegrees = 45f,
            [McpDescription("Uniform scale range {x=min,y=max}. Omit for 0.8-1.2.")] Vector2? scaleRange = null)
        {
            if (count <= 0)
                return ToolError.InvalidArgument("count", count, hint: "must be >= 1.");
            var range = scaleRange ?? new Vector2(0.8f, 1.2f);
            if (range.y < range.x)
                return ToolError.InvalidArgument("scaleRange", $"({range.x}, {range.y})", hint: "x (min) must be <= y (max).");

            var data = terrain.terrainData;

            var prototypes = data.treePrototypes;
            var prototypeIndex = -1;
            for (var i = 0; i < prototypes.Length; i++)
            {
                if (prototypes[i].prefab == treePrefab) { prototypeIndex = i; break; }
            }
            if (prototypeIndex < 0)
            {
                var expanded = new TreePrototype[prototypes.Length + 1];
                Array.Copy(prototypes, expanded, prototypes.Length);
                expanded[prototypes.Length] = new TreePrototype { prefab = treePrefab };
                data.treePrototypes = expanded;
                prototypeIndex = expanded.Length - 1;
            }

            var random = new System.Random(seed);
            var maxHeight = data.size.y;
            var planted = new List<TreeInstance>(count);
            var attempts = 0;
            var maxAttempts = count * 10;
            while (planted.Count < count && attempts < maxAttempts)
            {
                attempts++;
                var nx = (float)random.NextDouble();
                var nz = (float)random.NextDouble();
                var height01 = maxHeight > 0f ? data.GetInterpolatedHeight(nx, nz) / maxHeight : 0f;
                if (height01 < minHeight01 || height01 > maxHeight01) continue;
                if (data.GetSteepness(nx, nz) > maxSlopeDegrees) continue;

                var scale = Mathf.Lerp(range.x, range.y, (float)random.NextDouble());
                planted.Add(new TreeInstance
                {
                    position = new Vector3(nx, height01, nz),
                    widthScale = scale,
                    heightScale = scale,
                    rotation = (float)(random.NextDouble() * Math.PI * 2.0),
                    prototypeIndex = prototypeIndex,
                    color = Color.white,
                    lightmapColor = Color.white
                });
            }

            var existingInstances = data.treeInstances;
            var combined = new TreeInstance[existingInstances.Length + planted.Count];
            Array.Copy(existingInstances, combined, existingInstances.Length);
            planted.CopyTo(combined, existingInstances.Length);
            data.SetTreeInstances(combined, snapToHeightmap: true);

            return new { planted = planted.Count, attempts, prototypeIndex };
        }

        [McpTool("Sample terrain height at a world-space (x,z): local height, world Y, normalized 0-1, and steepness in degrees.")]
        public static object SampleHeight(
            Terrain terrain,
            [McpDescription("World-space X")] float worldX,
            [McpDescription("World-space Z")] float worldZ)
        {
            var data = terrain.terrainData;
            var localHeight = terrain.SampleHeight(new Vector3(worldX, 0f, worldZ));
            var position = terrain.transform.position;
            var size = data.size;
            var nx = size.x > 0f ? Mathf.Clamp01((worldX - position.x) / size.x) : 0f;
            var nz = size.z > 0f ? Mathf.Clamp01((worldZ - position.z) / size.z) : 0f;

            return new
            {
                worldX,
                worldZ,
                height = localHeight,
                worldY = position.y + localHeight,
                height01 = size.y > 0f ? localHeight / size.y : 0f,
                steepnessDegrees = data.GetSteepness(nx, nz)
            };
        }

        [McpTool("Terrain overview: size, resolutions, layers, tree prototypes/instances, and coarse min/max sampled height (33x33 sweep).")]
        public static object GetInfo(Terrain terrain)
        {
            var data = terrain.terrainData;
            var layers = (data.terrainLayers ?? Array.Empty<TerrainLayer>())
                .Select(layer => layer == null ? null : new
                {
                    name = layer.name,
                    assetPath = AssetDatabase.GetAssetPath(layer),
                    tileSize = new { x = layer.tileSize.x, y = layer.tileSize.y }
                })
                .ToArray();

            // A coarse 33x33 sweep is cheap and ignores the heightmap resolution.
            const int sweep = 33;
            float min = float.MaxValue, max = float.MinValue;
            for (var row = 0; row < sweep; row++)
                for (var col = 0; col < sweep; col++)
                {
                    var h = data.GetInterpolatedHeight(col / (float)(sweep - 1), row / (float)(sweep - 1));
                    if (h < min) min = h;
                    if (h > max) max = h;
                }

            return new
            {
                path = ToolHelpers.GameObjectToPath(terrain.gameObject),
                terrainDataPath = AssetDatabase.GetAssetPath(data),
                size = new { x = data.size.x, y = data.size.y, z = data.size.z },
                heightmapResolution = data.heightmapResolution,
                alphamapResolution = data.alphamapResolution,
                layerCount = layers.Length,
                layers,
                treePrototypeCount = data.treePrototypes.Length,
                treeInstanceCount = data.treeInstanceCount,
                minSampledHeight = min,
                maxSampledHeight = max,
                minSampledHeight01 = data.size.y > 0f ? min / data.size.y : 0f,
                maxSampledHeight01 = data.size.y > 0f ? max / data.size.y : 0f
            };
        }

        // Helpers

        static McpToolResult EnsureHeightmapResolution(int resolution)
        {
            foreach (var valid in s_validHeightmapResolutions)
                if (resolution == valid) return null;
            return ToolError.InvalidArgument("heightmapResolution", resolution,
                allowed: s_validHeightmapResolutions.Select(r => r.ToString()),
                hint: "must be 2^n+1 between 33 and 4097.");
        }

        // Octave-summed Perlin noise normalized to 0..1. PerlinNoise has no seed input, so the
        // seed deterministically offsets the sample coordinates instead.
        static float FractalNoise(float worldX, float worldZ, float noiseScale, int octaves, int seed)
        {
            var offsetX = seed * 7919.13f;
            var offsetZ = seed * 4513.37f;
            float sum = 0f, amplitude = 1f, frequency = 1f, range = 0f;
            for (var octave = 0; octave < octaves; octave++)
            {
                sum += amplitude * Mathf.PerlinNoise(worldX * frequency / noiseScale + offsetX,
                                                     worldZ * frequency / noiseScale + offsetZ);
                range += amplitude;
                amplitude *= 0.5f;
                frequency *= 2f;
            }
            return range > 0f ? sum / range : 0f;
        }

        struct PaintRule
        {
            public int LayerIndex;
            public float MinHeight01, MaxHeight01, MinSlopeDegrees, MaxSlopeDegrees;
            public float Weight;
        }
    }
}
