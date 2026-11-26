// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class LightingToolsTests : ToolTestBase
    {
        Color _savedAmbient;
        bool _savedFog;
        FogMode _savedFogMode;
        Color _savedFogColor;
        float _savedFogDensity;
        float _savedFogStart;
        float _savedFogEnd;
        UnityEngine.Rendering.AmbientMode _savedAmbientMode;
        Color _savedAmbientSky;
        Color _savedAmbientEquator;
        Color _savedAmbientGround;
        float _savedAmbientIntensity;
        float _savedReflectionIntensity;
        Material _savedSkybox;

        [SetUp]
        public override void SetUp()
        {
            base.SetUp();
            // RenderSettings is global project state, so save everything the tests touch.
            _savedAmbient = RenderSettings.ambientLight;
            _savedFog = RenderSettings.fog;
            _savedFogMode = RenderSettings.fogMode;
            _savedFogColor = RenderSettings.fogColor;
            _savedFogDensity = RenderSettings.fogDensity;
            _savedFogStart = RenderSettings.fogStartDistance;
            _savedFogEnd = RenderSettings.fogEndDistance;
            _savedAmbientMode = RenderSettings.ambientMode;
            _savedAmbientSky = RenderSettings.ambientSkyColor;
            _savedAmbientEquator = RenderSettings.ambientEquatorColor;
            _savedAmbientGround = RenderSettings.ambientGroundColor;
            _savedAmbientIntensity = RenderSettings.ambientIntensity;
            _savedReflectionIntensity = RenderSettings.reflectionIntensity;
            _savedSkybox = RenderSettings.skybox;
        }

        [TearDown]
        public override void TearDown()
        {
            RenderSettings.ambientLight = _savedAmbient;
            RenderSettings.fog = _savedFog;
            RenderSettings.fogMode = _savedFogMode;
            RenderSettings.fogColor = _savedFogColor;
            RenderSettings.fogDensity = _savedFogDensity;
            RenderSettings.fogStartDistance = _savedFogStart;
            RenderSettings.fogEndDistance = _savedFogEnd;
            RenderSettings.ambientMode = _savedAmbientMode;
            RenderSettings.ambientSkyColor = _savedAmbientSky;
            RenderSettings.ambientEquatorColor = _savedAmbientEquator;
            RenderSettings.ambientGroundColor = _savedAmbientGround;
            RenderSettings.ambientIntensity = _savedAmbientIntensity;
            RenderSettings.reflectionIntensity = _savedReflectionIntensity;
            RenderSettings.skybox = _savedSkybox;
            base.TearDown();
        }

        GameObject FindCreatedLight(string name)
        {
            return GameObject.Find(name);
        }

        [Test]
        public void Create_Directional_AddsLightComponent()
        {
            var info = ParseJson(LightingTools.Create("Directional", "__testLight__"));
            Assert.AreEqual("__testLight__", info["name"].Value<string>());

            var go = FindCreatedLight("__testLight__");
            Assert.IsNotNull(go);
            Assert.IsNotNull(go.GetComponent<Light>());
            Object.DestroyImmediate(go);
        }

        [Test]
        public void Create_BadType_ReturnsInvalidArgument()
        {
            AssertError(LightingTools.Create("MoonLight"), "InvalidArgument");
        }

        [Test]
        public void GetInfo_LightObject_ReturnsLightProperties()
        {
            var go = Spawn("light", _root.transform);
            var light = go.AddComponent<Light>();
            light.intensity = 2f;
            light.range = 5f;

            var info = ParseJson(LightingTools.GetInfo(light));
            Assert.AreEqual(2f, info["intensity"].Value<float>(), 0.001f);
            Assert.AreEqual(5f, info["range"].Value<float>(), 0.001f);
        }

        [Test]
        public async Task GetInfo_MissingGameObject_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(LightingTools).GetMethod(nameof(LightingTools.GetInfo)),
                new { gameObjectPath = "nope" });
            AssertError(result, "NotFound");
        }

        [Test]
        public async Task GetInfo_NoLightComponent_ReturnsNotFound()
        {
            var go = Spawn("noLight", _root.transform);
            var result = await InvokeAsync(
                typeof(LightingTools).GetMethod(nameof(LightingTools.GetInfo)),
                new { gameObjectPath = PathOf(go) });
            AssertError(result, "NotFound");
        }

        [Test]
        public void SetColor_AppliesColor()
        {
            var go = Spawn("light", _root.transform);
            var light = go.AddComponent<Light>();

            AssertSuccess(LightingTools.SetColor(light, 1f, 0f, 0f));
            Assert.AreEqual(1f, light.color.r, 0.0001f);
            Assert.AreEqual(0f, light.color.g, 0.0001f);
        }

        [Test]
        public void SetIntensity_AppliesIntensity()
        {
            var go = Spawn("light", _root.transform);
            var light = go.AddComponent<Light>();

            AssertSuccess(LightingTools.SetIntensity(light, 3.5f));
            Assert.AreEqual(3.5f, light.intensity, 0.0001f);
        }

        [Test]
        public void SetRange_AppliesRange()
        {
            var go = Spawn("light", _root.transform);
            var light = go.AddComponent<Light>();
            light.type = LightType.Point;

            AssertSuccess(LightingTools.SetRange(light, 12f));
            Assert.AreEqual(12f, light.range, 0.0001f);
        }

        [Test]
        public void GetEnvironment_ReturnsExpectedKeys()
        {
            var info = ParseJson(LightingTools.GetEnvironment());
            Assert.IsNotNull(info["ambientMode"]);
            Assert.IsNotNull(info["ambientColor"]);
            Assert.IsNotNull(info["fogEnabled"]);
        }

        [Test]
        public void SetAmbient_AppliesColor()
        {
            AssertSuccess(LightingTools.SetAmbient(0.5f, 0.5f, 0.5f));
            Assert.AreEqual(0.5f, RenderSettings.ambientLight.r, 0.0001f);
        }

        // Bake status

        [Test]
        public void GetBakeStatus_ReturnsExpectedKeys()
        {
            var info = ParseJson(LightingTools.GetBakeStatus());
            Assert.IsNotNull(info["isRunning"]);
            Assert.IsNotNull(info["lightmapCount"]);
            // lastBakeCompletedUtc and secondsSinceCompleted stay null until a bake completes this session.
            Assert.IsFalse(info["isRunning"].Value<bool>(), "no bake should be running during tests");
        }

        [Test]
        public void CancelBake_WhenIdle_ReturnsConflict()
        {
            AssertError(LightingTools.CancelBake(), "Conflict");
        }

        // SetEnvironment

        [Test]
        public void SetEnvironment_FogFields_ApplyToRenderSettings()
        {
            var result = LightingTools.SetEnvironment(
                fogEnabled: true,
                fogMode: "Exponential",
                fogColor: new Color(0.25f, 0.5f, 0.75f, 1f),
                fogDensity: 0.05f);

            AssertSuccess(result);
            Assert.IsTrue(RenderSettings.fog);
            Assert.AreEqual(FogMode.Exponential, RenderSettings.fogMode);
            Assert.AreEqual(0.25f, RenderSettings.fogColor.r, 0.0001f);
            Assert.AreEqual(0.05f, RenderSettings.fogDensity, 0.0001f);

            var info = ParseJson(result);
            Assert.IsTrue(info["fogEnabled"].Value<bool>());
        }

        [Test]
        public void SetEnvironment_TrilightColors_Apply()
        {
            AssertSuccess(LightingTools.SetEnvironment(
                ambientMode: "Trilight",
                ambientSkyColor: new Color(1f, 0f, 0f, 1f),
                ambientEquatorColor: new Color(0f, 1f, 0f, 1f),
                ambientGroundColor: new Color(0f, 0f, 1f, 1f)));

            Assert.AreEqual(UnityEngine.Rendering.AmbientMode.Trilight, RenderSettings.ambientMode);
            Assert.AreEqual(1f, RenderSettings.ambientSkyColor.r, 0.0001f);
            Assert.AreEqual(1f, RenderSettings.ambientEquatorColor.g, 0.0001f);
            Assert.AreEqual(1f, RenderSettings.ambientGroundColor.b, 0.0001f);
        }

        [Test]
        public void SetEnvironment_PartialUpdate_LeavesOtherFieldsUntouched()
        {
            var fogBefore = RenderSettings.fog;
            var densityBefore = RenderSettings.fogDensity;

            AssertSuccess(LightingTools.SetEnvironment(ambientIntensity: 1.5f));

            Assert.AreEqual(1.5f, RenderSettings.ambientIntensity, 0.0001f);
            Assert.AreEqual(fogBefore, RenderSettings.fog);
            Assert.AreEqual(densityBefore, RenderSettings.fogDensity, 0.0001f);
        }

        [Test]
        public void SetEnvironment_InvalidFogMode_ReturnsInvalidArgument()
        {
            AssertError(LightingTools.SetEnvironment(fogMode: "Thick"), "InvalidArgument");
        }

        [Test]
        public void SetEnvironment_InvalidAmbientMode_ReturnsInvalidArgument()
        {
            AssertError(LightingTools.SetEnvironment(ambientMode: "Quadlight"), "InvalidArgument");
        }

        [Test]
        public void SetEnvironment_NothingPassed_ReturnsInvalidArgument()
        {
            AssertError(LightingTools.SetEnvironment(), "InvalidArgument");
        }

        // Probes and settings

        [Test]
        public void AddLightProbeGroup_PlacesProbesInGrid()
        {
            var info = ParseJson(LightingTools.AddLightProbeGroup(
                centerX: 0, centerY: 0, centerZ: 0,
                sizeX: 4, sizeY: 4, sizeZ: 4,
                probesPerAxis: 3,
                name: "TestProbes"));

            Assert.AreEqual(27, info["probeCount"].Value<int>()); // 3^3
            var go = GameObject.Find("TestProbes");
            Assert.IsNotNull(go);
            var group = go.GetComponent<LightProbeGroup>();
            Assert.IsNotNull(group);
            Assert.AreEqual(27, group.probePositions.Length);
            Object.DestroyImmediate(go);
        }

        [Test]
        public void AddReflectionProbe_BadMode_ReturnsInvalidArgument()
        {
            AssertError(
                LightingTools.AddReflectionProbe(0, 0, 0, mode: "NotAMode"),
                "InvalidArgument");
        }

        [Test]
        public void AddReflectionProbe_HappyPath_CreatesProbe()
        {
            var info = ParseJson(LightingTools.AddReflectionProbe(
                centerX: 0, centerY: 0, centerZ: 0,
                mode: "Baked",
                name: "TestRefl"));

            Assert.AreEqual("Baked", info["mode"].Value<string>());
            var go = GameObject.Find("TestRefl");
            Assert.IsNotNull(go);
            Assert.IsNotNull(go.GetComponent<ReflectionProbe>());
            Object.DestroyImmediate(go);
        }

        [Test]
        public void GetSettings_ReturnsExpectedShape()
        {
            // Succeeds with or without a LightingSettings asset.
            AssertSuccess(LightingTools.GetSettings());
        }

        // SetSettings

        // Lightmapping.lightingSettings throws when no asset is assigned, so null means unassigned.
        static LightingSettings TryGetAssignedSettings()
        {
            try { return Lightmapping.lightingSettings; }
            catch (System.Exception) { return null; }
        }

        [Test]
        public void SetSettings_NothingPassed_ReturnsInvalidArgument()
        {
            AssertError(LightingTools.SetSettings(), "InvalidArgument");
        }

        [Test]
        public void SetSettings_InvalidLightmapper_ReturnsInvalidArgument()
        {
            AssertError(LightingTools.SetSettings(lightmapper: "Enlightenment"), "InvalidArgument");
        }

        [Test]
        public void SetSettings_InvalidMixedBakeMode_ReturnsInvalidArgument()
        {
            AssertError(LightingTools.SetSettings(mixedBakeMode: "Additive"), "InvalidArgument");
        }

        [Test]
        public void SetSettings_InvalidEnum_DoesNotCreateAsset()
        {
            const string scratchPath = "Assets/__McpLightingSettingsEnumTest__.asset";
            AssertError(LightingTools.SetSettings(filteringMode: "Blurry", saveAssetPath: scratchPath),
                "InvalidArgument");
            Assert.IsNull(AssetDatabase.LoadAssetAtPath<LightingSettings>(scratchPath),
                "validation failure must not leave a created asset behind");
        }

        [Test]
        public void SetSettings_SampleCounts_RoundTrip()
        {
            // LightingSettings is global, so restore the edited fields or delete the created asset.
            var prior = TryGetAssignedSettings();
            int priorDirect = 0, priorIndirect = 0;
            if (prior != null)
            {
                priorDirect = prior.directSampleCount;
                priorIndirect = prior.indirectSampleCount;
            }
            const string scratchPath = "Assets/__McpLightingSettingsTest__.asset";

            try
            {
                var info = ParseJson(LightingTools.SetSettings(
                    directSampleCount: 8,
                    indirectSampleCount: 64,
                    saveAssetPath: scratchPath));

                Assert.AreEqual(8, info["directSampleCount"].Value<int>());
                Assert.AreEqual(64, info["indirectSampleCount"].Value<int>());

                var settings = TryGetAssignedSettings();
                Assert.IsNotNull(settings, "tool must leave a LightingSettings assigned");
                Assert.AreEqual(8, settings.directSampleCount);
                Assert.AreEqual(64, settings.indirectSampleCount);

                if (prior == null)
                {
                    Assert.IsTrue(info["created"].Value<bool>(), "expected a created asset when none was assigned");
                    Assert.AreEqual(scratchPath, info["assetPath"].Value<string>());
                    Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<LightingSettings>(scratchPath));
                }
                else
                {
                    Assert.IsFalse(info["created"].Value<bool>());
                }
            }
            finally
            {
                if (prior != null)
                {
                    prior.directSampleCount = priorDirect;
                    prior.indirectSampleCount = priorIndirect;
                    EditorUtility.SetDirty(prior);
                    AssetDatabase.SaveAssets();
                }
                else
                {
                    Lightmapping.SetLightingSettingsForScene(
                        UnityEngine.SceneManagement.SceneManager.GetActiveScene(), null);
                    AssetDatabase.DeleteAsset(scratchPath);
                }
            }
        }

        [Test]
        public void SetSettings_PartialUpdate_LeavesOtherFieldsUntouched()
        {
            var prior = TryGetAssignedSettings();
            bool priorBakedGI = false;
            int priorMaxBounces = 0, priorDirect = 0;
            if (prior != null)
            {
                priorBakedGI = prior.bakedGI;
                priorMaxBounces = prior.maxBounces;
                priorDirect = prior.directSampleCount;
            }
            const string scratchPath = "Assets/__McpLightingSettingsPartialTest__.asset";

            try
            {
                AssertSuccess(LightingTools.SetSettings(
                    directSampleCount: 16, maxBounces: 3, saveAssetPath: scratchPath));

                // Set only bakedGI. The earlier values must survive.
                AssertSuccess(LightingTools.SetSettings(
                    bakedGI: true, saveAssetPath: scratchPath));

                var settings = TryGetAssignedSettings();
                Assert.IsNotNull(settings);
                Assert.IsTrue(settings.bakedGI);
                Assert.AreEqual(16, settings.directSampleCount, "untouched field must survive a partial update");
                Assert.AreEqual(3, settings.maxBounces, "untouched field must survive a partial update");
            }
            finally
            {
                if (prior != null)
                {
                    prior.bakedGI = priorBakedGI;
                    prior.maxBounces = priorMaxBounces;
                    prior.directSampleCount = priorDirect;
                    EditorUtility.SetDirty(prior);
                    AssetDatabase.SaveAssets();
                }
                else
                {
                    Lightmapping.SetLightingSettingsForScene(
                        UnityEngine.SceneManagement.SceneManager.GetActiveScene(), null);
                    AssetDatabase.DeleteAsset(scratchPath);
                }
            }
        }

        // Dispatcher round trip

        [Test]
        public async Task GetInfo_ViaDispatcher_WithLightPath_ReturnsLightProperties()
        {
            var go = Spawn("light", _root.transform);
            var light = go.AddComponent<Light>();
            light.intensity = 2f;
            light.range = 5f;

            var result = await InvokeAsync(
                typeof(LightingTools).GetMethod(nameof(LightingTools.GetInfo)),
                new { gameObjectPath = PathOf(go) });

            var info = ParseJson(result);
            Assert.AreEqual(2f, info["intensity"].Value<float>(), 0.001f);
            Assert.AreEqual(5f, info["range"].Value<float>(), 0.001f);
        }

        [Test]
        public async Task SetColor_ViaDispatcher_WithLightPath_AppliesColor()
        {
            var go = Spawn("light", _root.transform);
            var light = go.AddComponent<Light>();

            var result = await InvokeAsync(
                typeof(LightingTools).GetMethod(nameof(LightingTools.SetColor)),
                new { gameObjectPath = PathOf(go), r = 1f, g = 0f, b = 0f });

            AssertSuccess(result);
            Assert.AreEqual(1f, light.color.r, 0.0001f);
            Assert.AreEqual(0f, light.color.g, 0.0001f);
        }

        [Test]
        public async Task SetIntensity_ViaDispatcher_WithLightPath_AppliesIntensity()
        {
            var go = Spawn("light", _root.transform);
            var light = go.AddComponent<Light>();

            var result = await InvokeAsync(
                typeof(LightingTools).GetMethod(nameof(LightingTools.SetIntensity)),
                new { gameObjectPath = PathOf(go), intensity = 3.5f });

            AssertSuccess(result);
            Assert.AreEqual(3.5f, light.intensity, 0.0001f);
        }

        [Test]
        public async Task SetRange_ViaDispatcher_WithLightPath_AppliesRange()
        {
            var go = Spawn("light", _root.transform);
            var light = go.AddComponent<Light>();
            light.type = LightType.Point;

            var result = await InvokeAsync(
                typeof(LightingTools).GetMethod(nameof(LightingTools.SetRange)),
                new { gameObjectPath = PathOf(go), range = 12f });

            AssertSuccess(result);
            Assert.AreEqual(12f, light.range, 0.0001f);
        }
    }
}
