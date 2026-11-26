// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Maxymum.Mcp.Editor.Unity;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    [McpToolGroup("Screenshot")]
    internal static class ScreenshotTools
    {
        private const string SavePathDoc =
            "Optional FILE NAME to save the PNG under Temp/MaxymumMcp/Captures/ (e.g. 'variant-a.png'). " +
            "Any directory part is ignored — captures always land in that scratch folder, which Unity " +
            "clears on restart and never imports. The result gives the saved file's full path.";
        private const string ReturnImageDoc =
            "Default true: include the PNG inline so YOU see it. Set false (requires path) to only " +
            "save the file and get its path back, without the image bytes — zero image tokens.";

        // Sizes are bounded at 8000 px, the largest image the Claude API accepts. A larger size
        // would allocate a RenderTexture that big and return an image no client takes.
        [McpTool("Capture Scene view as base64 PNG.", Requires = McpToolRequirements.GraphicsDevice)]
        public static object SceneView(
            [McpDescription("Width in pixels")] [McpRange(16, 8000)] int width = 1920,
            [McpDescription("Height in pixels")] [McpRange(16, 8000)] int height = 1080,
            [McpDescription(SavePathDoc)] string path = null,
            [McpDescription(ReturnImageDoc)] bool returnImage = true)
        {
            if (width <= 0 || height <= 0)
                return ToolError.InvalidArgument("Width and height must be greater than 0");

            var sceneView = UnityEditor.SceneView.lastActiveSceneView;
            if (sceneView == null)
                return ToolError.Conflict("No active Scene view found",
                    hint: "open the Scene view window first");

            var camera = sceneView.camera;
            if (camera == null)
                return ToolError.Conflict("Scene view camera not available");

            return FinishCapture(CaptureCamera(camera, width, height), width, height, path, returnImage);
        }

        [McpTool("Capture Game view as base64 PNG. In PLAY MODE the default captures the frame the game rendered, incl. ScreenSpaceOverlay UI and UI Toolkit panels, at the view's current resolution (gameview_set_resolution changes it); a paused editor runs a frame or two for it and is paused again. In edit mode (or includeUI=false) it renders the main camera offscreen at width x height, WITHOUT overlay UI — use screenshot_editor to see edit-mode UI.", Requires = McpToolRequirements.GraphicsDevice)]
        public static async System.Threading.Tasks.Task<object> GameView(
            [McpDescription("True: real Game-view backbuffer incl. overlay UI (play mode only); width/height ignored. False: offscreen main-camera render.")] bool includeUI = true,
            [McpDescription("Camera-render width (includeUI=false or fallback only)")] [McpRange(16, 8000)] int width = 1920,
            [McpDescription("Camera-render height (includeUI=false or fallback only)")] [McpRange(16, 8000)] int height = 1080,
            [McpDescription(SavePathDoc)] string path = null,
            [McpDescription(ReturnImageDoc)] bool returnImage = true)
        {
            if (width <= 0 || height <= 0)
                return ToolError.InvalidArgument("Width and height must be greater than 0");

            string fallbackNote = null;
            if (includeUI)
            {
                var capture = await ScreenshotHelpers.CaptureGameViewAsync();
                var tex = capture.Texture;
                if (tex != null)
                {
                    try
                    {
                        var note = $"Game view {tex.width}x{tex.height} as the game rendered it (overlay UI included, Display 1)";
                        if (capture.FramesAdvanced > 0)
                            note += $". The editor was paused: the game ran {capture.FramesAdvanced} frame(s) so Unity could capture one, and is paused again";
                        return FinishCapture(tex.EncodeToPNG(), tex.width, tex.height, path, returnImage, note);
                    }
                    finally
                    {
                        Object.DestroyImmediate(tex);
                    }
                }
                fallbackNote = Application.isPlaying
                    ? capture.Failure + " Fell back to an offscreen camera render (overlay UI NOT included)."
                    : "Edit mode — capturing the Game view requires play mode; fell back to an offscreen camera render (overlay UI NOT included). Use screenshot_editor to see edit-mode UI.";
            }

            var mainCamera = Camera.main;
            if (mainCamera == null)
                return McpToolResult.Error("No camera is tagged MainCamera.",
                    hint: $"Pass a camera explicitly, or tag one MainCamera; call {ToolName.Of(typeof(GameObjectTools), nameof(GameObjectTools.Find))} with tag 'MainCamera' to check.",
                    kind: "NotFound");

            return FinishCapture(CaptureCamera(mainCamera, width, height), width, height,
                path, returnImage, fallbackNote);
        }

        [McpTool("screenshot_camera", "Capture render from a specific camera as base64 PNG.", Requires = McpToolRequirements.GraphicsDevice)]
        public static object CameraCapture(
            Camera camera,
            [McpDescription("Width in pixels")] [McpRange(16, 8000)] int width = 1920,
            [McpDescription("Height in pixels")] [McpRange(16, 8000)] int height = 1080,
            [McpDescription(SavePathDoc)] string path = null,
            [McpDescription(ReturnImageDoc)] bool returnImage = true)
        {
            if (width <= 0 || height <= 0)
                return ToolError.InvalidArgument("Width and height must be greater than 0");

            return FinishCapture(CaptureCamera(camera, width, height), width, height, path, returnImage);
        }

        [McpTool("Capture from main camera and save to file.", RequiresApproval = true, Requires = McpToolRequirements.GraphicsDevice)]
        public static object SaveToFile(
            [McpDescription("Absolute or project-root-relative path, e.g. 'Assets/Screenshots/capture.png'. Parent dir auto-created.")] string path,
            [McpDescription("Width in pixels")] [McpRange(16, 8000)] int width = 1920,
            [McpDescription("Height in pixels")] [McpRange(16, 8000)] int height = 1080)
        {
            if (width <= 0 || height <= 0)
                return ToolError.InvalidArgument("Width and height must be greater than 0");

            var mainCamera = Camera.main;
            if (mainCamera == null)
                return McpToolResult.Error("No camera is tagged MainCamera.",
                    hint: $"Pass a camera explicitly, or tag one MainCamera; call {ToolName.Of(typeof(GameObjectTools), nameof(GameObjectTools.Find))} with tag 'MainCamera' to check.",
                    kind: "NotFound");

            var bytes = CaptureCamera(mainCamera, width, height);
            var resolved = SaveToProjectPath(path, bytes);
            return $"Screenshot saved to: {resolved} ({width}x{height})";
        }

        [McpTool("Load an image asset (PNG/JPG/Texture2D) as inline PNG so AI can view it. Handles compressed + non-readable textures.", Requires = McpToolRequirements.GraphicsDevice)]
        public static McpToolResult Image(
            Texture2D texture,
            [McpDescription("Downscale to fit on either axis (aspect preserved); 0 disables.")]
                [McpRange(0, 8192)] int maxSize = 1024)
        {
            var bytes = ImagePreviewRenderer.EncodeAsPng(texture, maxSize, out var error);
            if (bytes == null)
                return ToolError.Conflict(error ?? "Failed to encode image", hint: $"asset: {AssetDatabase.GetAssetPath(texture)}");

            var imageResult = new McpToolResult { IsError = false };
            imageResult.Content.Add(McpContent.ImageContent(bytes, "image/png"));
            return imageResult;
        }

        [McpTool("Render a Material on a sphere with standard lighting; PNG with transparent background.", Requires = McpToolRequirements.GraphicsDevice)]
        public static object Material(
            UnityEngine.Material material,
            [McpDescription("Pixel size (square)")] [McpRange(64, 2048)] int viewSize = 512,
            [McpDescription(SavePathDoc)] string path = null,
            [McpDescription(ReturnImageDoc)] bool returnImage = true)
        {
            var bytes = MaterialPreviewRenderer.RenderPreview(material, viewSize, out var error);
            if (bytes == null)
                return ToolError.Conflict(error ?? "Failed to render material", hint: $"asset: {AssetDatabase.GetAssetPath(material)}");

            return FinishCapture(bytes, viewSize, viewSize, path, returnImage);
        }

        [McpTool("screenshot_model_six_views",
            "Render a model (FBX/prefab) from 6 orthographic angles (top/front/right/bottom/back/left) combined into a 3x2 grid PNG with transparent background.", Requires = McpToolRequirements.GraphicsDevice)]
        public static McpToolResult SixViews(
            [McpDescription("Model asset path, e.g. 'Assets/Models/Cube.fbx'")] GameObject model,
            [McpDescription("Pixel size per tile (square)")] [McpRange(64, 2048)] int viewSize = 512,
            [McpDescription("Padding around bounds. 1.0=tight, 1.2=20% margin.")] [McpRange(1.0f, 3.0f)] float padding = 1.1f)
        {
            var bytes = ModelPreviewRenderer.RenderSixViews(model, viewSize, padding, out var error);
            if (bytes == null)
                return ToolError.Conflict(error ?? "Failed to render model", hint: $"asset: {AssetDatabase.GetAssetPath(model)}");

            var imageResult = new McpToolResult { IsError = false };
            imageResult.Content.Add(McpContent.ImageContent(bytes, "image/png"));
            return imageResult;
        }

        [McpTool("Capture every focused editor window (Scene/Game/Inspector/Hierarchy/Console/etc.) and stitch into one PNG matching screen layout. Use when single view isn't enough — e.g. Inspector next to Scene selection.", Requires = McpToolRequirements.GraphicsDevice | McpToolRequirements.InteractiveEditor)]
        public static McpToolResult Editor()
        {
            if (!EditorWindowCapture.IsSupported())
                return ToolError.Conflict(
                    "EditorWindow capture not supported on this Unity version",
                    hint: "EditorWindow.m_Parent.GrabPixels reflection bind failed; use screenshot_scene_view / screenshot_game_view instead");

            var bytes = EditorWindowCapture.CaptureStitchedFocusedWindows(out var w, out var h);
            if (bytes == null || bytes.Length == 0)
                return ToolError.Conflict("No on-screen editor windows to capture",
                    // A minimised or hidden editor parks windows far off screen, which garbles a stitched capture.
                    hint: "restore the Unity editor window if it is minimised, or click into it so a view has focus, then retry");

            var result = new McpToolResult { IsError = false };
            result.Content.Add(McpContent.ImageContent(bytes, "image/png"));
            return result;
        }

        [McpTool("screenshot_filmstrip",
            "Capture K Game-view frames over time and composite into one grid PNG (tile 1 = top-left, reading order) — verify motion/animation during play mode. Frames as the game rendered them, incl. overlay UI. While paused, frames advance via editor stepping, plus the frame or two each capture runs.", Requires = McpToolRequirements.GraphicsDevice)]
        public static async System.Threading.Tasks.Task<object> Filmstrip(
            [McpDescription("Number of frames to capture")] [McpRange(2, 12)] int frameCount = 6,
            [McpDescription("Frames between captures (editor ticks while running; editor steps while paused)")] [McpRange(1, 120)] int intervalFrames = 5,
            System.Threading.CancellationToken cancellationToken = default)
        {
            if (!Application.isPlaying)
                return ToolError.WrongMode("Play mode", "Edit mode",
                    hint: "motion capture is meaningless in edit mode — call editor_play first; use animation_sample_pose to preview clip poses in edit mode.");

            var tiles = new System.Collections.Generic.List<Texture2D>();
            var legend = new System.Text.StringBuilder();
            try
            {
                const int tileWidth = 672; // three columns come to about 2016 px
                for (var i = 0; i < frameCount; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var capture = await ScreenshotHelpers.CaptureGameViewAsync();
                    var fullFrame = capture.Texture;
                    if (fullFrame == null)
                        return ToolError.Conflict("Could not capture the Game view: " + capture.Failure,
                            hint: "open the Game view window if none is, then retry");

                    // Downscale at once and free the full frame, so raw frames never pile up in memory.
                    var tile = ImageGridCompositor.DownscaleToWidth(fullFrame, tileWidth);
                    Object.DestroyImmediate(fullFrame);
                    tiles.Add(tile);

                    legend.Append(legend.Length > 0 ? " | " : "")
                        .Append($"tile {i + 1}: frame {Time.frameCount} t={Time.timeAsDouble:F2}s");

                    if (i == frameCount - 1) break;

                    // Space captures by editor steps while paused and by editor ticks while running.
                    if (UnityEditor.EditorApplication.isPaused)
                    {
                        for (var s = 0; s < intervalFrames; s++) UnityEditor.EditorApplication.Step();
                    }
                    else
                    {
                        for (var s = 0; s < intervalFrames; s++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            await ScreenshotHelpers.NextEditorUpdateAsync();
                        }
                    }
                }

                var columns = frameCount <= 4 ? 2 : 3;
                var png = ImageGridCompositor.ComposeGrid(tiles, columns, maxCompositeWidth: 2048, out var composeError);
                if (png == null)
                    return ToolError.UnityRefused(composeError ?? "Failed to compose filmstrip");

                var rows = (frameCount + columns - 1) / columns;
                var result = new McpToolResult { IsError = false };
                result.Content.Add(McpContent.TextContent(
                    $"Filmstrip: {frameCount} frames, {columns}x{rows} grid, reading order top-left → bottom-right. {legend}"));
                result.Content.Add(McpContent.ImageContent(png, "image/png"));
                return result;
            }
            finally
            {
                foreach (var tile in tiles) Object.DestroyImmediate(tile);
            }
        }

        /// <summary>Resolve a capture name inside Temp/MaxymumMcp/Captures and nowhere else.</summary>
        /// <remarks>The capture tools run without approval, so a caller must not pick the folder or a .cs or .bat extension.</remarks>
        static string ResolveScratchPath(string savePath)
        {
            var name = (savePath ?? "").Replace('\\', '/').TrimStart('/');
            // Keep only the file name, so no directory part is left to escape with.
            name = System.IO.Path.GetFileName(name);
            if (string.IsNullOrEmpty(name)) name = "capture.png";
            if (!name.EndsWith(".png", System.StringComparison.OrdinalIgnoreCase)) name += ".png";
            return System.IO.Path.GetFullPath(
                Maxymum.Mcp.Editor.Unity.McpPaths.Temp("Captures", name));
        }

        // Through the shared check, since a bare prefix test also matches a sibling such as
        // "AssetsBackup", and this predicate gates where an approval free tool may write.
        static bool IsUnderAssets(string resolvedPath) =>
            Maxymum.Mcp.Editor.Unity.McpPaths.IsUnder(resolvedPath, Application.dataPath);

        /// <summary>Write a capture to the scratch folder.</summary>
        /// <remarks>The folder is outside Assets/ and cleared on restart, so no AssetDatabase.Refresh runs.</remarks>
        static string SaveToScratch(string savePath, byte[] bytes)
        {
            var resolved = ResolveScratchPath(savePath);
            Maxymum.Mcp.Editor.Unity.McpPaths.EnsureDirFor(resolved);
            System.IO.File.WriteAllBytes(resolved, bytes);
            return resolved;
        }

        /// <summary>Write a capture to a path the caller picks and import it when it lands under Assets/.</summary>
        /// <remarks>Only screenshot_save_to_file calls this, and that tool requires approval.</remarks>
        static string SaveToProjectPath(string savePath, byte[] bytes)
        {
            var projectRoot = System.IO.Path.GetDirectoryName(Application.dataPath);
            var resolved = System.IO.Path.IsPathRooted(savePath)
                ? savePath
                : System.IO.Path.GetFullPath(System.IO.Path.Combine(projectRoot, savePath));

            Maxymum.Mcp.Editor.Unity.McpPaths.EnsureDirFor(resolved);
            System.IO.File.WriteAllBytes(resolved, bytes);

            if (IsUnderAssets(resolved)) AssetDatabase.Refresh();
            return resolved;
        }

        // Common capture tail. It optionally saves to savePath, then returns either the inline
        // image or, with returnImage false, the saved path and size without the image bytes.
        static object FinishCapture(byte[] pngBytes, int width, int height,
            string savePath, bool returnImage, string caption = null)
        {
            string resolved = null;
            if (!string.IsNullOrEmpty(savePath))
            {
                resolved = SaveToScratch(savePath, pngBytes);
            }

            if (!returnImage)
            {
                if (resolved == null)
                    return ToolError.InvalidArgument(
                        "returnImage=false requires path — otherwise the capture would be discarded.");
                return new { saved = resolved, width, height, note = caption };
            }

            var result = new McpToolResult { IsError = false };
            if (!string.IsNullOrEmpty(caption))
                result.Content.Add(McpContent.TextContent(caption));
            if (resolved != null)
                result.Content.Add(McpContent.TextContent($"Saved to: {resolved}"));
            result.Content.Add(McpContent.ImageContent(pngBytes, "image/png"));
            return result;
        }

        static byte[] CaptureCamera(Camera camera, int width, int height)
            => ScreenshotHelpers.CaptureCamera(camera, width, height);
    }
}
