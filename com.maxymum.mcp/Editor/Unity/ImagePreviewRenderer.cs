// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Encode any <see cref="Texture2D"/> as a PNG through a blit, whatever its import compression or read flag.</summary>
    internal static class ImagePreviewRenderer
    {
        /// <summary>Encode <paramref name="source"/> as a PNG, scaled down to fit <paramref name="maxSize"/> when <paramref name="maxSize"/> is positive.</summary>
        public static byte[] EncodeAsPng(Texture2D source, int maxSize, out string error)
        {
            error = null;
            if (source == null) { error = "source texture is null"; return null; }

            var srcW = source.width;
            var srcH = source.height;
            if (srcW <= 0 || srcH <= 0) { error = "source texture has zero size"; return null; }

            var dstW = srcW;
            var dstH = srcH;
            if (maxSize > 0 && (srcW > maxSize || srcH > maxSize))
            {
                var scale = Mathf.Min((float)maxSize / srcW, (float)maxSize / srcH);
                dstW = Mathf.Max(1, Mathf.RoundToInt(srcW * scale));
                dstH = Mathf.Max(1, Mathf.RoundToInt(srcH * scale));
            }

            RenderTexture rt = null;
            Texture2D readable = null;
            var prevActive = RenderTexture.active;
            try
            {
                rt = RenderTexture.GetTemporary(dstW, dstH, 0, RenderTextureFormat.ARGB32);
                Graphics.Blit(source, rt);
                RenderTexture.active = rt;
                readable = new Texture2D(dstW, dstH, TextureFormat.RGBA32, false);
                readable.ReadPixels(new Rect(0, 0, dstW, dstH), 0, 0);
                readable.Apply(false);
                return readable.EncodeToPNG();
            }
            finally
            {
                RenderTexture.active = prevActive;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                if (readable != null) Object.DestroyImmediate(readable);
            }
        }

    }
}
