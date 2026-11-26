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
using UnityEngine.Tilemaps;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Create and paint 2D Tilemaps.</summary>
    /// <remarks>Edits use Undo.RegisterCompleteObjectUndo because RecordObject misses the tilemap's sparse tile storage.</remarks>
    [McpToolGroup("Tilemap")]
    internal static class TilemapTools
    {
        [McpTool("tilemap_create", "Create a Grid with a child Tilemap (+ TilemapRenderer). The Grid is the parent; tiles paint onto the Tilemap.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object Create(
            [McpDescription("Grid GameObject name")] string gridName = "Grid",
            [McpDescription("Tilemap GameObject name")] string tilemapName = "Tilemap",
            [McpDescription("Optional parent for the Grid. Omit for scene root.")] GameObject parent = null,
            [McpDescription("Sorting layer name. Omit for 'Default'.")] string sortingLayer = null,
            [McpDescription("Renderer order in layer")] int orderInLayer = 0)
        {
            if (!string.IsNullOrEmpty(sortingLayer) && !SortingLayer.layers.Any(l => l.name == sortingLayer))
                return ToolError.InvalidArgument("sortingLayer", sortingLayer,
                    hint: "create it with sortinglayer_create, or use an existing name (sortinglayer_list).");

            using (var scope = UndoScope.Begin("Create Tilemap"))
            {
                var gridGo = new GameObject(string.IsNullOrEmpty(gridName) ? "Grid" : gridName);
                Undo.RegisterCreatedObjectUndo(gridGo, scope.Name);
                if (parent != null) Undo.SetTransformParent(gridGo.transform, parent.transform, scope.Name);
                gridGo.AddComponent<Grid>();

                var tmGo = new GameObject(string.IsNullOrEmpty(tilemapName) ? "Tilemap" : tilemapName);
                Undo.RegisterCreatedObjectUndo(tmGo, scope.Name);
                Undo.SetTransformParent(tmGo.transform, gridGo.transform, scope.Name);
                tmGo.AddComponent<Tilemap>();
                var renderer = tmGo.AddComponent<TilemapRenderer>();
                if (!string.IsNullOrEmpty(sortingLayer)) renderer.sortingLayerName = sortingLayer;
                renderer.sortingOrder = orderInLayer;

                return new
                {
                    gridPath = ToolHelpers.GameObjectToPath(gridGo),
                    tilemapPath = ToolHelpers.GameObjectToPath(tmGo),
                    sortingLayer = renderer.sortingLayerName,
                    orderInLayer
                };
            }
        }

        [McpTool("tilemap_create_tile_asset", "Create a Tile asset from a Sprite for painting onto a Tilemap.",
            RequiresApproval = true,
            Effect = McpToolEffect.MutatesAdditively)]
        public static object CreateTileAsset(
            Sprite sprite,
            [McpDescription("Destination asset path, e.g. 'Assets/Tiles/Grass.asset'")] string path,
            [McpDescription("Tint R 0-1")] [McpRange(0f, 1f)] float colorR = 1f,
            [McpDescription("Tint G 0-1")] [McpRange(0f, 1f)] float colorG = 1f,
            [McpDescription("Tint B 0-1")] [McpRange(0f, 1f)] float colorB = 1f,
            [McpDescription("Tint A 0-1")] [McpRange(0f, 1f)] float colorA = 1f,
            [McpDescription("'None', 'Sprite', or 'Grid'")] string colliderType = "Sprite")
        {
            if (string.IsNullOrEmpty(path))
                return ToolError.InvalidArgument("path is empty");
            if (!path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase)) path += ".asset";
            if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path) != null)
                return ToolError.Conflict($"Cannot create Tile '{path}' — an asset already exists at that path.",
                    hint: "pick a different path, or asset_delete the existing asset first.");
            if (!Enum.TryParse<Tile.ColliderType>(colliderType, true, out var ct))
                return ToolError.InvalidArgument("colliderType", colliderType, allowed: new[] { "None", "Sprite", "Grid" });

            var tile = ScriptableObject.CreateInstance<Tile>();
            tile.sprite = sprite;
            tile.color = new Color(colorR, colorG, colorB, colorA);
            tile.colliderType = ct;
            var missingFolder = AssetFolders.EnsureParentFolder(path);
            if (missingFolder != null) return missingFolder;
            AssetDatabase.CreateAsset(tile, path);
            AssetDatabase.SaveAssets();

            return new { path, sprite = AssetDatabase.GetAssetPath(sprite), guid = AssetDatabase.AssetPathToGUID(path) };
        }

        [McpTool("tilemap_set_tile", "Place a tile asset at a cell on a Tilemap.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetTile(
            Tilemap tilemap,
            [McpDescription("Tile/TileBase asset path")] string tilePath,
            [McpDescription("Cell X")] int x,
            [McpDescription("Cell Y")] int y,
            [McpDescription("Cell Z (usually 0)")] int z = 0)
        {
            var tile = AssetDatabase.LoadAssetAtPath<TileBase>(tilePath);
            if (tile == null) return ToolError.NotFound("Tile asset", tilePath, hint: "create one with tilemap_create_tile_asset.");

            Undo.RegisterCompleteObjectUndo(tilemap, "Set tile");
            tilemap.SetTile(new Vector3Int(x, y, z), tile);
            return new { tilemap = ToolHelpers.GameObjectToPath(tilemap.gameObject), cell = new { x, y, z }, tile = tile.name };
        }

        // Lost: whatever was in a cell whose tilePath is null. tilemap_set_tile cannot erase, so it carries no Effect.
        [McpTool("tilemap_set_tiles", "Place many tiles in one call (single rebuild + single undo). Mix paint and erase: a null/empty tilePath clears that cell.",
            RequiresApproval = true, Undoable = true, SceneOnly = true, Effect = McpToolEffect.Mutates)]
        public static object SetTiles(
            Tilemap tilemap,
            [McpDescription("[{x,y,z?,tilePath}]. tilePath null/empty clears that cell.")] JArray tiles)
        {
            if (tiles == null || tiles.Count == 0)
                return ToolError.InvalidArgument("tiles", "empty", hint: "pass [{x,y,z?,tilePath}] with >= 1 entry.");

            var positions = new Vector3Int[tiles.Count];
            var tileArray = new TileBase[tiles.Count];
            var cache = new Dictionary<string, TileBase>();
            int placed = 0, cleared = 0;

            for (int i = 0; i < tiles.Count; i++)
            {
                if (!(tiles[i] is JObject o))
                    return ToolError.InvalidArgument($"tiles[{i}] must be {{x,y,z?,tilePath}}");
                positions[i] = new Vector3Int(o["x"]?.Value<int>() ?? 0, o["y"]?.Value<int>() ?? 0, o["z"]?.Value<int>() ?? 0);

                var path = o["tilePath"]?.Value<string>();
                if (string.IsNullOrEmpty(path)) { tileArray[i] = null; cleared++; continue; }
                if (!cache.TryGetValue(path, out var tile))
                {
                    tile = AssetDatabase.LoadAssetAtPath<TileBase>(path);
                    if (tile == null) return ToolError.NotFound("Tile asset", path, hint: $"tiles[{i}] references a missing tile.");
                    cache[path] = tile;
                }
                tileArray[i] = tile;
                placed++;
            }

            Undo.RegisterCompleteObjectUndo(tilemap, "Set tiles");
            tilemap.SetTiles(positions, tileArray);
            return new { tilemap = ToolHelpers.GameObjectToPath(tilemap.gameObject), placed, cleared };
        }

        [McpTool("tilemap_box_fill", "Fill a rectangular cell range with a tile. start/end are inclusive.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object BoxFill(
            Tilemap tilemap,
            [McpDescription("Tile asset path")] string tilePath,
            [McpDescription("Start cell X (inclusive)")] int startX,
            [McpDescription("Start cell Y (inclusive)")] int startY,
            [McpDescription("End cell X (inclusive)")] int endX,
            [McpDescription("End cell Y (inclusive)")] int endY,
            [McpDescription("Cell Z (usually 0)")] int z = 0)
        {
            var tile = AssetDatabase.LoadAssetAtPath<TileBase>(tilePath);
            if (tile == null) return ToolError.NotFound("Tile asset", tilePath, hint: "create one with tilemap_create_tile_asset.");
            if (endX < startX || endY < startY)
                return ToolError.InvalidArgument("range", $"({startX},{startY})..({endX},{endY})", hint: "end must be >= start on both axes.");

            Undo.RegisterCompleteObjectUndo(tilemap, "Box fill");
            // A SetTile loop gives an inclusive rect fill. Tilemap.BoxFill maps cells differently.
            for (int x = startX; x <= endX; x++)
                for (int y = startY; y <= endY; y++)
                    tilemap.SetTile(new Vector3Int(x, y, z), tile);
            int filled = (endX - startX + 1) * (endY - startY + 1);
            return new { tilemap = ToolHelpers.GameObjectToPath(tilemap.gameObject), filled };
        }

        [McpTool("tilemap_get_tile", "Read the tile (if any) at a cell.")]
        public static object GetTile(
            Tilemap tilemap,
            [McpDescription("Cell X")] int x,
            [McpDescription("Cell Y")] int y,
            [McpDescription("Cell Z (usually 0)")] int z = 0)
        {
            var tile = tilemap.GetTile(new Vector3Int(x, y, z));
            return new
            {
                cell = new { x, y, z },
                hasTile = tile != null,
                tile = tile != null ? tile.name : null,
                tilePath = tile != null ? AssetDatabase.GetAssetPath(tile) : null
            };
        }

        [McpTool("List a Tilemap's painted cells (x, y, z and tile asset) in one call, row by row from the bottom; pass a cell range to read part of it. Paged.")]
        public static object GetTiles(
            Tilemap tilemap,
            [McpDescription("Lowest cell X of the range; omit the four range values for the painted area")] int? xMin = null,
            [McpDescription("Lowest cell Y of the range")] int? yMin = null,
            [McpDescription("Highest cell X of the range (inclusive)")] int? xMax = null,
            [McpDescription("Highest cell Y of the range (inclusive)")] int? yMax = null,
            [McpDescription("Cell Z (usually 0)")] int z = 0,
            [McpDescription("Cells to skip, for paging")] [McpRange(0, int.MaxValue)] int offset = 0,
            [McpDescription("Cells to return")] [McpRange(1, 5000)] int limit = 1000)
        {
            var given = new[] { xMin, yMin, xMax, yMax }.Count(v => v.HasValue);
            if (given != 0 && given != 4)
                return ToolError.InvalidArgument("A cell range needs all four of its corners.", hint: "Pass xMin, yMin, xMax and yMax together, or none of them for the whole painted area.");
            // cellBounds only grows, so it can exceed the painted area. CompressBounds would change the Tilemap.
            var used = tilemap.cellBounds;
            var min = given == 4 ? new Vector2Int(Math.Min(xMin.Value, xMax.Value), Math.Min(yMin.Value, yMax.Value)) : new Vector2Int(used.xMin, used.yMin);
            var max = given == 4 ? new Vector2Int(Math.Max(xMin.Value, xMax.Value), Math.Max(yMin.Value, yMax.Value)) : new Vector2Int(used.xMax - 1, used.yMax - 1);
            if ((long)(max.x - min.x + 1) * (max.y - min.y + 1) > 4_000_000)
                return ToolError.InvalidArgument("The range covers more than 4,000,000 cells.", hint: "Read a smaller range.");

            var cells = new List<object>();
            if (max.x >= min.x && max.y >= min.y)
            {
                var block = new BoundsInt(min.x, min.y, z, max.x - min.x + 1, max.y - min.y + 1, 1);
                var tiles = tilemap.GetTilesBlock(block);
                for (int i = 0; i < tiles.Length; i++)
                {
                    if (tiles[i] == null) continue;
                    int x = min.x + i % block.size.x, y = min.y + i / block.size.x;
                    cells.Add(new { x, y, z, tile = tiles[i].name, tilePath = AssetDatabase.GetAssetPath(tiles[i]) });
                }
            }
            var page = ToolPaging.Page(cells, offset, limit);
            return new
            {
                tilemap = ToolHelpers.GameObjectToPath(tilemap.gameObject),
                from = new { min.x, min.y },
                to = new { max.x, max.y },
                totalCount = page.TotalCount,
                returned = page.Returned,
                offset = page.Offset,
                truncated = page.Truncated,
                cells = page.Items,
            };
        }

        // Lost: every painted tile. ClearAllTiles is an instance call, invisible to a sweep.
        [McpTool("tilemap_clear", "Remove all tiles from a Tilemap.", RequiresApproval = true,
            Undoable = true, SceneOnly = true, Effect = McpToolEffect.Mutates)]
        public static object Clear(Tilemap tilemap)
        {
            Undo.RegisterCompleteObjectUndo(tilemap, "Clear tilemap");
            tilemap.ClearAllTiles();
            return $"Cleared {ToolHelpers.GameObjectToPath(tilemap.gameObject)}";
        }

        [McpTool("tilemap_get_used_bounds", "Return the cell bounds occupied by tiles + the used tile count.")]
        public static object GetUsedBounds(Tilemap tilemap)
        {
            var b = tilemap.cellBounds;
            return new
            {
                origin = new { x = b.xMin, y = b.yMin, z = b.zMin },
                size = new { x = b.size.x, y = b.size.y, z = b.size.z },
                tileCount = tilemap.GetUsedTilesCount()
            };
        }
    }
}
