// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class TilemapToolsTests : ToolTestBase
    {
        const string FixtureFolder = "TilemapToolsTests";
        string _scratchFolder;

        [OneTimeSetUp]
        public void OneTimeSetUp() => _scratchFolder = EnsureScratchFolder(FixtureFolder);

        [OneTimeTearDown]
        public void OneTimeTearDown() => DeleteScratchFolder(FixtureFolder);

        Tilemap CreateTilemap()
        {
            AssertSuccess(TilemapTools.Create("Grid", "Tilemap", _root));
            return _root.GetComponentInChildren<Tilemap>();
        }

        string TilePath(string name) => _scratchFolder + "/" + name + ".asset";

        TileBase CreateTile(string name)
        {
            var tile = ScriptableObject.CreateInstance<Tile>();
            var path = TilePath(name);
            AssetDatabase.CreateAsset(tile, path);
            AssetDatabase.SaveAssets();
            return AssetDatabase.LoadAssetAtPath<TileBase>(path);
        }

        [Test]
        public void Create_CreatesGridAndTilemap()
        {
            var info = ParseJson(TilemapTools.Create("Grid", "Tilemap", _root));
            Assert.IsNotNull(info["tilemapPath"]);
            Assert.IsNotNull(_root.GetComponentInChildren<Grid>());
            var tm = _root.GetComponentInChildren<Tilemap>();
            Assert.IsNotNull(tm);
            Assert.IsNotNull(tm.GetComponent<TilemapRenderer>());
        }

        [Test]
        public void Create_UnknownSortingLayer_ReturnsInvalidArgument()
        {
            AssertError(TilemapTools.Create("Grid", "Tilemap", _root, "__no_such_sorting_layer__"), "InvalidArgument");
        }

        [Test]
        public void SetTile_PlacesTileThatGetTileReads()
        {
            var tm = CreateTilemap();
            CreateTile("grass");
            AssertSuccess(TilemapTools.SetTile(tm, TilePath("grass"), 2, 3, 0));
            Assert.IsNotNull(tm.GetTile(new Vector3Int(2, 3, 0)));

            var got = ParseJson(TilemapTools.GetTile(tm, 2, 3, 0));
            Assert.IsTrue(got["hasTile"].Value<bool>());
        }

        [Test]
        public void SetTile_MissingTile_ReturnsNotFound()
        {
            var tm = CreateTilemap();
            AssertError(TilemapTools.SetTile(tm, TilePath("__nope__"), 0, 0, 0), "NotFound");
        }

        [Test]
        public void SetTiles_BatchPlacesAll()
        {
            var tm = CreateTilemap();
            CreateTile("dirt");
            var tiles = new JArray
            {
                new JObject { ["x"] = 0, ["y"] = 0, ["tilePath"] = TilePath("dirt") },
                new JObject { ["x"] = 1, ["y"] = 0, ["tilePath"] = TilePath("dirt") },
                new JObject { ["x"] = 2, ["y"] = 0, ["tilePath"] = TilePath("dirt") }
            };
            var info = ParseJson(TilemapTools.SetTiles(tm, tiles));
            Assert.AreEqual(3, info["placed"].Value<int>());
            Assert.IsNotNull(tm.GetTile(new Vector3Int(1, 0, 0)));
        }

        [Test]
        public void BoxFill_FillsRectInclusive()
        {
            var tm = CreateTilemap();
            CreateTile("box");
            AssertSuccess(TilemapTools.BoxFill(tm, TilePath("box"), 0, 0, 2, 2, 0));
            Assert.IsNotNull(tm.GetTile(new Vector3Int(0, 0, 0)));
            Assert.IsNotNull(tm.GetTile(new Vector3Int(2, 2, 0)));
        }

        [Test]
        public void BoxFill_InvertedRange_ReturnsInvalidArgument()
        {
            var tm = CreateTilemap();
            CreateTile("b2");
            AssertError(TilemapTools.BoxFill(tm, TilePath("b2"), 3, 3, 0, 0, 0), "InvalidArgument");
        }

        [Test]
        public void Clear_RemovesAllTiles()
        {
            var tm = CreateTilemap();
            CreateTile("c");
            AssertSuccess(TilemapTools.SetTile(tm, TilePath("c"), 0, 0, 0));
            AssertSuccess(TilemapTools.Clear(tm));
            Assert.IsNull(tm.GetTile(new Vector3Int(0, 0, 0)));
        }

        [Test]
        public void GetUsedBounds_ReturnsShape()
        {
            var tm = CreateTilemap();
            CreateTile("u");
            AssertSuccess(TilemapTools.SetTile(tm, TilePath("u"), 5, 5, 0));
            var b = ParseJson(TilemapTools.GetUsedBounds(tm));
            Assert.IsNotNull(b["origin"]);
            Assert.IsNotNull(b["size"]);
        }

        [Test]
        public void CreateTileAsset_HappyPath_PersistsTile()
        {
            var tex = new Texture2D(4, 4);
            var sprite = Sprite.Create(tex, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f));
            try
            {
                var path = _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + ".asset";
                AssertSuccess(TilemapTools.CreateTileAsset(sprite, path));
                Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<Tile>(path));
            }
            finally
            {
                Object.DestroyImmediate(sprite);
                Object.DestroyImmediate(tex);
            }
        }

        [Test]
        public void CreateTileAsset_BadColliderType_ReturnsInvalidArgument()
        {
            var tex = new Texture2D(4, 4);
            var sprite = Sprite.Create(tex, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f));
            try
            {
                AssertError(
                    TilemapTools.CreateTileAsset(sprite, _scratchFolder + "/badcollider.asset", colliderType: "Nope"),
                    "InvalidArgument");
            }
            finally
            {
                Object.DestroyImmediate(sprite);
                Object.DestroyImmediate(tex);
            }
        }

        [Test]
        public async Task CreateTileAsset_MissingSprite_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(TilemapTools).GetMethod(nameof(TilemapTools.CreateTileAsset)),
                new { spritePath = "Assets/__no_sprite__.png", path = _scratchFolder + "/x.asset" });
            AssertError(result, "NotFound");
        }
    }
}
