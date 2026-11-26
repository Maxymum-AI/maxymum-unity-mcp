// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using System;
using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Newtonsoft.Json.Linq;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Sampling a clip onto a hierarchy, and measuring what that produces.</summary>
    internal static partial class AnimationTools
    {
        // Pose sampling

        [McpTool("Pose a scene GameObject at one or more AnimationClip times (AnimationMode preview — original pose restored) and render the result. Multiple times → filmstrip grid. Edit mode only; use screenshot_filmstrip during play mode.", Requires = McpToolRequirements.GraphicsDevice, SceneOnly = true)]
        public static object SamplePose(
            [McpDescription("Scene GameObject to pose (the clip's Animator root)")] GameObject gameObject,
            AnimationClip clip,
            [McpDescription("Comma-separated clip times in seconds, e.g. '0,0.25,0.5'. Omit for sampleCount evenly spaced times over the clip length.")] string times = null,
            [McpDescription("Evenly spaced samples when 'times' omitted")] [McpRange(1, 12)] int sampleCount = 4,
            [McpDescription("Render from this camera instead of auto-framing the object's bounds")] Camera camera = null,
            [McpDescription("Pixel width per tile")] [McpRange(128, 1024)] int tileWidth = 480)
        {
            if (Application.isPlaying)
                return ToolError.WrongMode("Edit mode", "Play mode",
                    hint: "AnimationMode sampling is an edit-mode preview; use screenshot_filmstrip in play mode.");
            if (AnimationMode.InAnimationMode())
                return ToolError.Conflict("Animation preview mode is already active",
                    hint: "close the Animation window's preview first — sampling would stomp it");

            float[] parsedTimes;
            if (!string.IsNullOrEmpty(times))
            {
                var parts = times.Split(',');
                parsedTimes = new float[parts.Length];
                for (var i = 0; i < parts.Length; i++)
                {
                    if (!float.TryParse(parts[i].Trim(), System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out var t))
                        return ToolError.InvalidArgument("times", times, hint: "comma-separated numbers, e.g. '0,0.25,0.5'");
                    parsedTimes[i] = Mathf.Clamp(t, 0f, clip.length);
                }
            }
            else
            {
                parsedTimes = new float[sampleCount];
                for (var i = 0; i < sampleCount; i++)
                    parsedTimes[i] = sampleCount == 1 ? 0f : clip.length * i / (sampleCount - 1);
            }
            if (parsedTimes.Length > 12)
                return ToolError.InvalidArgument("times", times, hint: "max 12 sample times");

            var tiles = new System.Collections.Generic.List<Texture2D>();
            GameObject tempCameraGo = null;
            var staticBounds = ComputeRendererBounds(gameObject);
            var unionBounds = staticBounds;
            var movementDetected = false;

            AnimationMode.StartAnimationMode();
            try
            {
                // Frame the union of bounds over every time, so the camera stays fixed across tiles.
                foreach (var t in parsedTimes)
                {
                    AnimationMode.SampleAnimationClip(gameObject, clip, t);
                    var sampled = ComputeRendererBounds(gameObject);
                    if ((sampled.center - staticBounds.center).sqrMagnitude > 1e-6f ||
                        (sampled.size - staticBounds.size).sqrMagnitude > 1e-6f)
                        movementDetected = true;
                    unionBounds.Encapsulate(sampled);
                }

                Camera renderCamera = camera;
                var tileHeight = tileWidth; // square tiles when the camera is framed automatically
                if (renderCamera == null)
                {
                    tempCameraGo = new GameObject("__PoseSampleCamera") { hideFlags = HideFlags.HideAndDontSave };
                    renderCamera = tempCameraGo.AddComponent<Camera>();
                    renderCamera.enabled = false;
                    renderCamera.orthographic = true;
                    renderCamera.clearFlags = CameraClearFlags.SolidColor;
                    renderCamera.backgroundColor = new Color(0.18f, 0.18f, 0.18f, 1f);
                    var maxExtent = Mathf.Max(unionBounds.extents.x, Mathf.Max(unionBounds.extents.y, unionBounds.extents.z));
                    if (maxExtent < 1e-4f) maxExtent = 0.5f;
                    renderCamera.orthographicSize = maxExtent * 1.15f;
                    renderCamera.nearClipPlane = 0.01f;
                    renderCamera.farClipPlane = maxExtent * 16f + 2f;
                    var viewDirection = new Vector3(1f, 0.7f, -1f).normalized;
                    tempCameraGo.transform.position = unionBounds.center + viewDirection * (maxExtent * 4f + 1f);
                    tempCameraGo.transform.LookAt(unionBounds.center);
                }
                else
                {
                    tileHeight = Mathf.Max(8, Mathf.RoundToInt((float)camera.pixelHeight / Mathf.Max(1, camera.pixelWidth) * tileWidth));
                }

                foreach (var t in parsedTimes)
                {
                    AnimationMode.SampleAnimationClip(gameObject, clip, t);
                    tiles.Add(ScreenshotHelpers.CaptureCameraTexture(renderCamera, tileWidth, tileHeight));
                }

                var legend = string.Join(", ", parsedTimes.Select(t => t.ToString("F2")));
                var note = movementDetected
                    ? ""
                    : " warning: sampling moved no renderer bounds — the clip may not target this object's hierarchy.";

                var result = new McpToolResult { IsError = false };
                if (tiles.Count == 1)
                {
                    result.Content.Add(McpContent.TextContent(
                        $"Sampled '{clip.name}' on {gameObject.name} at t = {legend}s. Original pose restored.{note}"));
                    result.Content.Add(McpContent.ImageContent(tiles[0].EncodeToPNG(), "image/png"));
                }
                else
                {
                    var columns = tiles.Count <= 4 ? 2 : 3;
                    var png = ImageGridCompositor.ComposeGrid(tiles, columns, maxCompositeWidth: 2048, out var composeError);
                    if (png == null)
                        return ToolError.UnityRefused(composeError ?? "Failed to compose pose grid");
                    result.Content.Add(McpContent.TextContent(
                        $"Sampled '{clip.name}' on {gameObject.name} at t = {legend}s (grid reading order top-left → bottom-right). Original pose restored.{note}"));
                    result.Content.Add(McpContent.ImageContent(png, "image/png"));
                }
                return result;
            }
            finally
            {
                // StopAnimationMode restores the original pose.
                AnimationMode.StopAnimationMode();
                foreach (var tile in tiles) UnityEngine.Object.DestroyImmediate(tile);
                if (tempCameraGo != null) UnityEngine.Object.DestroyImmediate(tempCameraGo);
            }
        }

        static Bounds ComputeRendererBounds(GameObject gameObject)
        {
            var renderers = gameObject.GetComponentsInChildren<Renderer>();
            if (renderers.Length == 0)
                return new Bounds(gameObject.transform.position, Vector3.one);
            var bounds = renderers[0].bounds;
            for (var i = 1; i < renderers.Length; i++) bounds.Encapsulate(renderers[i].bounds);
            return bounds;
        }
    }
}
