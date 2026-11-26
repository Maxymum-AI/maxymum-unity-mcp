// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    // SerializedPropertyHelpers is internal, so these tests reach it through ScriptableObjectTools.SetProperty. Each test gets a fresh asset so Undo and SerializedProperty state do not leak.
    [TestFixture]
    public class SerializedPropertyHelpersTests : ToolTestBase
    {
        const string FixtureFolder = "SerializedPropertyHelpersTests";
        string _scratchFolder;
        string _soPath;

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
            _soPath = _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + ".asset";
            AssertSuccess(ScriptableObjectTools.Create("McpTestScriptableObject", _soPath));
        }

        McpTestScriptableObject Load() => AssetDatabase.LoadAssetAtPath<McpTestScriptableObject>(_soPath);
        ScriptableObject LoadSo() => AssetDatabase.LoadAssetAtPath<ScriptableObject>(_soPath);

        void AssertErrorMessageContains(object result, string expectedSubstring)
        {
            var r = Normalize(result);
            Assert.IsTrue(r.IsError, "expected error, got success: " + r.Content[0].Text);
            var body = JObject.Parse(r.Content[0].Text);
            var msg = body["message"]?.Value<string>() ?? "";
            Assert.IsTrue(msg.Contains(expectedSubstring),
                $"expected message to contain '{expectedSubstring}', got: {msg}");
        }

        // Primitives

        [Test]
        public void Integer_AppliesIntValue()
        {
            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "intField", JToken.FromObject(42)));
            Assert.AreEqual(42, Load().intField);
        }

        [Test]
        public void Boolean_AppliesBoolValue()
        {
            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "boolField", JToken.FromObject(true)));
            Assert.IsTrue(Load().boolField);
        }

        [Test]
        public void Float_AppliesFloatValue()
        {
            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "floatField", JToken.FromObject(1.5f)));
            Assert.AreEqual(1.5f, Load().floatField, 0.0001f);
        }

        [Test]
        public void String_AppliesStringValue()
        {
            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "stringField", JToken.FromObject("hello")));
            Assert.AreEqual("hello", Load().stringField);
        }

        [Test]
        public void String_NullCoercesToEmpty()
        {
            // Unity can read an empty string field back as null, so either passes.
            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "stringField", JValue.CreateNull()));
            Assert.IsTrue(string.IsNullOrEmpty(Load().stringField));
        }

        [Test]
        public void LayerMask_AppliesIntValue()
        {
            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "layerField", JToken.FromObject(5)));
            Assert.AreEqual(5, Load().layerField.value);
        }

        // Color

        [Test]
        public void Color_FromObject_AppliesColor()
        {
            var color = new JObject { ["r"] = 1f, ["g"] = 0f, ["b"] = 0f, ["a"] = 1f };
            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "colorField", color));

            var c = Load().colorField;
            Assert.AreEqual(1f, c.r, 0.0001f);
            Assert.AreEqual(0f, c.g, 0.0001f);
            Assert.AreEqual(0f, c.b, 0.0001f);
            Assert.AreEqual(1f, c.a, 0.0001f);
        }

        [Test]
        public void Color_BadShape_ReturnsExpectedError()
        {
            var bad = new JArray(1, 0, 0, 1);
            AssertErrorMessageContains(
                ScriptableObjectTools.SetProperty(LoadSo(), "colorField", bad),
                "Color expects");
        }

        // Enum

        [Test]
        public void Enum_ByDisplayName_AppliesValue()
        {
            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "enumField", JToken.FromObject("Beta")));
            Assert.AreEqual(McpTestEnum.Beta, Load().enumField);
        }

        [Test]
        public void Enum_ByRawNameCaseInsensitive_AppliesValue()
        {
            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "enumField", JToken.FromObject("beta")));
            Assert.AreEqual(McpTestEnum.Beta, Load().enumField);
        }

        [Test]
        public void Enum_ByInt_AppliesValue()
        {
            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "enumField", JToken.FromObject(2)));
            Assert.AreEqual(McpTestEnum.Gamma, Load().enumField);
        }

        [Test]
        public void Enum_UnknownName_ReturnsExpectedError()
        {
            AssertErrorMessageContains(
                ScriptableObjectTools.SetProperty(LoadSo(), "enumField", JToken.FromObject("Zeta")),
                "Enum value 'Zeta' not found");
        }

        // Vectors and Quaternion

        [Test]
        public void Vector2_FromObject_AppliesValue()
        {
            var v = new JObject { ["x"] = 1f, ["y"] = 2f };
            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "v2Field", v));
            Assert.AreEqual(new Vector2(1, 2), Load().v2Field);
        }

        [Test]
        public void Vector2_BadShape_ReturnsExpectedError()
        {
            AssertErrorMessageContains(
                ScriptableObjectTools.SetProperty(LoadSo(), "v2Field", JToken.FromObject("oops")),
                "Vector2 expects");
        }

        [Test]
        public void Vector3_FromObject_AppliesValue()
        {
            var v = new JObject { ["x"] = 1f, ["y"] = 2f, ["z"] = 3f };
            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "v3Field", v));
            Assert.AreEqual(new Vector3(1, 2, 3), Load().v3Field);
        }

        [Test]
        public void Vector4_FromObject_AppliesValue()
        {
            var v = new JObject { ["x"] = 1f, ["y"] = 2f, ["z"] = 3f, ["w"] = 4f };
            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "v4Field", v));
            Assert.AreEqual(new Vector4(1, 2, 3, 4), Load().v4Field);
        }

        [Test]
        public void Quaternion_FromObject_AppliesValue()
        {
            var q = new JObject { ["x"] = 0f, ["y"] = 0f, ["z"] = 0f, ["w"] = 1f };
            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "qField", q));
            var loaded = Load().qField;
            Assert.AreEqual(0f, loaded.x, 0.0001f);
            Assert.AreEqual(0f, loaded.y, 0.0001f);
            Assert.AreEqual(0f, loaded.z, 0.0001f);
            Assert.AreEqual(1f, loaded.w, 0.0001f);
        }

        // ObjectReference

        Material CreateScratchMaterial(string fileName)
        {
            var matPath = _scratchFolder + "/" + fileName;
            AssertSuccess(MaterialTools.Create(matPath, "Standard"));
            return AssetDatabase.LoadAssetAtPath<Material>(matPath);
        }

        [Test]
        public void ObjectReference_FromAssetPath_AppliesReference()
        {
            var mat = CreateScratchMaterial("ref_happy.mat");
            var matPath = AssetDatabase.GetAssetPath(mat);

            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "objRefField", JToken.FromObject(matPath)));

            Assert.AreEqual(mat, Load().objRefField);
        }

        [Test]
        public void ObjectReference_FromNull_ClearsReference()
        {
            var mat = CreateScratchMaterial("ref_clear.mat");
            AssertSuccess(ScriptableObjectTools.SetProperty(
                LoadSo(), "objRefField", JToken.FromObject(AssetDatabase.GetAssetPath(mat))));
            Assert.IsNotNull(Load().objRefField);

            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "objRefField", JValue.CreateNull()));
            Assert.IsNull(Load().objRefField);
        }

        [Test]
        public void ObjectReference_FromEmptyString_ClearsReference()
        {
            var mat = CreateScratchMaterial("ref_clear_empty.mat");
            AssertSuccess(ScriptableObjectTools.SetProperty(
                LoadSo(), "objRefField", JToken.FromObject(AssetDatabase.GetAssetPath(mat))));
            Assert.IsNotNull(Load().objRefField);

            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "objRefField", JToken.FromObject("")));
            Assert.IsNull(Load().objRefField);
        }

        [Test]
        public void ObjectReference_MissingAsset_ReturnsExpectedError()
        {
            AssertErrorMessageContains(
                ScriptableObjectTools.SetProperty(
                    LoadSo(), "objRefField", JToken.FromObject("Assets/__no_such_asset_xyz__.mat")),
                "not found at 'Assets/__no_such_asset_xyz__.mat'");
        }

        // Generic array

        [Test]
        public void Array_FromJArray_AppliesElements()
        {
            var arr = new JArray(1, 2, 3);
            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "intArrayField", arr));

            var values = Load().intArrayField;
            Assert.AreEqual(3, values.Length);
            Assert.AreEqual(1, values[0]);
            Assert.AreEqual(2, values[1]);
            Assert.AreEqual(3, values[2]);
        }

        [Test]
        public void Array_BadShape_ReturnsExpectedError()
        {
            AssertErrorMessageContains(
                ScriptableObjectTools.SetProperty(LoadSo(), "intArrayField", new JObject()),
                "Array expects");
        }

        [Test]
        public void Array_ElementError_ForwardsIndex()
        {
            // A JObject cannot become an int, so element 0 fails.
            var arr = new JArray(new JObject());
            AssertErrorMessageContains(
                ScriptableObjectTools.SetProperty(LoadSo(), "intArrayField", arr),
                "element [0]:");
        }

        // Nested structs

        [Test]
        public void StructArray_FromJArray_AppliesElementFields()
        {
            var arr = new JArray
            {
                new JObject { ["enemy"] = "Sapper", ["count"] = 3 },
                new JObject { ["enemy"] = "Sniper", ["count"] = 1 },
            };
            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "structArrayField", arr));

            var values = Load().structArrayField;
            Assert.AreEqual(2, values.Length);
            Assert.AreEqual("Sapper", values[0].enemy);
            Assert.AreEqual(3, values[0].count);
            Assert.AreEqual("Sniper", values[1].enemy);
            Assert.AreEqual(1, values[1].count);
        }

        [Test]
        public void StructArray_NestedArrayInsideElement_Applies()
        {
            // Each struct holds its own array, so the converter recurses twice.
            var arr = new JArray
            {
                new JObject
                {
                    ["entries"] = new JArray
                    {
                        new JObject { ["enemy"] = "Sapper", ["count"] = 5 },
                        new JObject { ["enemy"] = "Sniper", ["count"] = 2 },
                    },
                },
            };
            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "nestedArrayField", arr));

            var waves = Load().nestedArrayField;
            Assert.AreEqual(1, waves.Length);
            Assert.AreEqual(2, waves[0].entries.Length);
            Assert.AreEqual("Sapper", waves[0].entries[0].enemy);
            Assert.AreEqual(5, waves[0].entries[0].count);
            Assert.AreEqual(2, waves[0].entries[1].count);
        }

        [Test]
        public void StructArray_ShrinksToJsonLength()
        {
            var three = new JArray
            {
                new JObject { ["enemy"] = "a", ["count"] = 1 },
                new JObject { ["enemy"] = "b", ["count"] = 2 },
                new JObject { ["enemy"] = "c", ["count"] = 3 },
            };
            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "structArrayField", three));
            Assert.AreEqual(3, Load().structArrayField.Length);

            var one = new JArray { new JObject { ["enemy"] = "only", ["count"] = 9 } };
            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "structArrayField", one));

            var values = Load().structArrayField;
            Assert.AreEqual(1, values.Length);
            Assert.AreEqual("only", values[0].enemy);
        }

        [Test]
        public void StructArray_UnknownElementField_NamesTheField()
        {
            var arr = new JArray { new JObject { ["notAField"] = 1 } };
            AssertErrorMessageContains(
                ScriptableObjectTools.SetProperty(LoadSo(), "structArrayField", arr),
                "notAField");
        }

        [Test]
        public void StructArray_ElementNotAnObject_ReturnsExpectedError()
        {
            var arr = new JArray { 5 };
            AssertErrorMessageContains(
                ScriptableObjectTools.SetProperty(LoadSo(), "structArrayField", arr),
                "nested serialized object");
        }

        [Test]
        public void ArraySize_SetDirectly_Resizes()
        {
            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "intArrayField", new JArray(1, 2, 3)));
            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "intArrayField.Array.size", 5));
            Assert.AreEqual(5, Load().intArrayField.Length);
        }

        // Gradient and AnimationCurve

        [Test]
        public void AnimationCurve_FromObject_AppliesCurve()
        {
            var spec = new JObject
            {
                ["keys"] = new JArray
                {
                    new JObject { ["time"] = 0f, ["value"] = 0f },
                    new JObject { ["time"] = 1f, ["value"] = 10f, ["inTangent"] = 0f, ["outTangent"] = 0f }
                },
                ["postWrapMode"] = "Loop"
            };
            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "curveField", spec));

            var c = Load().curveField;
            Assert.AreEqual(2, c.length);
            // Evaluate(1f) wraps to 0 under a looping postWrapMode, so the keys are read directly.
            Assert.AreEqual(0f, c.keys[0].value, 0.001f);
            Assert.AreEqual(10f, c.keys[1].value, 0.001f);
            Assert.AreEqual(WrapMode.Loop, c.postWrapMode);
        }

        [Test]
        public void AnimationCurve_BadShape_ReturnsExpectedError()
        {
            AssertErrorMessageContains(
                ScriptableObjectTools.SetProperty(LoadSo(), "curveField", JToken.FromObject("anything")),
                "AnimationCurve expects");
        }

        [Test]
        public void Gradient_FromObject_AppliesGradient()
        {
            var spec = new JObject
            {
                ["colorKeys"] = new JArray
                {
                    new JObject { ["color"] = new JArray { 1f, 0f, 0f }, ["time"] = 0f },
                    new JObject { ["color"] = new JArray { 0f, 0f, 1f }, ["time"] = 1f }
                },
                ["alphaKeys"] = new JArray
                {
                    new JObject { ["alpha"] = 1f, ["time"] = 0f },
                    new JObject { ["alpha"] = 0f, ["time"] = 1f }
                },
                ["mode"] = "Blend"
            };
            AssertSuccess(ScriptableObjectTools.SetProperty(LoadSo(), "gradientField", spec));

            var g = Load().gradientField;
            Assert.AreEqual(2, g.colorKeys.Length);
            Assert.AreEqual(2, g.alphaKeys.Length);
            var c0 = g.Evaluate(0f);
            Assert.AreEqual(1f, c0.r, 0.02f);
            Assert.AreEqual(0f, c0.b, 0.02f);
        }

        [Test]
        public void Gradient_BadShape_ReturnsExpectedError()
        {
            AssertErrorMessageContains(
                ScriptableObjectTools.SetProperty(LoadSo(), "gradientField", JToken.FromObject("anything")),
                "Gradient expects");
        }

        [Test]
        public void Unsupported_Bounds_ReturnsNotSupportedError()
        {
            // Bounds has its own SerializedPropertyType that the setter doesn't handle.
            AssertErrorMessageContains(
                ScriptableObjectTools.SetProperty(LoadSo(), "boundsField", JToken.FromObject("anything")),
                "is not supported yet");
        }
    }
}
