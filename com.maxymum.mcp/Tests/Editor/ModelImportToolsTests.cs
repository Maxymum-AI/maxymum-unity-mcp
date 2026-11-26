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
    public class ModelImportToolsTests : ToolTestBase
    {
        const string FixtureFolder = "ModelImportToolsTests";
        string _scratchFolder;
        string _objPath;        // shared cube for importer-settings tests
        string _extractObjPath; // dedicated cube for material extraction (extraction mutates it)
        string _pngPath;        // non-model asset for NotFound coverage

        // Unit cube with face normals, so the importer does not warn about missing normals on every reimport. It references a material so the importer embeds one.
        const string CubeObj = @"mtllib cube.mtl
o Cube
v -0.5 -0.5 -0.5
v -0.5 -0.5 0.5
v -0.5 0.5 -0.5
v -0.5 0.5 0.5
v 0.5 -0.5 -0.5
v 0.5 -0.5 0.5
v 0.5 0.5 -0.5
v 0.5 0.5 0.5
vn -1 0 0
vn 1 0 0
vn 0 -1 0
vn 0 1 0
vn 0 0 -1
vn 0 0 1
usemtl TestMat
f 1//5 3//5 7//5
f 1//5 7//5 5//5
f 2//6 6//6 8//6
f 2//6 8//6 4//6
f 1//3 5//3 6//3
f 1//3 6//3 2//3
f 3//4 4//4 8//4
f 3//4 8//4 7//4
f 1//1 2//1 4//1
f 1//1 4//1 3//1
f 5//2 7//2 8//2
f 5//2 8//2 6//2
";

        const string CubeMtl = @"newmtl TestMat
Kd 1 0 0
";

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            _scratchFolder = EnsureScratchFolder(FixtureFolder);
            _objPath = _scratchFolder + "/cube.obj";
            _extractObjPath = _scratchFolder + "/cube_extract.obj";
            _pngPath = _scratchFolder + "/not_a_model.png";

            File.WriteAllText(Path.Combine(_scratchFolder, "cube.mtl").Replace('\\', '/'), CubeMtl);
            File.WriteAllText(_objPath, CubeObj);
            File.WriteAllText(_extractObjPath, CubeObj);

            var tex = new Texture2D(2, 2);
            File.WriteAllBytes(_pngPath, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);

            AssetDatabase.ImportAsset(_scratchFolder + "/cube.mtl", ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.ImportAsset(_objPath, ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.ImportAsset(_extractObjPath, ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.ImportAsset(_pngPath, ImportAssetOptions.ForceSynchronousImport);
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            DeleteScratchFolder(FixtureFolder);
        }

        [Test]
        public void Premise_ObjImportsWithModelImporter()
        {
            Assert.IsInstanceOf<ModelImporter>(AssetImporter.GetAtPath(_objPath),
                ".obj fixture must be handled by ModelImporter");
        }

        // model_set_import_settings

        [Test]
        public void SetImportSettings_RoundTrip()
        {
            AssertSuccess(ModelImportTools.SetImportSettings(_objPath,
                globalScale: 2.5f, isReadable: true, animationType: "Generic", meshCompression: "Medium"));

            var importer = (ModelImporter)AssetImporter.GetAtPath(_objPath);
            Assert.AreEqual(2.5f, importer.globalScale, 0.0001f);
            Assert.IsTrue(importer.isReadable);
            Assert.AreEqual(ModelImporterAnimationType.Generic, importer.animationType);
            Assert.AreEqual(ModelImporterMeshCompression.Medium, importer.meshCompression);
        }

        [Test]
        public void SetImportSettings_HumanoidAlias_MapsToHuman()
        {
            // A boneless cube cannot build a humanoid avatar and Unity logs about it. Only the alias mapping is under test.
            var previousIgnore = UnityEngine.TestTools.LogAssert.ignoreFailingMessages;
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            try
            {
                AssertSuccess(ModelImportTools.SetImportSettings(_objPath, animationType: "Humanoid"));
                var importer = (ModelImporter)AssetImporter.GetAtPath(_objPath);
                Assert.AreEqual(ModelImporterAnimationType.Human, importer.animationType);

                // Restore Generic so no humanoid rig is left behind.
                AssertSuccess(ModelImportTools.SetImportSettings(_objPath, animationType: "Generic"));
            }
            finally
            {
                UnityEngine.TestTools.LogAssert.ignoreFailingMessages = previousIgnore;
            }
        }

        [Test]
        public void SetImportSettings_InvalidEnum_ReturnsInvalidArgument()
        {
            AssertError(ModelImportTools.SetImportSettings(_objPath, meshCompression: "Ultra"),
                "InvalidArgument");
        }

        [Test]
        public void SetImportSettings_NonModelAsset_SaysItIsNotAModel()
        {
            // An asset that exists but is not a model is a wrong argument, not a missing one.
            AssertError(ModelImportTools.SetImportSettings(_pngPath, globalScale: 1f), "InvalidArgument");
        }

        // model_extract_materials

        [Test]
        public void ExtractMaterials_ImportStandard_ExtractsMatAssets()
        {
            AssertSuccess(ModelImportTools.SetImportSettings(_extractObjPath,
                materialImportMode: "ImportStandard"));

            var json = ParseJson(ModelImportTools.ExtractMaterials(_extractObjPath));
            Assert.GreaterOrEqual(json["count"].Value<int>(), 1,
                "the obj declares usemtl TestMat, so at least one embedded material must extract");
            var firstPath = json["extracted"][0].Value<string>();
            StringAssert.EndsWith(".mat", firstPath);
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<Material>(firstPath),
                "extracted .mat must exist as a standalone asset");
        }

        [Test]
        public void ExtractMaterials_MaterialModeNone_ReturnsConflict()
        {
            AssertSuccess(ModelImportTools.SetImportSettings(_objPath, materialImportMode: "None"));
            AssertError(ModelImportTools.ExtractMaterials(_objPath), "Conflict");
        }

        [Test]
        public void ExtractMaterials_NonModelAsset_SaysItIsNotAModel()
        {
            AssertError(ModelImportTools.ExtractMaterials(_pngPath), "InvalidArgument");
        }

        // model_set_clip_animations

        [Test]
        public void SetClipAnimations_ObjWithoutTakes_ReturnsConflict()
        {
            var clips = new JArray
            {
                new JObject { ["name"] = "Idle", ["takeName"] = "Take 001" }
            };
            AssertError(ModelImportTools.SetClipAnimations(_objPath, clips), "Conflict");
        }

        // lodgroup_get_lods and lodgroup_set_lods

        (LODGroup lodGroup, GameObject cubeA, GameObject cubeB) CreateLodRig()
        {
            var parent = Spawn("LodParent", _root.transform);
            var lodGroup = parent.AddComponent<LODGroup>();
            var cubeA = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cubeA.name = "LodA";
            cubeA.transform.SetParent(parent.transform, false);
            var cubeB = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cubeB.name = "LodB";
            cubeB.transform.SetParent(parent.transform, false);
            return (lodGroup, cubeA, cubeB);
        }

        [Test]
        public void SetLods_TwoLevels_RoundTrip()
        {
            var (lodGroup, cubeA, cubeB) = CreateLodRig();
            var lods = new JArray
            {
                new JObject { ["screenRelativeHeight"] = 0.6f, ["rendererPaths"] = new JArray(PathOf(cubeA)) },
                new JObject { ["screenRelativeHeight"] = 0.2f, ["rendererPaths"] = new JArray(PathOf(cubeB)) }
            };

            var setJson = ParseJson(ModelImportTools.SetLods(lodGroup, lods));
            Assert.AreEqual(2, setJson["lodCount"].Value<int>());

            var getJson = ParseJson(ModelImportTools.GetLods(lodGroup));
            var levels = (JArray)getJson["levels"];
            Assert.AreEqual(2, levels.Count);
            Assert.AreEqual(0.6f, levels[0]["screenRelativeTransitionHeight"].Value<float>(), 0.0001f);
            Assert.AreEqual(0.2f, levels[1]["screenRelativeTransitionHeight"].Value<float>(), 0.0001f);
            Assert.AreEqual(PathOf(cubeA), levels[0]["renderers"][0].Value<string>());
            Assert.AreEqual(PathOf(cubeB), levels[1]["renderers"][0].Value<string>());
        }

        [Test]
        public void SetLods_NonDescendingHeights_ReturnsInvalidArgument()
        {
            var (lodGroup, cubeA, cubeB) = CreateLodRig();
            var lods = new JArray
            {
                new JObject { ["screenRelativeHeight"] = 0.2f, ["rendererPaths"] = new JArray(PathOf(cubeA)) },
                new JObject { ["screenRelativeHeight"] = 0.6f, ["rendererPaths"] = new JArray(PathOf(cubeB)) }
            };
            AssertError(ModelImportTools.SetLods(lodGroup, lods), "InvalidArgument");
        }

        [Test]
        public void SetLods_MissingRendererPath_ReturnsNotFound()
        {
            var (lodGroup, _, _) = CreateLodRig();
            var lods = new JArray
            {
                new JObject { ["screenRelativeHeight"] = 0.5f, ["rendererPaths"] = new JArray("nope/missing") }
            };
            AssertError(ModelImportTools.SetLods(lodGroup, lods), "NotFound");
        }
    }
}
