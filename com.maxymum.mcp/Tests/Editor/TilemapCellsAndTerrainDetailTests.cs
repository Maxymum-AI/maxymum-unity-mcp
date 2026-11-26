// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// A tilemap's painted cells are read in one paged call, and grass and detail meshes are added
    /// to a terrain and painted.
    /// </summary>
    [TestFixture]
    public class TilemapCellsAndTerrainDetailTests : ToolTestBase
    {
        const string Fixture = "TilemapAndTerrain";

        [TearDown]
        public void RemoveFolder() => DeleteScratchFolder(Fixture);

        static Task<McpToolResult> Call(System.Type type, string method, JObject args)
        {
            var info = type.GetMethod(method, BindingFlags.Public | BindingFlags.Static);
            Assert.IsNotNull(info, $"there is no {type.Name}.{method}");
            return InvokeAsync(info, args);
        }

        [Test]
        public async Task ATilemapsPaintedCellsAreReadInOneCall_AndPaged()
        {
            var grid = Spawn("ProbeGrid", _root.transform);
            grid.AddComponent<Grid>();
            var map = Spawn("ProbeMap", grid.transform).AddComponent<Tilemap>();
            var tile = ScriptableObject.CreateInstance<Tile>();
            tile.name = "ProbeTile";
            foreach (var cell in new[] { new Vector3Int(0, 0, 0), new Vector3Int(2, 0, 0), new Vector3Int(1, 3, 0) })
                map.SetTile(cell, tile);
            try
            {
                var all = await Call(typeof(TilemapTools), "GetTiles", new JObject { ["gameObjectPath"] = PathOf(map.gameObject) });
                AssertSuccess(all);
                var body = ParseJson(all);
                Assert.AreEqual(3, body["totalCount"]?.Value<int>(), body.ToString());
                var cells = body["cells"].Select(c => (c["x"].Value<int>(), c["y"].Value<int>())).ToList();
                CollectionAssert.AreEqual(new[] { (0, 0), (2, 0), (1, 3) }, cells, "cells not listed row by row from the bottom");

                var part = ParseJson(await Call(typeof(TilemapTools), "GetTiles", new JObject
                {
                    ["gameObjectPath"] = PathOf(map.gameObject), ["xMin"] = 0, ["yMin"] = 0, ["xMax"] = 2, ["yMax"] = 1, ["limit"] = 1,
                }));
                Assert.AreEqual(2, part["totalCount"]?.Value<int>(), part.ToString());
                Assert.AreEqual(true, part["truncated"]?.Value<bool>(), part.ToString());
                AssertError(await Call(typeof(TilemapTools), "GetTiles", new JObject { ["gameObjectPath"] = PathOf(map.gameObject), ["xMin"] = 0 }), "InvalidArgument");
            }
            finally { Object.DestroyImmediate(tile); }
        }

        [Test]
        public async Task GrassIsAddedToATerrain_AndPaintedByRules()
        {
            var folder = EnsureScratchFolder(Fixture);
            var data = new TerrainData { heightmapResolution = 33, size = new Vector3(32, 10, 32) };
            data.SetDetailResolution(32, 8);
            AssetDatabase.CreateAsset(data, folder + "/ProbeTerrain.asset");
            var terrainGo = Terrain.CreateTerrainGameObject(data);
            terrainGo.transform.SetParent(_root.transform);
            var texPath = folder + "/Grass.png";
            System.IO.File.WriteAllBytes(System.IO.Path.GetFullPath(texPath), new Texture2D(4, 4).EncodeToPNG());
            AssetDatabase.ImportAsset(texPath, ImportAssetOptions.ForceSynchronousImport);

            var added = await Call(typeof(TerrainTools), "AddDetail", new JObject { ["gameObjectPath"] = PathOf(terrainGo), ["grassTexturePath"] = texPath });
            AssertSuccess(added);
            Assert.AreEqual(1, data.detailPrototypes.Length);
            AssertError(await Call(typeof(TerrainTools), "AddDetail", new JObject { ["gameObjectPath"] = PathOf(terrainGo) }), "InvalidArgument");

            AssertSuccess(await Call(typeof(TerrainTools), "PaintDetailsByRules", new JObject { ["gameObjectPath"] = PathOf(terrainGo), ["detailIndex"] = 0, ["density"] = 5 }));
            var layer = data.GetDetailLayer(0, 0, data.detailResolution, data.detailResolution, 0);
            Assert.AreEqual(5, layer[3, 7], "the flat terrain was not painted");
            AssertError(await Call(typeof(TerrainTools), "PaintDetailsByRules", new JObject { ["gameObjectPath"] = PathOf(terrainGo), ["detailIndex"] = 1 }), "InvalidArgument");
        }
    }
}
