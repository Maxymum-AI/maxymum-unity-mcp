// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Linq;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Add detail prototypes and paint their density maps by rules.</summary>
    internal static partial class TerrainTools
    {
        [McpTool("Add a detail (grass from a texture, or a small mesh from a prefab) to a terrain's detail list; its index feeds terrain_paint_details_by_rules. Give exactly one of grassTexturePath and detailPrefabPath.",
            RequiresApproval = true, Effect = McpToolEffect.MutatesAdditively)]
        public static object AddDetail(
            Terrain terrain,
            [McpDescription("Grass texture")] Texture2D grassTexture = null,
            [McpDescription("Prefab whose mesh is the detail, e.g. a rock or a flower")] GameObject detailPrefab = null,
            [McpDescription("Smallest width")] [McpRange(0, 1000)] float minWidth = 1f,
            [McpDescription("Largest width")] [McpRange(0, 1000)] float maxWidth = 2f,
            [McpDescription("Smallest height")] [McpRange(0, 1000)] float minHeight = 1f,
            [McpDescription("Largest height")] [McpRange(0, 1000)] float maxHeight = 2f)
        {
            if ((grassTexture == null) == (detailPrefab == null))
                return ToolError.InvalidArgument("A detail is either a grass texture or a prefab, so give exactly one of them.",
                    hint: "Pass grassTexturePath or detailPrefabPath, not both and not neither.");
            if (minWidth > maxWidth || minHeight > maxHeight)
                return ToolError.InvalidArgument("A smallest size is larger than the largest.", hint: "Make minWidth <= maxWidth and minHeight <= maxHeight.");

            var prototype = new DetailPrototype
            {
                minWidth = minWidth, maxWidth = maxWidth, minHeight = minHeight, maxHeight = maxHeight,
            };
            if (grassTexture != null)
            {
                prototype.prototypeTexture = grassTexture;
                prototype.renderMode = DetailRenderMode.GrassBillboard;
                prototype.usePrototypeMesh = false;
            }
            else
            {
                prototype.prototype = detailPrefab;
                prototype.renderMode = DetailRenderMode.VertexLit;
                prototype.usePrototypeMesh = true;
            }

            var data = terrain.terrainData;
            Undo.RegisterCompleteObjectUndo(data, "Add terrain detail");
            var prototypes = (data.detailPrototypes ?? Array.Empty<DetailPrototype>()).ToList();
            prototypes.Add(prototype);
            data.detailPrototypes = prototypes.ToArray();
            EditorUtility.SetDirty(data);
            return new
            {
                detailIndex = prototypes.Count - 1,
                detailCount = prototypes.Count,
                kind = grassTexture != null ? "grass" : "mesh",
                source = AssetDatabase.GetAssetPath(grassTexture != null ? (UnityEngine.Object)grassTexture : detailPrefab),
            };
        }

        [McpTool("Paint one terrain detail (grass or mesh, from terrain_add_detail) from height/slope rules: every detail cell that matches gets the density, every other cell of that detail is cleared. Other details are left alone.",
            RequiresApproval = true)]
        public static object PaintDetailsByRules(
            Terrain terrain,
            [McpDescription("Index in the terrain's detail list")] [McpRange(0, 1000)] int detailIndex,
            [McpDescription("Value written into each matching cell: how dense the detail grows there (0 clears)")] [McpRange(0, 255)] int density = 8,
            [McpDescription("Lowest height, 0 to 1 of the terrain's height")] [McpRange(0, 1)] float minHeight01 = 0f,
            [McpDescription("Highest height, 0 to 1")] [McpRange(0, 1)] float maxHeight01 = 1f,
            [McpDescription("Least steepness in degrees")] [McpRange(0, 90)] float minSlopeDegrees = 0f,
            [McpDescription("Most steepness in degrees")] [McpRange(0, 90)] float maxSlopeDegrees = 90f)
        {
            var data = terrain.terrainData;
            var count = data.detailPrototypes?.Length ?? 0;
            if (detailIndex >= count)
                return ToolError.InvalidArgument("detailIndex", detailIndex,
                    hint: count == 0 ? $"The terrain has no details; add one with {ToolName.Of(typeof(TerrainTools), nameof(AddDetail))}." : $"The terrain has {count} detail(s), numbered 0 to {count - 1}.");
            if (minHeight01 > maxHeight01 || minSlopeDegrees > maxSlopeDegrees)
                return ToolError.InvalidArgument("A lowest value is above its highest.", hint: "Make minHeight01 <= maxHeight01 and minSlopeDegrees <= maxSlopeDegrees.");

            var res = data.detailResolution;
            var map = new int[res, res];
            var maxHeight = data.size.y;
            var step = 1f / Mathf.Max(1, res - 1);
            var painted = 0;
            for (var row = 0; row < res; row++)
                for (var col = 0; col < res; col++)
                {
                    // In map[row, col] the row runs along Z and the col along X, as in the heightmap.
                    float nx = col * step, nz = row * step;
                    var height01 = maxHeight > 0f ? data.GetInterpolatedHeight(nx, nz) / maxHeight : 0f;
                    var slope = data.GetSteepness(nx, nz);
                    if (height01 < minHeight01 || height01 > maxHeight01 || slope < minSlopeDegrees || slope > maxSlopeDegrees) continue;
                    map[row, col] = density;
                    if (density > 0) painted++;
                }
            Undo.RegisterCompleteObjectUndo(data, "Paint terrain details");
            data.SetDetailLayer(0, 0, detailIndex, map);
            EditorUtility.SetDirty(data);
            return new { detailIndex, density, detailResolution = res, cellsPainted = painted, cells = res * res };
        }
    }
}
