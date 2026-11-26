// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.IO;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class TerrainToolsTests : ToolTestBase
    {
        const string FixtureFolder = "TerrainToolsTests";
        string _scratchFolder;
        string _texturePath;
        string _prefabPath;

        // CreateTerrainGameObject puts terrains at the scene root, outside _root, so TearDown destroys them from this list.
        readonly List<GameObject> _createdTerrains = new List<GameObject>();
        int _terrainSeq;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            _scratchFolder = EnsureScratchFolder(FixtureFolder);

            // A tiny solid PNG for TerrainLayer.diffuseTexture.
            _texturePath = _scratchFolder + "/diffuse.png";
            var tex = new Texture2D(4, 4);
            var pixels = new Color32[16];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = new Color32(0, 200, 0, 255);
            tex.SetPixels32(pixels);
            tex.Apply();
            File.WriteAllBytes(_texturePath, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(_texturePath, ImportAssetOptions.ForceSynchronousImport);

            _prefabPath = _scratchFolder + "/Tree.prefab";
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            PrefabUtility.SaveAsPrefabAsset(cube, _prefabPath);
            Object.DestroyImmediate(cube);
        }

        [OneTimeTearDown]
        public void OneTimeTearDown() => DeleteScratchFolder(FixtureFolder);

        [TearDown]
        public override void TearDown()
        {
            foreach (var go in _createdTerrains)
                if (go != null) Object.DestroyImmediate(go);
            _createdTerrains.Clear();
            base.TearDown();
        }

        string DataPath() => _scratchFolder + "/Terrain_" + (_terrainSeq++) + ".asset";

        Texture2D Diffuse() => AssetDatabase.LoadAssetAtPath<Texture2D>(_texturePath);

        // A small default heightmap keeps the sweeps cheap.
        Terrain MakeTerrain(float width = 100f, float length = 100f, float height = 50f, int resolution = 65)
        {
            var dataPath = DataPath();
            // A unique name keeps the lookup off a sibling terrain in the same scene.
            var name = "TestTerrain_" + _terrainSeq;
            var info = ParseJson(TerrainTools.Create(dataPath, width, length, height, resolution, name));
            var go = FindRoot(info["path"].Value<string>());
            Assert.IsNotNull(go, "created terrain GameObject not found at returned path");
            _createdTerrains.Add(go);
            var terrain = go.GetComponent<Terrain>();
            Assert.IsNotNull(terrain, "created GameObject has no Terrain component");
            return terrain;
        }

        // Terrains sit at the scene root, so GameObject.Find resolves their one segment path.
        static GameObject FindRoot(string path) => GameObject.Find(path);

        // create

        [Test]
        public void Create_ValidResolution_CreatesTerrainWithData()
        {
            var dataPath = DataPath();
            var info = ParseJson(TerrainTools.Create(dataPath, 200f, 300f, 80f, 65, "MyTerrain"));

            Assert.AreEqual(65, info["heightmapResolution"].Value<int>());
            Assert.AreEqual(200f, info["size"]["x"].Value<float>(), 0.001f);
            Assert.AreEqual(80f, info["size"]["y"].Value<float>(), 0.001f);
            Assert.AreEqual(300f, info["size"]["z"].Value<float>(), 0.001f);

            var go = FindRoot(info["path"].Value<string>());
            _createdTerrains.Add(go);
            Assert.IsNotNull(go);
            Assert.IsNotNull(go.GetComponent<Terrain>());

            var data = AssetDatabase.LoadAssetAtPath<TerrainData>(dataPath);
            Assert.IsNotNull(data, "TerrainData asset not persisted at path");
            Assert.AreEqual(65, data.heightmapResolution);
        }

        [Test]
        public void Create_BadResolution_ReturnsInvalidArgument()
        {
            AssertError(TerrainTools.Create(DataPath(), 100f, 100f, 50f, 500, "BadRes"), "InvalidArgument");
        }

        [Test]
        public void Create_ExistingPath_ReturnsConflict()
        {
            var dataPath = DataPath();
            var first = ParseJson(TerrainTools.Create(dataPath, 100f, 100f, 50f, 65, "First"));
            _createdTerrains.Add(FindRoot(first["path"].Value<string>()));

            AssertError(TerrainTools.Create(dataPath, 100f, 100f, 50f, 65, "Second"), "Conflict");
        }

        // set_heights

        [Test]
        public void SetHeights_Noise_ProducesVariedHeights()
        {
            var terrain = MakeTerrain();
            var info = ParseJson(TerrainTools.SetHeights(terrain, "Noise",
                amplitude01: 0.5f, noiseScale: 30f, octaves: 4, seed: 1));

            var min = info["minHeight01"].Value<float>();
            var max = info["maxHeight01"].Value<float>();
            Assert.Greater(max, 0f, "noise should raise some height above 0");
            Assert.Less(min, max, "noise should produce varied heights");
        }

        [Test]
        public void SetHeights_Flat_SamplesToLevel()
        {
            var terrain = MakeTerrain(height: 50f);
            AssertSuccess(TerrainTools.SetHeights(terrain, "Flat", flatHeight01: 0.5f));

            var sample = ParseJson(TerrainTools.SampleHeight(terrain, 50f, 50f));
            Assert.AreEqual(0.5f, sample["height01"].Value<float>(), 0.02f);
            Assert.AreEqual(25f, sample["height"].Value<float>(), 1f);
        }

        [Test]
        public void SetHeights_UnknownMode_ReturnsInvalidArgument()
        {
            var terrain = MakeTerrain();
            AssertError(TerrainTools.SetHeights(terrain, "Crater"), "InvalidArgument");
        }

        // add_layer and paint

        [Test]
        public void AddLayer_AppendsLayer()
        {
            var terrain = MakeTerrain();
            var layerPath = _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + ".terrainlayer";
            var info = ParseJson(TerrainTools.AddLayer(terrain, Diffuse(), layerPath));

            Assert.AreEqual(0, info["layerIndex"].Value<int>());
            Assert.AreEqual(1, info["layerCount"].Value<int>());
            Assert.AreEqual(1, terrain.terrainData.terrainLayers.Length);
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<TerrainLayer>(layerPath));
        }

        [Test]
        public void PaintByRules_FillRule_CoversFullLayer()
        {
            var terrain = MakeTerrain();
            var layerPath = _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + ".terrainlayer";
            AssertSuccess(TerrainTools.AddLayer(terrain, Diffuse(), layerPath));

            // A rule covering every height and slope fills layer 0 everywhere.
            var rules = new JArray
            {
                new JObject
                {
                    ["layerIndex"] = 0,
                    ["minHeight01"] = 0f,
                    ["maxHeight01"] = 1f,
                    ["minSlopeDegrees"] = 0f,
                    ["maxSlopeDegrees"] = 90f,
                    ["weight"] = 1f
                }
            };
            AssertSuccess(TerrainTools.PaintByRules(terrain, rules));

            var data = terrain.terrainData;
            var res = data.alphamapResolution;
            var maps = data.GetAlphamaps(0, 0, res, res);
            Assert.AreEqual(1f, maps[0, 0, 0], 0.001f);
            Assert.AreEqual(1f, maps[res / 2, res / 2, 0], 0.001f);
        }

        [Test]
        public void PaintByRules_NoLayers_ReturnsConflict()
        {
            var terrain = MakeTerrain();
            var rules = new JArray { new JObject { ["layerIndex"] = 0 } };
            AssertError(TerrainTools.PaintByRules(terrain, rules), "Conflict");
        }

        [Test]
        public void PaintByRules_BadLayerIndex_ReturnsInvalidArgument()
        {
            var terrain = MakeTerrain();
            var layerPath = _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + ".terrainlayer";
            AssertSuccess(TerrainTools.AddLayer(terrain, Diffuse(), layerPath));

            // Only layer 0 exists.
            var rules = new JArray { new JObject { ["layerIndex"] = 5 } };
            AssertError(TerrainTools.PaintByRules(terrain, rules), "InvalidArgument");
        }

        [Test]
        public void ScatterTrees_PlacesWithinCount()
        {
            var terrain = MakeTerrain();
            // Flat ground has zero slope, so maxSlope rejects nothing.
            AssertSuccess(TerrainTools.SetHeights(terrain, "Flat", flatHeight01: 0.3f));

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_prefabPath);
            var info = ParseJson(TerrainTools.ScatterTrees(terrain, prefab,
                count: 20, seed: 7, minHeight01: 0f, maxHeight01: 1f, maxSlopeDegrees: 90f));

            var planted = info["planted"].Value<int>();
            Assert.Greater(planted, 0, "expected at least one tree planted on flat terrain");
            Assert.LessOrEqual(planted, 20);
            Assert.AreEqual(0, info["prototypeIndex"].Value<int>());
            Assert.AreEqual(planted, terrain.terrainData.treeInstanceCount);
        }

        // sample and info

        [Test]
        public void SampleHeight_OnFlatTerrain_ReturnsHalfMaxHeight()
        {
            var terrain = MakeTerrain(width: 100f, length: 100f, height: 60f);
            AssertSuccess(TerrainTools.SetHeights(terrain, "Flat", flatHeight01: 0.5f));

            var sample = ParseJson(TerrainTools.SampleHeight(terrain, 50f, 50f));
            Assert.AreEqual(30f, sample["height"].Value<float>(), 1f); // 60 * 0.5
            Assert.IsNotNull(sample["steepnessDegrees"]);
        }

        [Test]
        public void GetInfo_ReturnsShape()
        {
            var terrain = MakeTerrain();
            var layerPath = _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + ".terrainlayer";
            AssertSuccess(TerrainTools.AddLayer(terrain, Diffuse(), layerPath));

            var info = ParseJson(TerrainTools.GetInfo(terrain));
            Assert.IsNotNull(info["terrainDataPath"]);
            Assert.IsNotNull(info["size"]);
            Assert.IsNotNull(info["heightmapResolution"]);
            Assert.IsNotNull(info["alphamapResolution"]);
            Assert.AreEqual(1, info["layerCount"].Value<int>());
            Assert.AreEqual(1, ((JArray)info["layers"]).Count);
            Assert.IsNotNull(info["treePrototypeCount"]);
            Assert.IsNotNull(info["treeInstanceCount"]);
        }
    }
}
