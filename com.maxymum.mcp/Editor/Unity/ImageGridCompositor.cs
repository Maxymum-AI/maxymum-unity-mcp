// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Compose captured textures into one grid PNG, tile 0 at top left. The caller keeps the input textures.</summary>
    internal static class ImageGridCompositor
    {
        public static byte[] ComposeGrid(IReadOnlyList<Texture2D> tiles, int columns, int maxCompositeWidth, out string error)
        {
            error = null;
            if (tiles == null || tiles.Count == 0) { error = "no tiles to compose"; return null; }
            if (columns < 1) columns = 1;
            if (columns > tiles.Count) columns = tiles.Count;

            var rows = (tiles.Count + columns - 1) / columns;
            var tileWidth = Mathf.Min(maxCompositeWidth / columns, tiles[0].width);
            if (tileWidth < 8) { error = "composite width too small for the tile count"; return null; }
            var aspect = (float)tiles[0].height / tiles[0].width;
            var tileHeight = Mathf.Max(8, Mathf.RoundToInt(tileWidth * aspect));

            var previousActive = RenderTexture.active;
            RenderTexture rt = null;
            Texture2D combined = null;
            var ok = false;
            try
            {
                rt = RenderTexture.GetTemporary(tileWidth, tileHeight, 0, RenderTextureFormat.ARGB32);
                combined = new Texture2D(tileWidth * columns, tileHeight * rows, TextureFormat.RGBA32, false);

                for (var i = 0; i < tiles.Count; i++)
                {
                    var col = i % columns;
                    var row = i / columns;

                    Graphics.Blit(tiles[i], rt);
                    RenderTexture.active = rt;
                    // Flip the row so tile 0 lands top left, since the texture origin is bottom left.
                    combined.ReadPixels(new Rect(0, 0, tileWidth, tileHeight),
                        col * tileWidth, (rows - 1 - row) * tileHeight, false);
                }

                combined.Apply(false);
                ok = true;
                return combined.EncodeToPNG();
            }
            finally
            {
                RenderTexture.active = previousActive;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                if (combined != null) Object.DestroyImmediate(combined);
                if (!ok) error ??= "grid composition failed";
            }
        }

        /// <summary>Downscale a texture on the GPU to <paramref name="width"/>, keeping its aspect. The caller owns the new texture.</summary>
        public static Texture2D DownscaleToWidth(Texture2D source, int width)
        {
            if (source.width <= width)
            {
                var copy = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false);
                copy.SetPixels32(ReadPixels(source, source.width, source.height));
                copy.Apply(false);
                return copy;
            }

            var height = Mathf.Max(8, Mathf.RoundToInt((float)source.height / source.width * width));
            var scaled = new Texture2D(width, height, TextureFormat.RGBA32, false);
            scaled.SetPixels32(ReadPixels(source, width, height));
            scaled.Apply(false);
            return scaled;
        }

        static Color32[] ReadPixels(Texture2D source, int width, int height)
        {
            var previousActive = RenderTexture.active;
            var rt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32);
            try
            {
                Graphics.Blit(source, rt);
                RenderTexture.active = rt;
                var reader = new Texture2D(width, height, TextureFormat.RGBA32, false);
                reader.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                var pixels = reader.GetPixels32();
                Object.DestroyImmediate(reader);
                return pixels;
            }
            finally
            {
                RenderTexture.active = previousActive;
                RenderTexture.ReleaseTemporary(rt);
            }
        }
    }
}
