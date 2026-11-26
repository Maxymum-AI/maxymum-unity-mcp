// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Capture editor windows through <c>HostView.GrabPixels</c>, reached by reflection so it works from 2021.3 to 6000.x on every platform.</summary>
    [NoAutoStaticsCleanup]
    internal static partial class EditorWindowCapture
    {
        private static FieldInfo s_mParentField;
        private static MethodInfo s_grabPixelsMethod;

        /// <summary>True if reflection bound successfully and capture is supported.</summary>
        public static bool IsSupported()
        {
            return EnsureReflection(out _);
        }

        /// <summary>Render <paramref name="window"/> into a new <see cref="Texture2D"/> that the caller must <see cref="Object.DestroyImmediate"/>.</summary>
        public static Texture2D CaptureWindow(EditorWindow window, int width, int height)
        {
            if (window == null) return null;
            if (!EnsureReflection(out var reason))
            {
                UnityEngine.Debug.LogWarning($"[Maxymum MCP] Capturing editor windows is not supported in this Unity version: {reason}");
                return null;
            }

            var rtFormat = PlayerSettings.colorSpace == ColorSpace.Gamma
                ? RenderTextureFormat.ARGB32
                : RenderTextureFormat.ARGBHalf;

            var desc = new RenderTextureDescriptor
            {
                width = width,
                height = height,
                dimension = UnityEngine.Rendering.TextureDimension.Tex2D,
                depthBufferBits = 0,
                colorFormat = rtFormat,
                mipCount = 0,
                volumeDepth = 1,
                msaaSamples = 1,
                sRGB = false
            };

            var rt = new RenderTexture(desc);
            var rect = new Rect(0, 0, width, height);

            // A new RenderTexture holds garbage and GrabPixels may skip pixels, so clear to black first.
            {
                var prev = RenderTexture.active;
                RenderTexture.active = rt;
                GL.Clear(true, true, Color.black);
                RenderTexture.active = prev;
            }

            try
            {
                var parent = s_mParentField.GetValue(window);
                if (parent == null)
                {
                    UnityEngine.Debug.LogWarning("[Maxymum MCP] Could not capture the window: it is not docked or shown.");
                    UnityEngine.Object.DestroyImmediate(rt);
                    return null;
                }

                GL.PushMatrix();
                GL.LoadOrtho();
                s_grabPixelsMethod.Invoke(parent, new object[] { rt, rect });
                GL.PopMatrix();
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning($"[Maxymum MCP] Capturing the window failed: {ex.Message}");
                UnityEngine.Object.DestroyImmediate(rt);
                return null;
            }

            Texture2D tex = null;
            var prevActive = RenderTexture.active;
            try
            {
                RenderTexture.active = rt;
                tex = new Texture2D(width, height, TextureFormat.RGBA32, false);
                tex.ReadPixels(rect, 0, 0, false);
                tex.Apply(false, false);
            }
            finally
            {
                RenderTexture.active = prevActive;
                UnityEngine.Object.DestroyImmediate(rt);
            }
            return tex;
        }

        /// <summary>True when <paramref name="window"/> sits near enough to the main window to be part of the layout.</summary>
        /// <remarks>Unity parks a hidden container's windows near (-18285, -18285) with compressed rects, so they cannot be placed and are dropped. A degenerate main rect counts as on screen.</remarks>
        internal static bool IsOnScreen(Rect window, Rect mainWindow)
        {
            if (mainWindow.width < 1 || mainWindow.height < 1) return true;
            return WithinGap(window, mainWindow, OnScreenSlack);
        }

        /// <summary>How far outside the main window a view may sit and still count as on screen. It covers a second monitor and stays far below parked coordinates.</summary>
        internal const float OnScreenSlack = 2000f;

        private static bool WithinGap(Rect a, Rect b, float gap)
        {
            var dx = Mathf.Max(0f, Mathf.Max(a.xMin - b.xMax, b.xMin - a.xMax));
            var dy = Mathf.Max(0f, Mathf.Max(a.yMin - b.yMax, b.yMin - a.yMax));
            return dx <= gap && dy <= gap;
        }

        /// <summary>True when a canvas of this size fits in a texture.</summary>
        internal static bool FitsInTexture(int width, int height, int maxTextureSize)
            => width > 0 && height > 0 && width <= maxTextureSize && height <= maxTextureSize;

        /// <summary>Capture every focused editor window and stitch them into one PNG laid out like the screen.</summary>
        /// <remarks>Batch mode has no focus, so it captures every window.</remarks>
        public static byte[] CaptureStitchedFocusedWindows(out int outWidth, out int outHeight)
        {
            outWidth = 0;
            outHeight = 0;

            if (!EnsureReflection(out var reason))
            {
                UnityEngine.Debug.LogWarning($"[Maxymum MCP] Capturing editor windows is not supported in this Unity version: {reason}");
                return null;
            }

            var windows = Resources.FindObjectsOfTypeAll<EditorWindow>();
            if (windows == null || windows.Length == 0) return null;

            var scaling = EditorGUIUtility.pixelsPerPoint;
            var isBatch = Application.isBatchMode;

            var captured = new List<(Rect rect, Texture2D tex)>();
            var seen = new HashSet<EditorWindow>();
            float minX = float.MaxValue, minY = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue;

            // Collect candidates first so the on screen filter runs before any render.
            var candidates = new List<(EditorWindow window, Rect rect)>();
            foreach (var window in windows)
            {
                if (window == null || seen.Contains(window)) continue;
                if (!isBatch && !window.hasFocus) continue;

                var rect = window.position;
                if (rect.width < 10 || rect.height < 10) continue;
                seen.Add(window);
                candidates.Add((window, rect));
            }
            if (candidates.Count == 0) return null;

            // Drop windows parked by a hidden container.
            var mainWindow = isBatch ? new Rect() : EditorGUIUtility.GetMainWindowPosition();
            var keep = new List<int>();
            for (var i = 0; i < candidates.Count; i++)
                if (isBatch || IsOnScreen(candidates[i].rect, mainWindow)) keep.Add(i);
            if (keep.Count == 0) return null;

            try
            {
                foreach (var index in keep)
                {
                    var (window, rect) = candidates[index];

                    var w = Mathf.RoundToInt(rect.width * scaling);
                    var h = Mathf.RoundToInt(rect.height * scaling);
                    var tex = CaptureWindow(window, w, h);
                    if (tex == null) continue;

                    captured.Add((rect, tex));
                    if (rect.x < minX) minX = rect.x;
                    if (rect.y < minY) minY = rect.y;
                    if (rect.x + rect.width > maxX) maxX = rect.x + rect.width;
                    if (rect.y + rect.height > maxY) maxY = rect.y + rect.height;
                }

                if (captured.Count == 0) return null;

                var canvasW = Mathf.RoundToInt((maxX - minX) * scaling);
                var canvasH = Mathf.RoundToInt((maxY - minY) * scaling);
                if (canvasW <= 0 || canvasH <= 0) return null;

                // new Texture2D would throw without naming the size or the window. The on screen filter should prevent it.
                if (!FitsInTexture(canvasW, canvasH, SystemInfo.maxTextureSize))
                {
                    UnityEngine.Debug.LogWarning(
                        $"[Maxymum MCP] Stitched canvas {canvasW}x{canvasH} exceeds the " +
                        $"{SystemInfo.maxTextureSize} maximum texture dimension — an editor window is " +
                        "probably positioned off-desktop. Capturing nothing rather than throwing.");
                    return null;
                }

                // Push the canvas with one SetPixels32. The rect overload leaks stale pixels between panels.
                var canvasPixels = new Color32[canvasW * canvasH];
                var black = new Color32(0, 0, 0, 255);
                for (var i = 0; i < canvasPixels.Length; i++) canvasPixels[i] = black;

                foreach (var (rect, tex) in captured)
                {
                    var rx = Mathf.RoundToInt((rect.x - minX) * scaling);
                    var ry = Mathf.RoundToInt((rect.y - minY) * scaling);
                    var flippedY = canvasH - ry - tex.height;

                    var src = tex.GetPixels32();
                    var rowSrcWidth = tex.width;

                    for (var row = 0; row < tex.height; row++)
                    {
                        var dstY = flippedY + row;
                        if (dstY < 0 || dstY >= canvasH) continue;

                        var srcOffset = 0;
                        var copyWidth = rowSrcWidth;
                        var dstX = rx;

                        // Clip horizontally if the window straddles the canvas edge.
                        if (dstX < 0) { srcOffset = -dstX; copyWidth += dstX; dstX = 0; }
                        if (dstX + copyWidth > canvasW) copyWidth = canvasW - dstX;
                        if (copyWidth <= 0) continue;

                        var srcStart = row * rowSrcWidth + srcOffset;
                        var dstStart = dstY * canvasW + dstX;
                        Array.Copy(src, srcStart, canvasPixels, dstStart, copyWidth);
                    }
                }

                var canvas = new Texture2D(canvasW, canvasH, TextureFormat.RGB24, false);
                try
                {
                    canvas.SetPixels32(canvasPixels);
                    canvas.Apply();
                    outWidth = canvas.width;
                    outHeight = canvas.height;
                    return canvas.EncodeToPNG();
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(canvas);
                }
            }
            finally
            {
                foreach (var (_, tex) in captured)
                    if (tex != null) UnityEngine.Object.DestroyImmediate(tex);
            }
        }

        private static bool EnsureReflection(out string reason)
        {
            if (s_mParentField != null && s_grabPixelsMethod != null) { reason = null; return true; }

            s_mParentField = typeof(EditorWindow).GetField("m_Parent",
                BindingFlags.Instance | BindingFlags.NonPublic);
            if (s_mParentField == null)
            {
                reason = "EditorWindow.m_Parent field not found";
                return false;
            }

            s_grabPixelsMethod = s_mParentField.FieldType.GetMethod("GrabPixels",
                BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance, null,
                new[] { typeof(RenderTexture), typeof(Rect) }, null);
            if (s_grabPixelsMethod == null)
            {
                reason = $"{s_mParentField.FieldType.Name}.GrabPixels(RenderTexture, Rect) not found";
                return false;
            }

            reason = null;
            return true;
        }
    }
}
