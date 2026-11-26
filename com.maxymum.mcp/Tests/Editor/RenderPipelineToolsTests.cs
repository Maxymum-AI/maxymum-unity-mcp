// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Maxymum.Mcp.Editor.Tests
{
    // The test project may use Built in, URP or HDRP. Read tools succeed everywhere, write tools return Conflict off URP, and URP round trips restore the pipeline asset.
    [TestFixture]
    public class RenderPipelineToolsTests : ToolTestBase
    {
        static RenderPipelineAsset DefaultPipeline => GraphicsSettings.defaultRenderPipeline;

        static bool DefaultIsUrp =>
            DefaultPipeline != null && DefaultPipeline.GetType().Name == "UniversalRenderPipelineAsset";

        [Test]
        public void GetInfo_AlwaysSucceeds_ReportsBuiltInOrPipelineType()
        {
            var info = ParseJson(RenderPipelineTools.GetInfo());

            var def = (JObject)info["defaultPipeline"];
            Assert.IsNotNull(def);
            var pipeline = def["pipeline"]?.Value<string>();
            Assert.IsFalse(string.IsNullOrEmpty(pipeline), "defaultPipeline.pipeline must be reported");

            if (pipeline == "BuiltIn")
            {
                Assert.IsNull(DefaultPipeline, "BuiltIn report must match GraphicsSettings");
            }
            else
            {
                Assert.IsNotNull(DefaultPipeline);
                Assert.IsNotNull(def["assetPath"]?.Value<string>());
                Assert.IsNotNull(def["typeName"]?.Value<string>());
            }

            Assert.IsNotNull(info["activeForCurrentQuality"]);
            Assert.IsNotNull(((JObject)info["activeForCurrentQuality"])["pipeline"]);
        }

        [Test]
        public void GetInfo_PerQualityLevel_CoversAllLevels()
        {
            var info = ParseJson(RenderPipelineTools.GetInfo());

            var perQuality = (JArray)info["perQualityLevel"];
            Assert.IsNotNull(perQuality);
            Assert.AreEqual(QualitySettings.names.Length, perQuality.Count);
            for (int i = 0; i < perQuality.Count; i++)
            {
                Assert.AreEqual(i, perQuality[i]["index"].Value<int>());
                Assert.IsNotNull(perQuality[i]["name"]);
            }
        }

        [Test]
        public void GetInfo_OnUrp_ReportsScalarSettings()
        {
            if (!DefaultIsUrp) Assert.Ignore("default pipeline is not URP in this project");

            var info = ParseJson(RenderPipelineTools.GetInfo());
            var settings = (JObject)info["defaultPipeline"]["settings"];
            Assert.IsNotNull(settings, "URP report must include a settings object");
            // renderScale is a public URP property since 7.x.
            Assert.IsNotNull(settings["renderScale"], "expected at least renderScale to resolve");
        }

        [Test]
        public void Set_NothingPassed_ReturnsInvalidArgument()
        {
            AssertError(RenderPipelineTools.Set(), "InvalidArgument");
        }

        [Test]
        public void Set_InvalidMsaa_ReturnsInvalidArgument_EvenWithoutUrp()
        {
            // Argument validation must come before pipeline-target resolution.
            AssertError(RenderPipelineTools.Set(msaaSampleCount: 3), "InvalidArgument");
        }

        [Test]
        public void Set_InvalidCascadeCount_ReturnsInvalidArgument()
        {
            AssertError(RenderPipelineTools.Set(shadowCascadeCount: 5), "InvalidArgument");
        }

        [Test]
        public void Set_RenderScale_RoundTripsOnUrp_OrConflictsElsewhere()
        {
            if (!DefaultIsUrp)
            {
                AssertError(RenderPipelineTools.Set(renderScale: 1.0f), "Conflict");
                return;
            }

            // The pipeline asset is global, so always restore it.
            var prop = DefaultPipeline.GetType().GetProperty("renderScale");
            Assert.IsNotNull(prop, "URP asset must expose renderScale");
            var original = (float)prop.GetValue(DefaultPipeline);
            var target = original > 1.4f ? 0.5f : 1.5f; // guaranteed different from original
            try
            {
                var info = ParseJson(RenderPipelineTools.Set(renderScale: target));

                Assert.Contains("renderScale", info["applied"].ToObject<string[]>());
                Assert.AreEqual(target, (float)prop.GetValue(DefaultPipeline), 0.0001f);
            }
            finally
            {
                prop.SetValue(DefaultPipeline, original);
                EditorUtility.SetDirty(DefaultPipeline);
                AssetDatabase.SaveAssets();
            }
        }

        [Test]
        public void Set_SupportsHDR_RoundTripsOnUrp()
        {
            if (!DefaultIsUrp) Assert.Ignore("default pipeline is not URP in this project");

            var prop = DefaultPipeline.GetType().GetProperty("supportsHDR");
            Assert.IsNotNull(prop, "URP asset must expose supportsHDR");
            var original = (bool)prop.GetValue(DefaultPipeline);
            try
            {
                var info = ParseJson(RenderPipelineTools.Set(supportsHDR: !original));

                Assert.Contains("supportsHDR", info["applied"].ToObject<string[]>());
                Assert.AreEqual(!original, (bool)prop.GetValue(DefaultPipeline));
            }
            finally
            {
                prop.SetValue(DefaultPipeline, original);
                EditorUtility.SetDirty(DefaultPipeline);
                AssetDatabase.SaveAssets();
            }
        }

        [Test]
        public void ListRendererFeatures_OnUrpSucceeds_OtherwiseConflicts()
        {
            if (!DefaultIsUrp)
            {
                AssertError(RenderPipelineTools.ListRendererFeatures(), "Conflict");
                return;
            }

            var info = ParseJson(RenderPipelineTools.ListRendererFeatures());
            Assert.IsNotNull(info["renderers"]);
            Assert.AreEqual(((JArray)info["renderers"]).Count, info["rendererCount"].Value<int>());
        }
    }
}
