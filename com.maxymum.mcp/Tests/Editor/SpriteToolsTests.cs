// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class SpriteToolsTests : ToolTestBase
    {
        const string FixtureFolder = "SpriteToolsTests";
        string _scratchFolder;
        string _texturePath;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            _scratchFolder = EnsureScratchFolder(FixtureFolder);
            _texturePath = _scratchFolder + "/test.png";

            var tex = new Texture2D(4, 4);
            var pixels = new Color32[16];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = new Color32(255, 0, 0, 255);
            tex.SetPixels32(pixels);
            tex.Apply();
            File.WriteAllBytes(_texturePath, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(_texturePath, ImportAssetOptions.ForceSynchronousImport);
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            DeleteScratchFolder(FixtureFolder);
        }

        [Test]
        public void GetImportSettings_MissingAsset_ReturnsNotFound()
        {
            AssertError(SpriteTools.GetImportSettings("Assets/no_such_image_xyz.png"), "NotFound");
        }

        [Test]
        public void GetImportSettings_HappyPath_ReturnsExpectedFields()
        {
            var json = ParseJson(SpriteTools.GetImportSettings(_texturePath));
            Assert.AreEqual(_texturePath, json["assetPath"]?.Value<string>());
            Assert.IsNotNull(json["textureType"]);
            Assert.IsNotNull(json["spriteImportMode"]);
            Assert.IsNotNull(json["filterMode"]);
            Assert.IsNotNull(json["maxTextureSize"]);
        }

        [Test]
        public void SetImportSettings_MissingAsset_ReturnsNotFound()
        {
            AssertError(SpriteTools.SetImportSettings("Assets/no_such.png", textureType: "Sprite"),
                "NotFound");
        }

        [Test]
        public void SetImportSettings_InvalidTextureType_ReturnsInvalidArgument()
        {
            AssertError(SpriteTools.SetImportSettings(_texturePath, textureType: "NotAType"),
                "InvalidArgument");
        }

        [Test]
        public void SetImportSettings_InvalidSpriteMode_ReturnsInvalidArgument()
        {
            AssertError(SpriteTools.SetImportSettings(_texturePath, spriteMode: "Hexagonal"),
                "InvalidArgument");
        }

        [Test]
        public void SetImportSettings_InvalidFilterMode_ReturnsInvalidArgument()
        {
            AssertError(SpriteTools.SetImportSettings(_texturePath, filterMode: "Quad"),
                "InvalidArgument");
        }

        [Test]
        public void SetImportSettings_InvalidCompression_ReturnsInvalidArgument()
        {
            AssertError(SpriteTools.SetImportSettings(_texturePath, compression: "Maximum"),
                "InvalidArgument");
        }

        [Test]
        public void SetImportSettings_HappyPath_AppliesChanges()
        {
            AssertSuccess(SpriteTools.SetImportSettings(_texturePath,
                textureType: "Sprite", spriteMode: "Single", pixelsPerUnit: 32f,
                filterMode: "Point"));

            var importer = (TextureImporter)AssetImporter.GetAtPath(_texturePath);
            Assert.AreEqual(TextureImporterType.Sprite, importer.textureType);
            Assert.AreEqual(SpriteImportMode.Single, importer.spriteImportMode);
            Assert.AreEqual(32f, importer.spritePixelsPerUnit, 0.0001f);
            Assert.AreEqual(FilterMode.Point, importer.filterMode);
        }

        [Test]
        public void SetImportSettings_NewDefaultFields_RoundTrip()
        {
            AssertSuccess(SpriteTools.SetImportSettings(_texturePath,
                crunchedCompression: true, compressionQuality: 75, anisoLevel: 4, wrapMode: "Clamp"));

            var importer = (TextureImporter)AssetImporter.GetAtPath(_texturePath);
            Assert.IsTrue(importer.crunchedCompression);
            Assert.AreEqual(75, importer.compressionQuality);
            Assert.AreEqual(4, importer.anisoLevel);
            Assert.AreEqual(TextureWrapMode.Clamp, importer.wrapMode);
        }

        [Test]
        public void SetImportSettings_InvalidWrapMode_ReturnsInvalidArgument()
        {
            AssertError(SpriteTools.SetImportSettings(_texturePath, wrapMode: "Bounce"),
                "InvalidArgument");
        }

        [Test]
        public void SetPlatformSettings_Android_CreatesOverride_AndGetReflectsIt()
        {
            try
            {
                AssertSuccess(SpriteTools.SetPlatformSettings(_texturePath, "Android",
                    maxTextureSize: 256, format: "Automatic"));

                var importer = (TextureImporter)AssetImporter.GetAtPath(_texturePath);
                var settings = importer.GetPlatformTextureSettings("Android");
                Assert.IsTrue(settings.overridden);
                Assert.AreEqual(256, settings.maxTextureSize);

                var platformJson = ParseJson(SpriteTools.GetPlatformSettings(_texturePath, "Android"));
                Assert.IsTrue(platformJson["overridden"].Value<bool>());
                Assert.AreEqual(256, platformJson["maxTextureSize"].Value<int>());

                var defaultJson = ParseJson(SpriteTools.GetImportSettings(_texturePath));
                var overriddenPlatforms = (JArray)defaultJson["overriddenPlatforms"];
                Assert.IsTrue(overriddenPlatforms.ToString().Contains("Android"),
                    "overriddenPlatforms should list Android");
            }
            finally
            {
                SpriteTools.SetPlatformSettings(_texturePath, "Android", overridden: false);
            }
        }

        [Test]
        public void SetPlatformSettings_OverriddenFalse_ClearsOverride()
        {
            AssertSuccess(SpriteTools.SetPlatformSettings(_texturePath, "Android", maxTextureSize: 128));
            AssertSuccess(SpriteTools.SetPlatformSettings(_texturePath, "Android", overridden: false));

            var importer = (TextureImporter)AssetImporter.GetAtPath(_texturePath);
            Assert.IsFalse(importer.GetPlatformTextureSettings("Android").overridden);
        }

        [Test]
        public void SetPlatformSettings_BadPlatform_ReturnsInvalidArgument()
        {
            // Unity names the texture platform iPhone, not iOS.
            AssertError(SpriteTools.SetPlatformSettings(_texturePath, "iOS", maxTextureSize: 256),
                "InvalidArgument");
        }

        [Test]
        public void SetPlatformSettings_BadFormat_ReturnsInvalidArgument()
        {
            AssertError(SpriteTools.SetPlatformSettings(_texturePath, "Android", format: "JPEG2000"),
                "InvalidArgument");
        }

        [Test]
        public void GetPlatformSettings_MissingAsset_ReturnsNotFound()
        {
            AssertError(SpriteTools.GetPlatformSettings("Assets/no_such.png", "Android"), "NotFound");
        }
    }
}
