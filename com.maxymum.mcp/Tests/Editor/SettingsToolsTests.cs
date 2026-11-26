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
    [TestFixture]
    public class SettingsToolsTests : ToolTestBase
    {
        // Quality / Time mutate global state. Save and restore around every test.
        int _savedQualityLevel;
        float _savedFixedDeltaTime;
        float _savedTimeScale;
        float _savedMaximumDeltaTime;
        RenderPipelineAsset _savedDefaultPipeline;
        // Values SetQualityLevelValues edits on the active quality level.
        int _savedVSyncCount;
        float _savedShadowDistance;
        const string TestKey = "__McpSettingsTestKey__";

        [SetUp]
        public override void SetUp()
        {
            base.SetUp();
            _savedQualityLevel = QualitySettings.GetQualityLevel();
            _savedFixedDeltaTime = Time.fixedDeltaTime;
            _savedTimeScale = Time.timeScale;
            _savedMaximumDeltaTime = Time.maximumDeltaTime;
            _savedDefaultPipeline = GraphicsSettings.defaultRenderPipeline;
            _savedVSyncCount = QualitySettings.vSyncCount;
            _savedShadowDistance = QualitySettings.shadowDistance;
        }

        [TearDown]
        public override void TearDown()
        {
            // Return to the saved level first so the scalars land on the level they came from.
            QualitySettings.SetQualityLevel(_savedQualityLevel, applyExpensiveChanges: false);
            QualitySettings.vSyncCount = _savedVSyncCount;
            QualitySettings.shadowDistance = _savedShadowDistance;
            GraphicsSettings.defaultRenderPipeline = _savedDefaultPipeline;
            Time.fixedDeltaTime = _savedFixedDeltaTime;
            Time.timeScale = _savedTimeScale;
            Time.maximumDeltaTime = _savedMaximumDeltaTime;
            EditorPrefs.DeleteKey(TestKey);
            base.TearDown();
        }

        // Quality

        [Test]
        public void GetQuality_ReturnsExpectedShape()
        {
            var info = ParseJson(SettingsTools.GetQuality());
            Assert.IsNotNull(info["currentLevel"]);
            Assert.IsNotNull(info["currentName"]);
            Assert.IsNotNull(info["levels"]);
            Assert.GreaterOrEqual(info["count"].Value<int>(), 1);
        }

        [Test]
        public void SetQualityLevel_OutOfRange_ReturnsInvalidArgument()
        {
            AssertError(SettingsTools.SetQualityLevel(-1), "InvalidArgument");
            AssertError(SettingsTools.SetQualityLevel(99999), "InvalidArgument");
        }

        [Test]
        public void SetQualityLevel_HappyPath_Switches()
        {
            // QualitySettings always has level 0.
            AssertSuccess(SettingsTools.SetQualityLevel(0));
            Assert.AreEqual(0, QualitySettings.GetQualityLevel());
        }

        [Test]
        public void SetQualityLevelValues_OutOfRange_ReturnsInvalidArgument()
        {
            AssertError(SettingsTools.SetQualityLevelValues(level: 99999, vSyncCount: 0), "InvalidArgument");
        }

        [Test]
        public void SetQualityLevelValues_BadVSync_ReturnsInvalidArgument()
        {
            AssertError(SettingsTools.SetQualityLevelValues(vSyncCount: 99), "InvalidArgument");
        }

        [Test]
        public void SetQualityLevelValues_ActiveLevel_AppliesAndRestoresActiveLevel()
        {
            int activeBefore = QualitySettings.GetQualityLevel();

            // Omitting 'level' edits the active level. Restored in TearDown.
            var info = ParseJson(SettingsTools.SetQualityLevelValues(
                vSyncCount: 0, shadowDistance: 42f));

            Assert.AreEqual(activeBefore, info["level"].Value<int>());
            Assert.AreEqual(0, info["vSyncCount"].Value<int>());
            Assert.AreEqual(42f, info["shadowDistance"].Value<float>(), 0.01f);

            Assert.AreEqual(0, QualitySettings.vSyncCount);
            Assert.AreEqual(42f, QualitySettings.shadowDistance, 0.01f);
            Assert.AreEqual(activeBefore, QualitySettings.GetQualityLevel());
        }

        // Time

        [Test]
        public void GetTime_ReturnsExpectedShape()
        {
            var info = ParseJson(SettingsTools.GetTime());
            Assert.IsNotNull(info["fixedDeltaTime"]);
            Assert.IsNotNull(info["timeScale"]);
            Assert.IsNotNull(info["maximumDeltaTime"]);
        }

        [Test]
        public void SetTime_NullFields_AreSkipped()
        {
            Time.fixedDeltaTime = 0.02f;
            Time.timeScale = 1f;

            // SetTime takes float?, and null means skip.
            AssertSuccess(SettingsTools.SetTime(
                fixedDeltaTime: null,
                timeScale: null,
                maximumDeltaTime: null));

            Assert.AreEqual(0.02f, Time.fixedDeltaTime, 0.0001f);
            Assert.AreEqual(1f, Time.timeScale, 0.0001f);
        }

        [Test]
        public void SetTime_AppliesProvidedFields()
        {
            AssertSuccess(SettingsTools.SetTime(
                fixedDeltaTime: 0.0166667f,
                timeScale: 0.5f,
                maximumDeltaTime: 0.1f));

            Assert.AreEqual(0.0166667f, Time.fixedDeltaTime, 0.0001f);
            Assert.AreEqual(0.5f, Time.timeScale, 0.0001f);
            Assert.AreEqual(0.1f, Time.maximumDeltaTime, 0.0001f);
        }

        // Graphics

        [Test]
        public void GetGraphics_ReturnsExpectedShape()
        {
            var info = ParseJson(SettingsTools.GetGraphics());
            Assert.IsNotNull(info["currentRenderPipeline"]);
            Assert.IsNotNull(info["transparencySortMode"]);
        }

        [Test]
        public void SetGraphicsPipeline_Null_ClearsToBuiltIn()
        {
            // Null selects the Built-in pipeline. TearDown restores the original.
            var info = ParseJson(SettingsTools.SetGraphicsPipeline(null));
            Assert.AreEqual("BuiltIn", info["pipeline"].Value<string>());
            Assert.IsNull(GraphicsSettings.defaultRenderPipeline);
        }

        // EditorPrefs

        [Test]
        public void GetPref_NoSuchKey_ReturnsExistsFalse()
        {
            EditorPrefs.DeleteKey(TestKey);
            var info = ParseJson(SettingsTools.GetPref(TestKey));
            Assert.IsFalse(info["exists"].Value<bool>());
        }

        [Test]
        public void SetPref_NoTypedValue_ReturnsInvalidArgument()
        {
            AssertError(SettingsTools.SetPref(TestKey), "InvalidArgument");
        }

        [Test]
        public void SetPref_String_RoundTrips()
        {
            AssertSuccess(SettingsTools.SetPref(TestKey, stringValue: "hello"));
            var info = ParseJson(SettingsTools.GetPref(TestKey));
            Assert.IsTrue(info["exists"].Value<bool>());
            Assert.AreEqual("hello", info["asString"].Value<string>());
        }

        [Test]
        public void SetPref_Int_RoundTrips()
        {
            AssertSuccess(SettingsTools.SetPref(TestKey, intValue: 42));
            var info = ParseJson(SettingsTools.GetPref(TestKey));
            Assert.AreEqual(42, info["asInt"].Value<int>());
        }

        [Test]
        public void SetPref_Float_RoundTrips()
        {
            AssertSuccess(SettingsTools.SetPref(TestKey, floatValue: 3.14f));
            var info = ParseJson(SettingsTools.GetPref(TestKey));
            Assert.AreEqual(3.14f, info["asFloat"].Value<float>(), 0.0001f);
        }

        [Test]
        public void DeletePref_NonExistent_ReturnsNotFound()
        {
            EditorPrefs.DeleteKey(TestKey);
            AssertError(SettingsTools.DeletePref(TestKey), "NotFound");
        }

        [Test]
        public void DeletePref_RemovesKey()
        {
            EditorPrefs.SetString(TestKey, "x");
            AssertSuccess(SettingsTools.DeletePref(TestKey));
            Assert.IsFalse(EditorPrefs.HasKey(TestKey));
        }

        [Test]
        public void GetPref_EmptyKey_ReturnsInvalidArgument()
        {
            AssertError(SettingsTools.GetPref(""), "InvalidArgument");
        }
    }
}
