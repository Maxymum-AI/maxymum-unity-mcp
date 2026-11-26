// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Tools;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class ScreenshotHelpersTests
    {
        private GameObject _go;
        private Camera _camera;

        [SetUp]
        public void SetUp()
        {
            // RenderTextures cannot be allocated under -nographics.
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Graphics device unavailable (-nographics); ScreenshotHelpers requires a GPU");

            _go = new GameObject("__screenshot-test-camera__");
            _camera = _go.AddComponent<Camera>();
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = new Color(0.1f, 0.2f, 0.3f, 1f);
        }

        [TearDown]
        public void TearDown()
        {
            if (_go != null) Object.DestroyImmediate(_go);
        }

        [Test]
        public void CaptureCamera_ReturnsNonEmptyPngBytes()
        {
            var bytes = ScreenshotHelpers.CaptureCamera(_camera, 32, 32);

            Assert.IsNotNull(bytes);
            Assert.Greater(bytes.Length, 8, "PNG output must be larger than its 8-byte signature");
            // A PNG starts with the bytes 89 50 4E 47.
            Assert.AreEqual(0x89, bytes[0]);
            Assert.AreEqual(0x50, bytes[1]); // 'P'
            Assert.AreEqual(0x4E, bytes[2]); // 'N'
            Assert.AreEqual(0x47, bytes[3]); // 'G'
        }

        [Test]
        public void CaptureCamera_RestoresPreviousTargetTexture()
        {
            // The helper swaps Camera.targetTexture, so check a set prior value comes back.
            var preexisting = new RenderTexture(16, 16, 16);
            try
            {
                _camera.targetTexture = preexisting;
                ScreenshotHelpers.CaptureCamera(_camera, 32, 32);
                Assert.AreSame(preexisting, _camera.targetTexture,
                    "Camera.targetTexture should be restored to its prior value");
            }
            finally
            {
                _camera.targetTexture = null;
                preexisting.Release();
                Object.DestroyImmediate(preexisting);
            }
        }

        [Test]
        public void CaptureCamera_DoesNotLeakActiveRenderTexture()
        {
            var prior = RenderTexture.active;
            ScreenshotHelpers.CaptureCamera(_camera, 32, 32);
            Assert.AreSame(prior, RenderTexture.active,
                "RenderTexture.active should be restored to its prior value");
        }

        [Test]
        public void CaptureCamera_RespectsRequestedSize()
        {
            // The PNG header holds width then height as big endian ints at offset 16.
            var bytes = ScreenshotHelpers.CaptureCamera(_camera, 64, 48);
            int width = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
            int height = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
            Assert.AreEqual(64, width);
            Assert.AreEqual(48, height);
        }

        /// <summary>CaptureScreenshotAsTexture reads whatever render target is active, which in editor code is not the finished frame, so it can return blank or fail.</summary>
        [Test]
        public void NothingReadsTheBackbufferOutsideTheEndOfAFrame()
        {
            var pkg = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(ScreenshotHelpers).Assembly);
            Assert.IsNotNull(pkg, "the package source was not found, so this guard would pass reading nothing");
            var files = TestSourceCache.Files(System.IO.Path.Combine(pkg.resolvedPath, "Editor"), "*.cs");
            Assert.Greater(files.Length, 150, "too few files scanned for the sweep to mean anything");
            var calls = new System.Collections.Generic.List<string>();
            foreach (var file in files)
            {
                var lines = TestSourceCache.Text(file).Split('\n');
                for (var i = 0; i < lines.Length; i++)
                {
                    var code = lines[i].TrimStart();
                    if (code.StartsWith("//") || code.StartsWith("*")) continue;
                    if (code.Contains("CaptureScreenshotAsTexture(")) calls.Add($"{System.IO.Path.GetFileName(file)}:{i + 1}");
                }
            }
            CollectionAssert.IsEmpty(calls);
        }
    }
}
