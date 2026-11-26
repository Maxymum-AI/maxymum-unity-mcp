// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.U2D;
using UnityEditor.U2D.Sprites;
using UnityEngine;
using UnityEngine.U2D;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Slice sprite sheets, set pivots and borders and create SpriteAtlases.</summary>
    /// <remarks>It lives in an assembly gated on com.unity.2d.sprite, so it uses the U2D data provider API directly.</remarks>
    [McpToolGroup("Sprite")]
    internal static class SpriteSliceTools
    {
        [McpTool("sprite_slice_grid",
            "Slice a texture into a grid of sprites. EITHER cellWidth+cellHeight OR columns+rows. Auto-sets Sprite/Multiple. Re-slicing preserves sprite fileIDs by name.",
            RequiresApproval = true)]
        public static object SliceGrid(
            [McpDescription("Texture asset path, e.g. 'Assets/Sprites/sheet.png'")] string path,
            [McpDescription("Cell width in pixels (pair with cellHeight)")] int? cellWidth = null,
            [McpDescription("Cell height in pixels (pair with cellWidth)")] int? cellHeight = null,
            [McpDescription("Number of columns (pair with rows)")] int? columns = null,
            [McpDescription("Number of rows (pair with columns)")] int? rows = null,
            [McpDescription("Grid origin offset in pixels from the TOP-LEFT corner {x,y}")] Vector2? offset = null,
            [McpDescription("Padding between cells in pixels {x,y}")] Vector2? padding = null,
            [McpDescription("SpriteAlignment name: 'Center','TopLeft','TopCenter','TopRight','LeftCenter','RightCenter','BottomLeft','BottomCenter','BottomRight','Custom'")] string pivot = "Center",
            [McpDescription("Normalized pivot {x,y} 0-1; required when pivot='Custom'")] Vector2? customPivot = null,
            [McpDescription("9-slice border in pixels {left,bottom,right,top}, applied to every sprite")] JObject border = null,
            [McpDescription("Sprite name prefix; default '{textureName}_'. Names are '{prefix}{n}' counting kept cells")] string namePrefix = null,
            [McpDescription("Drop cells whose pixels are all fully transparent")] bool skipEmpty = true)
        {
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer == null)
                return ToolError.WrongAssetType(path, "an image",
                    hint: $"Pass the path of an image asset (png, jpg, psd, …); call {ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find))} with filter 't:Texture2D' for the ones in the project.");

            var byCell = cellWidth.HasValue && cellHeight.HasValue;
            var byCount = columns.HasValue && rows.HasValue;
            var halfPair = (cellWidth.HasValue ^ cellHeight.HasValue) || (columns.HasValue ^ rows.HasValue);
            if (byCell == byCount || halfPair)
                return ToolError.InvalidArgument(
                    "Specify exactly one grid mode: cellWidth+cellHeight OR columns+rows",
                    hint: "both values of the chosen pair are required");

            var pivotError = ParsePivot(pivot, customPivot, out var alignment, out var pivotValue);
            if (pivotError != null) return pivotError;
            var borderVec = ParseBorder(border);

            // Decode the file bytes, which needs no isReadable and gives the source pixel space.
            int texW, texH;
            Color32[] pixels = null;
            if (skipEmpty)
            {
                var decoded = new Texture2D(2, 2);
                try
                {
                    if (!ImageConversion.LoadImage(decoded, System.IO.File.ReadAllBytes(path)))
                        return ToolError.InvalidArgument(
                            $"Could not decode '{path}' for transparency analysis (PNG/JPG only)",
                            hint: "pass skipEmpty=false to slice without alpha analysis");
                    texW = decoded.width;
                    texH = decoded.height;
                    pixels = decoded.GetPixels32();
                }
                finally
                {
                    Object.DestroyImmediate(decoded);
                }
            }
            else
            {
                var factory = new SpriteDataProviderFactories();
                factory.Init();
                var dims = factory.GetSpriteEditorDataProviderFromObject(importer);
                dims.InitSpriteEditorDataProvider();
                dims.GetDataProvider<ITextureDataProvider>().GetTextureActualWidthAndHeight(out texW, out texH);
            }

            var ox = (int)(offset?.x ?? 0);
            var oy = (int)(offset?.y ?? 0);
            var px = (int)(padding?.x ?? 0);
            var py = (int)(padding?.y ?? 0);

            int cw, ch, cols, rowCount;
            if (byCell)
            {
                cw = cellWidth.Value;
                ch = cellHeight.Value;
                if (cw <= 0 || ch <= 0)
                    return ToolError.InvalidArgument("cellWidth/cellHeight", $"{cw}x{ch}",
                        hint: "cell dimensions must be positive");
                cols = (texW - ox + px) / (cw + px);
                rowCount = (texH - oy + py) / (ch + py);
            }
            else
            {
                cols = columns.Value;
                rowCount = rows.Value;
                if (cols <= 0 || rowCount <= 0)
                    return ToolError.InvalidArgument("columns/rows", $"{cols}x{rowCount}",
                        hint: "grid counts must be positive");
                cw = (texW - ox - (cols - 1) * px) / cols;
                ch = (texH - oy - (rowCount - 1) * py) / rowCount;
            }
            if (cols <= 0 || rowCount <= 0 || cw <= 0 || ch <= 0)
                return ToolError.InvalidArgument(
                    $"Grid does not fit texture {texW}x{texH}: {cols}x{rowCount} cells of {cw}x{ch}px",
                    hint: "check cell size / counts against the texture dimensions (minus offset/padding)");

            var prefix = namePrefix ?? System.IO.Path.GetFileNameWithoutExtension(path) + "_";

            // Walk cells by row from the top left, then convert to Unity's bottom left rect origin.
            var newRects = new List<SpriteRect>();
            for (var row = 0; row < rowCount; row++)
            {
                for (var col = 0; col < cols; col++)
                {
                    var x = ox + col * (cw + px);
                    var yTop = oy + row * (ch + py);
                    var rect = new Rect(x, texH - yTop - ch, cw, ch);
                    if (skipEmpty && IsRectFullyTransparent(pixels, texW, rect))
                        continue;
                    newRects.Add(new SpriteRect
                    {
                        name = prefix + newRects.Count,
                        rect = rect,
                        alignment = alignment,
                        pivot = pivotValue,
                        border = borderVec
                    });
                }
            }

            return ApplySpriteRects(path, newRects);
        }

        [McpTool("sprite_slice_rects",
            "Slice a texture with explicit sprite rects (bottom-left-origin pixels). Auto-sets Sprite/Multiple. append=true keeps existing rects, overwriting by name. Re-slicing preserves sprite fileIDs by name.",
            RequiresApproval = true)]
        public static object SliceRects(
            [McpDescription("Texture asset path, e.g. 'Assets/Sprites/sheet.png'")] string path,
            [McpDescription("Rect entries: [{name, x, y, width, height, pivot?, customPivot?{x,y}, border?{left,bottom,right,top}}]. x,y are bottom-left-origin pixels; pivot is a SpriteAlignment name")] JArray rects,
            [McpDescription("Keep existing sprite rects, overwriting same-named entries; false replaces the whole set")] bool append = false)
        {
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer == null)
                return ToolError.WrongAssetType(path, "an image",
                    hint: $"Pass the path of an image asset (png, jpg, psd, …); call {ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find))} with filter 't:Texture2D' for the ones in the project.");
            if (rects == null || rects.Count == 0)
                return ToolError.InvalidArgument("rects", rects, hint: "provide at least one rect entry");

            var factory = new SpriteDataProviderFactories();
            factory.Init();
            var dp = factory.GetSpriteEditorDataProviderFromObject(importer);
            dp.InitSpriteEditorDataProvider();
            dp.GetDataProvider<ITextureDataProvider>().GetTextureActualWidthAndHeight(out var texW, out var texH);

            var newRects = append
                ? new List<SpriteRect>(dp.GetSpriteRects())
                : new List<SpriteRect>();

            for (var i = 0; i < rects.Count; i++)
            {
                if (!(rects[i] is JObject entry))
                    return ToolError.InvalidArgument($"rects[{i}]", rects[i],
                        hint: "each entry must be an object {name, x, y, width, height, ...}");

                var name = entry["name"]?.Value<string>();
                if (string.IsNullOrEmpty(name))
                    return ToolError.InvalidArgument($"rects[{i}].name", entry["name"],
                        hint: "every rect entry needs a sprite name");

                var x = entry["x"]?.Value<float>() ?? 0f;
                var y = entry["y"]?.Value<float>() ?? 0f;
                var w = entry["width"]?.Value<float>() ?? 0f;
                var h = entry["height"]?.Value<float>() ?? 0f;
                if (w <= 0 || h <= 0 || x < 0 || y < 0 || x + w > texW || y + h > texH)
                    return ToolError.InvalidArgument(
                        $"rects[{i}] ('{name}') out of bounds: ({x},{y},{w},{h}) on a {texW}x{texH} texture",
                        hint: "x,y are bottom-left-origin pixels; the rect must lie inside the texture");

                var alignment = SpriteAlignment.Center;
                var pivotValue = new Vector2(0.5f, 0.5f);
                var pivotToken = entry["pivot"]?.Value<string>();
                Vector2? customPivot = null;
                if (entry["customPivot"] is JObject cp)
                    customPivot = new Vector2(cp["x"]?.Value<float>() ?? 0.5f, cp["y"]?.Value<float>() ?? 0.5f);
                if (pivotToken != null)
                {
                    var pivotError = ParsePivot(pivotToken, customPivot, out alignment, out pivotValue);
                    if (pivotError != null) return pivotError;
                }

                var sr = new SpriteRect
                {
                    name = name,
                    rect = new Rect(x, y, w, h),
                    alignment = alignment,
                    pivot = pivotValue,
                    border = ParseBorder(entry["border"] as JObject)
                };

                // Replace a rect of the same name, for append mode and duplicate input names.
                var existingIndex = newRects.FindIndex(r => r.name == name);
                if (existingIndex >= 0) newRects[existingIndex] = sr;
                else newRects.Add(sr);
            }

            return ApplySpriteRects(path, newRects);
        }

        [McpTool("sprite_get_slices",
            "List the sprite rects of a Multiple-mode texture: name, rect, alignment, pivot, 9-slice border, spriteID. Read-only.")]
        public static object GetSlices(
            [McpDescription("Texture asset path, e.g. 'Assets/Sprites/sheet.png'")] string path)
        {
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer == null)
                return ToolError.WrongAssetType(path, "an image",
                    hint: $"Pass the path of an image asset (png, jpg, psd, …); call {ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find))} with filter 't:Texture2D' for the ones in the project.");
            if (importer.spriteImportMode != SpriteImportMode.Multiple)
                return ToolError.WrongMode("spriteImportMode=Multiple",
                    $"spriteImportMode={importer.spriteImportMode}",
                    hint: "slice the texture first (sprite_slice_grid / sprite_slice_rects)");

            var factory = new SpriteDataProviderFactories();
            factory.Init();
            var dp = factory.GetSpriteEditorDataProviderFromObject(importer);
            dp.InitSpriteEditorDataProvider();
            var spriteRects = dp.GetSpriteRects();

            return new
            {
                assetPath = path,
                spriteImportMode = importer.spriteImportMode,
                count = spriteRects.Length,
                sprites = spriteRects.Select(r => new
                {
                    r.name,
                    rect = new { x = r.rect.x, y = r.rect.y, width = r.rect.width, height = r.rect.height },
                    alignment = r.alignment,
                    pivot = new { x = r.pivot.x, y = r.pivot.y },
                    border = new { left = r.border.x, bottom = r.border.y, right = r.border.z, top = r.border.w },
                    spriteID = r.spriteID.ToString()
                }).ToList()
            };
        }

        [McpTool("spriteatlas_create",
            "Create a SpriteAtlas asset and add packables (sprite/texture/folder asset paths). Optionally packs immediately for the active build target.",
            RequiresApproval = true)]
        public static object CreateAtlas(
            [McpDescription("Destination asset path, e.g. 'Assets/Atlases/UI.spriteatlas' ('.spriteatlas' appended if missing)")] string path,
            [McpDescription("Asset paths to pack: sprites, textures, or folders")] JArray packables,
            [McpDescription("Pack the atlas immediately for the active build target")] bool pack = true,
            [McpDescription("Include the atlas in builds; omit to keep Unity's default")] bool? includeInBuild = null)
        {
            if (string.IsNullOrEmpty(path))
                return ToolError.InvalidArgument("path", path, hint: "provide an Assets/... path");
            if (!path.EndsWith(".spriteatlas", System.StringComparison.OrdinalIgnoreCase))
                path += ".spriteatlas";
            if (AssetDatabase.LoadMainAssetAtPath(path) != null)
                return ToolError.Conflict($"Asset already exists at '{path}'",
                    hint: "pick a different path or delete the existing atlas first");

            var objects = new List<Object>();
            if (packables != null)
            {
                for (var i = 0; i < packables.Count; i++)
                {
                    var packablePath = packables[i]?.Value<string>();
                    var obj = string.IsNullOrEmpty(packablePath) ? null : AssetDatabase.LoadMainAssetAtPath(packablePath);
                    if (obj == null)
                        return ToolError.NotFound($"Packable asset (packables[{i}])", packablePath,
                            suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));
                    objects.Add(obj);
                }
            }

            var atlas = new SpriteAtlas();
            var missingFolder = AssetFolders.EnsureParentFolder(path);
            if (missingFolder != null) return missingFolder;
            AssetDatabase.CreateAsset(atlas, path);
            if (objects.Count > 0) atlas.Add(objects.ToArray());
            if (includeInBuild.HasValue) atlas.SetIncludeInBuild(includeInBuild.Value);
            AssetDatabase.SaveAssets();

            // PackAtlases can crash the editor without a graphics device, so it is skipped in batch mode.
            var didPack = pack && !Application.isBatchMode;
            if (didPack)
                SpriteAtlasUtility.PackAtlases(new[] { atlas }, EditorUserBuildSettings.activeBuildTarget);

            return new
            {
                assetPath = path,
                packableCount = objects.Count,
                spriteCount = atlas.spriteCount,
                packed = didPack,
                packSkipped = pack && !didPack ? "batch mode (SpriteAtlasUtility.PackAtlases is unsafe headless)" : null,
            };
        }

        [McpTool("spriteatlas_list",
            "List all SpriteAtlas assets with packed sprite count + textures used.")]
        public static object ListAtlases()
        {
            var atlases = new List<object>();
            foreach (var guid in AssetDatabase.FindAssets("t:SpriteAtlas"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var atlas = AssetDatabase.LoadAssetAtPath<SpriteAtlas>(path);
                if (atlas == null) continue;
                atlases.Add(new
                {
                    assetPath = path,
                    name = atlas.name,
                    spriteCount = atlas.spriteCount
                });
            }
            return new
            {
                count = atlases.Count,
                atlases
            };
        }

        // Shared helpers

        /// <summary>Write rects as the texture's sprite sheet and reimport.</summary>
        /// <remarks>Sprite ids are kept by name so references survive a reslice.</remarks>
        static object ApplySpriteRects(string assetPath, List<SpriteRect> newRects)
        {
            var importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (importer == null)
                return ToolError.WrongAssetType(assetPath, "an image",
                    hint: $"Pass the path of an image asset (png, jpg, psd, …); call {ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find))} with filter 't:Texture2D' for the ones in the project.");

            if (importer.textureType != TextureImporterType.Sprite)
                importer.textureType = TextureImporterType.Sprite;
            if (importer.spriteImportMode != SpriteImportMode.Multiple)
                importer.spriteImportMode = SpriteImportMode.Multiple;

            var factory = new SpriteDataProviderFactories();
            factory.Init();
            var dp = factory.GetSpriteEditorDataProviderFromObject(importer);
            dp.InitSpriteEditorDataProvider();

            var existingIds = new Dictionary<string, GUID>();
            foreach (var existing in dp.GetSpriteRects())
                if (!existingIds.ContainsKey(existing.name))
                    existingIds[existing.name] = existing.spriteID;
            foreach (var r in newRects)
                r.spriteID = existingIds.TryGetValue(r.name, out var id) ? id : GUID.Generate();

            dp.SetSpriteRects(newRects.ToArray());

            // Keep the name to fileId table in step, or renamed and added sprites get new fileIDs on reimport.
            var nameIdDp = dp.GetDataProvider<ISpriteNameFileIdDataProvider>();
            nameIdDp?.SetNameFileIdPairs(newRects.Select(r => new SpriteNameFileIdPair(r.name, r.spriteID)).ToList());

            dp.Apply();
            importer.SaveAndReimport();

            return new
            {
                assetPath,
                spriteCount = newRects.Count,
                sprites = newRects.Select(r => new
                {
                    r.name,
                    rect = new { x = r.rect.x, y = r.rect.y, width = r.rect.width, height = r.rect.height },
                    alignment = r.alignment,
                    pivot = new { x = r.pivot.x, y = r.pivot.y },
                    border = new { left = r.border.x, bottom = r.border.y, right = r.border.z, top = r.border.w }
                }).ToList()
            };
        }

        static McpToolResult ParsePivot(string pivot, Vector2? customPivot,
            out SpriteAlignment alignment, out Vector2 pivotValue)
        {
            pivotValue = new Vector2(0.5f, 0.5f);
            if (!System.Enum.TryParse(pivot, ignoreCase: true, result: out alignment))
                return ToolError.InvalidArgument("pivot", pivot,
                    allowed: System.Enum.GetNames(typeof(SpriteAlignment)));
            if (alignment == SpriteAlignment.Custom)
            {
                if (!customPivot.HasValue)
                    return ToolError.InvalidArgument("customPivot", null,
                        hint: "pivot='Custom' requires customPivot {x,y} (normalized 0-1)");
                pivotValue = customPivot.Value;
            }
            else
            {
                pivotValue = PivotFor(alignment);
            }
            return null;
        }

        static Vector2 PivotFor(SpriteAlignment alignment)
        {
            switch (alignment)
            {
                case SpriteAlignment.TopLeft: return new Vector2(0f, 1f);
                case SpriteAlignment.TopCenter: return new Vector2(0.5f, 1f);
                case SpriteAlignment.TopRight: return new Vector2(1f, 1f);
                case SpriteAlignment.LeftCenter: return new Vector2(0f, 0.5f);
                case SpriteAlignment.RightCenter: return new Vector2(1f, 0.5f);
                case SpriteAlignment.BottomLeft: return new Vector2(0f, 0f);
                case SpriteAlignment.BottomCenter: return new Vector2(0.5f, 0f);
                case SpriteAlignment.BottomRight: return new Vector2(1f, 0f);
                default: return new Vector2(0.5f, 0.5f);
            }
        }

        static Vector4 ParseBorder(JObject border)
        {
            if (border == null) return Vector4.zero;
            return new Vector4(
                border["left"]?.Value<float>() ?? 0f,
                border["bottom"]?.Value<float>() ?? 0f,
                border["right"]?.Value<float>() ?? 0f,
                border["top"]?.Value<float>() ?? 0f);
        }

        static bool IsRectFullyTransparent(Color32[] pixels, int texW, Rect rect)
        {
            var xMin = Mathf.Max(0, (int)rect.xMin);
            var yMin = Mathf.Max(0, (int)rect.yMin);
            var xMax = Mathf.Min(texW, (int)rect.xMax);
            var yMax = (int)rect.yMax;
            for (var y = yMin; y < yMax; y++)
            {
                var rowStart = y * texW;
                if (rowStart + xMin >= pixels.Length) break;
                for (var x = xMin; x < xMax; x++)
                {
                    var index = rowStart + x;
                    if (index >= pixels.Length) break;
                    if (pixels[index].a != 0) return false;
                }
            }
            return true;
        }
    }
}
