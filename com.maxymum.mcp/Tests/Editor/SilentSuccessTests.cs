// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Reflection;
using Maxymum.Mcp.Tools;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using ShaderPropertyFlags = UnityEngine.Rendering.ShaderPropertyFlags;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Tools must not report success while doing nothing, or fail with an error naming the wrong
    /// cause. Each test asserts the state afterwards, not just the result kind.
    /// </summary>
    [TestFixture]
    public class SilentSuccessTests : ToolTestBase
    {
        // component_remove

        [Test]
        public void RemovingAComponentAnotherOneRequiresIsRefusedAndNamesTheDependent()
        {
            var go = Spawn("Required", _root.transform);
            go.AddComponent<Rigidbody>();
            go.AddComponent<ConstantForce>(); // [RequireComponent(typeof(Rigidbody))]

            var result = Normalize(ComponentTools.Remove(PathOf(go), "Rigidbody"));

            AssertError(result, "Conflict");
            StringAssert.Contains("ConstantForce", result.Content[0].Text);
            Assert.IsNotNull(go.GetComponent<Rigidbody>(), "the Rigidbody must still be there");
        }

        [Test]
        public void RemovingTheDependentFirstThenTheRequiredOneSucceeds()
        {
            var go = Spawn("Ordered", _root.transform);
            go.AddComponent<Rigidbody>();
            go.AddComponent<ConstantForce>();

            AssertSuccess(ComponentTools.Remove(PathOf(go), "ConstantForce"));
            AssertSuccess(ComponentTools.Remove(PathOf(go), "Rigidbody"));
            Assert.IsNull(go.GetComponent<Rigidbody>());
        }

        // component_add

        [Test]
        public void AddingASecondRigidbodySaysOneIsAlreadyThere()
        {
            var go = Spawn("OneBody", _root.transform);
            go.AddComponent<Rigidbody>();

            // Unity logs its own refusal, which this test ignores.
            LogAssert.ignoreFailingMessages = true;
            try
            {
                var result = Normalize(ComponentTools.Add(PathOf(go), "Rigidbody"));
                AssertError(result, "Conflict");
                StringAssert.Contains("already has a Rigidbody", result.Content[0].Text);
                StringAssert.DoesNotContain("RequireComponent", result.Content[0].Text,
                    "the message must not blame [RequireComponent] for this");
            }
            finally
            {
                LogAssert.ignoreFailingMessages = false;
            }
            Assert.AreEqual(1, go.GetComponents<Rigidbody>().Length);
        }

        // material_set_color and material_set_float

        static Material NewMaterial(string shaderName)
        {
            var shader = Shader.Find(shaderName);
            if (shader == null) Assert.Ignore($"Shader '{shaderName}' is not available in this project");
            return new Material(shader);
        }

        [Test]
        public void SetFloatOnAPropertyTheShaderDoesNotHaveIsRefused()
        {
            var mat = NewMaterial("Standard");
            try
            {
                var result = Normalize(MaterialTools.SetFloat(mat, "_NoSuchProperty", 0.5f));
                AssertError(result, "NotFound");
                Assert.IsFalse(mat.HasProperty("_NoSuchProperty"));
                // The refusal lists properties that exist.
                StringAssert.Contains("_Metallic", result.Content[0].Text);
                StringAssert.Contains("Nothing was changed", result.Content[0].Text);
            }
            finally { UnityEngine.Object.DestroyImmediate(mat); }
        }

        [Test]
        public void SetColorOnAPropertyTheShaderDoesNotHaveIsRefused()
        {
            var mat = NewMaterial("Standard");
            try { AssertError(MaterialTools.SetColor(mat, "_NoSuchColor", 1f, 0f, 0f), "NotFound"); }
            finally { UnityEngine.Object.DestroyImmediate(mat); }
        }

        [Test]
        public void SetColorOnAFloatPropertyIsRefused()
        {
            var mat = NewMaterial("Standard");
            try { AssertError(MaterialTools.SetColor(mat, "_Metallic", 1f, 0f, 0f), "InvalidArgument"); }
            finally { UnityEngine.Object.DestroyImmediate(mat); }
        }

        [Test]
        public void OnTheBuiltInStandardShaderColorAndGlossinessAreRealProperties()
        {
            var mat = NewMaterial("Standard");
            try
            {
                AssertSuccess(MaterialTools.SetColor(mat, "_Color", 1f, 0f, 0f));
                AssertSuccess(MaterialTools.SetFloat(mat, "_Glossiness", 0.25f));
                Assert.AreEqual(0.25f, mat.GetFloat("_Glossiness"), 0.0001f);
            }
            finally { UnityEngine.Object.DestroyImmediate(mat); }
        }

        [Test]
        public void OnUrpLitTheHiddenLegacyAliasesAreRefusedLikeAMissingPropertyWithTheRealName()
        {
            var mat = NewMaterial("Universal Render Pipeline/Lit");
            try
            {
                var color = Normalize(MaterialTools.SetColor(mat, "_Color", 1f, 0f, 0f));
                AssertError(color, "NotFound");
                StringAssert.Contains("Use '_BaseColor'", color.Content[0].Text);

                var gloss = Normalize(MaterialTools.SetFloat(mat, "_Glossiness", 0.5f));
                AssertError(gloss, "NotFound");
                StringAssert.Contains("Use '_Smoothness'", gloss.Content[0].Text);

                var mainTex = Normalize(MaterialTools.SetTexture(mat, "_MainTex", null));
                AssertError(mainTex, "NotFound");
                StringAssert.Contains("Use '_BaseMap'", mainTex.Content[0].Text);

                AssertSuccess(MaterialTools.SetColor(mat, "_BaseColor", 1f, 0f, 0f));
                Assert.AreEqual(1f, mat.GetColor("_BaseColor").r, 0.0001f);
                AssertSuccess(MaterialTools.SetFloat(mat, "_Smoothness", 0.5f));
            }
            finally { UnityEngine.Object.DestroyImmediate(mat); }
        }

        // HDRP is not installed here, so its Lit and Unlit property layout is passed as data.
        // _MainTex and _Color are hidden copies HDRP refills from the main colour and texture for lightmap baking.
        // A write to either changes nothing on screen.
        static (string, ShaderPropertyFlags)[] HdrpLitProperties() => new[]
        {
            ("_BaseColor", ShaderPropertyFlags.MainColor),
            ("_BaseColorMap", ShaderPropertyFlags.MainTexture),
            ("_Smoothness", ShaderPropertyFlags.None),
            ("_MainTex", ShaderPropertyFlags.HideInInspector),
            ("_Color", ShaderPropertyFlags.HideInInspector),
        };

        static (string, ShaderPropertyFlags)[] HdrpUnlitProperties() => new[]
        {
            ("_UnlitColor", ShaderPropertyFlags.MainColor),
            ("_UnlitColorMap", ShaderPropertyFlags.MainTexture),
            ("_MainTex", ShaderPropertyFlags.HideInInspector),
            ("_Color", ShaderPropertyFlags.HideInInspector),
        };

        [Test]
        public void OnAnHdrpLitLayoutTheHiddenMainTexIsRefusedInFavourOfTheColorMap()
        {
            Assert.IsTrue(MaterialTools.IsHiddenLegacyAlias("_MainTex", HdrpLitProperties(), out var map),
                "HDRP Lit samples _BaseColorMap and overwrites _MainTex from it");
            Assert.AreEqual("_BaseColorMap", map);

            Assert.IsTrue(MaterialTools.IsHiddenLegacyAlias("_Color", HdrpLitProperties(), out var color));
            Assert.AreEqual("_BaseColor", color);

            // HDRP has no _Glossiness, yet the lookup still names _Smoothness.
            Assert.IsFalse(MaterialTools.IsHiddenLegacyAlias("_Glossiness", HdrpLitProperties(), out var gloss));
            Assert.AreEqual("_Smoothness", gloss);
        }

        [Test]
        public void OnAnHdrpUnlitLayoutTheHiddenColorAndMainTexAreRefusedInFavourOfTheUnlitOnes()
        {
            Assert.IsTrue(MaterialTools.IsHiddenLegacyAlias("_Color", HdrpUnlitProperties(), out var color),
                "HDRP Unlit renders _UnlitColor and has no _BaseColor");
            Assert.AreEqual("_UnlitColor", color);

            Assert.IsTrue(MaterialTools.IsHiddenLegacyAlias("_MainTex", HdrpUnlitProperties(), out var map),
                "HDRP Unlit samples _UnlitColorMap and has no _BaseMap");
            Assert.AreEqual("_UnlitColorMap", map);
        }

        [Test]
        public void AVisibleColorIsARealPropertyEvenWhenTheShaderMarksAnotherOneMain()
        {
            var properties = new[]
            {
                ("_Color", ShaderPropertyFlags.None),
                ("_TintColor", ShaderPropertyFlags.MainColor),
            };
            Assert.IsFalse(MaterialTools.IsHiddenLegacyAlias("_Color", properties, out _),
                "only a HIDDEN _Color is a legacy copy; a visible one is what the shader renders with");
        }

        // Unknown and renamed parameters

        [Test]
        public async System.Threading.Tasks.Task ARetiredParameterNameIsRefusedAndNamesItsReplacement()
        {
            // prefab_create takes path, and savePath is its retired name.
            var go = Spawn("PrefabSource", _root.transform);
            var result = await InvokeAsync(typeof(PrefabTools).GetMethod(nameof(PrefabTools.Create)),
                new { gameObjectPath = PathOf(go), savePath = "Assets/__never_written__.prefab" });
            AssertError(result, "InvalidArgument");
            StringAssert.Contains("savePath (renamed to 'path')", result.Content[0].Text);
            StringAssert.Contains("Nothing was run", result.Content[0].Text);
            Assert.IsNull(UnityEditor.AssetDatabase.LoadMainAssetAtPath("Assets/__never_written__.prefab"));
        }

        [Test]
        public void ParameterSuggestionsAreOfferedOnlyWhenOneNameIsClearlyMeant()
        {
            var valid = new System.Collections.Generic.List<string> { "gameObjectPath", "componentType", "index" };
            Assert.AreEqual("componentType", Maxymum.Mcp.Editor.Unity.UnityToolRegistration.SuggestParameter("componentTyp", valid, out var r1));
            Assert.IsFalse(r1);
            Assert.AreEqual("gameObjectPath", Maxymum.Mcp.Editor.Unity.UnityToolRegistration.SuggestParameter("GameObjectPath", valid, out _));
            Assert.IsNull(Maxymum.Mcp.Editor.Unity.UnityToolRegistration.SuggestParameter("color", valid, out _));
            // A retired name only maps to its replacement when this tool actually takes it.
            Assert.IsNull(Maxymum.Mcp.Editor.Unity.UnityToolRegistration.SuggestParameter("assetPath", valid, out _));
            Assert.AreEqual("path", Maxymum.Mcp.Editor.Unity.UnityToolRegistration.SuggestParameter("assetPath", new[] { "path", "name" }, out var r2));
            Assert.IsTrue(r2);
        }

        // runtime_get_member

        class ThrowingGetter
        {
            public int Broken => throw new InvalidOperationException("the real reason");
        }

        [Test]
        public void AGetterThatThrowsSurfacesItsOwnExceptionNotTheReflectionWrapper()
        {
            var ex = Assert.Throws<InvalidOperationException>(() =>
                RuntimeTools.WalkMemberPath(new ThrowingGetter(), "Broken", out _, out _, out _));
            Assert.AreEqual("the real reason", ex.Message);
        }

        [Test]
        public void Control_WithoutTheUnwrapTheReflectionWrapperIsWhatArrives()
        {
            var prop = typeof(ThrowingGetter).GetProperty("Broken");
            Assert.Throws<TargetInvocationException>(() => prop.GetValue(new ThrowingGetter()));
            Assert.Throws<InvalidOperationException>(() =>
                RuntimeTools.Unwrapped(() => prop.GetValue(new ThrowingGetter())));
        }
    }
}
