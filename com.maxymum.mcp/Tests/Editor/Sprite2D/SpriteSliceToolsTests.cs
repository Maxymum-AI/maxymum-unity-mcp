// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.IO;
using System.Linq;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    // Gated on MAXYMUM_HAS_2DSPRITE like the Sprite2D tool assembly.
    [TestFixture]
    public class SpriteSliceToolsTests : ToolTestBase
    {
        const string FixtureFolder = "SpriteSliceToolsTests";
        string _scratchFolder;
        string _sheetPath;  // 8x8 PNG of four opaque 4x4 quadrants in different colours
        string _holesPath;  // 8x8 PNG whose top right 4x4 quadrant is transparent

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            _scratchFolder = EnsureScratchFolder(FixtureFolder);
            _sheetPath = _scratchFolder + "/sheet.png";
            _holesPath = _scratchFolder + "/holes.png";

            WritePng(_sheetPath,
                bottomLeft: new Color32(255, 0, 0, 255),
                bottomRight: new Color32(0, 255, 0, 255),
                topLeft: new Color32(0, 0, 255, 255),
                topRight: new Color32(255, 255, 255, 255));
            WritePng(_holesPath,
                bottomLeft: new Color32(255, 0, 0, 255),
                bottomRight: new Color32(0, 255, 0, 255),
                topLeft: new Color32(0, 0, 255, 255),
                topRight: new Color32(0, 0, 0, 0));
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            DeleteScratchFolder(FixtureFolder);
        }

        static void WritePng(string assetPath, Color32 bottomLeft, Color32 bottomRight, Color32 topLeft, Color32 topRight)
        {
            var tex = new Texture2D(8, 8, TextureFormat.RGBA32, false);
            var pixels = new Color32[64];
            for (var y = 0; y < 8; y++)
            {
                for (var x = 0; x < 8; x++)
                {
                    var color = y < 4
                        ? (x < 4 ? bottomLeft : bottomRight)
                        : (x < 4 ? topLeft : topRight);
                    pixels[y * 8 + x] = color;
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply();
            File.WriteAllBytes(assetPath, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);

            // SpriteAtlas packing logs "Image invalid format!" for compressed source textures, so import uncompressed.
            var importer = (TextureImporter)AssetImporter.GetAtPath(assetPath);
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.SaveAndReimport();
        }

        static HashSet<(float x, float y)> RectOrigins(JToken sprites)
            => new HashSet<(float, float)>(sprites.Select(s =>
                (s["rect"]["x"].Value<float>(), s["rect"]["y"].Value<float>())));

        // sprite_slice_grid

        [Test]
        public void SliceGrid_ByCount_2x2_ProducesFourTiledRects()
        {
            var json = ParseJson(SpriteSliceTools.SliceGrid(_sheetPath, columns: 2, rows: 2, skipEmpty: false));

            Assert.AreEqual(4, json["spriteCount"].Value<int>());
            var sprites = (JArray)json["sprites"];
            Assert.AreEqual(4, sprites.Count);

            // Names count kept cells with the default '{textureName}_' prefix.
            CollectionAssert.AreEqual(
                new[] { "sheet_0", "sheet_1", "sheet_2", "sheet_3" },
                sprites.Select(s => s["name"].Value<string>()).ToArray());

            // Cells run row by row from the top left. Rect space starts bottom left, so the first cell is at (0,4).
            Assert.AreEqual(0f, sprites[0]["rect"]["x"].Value<float>());
            Assert.AreEqual(4f, sprites[0]["rect"]["y"].Value<float>());

            foreach (var s in sprites)
            {
                Assert.AreEqual(4f, s["rect"]["width"].Value<float>());
                Assert.AreEqual(4f, s["rect"]["height"].Value<float>());
            }
            CollectionAssert.AreEquivalent(
                new[] { (0f, 0f), (4f, 0f), (0f, 4f), (4f, 4f) },
                RectOrigins(sprites));

            var importer = (TextureImporter)AssetImporter.GetAtPath(_sheetPath);
            Assert.AreEqual(TextureImporterType.Sprite, importer.textureType, "auto-set to Sprite");
            Assert.AreEqual(SpriteImportMode.Multiple, importer.spriteImportMode, "auto-set to Multiple");
        }

        [Test]
        public void SliceGrid_ByCellSize_4x4_ProducesFourTiledRects()
        {
            var json = ParseJson(SpriteSliceTools.SliceGrid(_sheetPath, cellWidth: 4, cellHeight: 4, skipEmpty: false));

            Assert.AreEqual(4, json["spriteCount"].Value<int>());
            CollectionAssert.AreEquivalent(
                new[] { (0f, 0f), (4f, 0f), (0f, 4f), (4f, 4f) },
                RectOrigins(json["sprites"]));
        }

        [Test]
        public void SliceGrid_BothModes_ReturnsInvalidArgument()
        {
            AssertError(SpriteSliceTools.SliceGrid(_sheetPath,
                cellWidth: 4, cellHeight: 4, columns: 2, rows: 2), "InvalidArgument");
        }

        [Test]
        public void SliceGrid_NeitherMode_ReturnsInvalidArgument()
        {
            AssertError(SpriteSliceTools.SliceGrid(_sheetPath), "InvalidArgument");
        }

        [Test]
        public void SliceGrid_MissingAsset_ReturnsNotFound()
        {
            AssertError(SpriteSliceTools.SliceGrid("Assets/no_such_sheet_xyz.png", columns: 2, rows: 2),
                "NotFound");
        }

        [Test]
        public void SliceGrid_SkipEmpty_DropsTransparentCell()
        {
            var json = ParseJson(SpriteSliceTools.SliceGrid(_holesPath, columns: 2, rows: 2, skipEmpty: true));

            Assert.AreEqual(3, json["spriteCount"].Value<int>(),
                "the fully-transparent top-right quadrant must be dropped");
            var origins = RectOrigins(json["sprites"]);
            Assert.IsFalse(origins.Contains((4f, 4f)), "top-right quadrant (bottom-left origin (4,4)) skipped");
            CollectionAssert.AreEqual(
                new[] { "holes_0", "holes_1", "holes_2" },
                ((JArray)json["sprites"]).Select(s => s["name"].Value<string>()).ToArray(),
                "names count KEPT cells, with no gaps");
        }

        [Test]
        public void SliceGrid_PivotAndBorder_AppliedToSubAssets()
        {
            var borderJson = new JObject { ["left"] = 1, ["bottom"] = 1, ["right"] = 1, ["top"] = 1 };
            AssertSuccess(SpriteSliceTools.SliceGrid(_sheetPath, columns: 2, rows: 2,
                pivot: "BottomLeft", border: borderJson, skipEmpty: false));

            var slices = ParseJson(SpriteSliceTools.GetSlices(_sheetPath));
            Assert.AreEqual(4, slices["count"].Value<int>());
            foreach (var s in (JArray)slices["sprites"])
            {
                Assert.AreEqual("BottomLeft", s["alignment"].Value<string>());
                Assert.AreEqual(1f, s["border"]["left"].Value<float>());
                Assert.AreEqual(1f, s["border"]["bottom"].Value<float>());
                Assert.AreEqual(1f, s["border"]["right"].Value<float>());
                Assert.AreEqual(1f, s["border"]["top"].Value<float>());
            }

            var spriteAssets = AssetDatabase.LoadAllAssetsAtPath(_sheetPath).OfType<Sprite>().ToArray();
            Assert.AreEqual(4, spriteAssets.Length, "four Sprite sub-assets expected");
            foreach (var sprite in spriteAssets)
            {
                Assert.AreEqual(new Vector4(1, 1, 1, 1), sprite.border, $"border on '{sprite.name}'");
                // Sprite.pivot is in pixels relative to the rect's bottom-left corner.
                Assert.AreEqual(Vector2.zero, sprite.pivot, $"BottomLeft pivot on '{sprite.name}'");
            }
        }

        // sprite_slice_rects

        [Test]
        public void SliceRects_Explicit_RoundTrip()
        {
            var rects = new JArray
            {
                new JObject { ["name"] = "left_half", ["x"] = 0, ["y"] = 0, ["width"] = 4, ["height"] = 8 },
                new JObject { ["name"] = "right_half", ["x"] = 4, ["y"] = 0, ["width"] = 4, ["height"] = 8 }
            };
            var json = ParseJson(SpriteSliceTools.SliceRects(_sheetPath, rects));
            Assert.AreEqual(2, json["spriteCount"].Value<int>());

            var slices = ParseJson(SpriteSliceTools.GetSlices(_sheetPath));
            Assert.AreEqual(2, slices["count"].Value<int>());
            var byName = ((JArray)slices["sprites"]).ToDictionary(s => s["name"].Value<string>());
            Assert.AreEqual(0f, byName["left_half"]["rect"]["x"].Value<float>());
            Assert.AreEqual(4f, byName["left_half"]["rect"]["width"].Value<float>());
            Assert.AreEqual(8f, byName["left_half"]["rect"]["height"].Value<float>());
            Assert.AreEqual(4f, byName["right_half"]["rect"]["x"].Value<float>());
        }

        [Test]
        public void SliceRects_OutOfBounds_ReturnsInvalidArgument()
        {
            var rects = new JArray
            {
                new JObject { ["name"] = "too_big", ["x"] = 4, ["y"] = 4, ["width"] = 8, ["height"] = 8 }
            };
            var result = SpriteSliceTools.SliceRects(_sheetPath, rects);
            AssertError(result, "InvalidArgument");
            StringAssert.Contains("too_big", Normalize(result).Content[0].Text,
                "error must name the offending entry");
        }

        // spriteID stability

        [Test]
        public void Reslice_PreservesSpriteIdsByName()
        {
            ParseJson(SpriteSliceTools.SliceGrid(_sheetPath, columns: 2, rows: 2, skipEmpty: false));
            var before = ParseJson(SpriteSliceTools.GetSlices(_sheetPath));
            var idsBefore = ((JArray)before["sprites"])
                .ToDictionary(s => s["name"].Value<string>(), s => s["spriteID"].Value<string>());

            // Same grid with a new pivot, so the rect data changes.
            ParseJson(SpriteSliceTools.SliceGrid(_sheetPath, columns: 2, rows: 2,
                pivot: "TopRight", skipEmpty: false));
            var after = ParseJson(SpriteSliceTools.GetSlices(_sheetPath));

            foreach (var s in (JArray)after["sprites"])
            {
                var name = s["name"].Value<string>();
                Assert.AreEqual(idsBefore[name], s["spriteID"].Value<string>(),
                    $"spriteID of '{name}' must survive a re-slice");
            }
        }

        // sprite_get_slices

        [Test]
        public void GetSlices_SingleMode_ReturnsWrongMode()
        {
            AssertSuccess(SpriteTools.SetImportSettings(_holesPath, textureType: "Sprite", spriteMode: "Single"));
            AssertError(SpriteSliceTools.GetSlices(_holesPath), "WrongMode");
        }

        // spriteatlas_create and spriteatlas_list

        [Test]
        public void CreateAtlas_AddFolder_Smoke()
        {
            // No packing. SpriteAtlasUtility.PackAtlases can crash the editor natively on some GPUs.
            ParseJson(SpriteSliceTools.SliceGrid(_sheetPath, columns: 2, rows: 2, skipEmpty: false));

            var atlasPath = _scratchFolder + "/TestAtlas.spriteatlas";

            var json = ParseJson(SpriteSliceTools.CreateAtlas(
                atlasPath, new JArray { _scratchFolder }, pack: false));

            Assert.AreEqual(atlasPath, json["assetPath"].Value<string>());
            Assert.AreEqual(1, json["packableCount"].Value<int>());
            Assert.IsFalse(json["packed"].Value<bool>(), "pack:false must not pack");
            Assert.IsNotNull(AssetDatabase.LoadMainAssetAtPath(atlasPath), "atlas asset must exist");

            AssertError(SpriteSliceTools.CreateAtlas(atlasPath, new JArray()), "Conflict");

            var list = ParseJson(SpriteSliceTools.ListAtlases());
            Assert.IsTrue(((JArray)list["atlases"]).Any(a => a["assetPath"].Value<string>() == atlasPath),
                "spriteatlas_list must include the newly created atlas");
        }

        [Test]
        public void CreateAtlas_MissingPackable_ReturnsNotFound()
        {
            AssertError(SpriteSliceTools.CreateAtlas(
                _scratchFolder + "/MissingPackableAtlas.spriteatlas",
                new JArray { "Assets/no_such_sprite_xyz.png" }), "NotFound");
        }
    }
}
