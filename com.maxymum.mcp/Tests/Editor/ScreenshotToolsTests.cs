// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor.Unity;
using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace Maxymum.Mcp.Editor.Tests
{
    // Capture needs RenderTextures and a real camera, so these cover the error paths and one success on a fresh Camera.
    [TestFixture]
    public class ScreenshotToolsTests : ToolTestBase
    {
        [Test]
        public void SceneView_NonPositiveWidth_ReturnsInvalidArgument()
        {
            AssertError(ScreenshotTools.SceneView(0, 100), "InvalidArgument");
        }

        [Test]
        public void SceneView_NonPositiveHeight_ReturnsInvalidArgument()
        {
            AssertError(ScreenshotTools.SceneView(100, 0), "InvalidArgument");
        }

        [Test]
        public async Task GameView_NonPositiveWidth_ReturnsInvalidArgument()
        {
            AssertError(await ScreenshotTools.GameView(includeUI: false, width: 0, height: 100), "InvalidArgument");
        }

        [Test]
        public async Task GameView_IncludeUI_ReturnsImageOrCameraFallback()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Graphics device unavailable (-nographics)");

            // A main camera lets the fallback for a missing Game view succeed in batch mode.
            var go = Spawn("test_main_camera", _root.transform);
            go.tag = "MainCamera";
            go.AddComponent<Camera>();

            var r = Normalize(await ScreenshotTools.GameView(includeUI: true, width: 64, height: 64));
            Assert.IsFalse(r.IsError, "expected success: " + r.Content[0].Text);
            // Either path returns a note and an image.
            var hasImage = false;
            foreach (var content in r.Content)
                if (content.Type == "image") hasImage = true;
            Assert.IsTrue(hasImage, "expected at least one image content block");
        }

        /// <summary>
        /// What the image is (overlay UI or not, frames a paused game ran) matters as much without
        /// the bytes, so a saved-only result carries that note too.
        /// </summary>
        [Test]
        public async Task GameView_ReturnImageFalse_StillSaysWhatWasCaptured()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Graphics device unavailable (-nographics)");
            var go = Spawn("test_main_camera", _root.transform);
            go.tag = "MainCamera";
            go.AddComponent<Camera>();

            var json = ParseJson(await ScreenshotTools.GameView(includeUI: true, width: 64, height: 64, path: TempCapturePath(), returnImage: false));
            Assert.IsNotNull(json["saved"]);
            StringAssert.Contains("overlay UI NOT included", json["note"]?.Value<string>() ?? "(no note)");
        }

        [Test]
        public async Task CaptureGameViewAsync_InEditMode_SaysWhyThereIsNoFrame()
        {
            // EditMode tests run in edit mode, where the game renders no frame to capture.
            Assert.IsFalse(UnityEditor.EditorApplication.isPlaying, "precondition");
            var capture = await ScreenshotHelpers.CaptureGameViewAsync();
            if (capture.Texture != null) Object.DestroyImmediate(capture.Texture);
            Assert.IsNull(capture.Texture);
            StringAssert.Contains("Edit mode", capture.Failure);
        }

        [Test]
        public async Task CameraCapture_MissingGameObject_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(ScreenshotTools).GetMethod(nameof(ScreenshotTools.CameraCapture)),
                new { gameObjectPath = "nope/no_camera" });
            AssertError(result, "NotFound");
        }

        [Test]
        public async Task CameraCapture_GameObjectWithoutCamera_ReturnsNotFound()
        {
            var go = Spawn("no_camera_here", _root.transform);
            var result = await InvokeAsync(
                typeof(ScreenshotTools).GetMethod(nameof(ScreenshotTools.CameraCapture)),
                new { gameObjectPath = PathOf(go) });
            AssertError(result, "NotFound");
        }

        [Test]
        public void CameraCapture_HappyPath_ReturnsImage()
        {
            // RenderTextures can't be allocated in -batchmode -nographics.
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Graphics device unavailable (-nographics)");

            var go = Spawn("test_camera", _root.transform);
            var camera = go.AddComponent<Camera>();
            var r = Normalize(ScreenshotTools.CameraCapture(camera, width: 64, height: 64));
            Assert.IsFalse(r.IsError, "expected success: " + r.Content[0].Text);
            Assert.AreEqual(1, r.Content.Count);
            Assert.AreEqual("image", r.Content[0].Type);
            Assert.AreEqual("image/png", r.Content[0].MimeType);
            Assert.IsFalse(string.IsNullOrEmpty(r.Content[0].Data));
        }

        [Test]
        public async Task Image_EmptyAssetPath_ReturnsInvalidArgument()
        {
            var result = await InvokeAsync(
                typeof(ScreenshotTools).GetMethod(nameof(ScreenshotTools.Image)),
                new { texturePath = "" });
            AssertError(result, "InvalidArgument");
        }

        [Test]
        public async Task Image_MissingAsset_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(ScreenshotTools).GetMethod(nameof(ScreenshotTools.Image)),
                new { texturePath = "Assets/no_such_image_xyz.png" });
            AssertError(result, "NotFound");
        }

        [Test]
        public async Task Material_EmptyAssetPath_ReturnsInvalidArgument()
        {
            var result = await InvokeAsync(
                typeof(ScreenshotTools).GetMethod(nameof(ScreenshotTools.Material)),
                new { materialPath = "" });
            AssertError(result, "InvalidArgument");
        }

        [Test]
        public async Task Material_MissingAsset_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(ScreenshotTools).GetMethod(nameof(ScreenshotTools.Material)),
                new { materialPath = "Assets/no_such_material_xyz.mat" });
            AssertError(result, "NotFound");
        }

        [Test]
        public async Task SixViews_EmptyAssetPath_ReturnsInvalidArgument()
        {
            var result = await InvokeAsync(
                typeof(ScreenshotTools).GetMethod(nameof(ScreenshotTools.SixViews)),
                new { modelPath = "" });
            AssertError(result, "InvalidArgument");
        }

        [Test]
        public async Task SixViews_MissingAsset_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(ScreenshotTools).GetMethod(nameof(ScreenshotTools.SixViews)),
                new { modelPath = "Assets/no_such_model_xyz.fbx" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void SaveToFile_NonPositiveWidth_ReturnsInvalidArgument()
        {
            AssertError(ScreenshotTools.SaveToFile("Temp/test.png", 0, 100), "InvalidArgument");
        }

        [Test]
        public async Task Filmstrip_InEditMode_ReturnsWrongMode()
        {
            if (Application.isPlaying)
                Assert.Ignore("test asserts the edit-mode gate; skipped while playing");

            AssertError(await ScreenshotTools.Filmstrip(), "WrongMode");
        }

        // savePath and returnImage

        static string TempCapturePath() =>
            "Temp/maxymum_test_captures/" + TestContext.CurrentContext.Test.Name + ".png";

        [Test]
        public void CameraCapture_SavePath_WritesFileAndStillReturnsImage()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Graphics device unavailable (-nographics)");

            var go = Spawn("test_camera", _root.transform);
            var camera = go.AddComponent<Camera>();
            var savePath = TempCapturePath();

            var r = Normalize(ScreenshotTools.CameraCapture(camera, 64, 64, savePath));
            Assert.IsFalse(r.IsError, "expected success: " + r.Content[0].Text);

            // savePath keeps only its file name, so a capture cannot leave Temp/MaxymumMcp/Captures.
            var expected = Maxymum.Mcp.Editor.Unity.McpPaths.Temp(
                "Captures", System.IO.Path.GetFileName(savePath));
            Assert.IsTrue(System.IO.File.Exists(expected),
                "capture must be written into Temp/MaxymumMcp/Captures, at " + expected);

            var hasImage = false;
            foreach (var c in r.Content) if (c.Type == "image") hasImage = true;
            Assert.IsTrue(hasImage, "returnImage defaults to true — inline image expected");
        }

        [Test]
        public void CameraCapture_ReturnImageFalse_ReturnsSavedSummaryWithoutImageBytes()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Graphics device unavailable (-nographics)");

            var go = Spawn("test_camera", _root.transform);
            var camera = go.AddComponent<Camera>();

            var result = ScreenshotTools.CameraCapture(camera, 64, 64, TempCapturePath(), returnImage: false);
            var json = ParseJson(result);
            Assert.IsNotNull(json["saved"], "bytes-free result must carry the resolved path");
            Assert.AreEqual(64, json["width"].Value<int>());

            var normalized = Normalize(result);
            foreach (var c in normalized.Content)
                Assert.AreNotEqual("image", c.Type, "returnImage=false must not emit image blocks");
        }

        [Test]
        public void CameraCapture_ReturnImageFalseWithoutSavePath_ReturnsInvalidArgument()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Graphics device unavailable (-nographics)");

            var go = Spawn("test_camera", _root.transform);
            var camera = go.AddComponent<Camera>();
            AssertError(ScreenshotTools.CameraCapture(camera, 64, 64, path: null, returnImage: false),
                "InvalidArgument");
        }

        // Containment

        /// <summary>
        /// A capture cannot reach Assets/ or leave the project, whatever savePath it is given, so
        /// there is nothing to refuse. A relative "../" path and an absolute path both collapse to
        /// the file name.
        /// </summary>
        [Test]
        public void CameraCapture_SavePathCannotEscapeTheScratchFolder()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Graphics device unavailable (-nographics)");

            var go = Spawn("test_camera", _root.transform);
            var camera = go.AddComponent<Camera>();
            var projectRoot = System.IO.Path.GetDirectoryName(Application.dataPath);

            var escapes = new[]
            {
                "Assets/ro_capture_should_not_exist.png",
                "../escaped_capture_should_not_exist.png",
                System.IO.Path.Combine(projectRoot, "abs_capture_should_not_exist.png"),
            };

            foreach (var attempt in escapes)
            {
                var r = Normalize(ScreenshotTools.CameraCapture(camera, 64, 64, attempt));
                Assert.IsFalse(r.IsError, "capture should succeed, just contained: " + attempt);

                var landed = Maxymum.Mcp.Editor.Unity.McpPaths.Temp(
                    "Captures", System.IO.Path.GetFileName(attempt));
                Assert.IsTrue(System.IO.File.Exists(landed),
                    "should have landed in the scratch folder: " + landed);
                Assert.IsTrue(Maxymum.Mcp.Editor.Unity.McpPaths.IsUnderTemp(landed),
                    "resolved path must be under Temp/MaxymumMcp: " + landed);
            }

            Assert.IsFalse(System.IO.File.Exists(
                System.IO.Path.Combine(Application.dataPath, "ro_capture_should_not_exist.png")),
                "nothing may be written into Assets/");
            Assert.IsFalse(System.IO.File.Exists(
                System.IO.Path.Combine(projectRoot, "..", "escaped_capture_should_not_exist.png")),
                "nothing may be written outside the project");
            Assert.IsFalse(System.IO.File.Exists(
                System.IO.Path.Combine(projectRoot, "abs_capture_should_not_exist.png")),
                "an absolute savePath must not be honoured");
        }

        [Test]
        public void CameraCapture_ToATempPath_Succeeds()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Graphics device unavailable (-nographics)");

            // A Temp path keeps Assets clean. An ordinary capture must not fail with WrongMode.
            var go = Spawn("test_camera", _root.transform);
            var camera = go.AddComponent<Camera>();
            AssertSuccess(ScreenshotTools.CameraCapture(camera, 64, 64, path: TempCapturePath()));
        }

        // Dispatcher round trip

        [Test]
        public async Task CameraCapture_ViaDispatcher_WithCameraPath_ReturnsImage()
        {
            // RenderTextures can't be allocated in -batchmode -nographics.
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Graphics device unavailable (-nographics)");

            var go = Spawn("test_camera", _root.transform);
            go.AddComponent<Camera>();

            var result = await InvokeAsync(
                typeof(ScreenshotTools).GetMethod(nameof(ScreenshotTools.CameraCapture)),
                new { gameObjectPath = PathOf(go), width = 64, height = 64 });

            AssertSuccess(result);
            Assert.AreEqual("image", result.Content[0].Type);
            Assert.AreEqual("image/png", result.Content[0].MimeType);
            Assert.IsFalse(string.IsNullOrEmpty(result.Content[0].Data));
        }

    }
}
