// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor.Unity;
using System.Collections.Generic;
using Maxymum.Mcp.Tools;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace Maxymum.Mcp.Editor.Tests
{
    // Compositing needs a real graphics device, so tests skip under nographics.
    [TestFixture]
    public class ImageGridCompositorTests
    {
        readonly List<Object> _cleanup = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var obj in _cleanup)
                if (obj != null) Object.DestroyImmediate(obj);
            _cleanup.Clear();
        }

        Texture2D Solid(Color color, int width = 64, int height = 64)
        {
            var tex = new Texture2D(width, height, TextureFormat.RGBA32, false);
            var pixels = new Color32[width * height];
            Color32 c = color;
            for (var i = 0; i < pixels.Length; i++) pixels[i] = c;
            tex.SetPixels32(pixels);
            tex.Apply(false);
            _cleanup.Add(tex);
            return tex;
        }

        static void RequireGraphicsDevice()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Graphics device unavailable (-nographics) — Blit needs a GPU");
        }

        static void AssertColorApprox(Color expected, Color actual, string label)
        {
            const float tolerance = 0.05f;
            Assert.AreEqual(expected.r, actual.r, tolerance, label + " (r)");
            Assert.AreEqual(expected.g, actual.g, tolerance, label + " (g)");
            Assert.AreEqual(expected.b, actual.b, tolerance, label + " (b)");
        }

        [Test]
        public void ComposeGrid_FourTilesTwoColumns_Tile0LandsTopLeft()
        {
            RequireGraphicsDevice();

            var tiles = new List<Texture2D>
            {
                Solid(Color.red),
                Solid(Color.green),
                Solid(Color.blue),
                Solid(Color.yellow)
            };

            var png = ImageGridCompositor.ComposeGrid(tiles, columns: 2, maxCompositeWidth: 128, out var error);

            Assert.IsNull(error, "compose error: " + error);
            Assert.IsNotNull(png);

            var loaded = new Texture2D(2, 2);
            _cleanup.Add(loaded);
            Assert.IsTrue(loaded.LoadImage(png), "PNG must round-trip through LoadImage");
            Assert.AreEqual(128, loaded.width);
            Assert.AreEqual(128, loaded.height);

            // Texture origin is bottom left, so tile 0 must read at low x and high y.
            AssertColorApprox(Color.red, loaded.GetPixel(32, 96), "tile 0 top-left");
            AssertColorApprox(Color.green, loaded.GetPixel(96, 96), "tile 1 top-right");
            AssertColorApprox(Color.blue, loaded.GetPixel(32, 32), "tile 2 bottom-left");
            AssertColorApprox(Color.yellow, loaded.GetPixel(96, 32), "tile 3 bottom-right");
        }

        [Test]
        public void ComposeGrid_NoTiles_ReturnsNullWithError()
        {
            var png = ImageGridCompositor.ComposeGrid(new List<Texture2D>(), 2, 128, out var error);
            Assert.IsNull(png);
            Assert.IsFalse(string.IsNullOrEmpty(error));
        }

        [Test]
        public void DownscaleToWidth_HalvesWideSourcePreservingAspect()
        {
            RequireGraphicsDevice();

            var source = Solid(Color.red, width: 128, height: 64);

            var scaled = ImageGridCompositor.DownscaleToWidth(source, 64);
            _cleanup.Add(scaled);

            Assert.AreEqual(64, scaled.width);
            Assert.AreEqual(32, scaled.height);
            // The caller keeps ownership, so the input stays untouched.
            Assert.AreEqual(128, source.width);
        }
    }
}
