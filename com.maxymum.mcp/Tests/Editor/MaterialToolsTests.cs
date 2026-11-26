// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class MaterialToolsTests : ToolTestBase
    {
        const string FixtureFolder = "MaterialToolsTests";
        string _scratchFolder;
        string _matPath;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            _scratchFolder = EnsureScratchFolder(FixtureFolder);
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            DeleteScratchFolder(FixtureFolder);
        }

        [SetUp]
        public override void SetUp()
        {
            base.SetUp();
            _matPath = _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + ".mat";
        }

        Material LoadMat() => AssetDatabase.LoadAssetAtPath<Material>(_matPath);

        [Test]
        public void Create_StandardShader_PersistsMaterialAsset()
        {
            AssertSuccess(MaterialTools.Create(_matPath, "Standard"));
            Assert.IsNotNull(LoadMat(), "expected material asset at " + _matPath);
        }

        [Test]
        public void Create_UnknownShader_ReturnsNotFound()
        {
            AssertError(MaterialTools.Create(_matPath, "Definitely/Not/A/Real/Shader/xyz"), "NotFound");
        }

        // material_set_properties

        Material CreateStandardMat()
        {
            AssertSuccess(MaterialTools.Create(_matPath, "Standard"));
            return LoadMat();
        }

        [Test]
        public void SetProperties_AppliesFloatAndColorTogether()
        {
            var mat = CreateStandardMat();
            var result = ParseJson(MaterialTools.SetProperties(mat, new JObject
            {
                ["_Metallic"] = 0.75f,
                ["_Color"] = "#FF0000",
            }));

            Assert.AreEqual(2, ((JArray)result["applied"]).Count);
            Assert.AreEqual(0, ((JArray)result["skipped"]).Count);
            Assert.AreEqual(0.75f, mat.GetFloat("_Metallic"), 0.001f);
            Assert.AreEqual(Color.red, mat.GetColor("_Color"));
        }

        [Test]
        public void SetProperties_ColorAsArray_Applies()
        {
            var mat = CreateStandardMat();
            AssertSuccess(MaterialTools.SetProperties(mat, new JObject
            {
                ["_Color"] = new JArray(0f, 1f, 0f, 1f),
            }));
            Assert.AreEqual(Color.green, mat.GetColor("_Color"));
        }

        // The call fails only when nothing applied.
        [Test]
        public void SetProperties_UnknownProperty_SkippedNotFatal()
        {
            var mat = CreateStandardMat();
            var result = ParseJson(MaterialTools.SetProperties(mat, new JObject
            {
                ["_Metallic"] = 0.5f,
                ["_NotARealProp"] = 1f,
            }));
            Assert.AreEqual(1, ((JArray)result["applied"]).Count);
            Assert.AreEqual(1, ((JArray)result["skipped"]).Count);
        }

        [Test]
        public void SetProperties_NothingApplied_ReturnsInvalidArgument()
        {
            var mat = CreateStandardMat();
            AssertError(MaterialTools.SetProperties(mat, new JObject
            {
                ["_NotARealProp"] = 1f,
            }), "InvalidArgument");
        }

        [Test]
        public void SetProperties_EmptyValues_ReturnsInvalidArgument()
        {
            var mat = CreateStandardMat();
            AssertError(MaterialTools.SetProperties(mat, new JObject()), "InvalidArgument");
        }

        [Test]
        public void SetProperties_DoubleApply_IsIdempotent()
        {
            var mat = CreateStandardMat();
            var values = new JObject { ["_Metallic"] = 0.3f };
            AssertSuccess(MaterialTools.SetProperties(mat, values));
            AssertSuccess(MaterialTools.SetProperties(mat, values));
            Assert.AreEqual(0.3f, mat.GetFloat("_Metallic"), 0.001f);
        }

        [Test]
        public void Create_AlreadyExists_ReturnsConflictWithExplicitMessage()
        {
            AssertSuccess(MaterialTools.Create(_matPath, "Standard"));

            var result = MaterialTools.Create(_matPath, "Standard");
            AssertError(result, "Conflict");
            var body = JObject.Parse(Normalize(result).Content[0].Text);
            StringAssert.Contains("already exists", body["message"].Value<string>());
            StringAssert.Contains(_matPath, body["message"].Value<string>(),
                "The error message should name the conflicting path so the AI can react.");
        }

        [Test]
        public async Task GetInfo_MissingMaterial_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(MaterialTools).GetMethod(nameof(MaterialTools.GetInfo)),
                new { materialPath = "Assets/no_such_material.mat" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void GetInfo_OnExistingMaterial_ReturnsShaderName()
        {
            AssertSuccess(MaterialTools.Create(_matPath, "Standard"));

            var info = ParseJson(MaterialTools.GetInfo(LoadMat()));
            Assert.AreEqual("Standard", info["shader"].Value<string>());
        }

        [Test]
        public void SetColor_AppliesColorToMaterial()
        {
            AssertSuccess(MaterialTools.Create(_matPath, "Standard"));
            AssertSuccess(MaterialTools.SetColor(LoadMat(), "_Color", 1f, 0f, 0f));

            var c = LoadMat().GetColor("_Color");
            Assert.AreEqual(1f, c.r, 0.0001f);
        }

        [Test]
        public async Task SetColor_MissingMaterial_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(MaterialTools).GetMethod(nameof(MaterialTools.SetColor)),
                new { materialPath = "Assets/no_such_material.mat", propertyName = "_Color", r = 1f, g = 0f, b = 0f });
            AssertError(result, "NotFound");
        }

        [Test]
        public void SetFloat_AppliesValue()
        {
            AssertSuccess(MaterialTools.Create(_matPath, "Standard"));
            AssertSuccess(MaterialTools.SetFloat(LoadMat(), "_Metallic", 0.7f));
            Assert.AreEqual(0.7f, LoadMat().GetFloat("_Metallic"), 0.0001f);
        }

        [Test]
        public async Task SetTexture_MissingTexture_ReturnsNotFound()
        {
            AssertSuccess(MaterialTools.Create(_matPath, "Standard"));
            var result = await InvokeAsync(
                typeof(MaterialTools).GetMethod(nameof(MaterialTools.SetTexture)),
                new { materialPath = _matPath, propertyName = "_MainTex", texturePath = "Assets/no_such_texture.png" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void SetShader_ChangesShader()
        {
            AssertSuccess(MaterialTools.Create(_matPath, "Standard"));
            AssertSuccess(MaterialTools.SetShader(LoadMat(), "Unlit/Color"));
            Assert.AreEqual("Unlit/Color", LoadMat().shader.name);
        }

        [Test]
        public void SetShader_UnknownShader_ReturnsNotFound()
        {
            AssertSuccess(MaterialTools.Create(_matPath, "Standard"));
            AssertError(
                MaterialTools.SetShader(LoadMat(), "Definitely/Not/Real/xyz"),
                "NotFound");
        }

        [Test]
        public void Assign_OnRenderer_AppliesMaterial()
        {
            AssertSuccess(MaterialTools.Create(_matPath, "Standard"));
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.SetParent(_root.transform, worldPositionStays: false);

            AssertSuccess(MaterialTools.Assign(cube.GetComponent<MeshRenderer>(), LoadMat()));

            Assert.AreEqual(LoadMat(), cube.GetComponent<MeshRenderer>().sharedMaterial);
        }

        [Test]
        public async Task Assign_MissingGameObject_ReturnsNotFound()
        {
            AssertSuccess(MaterialTools.Create(_matPath, "Standard"));
            var result = await InvokeAsync(
                typeof(MaterialTools).GetMethod(nameof(MaterialTools.Assign)),
                new { gameObjectPath = "nope", materialPath = _matPath });
            AssertError(result, "NotFound");
        }

        [Test]
        public async Task Assign_NoRenderer_ReturnsNotFound()
        {
            AssertSuccess(MaterialTools.Create(_matPath, "Standard"));
            var go = Spawn("noRenderer", _root.transform);
            var result = await InvokeAsync(
                typeof(MaterialTools).GetMethod(nameof(MaterialTools.Assign)),
                new { gameObjectPath = PathOf(go), materialPath = _matPath });
            AssertError(result, "NotFound");
        }

        [Test]
        public void GetAssigned_OnCube_ListsOneMaterial()
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.SetParent(_root.transform, worldPositionStays: false);

            var arr = ParseJsonArray(MaterialTools.GetAssigned(cube.GetComponent<MeshRenderer>()));
            Assert.GreaterOrEqual(arr.Count, 1);
        }

        [Test]
        public async Task GetAssigned_NoRenderer_ReturnsNotFound()
        {
            var go = Spawn("noRenderer", _root.transform);
            var result = await InvokeAsync(
                typeof(MaterialTools).GetMethod(nameof(MaterialTools.GetAssigned)),
                new { gameObjectPath = PathOf(go) });
            AssertError(result, "NotFound");
        }

        [Test]
        public void ListShaders_ReturnsArrayWithStandard()
        {
            var arr = ParseJsonArray(MaterialTools.ListShaders("Standard"));
            Assert.GreaterOrEqual(arr.Count, 1);
        }

        [Test]
        public void SetKeyword_OnMaterial_TogglesKeyword()
        {
            AssertSuccess(MaterialTools.Create(_matPath, "Standard"));
            AssertSuccess(MaterialTools.SetKeyword(LoadMat(), "_NORMALMAP", true));

            bool found = false;
            foreach (var kw in LoadMat().shaderKeywords)
                if (kw == "_NORMALMAP") { found = true; break; }
            Assert.IsTrue(found);
        }

        // Dispatcher round trip

        [Test]
        public async Task GetInfo_ViaDispatcher_WithMaterialPath_ReturnsShaderName()
        {
            AssertSuccess(MaterialTools.Create(_matPath, "Standard"));

            var result = await InvokeAsync(
                typeof(MaterialTools).GetMethod(nameof(MaterialTools.GetInfo)),
                new { materialPath = _matPath });

            var info = ParseJson(result);
            Assert.AreEqual("Standard", info["shader"].Value<string>());
        }

        [Test]
        public async Task SetColor_ViaDispatcher_WithMaterialPath_AppliesColor()
        {
            AssertSuccess(MaterialTools.Create(_matPath, "Standard"));

            var result = await InvokeAsync(
                typeof(MaterialTools).GetMethod(nameof(MaterialTools.SetColor)),
                new { materialPath = _matPath, propertyName = "_Color", r = 1f, g = 0f, b = 0f });

            AssertSuccess(result);
            var c = LoadMat().GetColor("_Color");
            Assert.AreEqual(1f, c.r, 0.0001f);
        }

        [Test]
        public async Task SetFloat_ViaDispatcher_WithMaterialPath_AppliesValue()
        {
            AssertSuccess(MaterialTools.Create(_matPath, "Standard"));

            var result = await InvokeAsync(
                typeof(MaterialTools).GetMethod(nameof(MaterialTools.SetFloat)),
                new { materialPath = _matPath, propertyName = "_Metallic", value = 0.7f });

            AssertSuccess(result);
            Assert.AreEqual(0.7f, LoadMat().GetFloat("_Metallic"), 0.0001f);
        }

        [Test]
        public async Task SetTexture_ViaDispatcher_WithMaterialAndTexturePaths_AppliesTexture()
        {
            AssertSuccess(MaterialTools.Create(_matPath, "Standard"));

            var texPath = _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + ".png";
            var tex = new Texture2D(4, 4);
            var pixels = new Color32[16];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = new Color32(255, 0, 0, 255);
            tex.SetPixels32(pixels);
            tex.Apply();
            File.WriteAllBytes(texPath, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(texPath, ImportAssetOptions.ForceSynchronousImport);

            var result = await InvokeAsync(
                typeof(MaterialTools).GetMethod(nameof(MaterialTools.SetTexture)),
                new { materialPath = _matPath, propertyName = "_MainTex", texturePath = texPath });

            AssertSuccess(result);
            Assert.IsNotNull(LoadMat().GetTexture("_MainTex"));
        }

        [Test]
        public async Task SetShader_ViaDispatcher_WithMaterialPath_ChangesShader()
        {
            AssertSuccess(MaterialTools.Create(_matPath, "Standard"));

            var result = await InvokeAsync(
                typeof(MaterialTools).GetMethod(nameof(MaterialTools.SetShader)),
                new { materialPath = _matPath, shaderName = "Unlit/Color" });

            AssertSuccess(result);
            Assert.AreEqual("Unlit/Color", LoadMat().shader.name);
        }

        [Test]
        public async Task Assign_ViaDispatcher_WithRendererAndMaterialPaths_AppliesMaterial()
        {
            AssertSuccess(MaterialTools.Create(_matPath, "Standard"));
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.SetParent(_root.transform, worldPositionStays: false);

            var result = await InvokeAsync(
                typeof(MaterialTools).GetMethod(nameof(MaterialTools.Assign)),
                new { gameObjectPath = PathOf(cube), materialPath = _matPath });

            AssertSuccess(result);
            Assert.AreEqual(LoadMat(), cube.GetComponent<MeshRenderer>().sharedMaterial);
        }

        [Test]
        public async Task GetAssigned_ViaDispatcher_WithRendererPath_ListsOneMaterial()
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.SetParent(_root.transform, worldPositionStays: false);

            var result = await InvokeAsync(
                typeof(MaterialTools).GetMethod(nameof(MaterialTools.GetAssigned)),
                new { gameObjectPath = PathOf(cube) });

            var arr = ParseJsonArray(result);
            Assert.GreaterOrEqual(arr.Count, 1);
        }

        [Test]
        public async Task SetKeyword_ViaDispatcher_WithMaterialPath_TogglesKeyword()
        {
            AssertSuccess(MaterialTools.Create(_matPath, "Standard"));

            var result = await InvokeAsync(
                typeof(MaterialTools).GetMethod(nameof(MaterialTools.SetKeyword)),
                new { materialPath = _matPath, keyword = "_NORMALMAP", enabled = true });

            AssertSuccess(result);
            bool found = false;
            foreach (var kw in LoadMat().shaderKeywords)
                if (kw == "_NORMALMAP") { found = true; break; }
            Assert.IsTrue(found);
        }
    }
}
