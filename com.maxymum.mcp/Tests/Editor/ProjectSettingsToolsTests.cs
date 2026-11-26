// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    // These tools edit persisted project settings, so each writing test restores the touched value in TearDown, even on failure.
    [TestFixture]
    public class ProjectSettingsToolsTests : ToolTestBase
    {
        Vector3 _savedGravity;
        bool _savedEnterPlayModeEnabled;
        EnterPlayModeOptions _savedEnterPlayModeOptions;

        [SetUp]
        public override void SetUp()
        {
            base.SetUp();
            _savedGravity = Physics.gravity;
            _savedEnterPlayModeEnabled = EditorSettings.enterPlayModeOptionsEnabled;
            _savedEnterPlayModeOptions = EditorSettings.enterPlayModeOptions;
        }

        [TearDown]
        public override void TearDown()
        {
            // Restore through SerializedObject, the path the tool writes, so any property edit is undone.
            var so = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/DynamicsManager.asset").First(a => a != null));
            var grav = so.FindProperty("m_Gravity");
            if (grav != null) grav.vector3Value = _savedGravity;
            so.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssets();

            EditorSettings.enterPlayModeOptionsEnabled = _savedEnterPlayModeEnabled;
            EditorSettings.enterPlayModeOptions = _savedEnterPlayModeOptions;
            base.TearDown();
        }

        [Test]
        public void ListAssets_ReturnsAliasMapAndExistingFiles()
        {
            var info = ParseJson(ProjectSettingsTools.ListAssets());

            var files = info["files"] as JArray;
            Assert.IsNotNull(files);
            Assert.Greater(files.Count, 0, "expected at least one ProjectSettings/*.asset on disk");

            var aliases = info["aliases"] as JArray;
            Assert.IsNotNull(aliases);
            var aliasNames = aliases.Select(a => a["alias"].Value<string>()).ToList();
            CollectionAssert.Contains(aliasNames, "physics");
            CollectionAssert.Contains(aliasNames, "time");
            CollectionAssert.Contains(aliasNames, "graphics");

            var physics = aliases.First(a => a["alias"].Value<string>() == "physics");
            Assert.AreEqual("DynamicsManager.asset", physics["file"].Value<string>());
            Assert.IsTrue(physics["exists"].Value<bool>(), "DynamicsManager.asset should exist");
        }

        // get_properties

        [Test]
        public void GetProperties_Physics_ReturnsGravityProperty()
        {
            var info = ParseJson(ProjectSettingsTools.GetProperties("physics"));
            Assert.AreEqual("DynamicsManager.asset", System.IO.Path.GetFileName(info["path"].Value<string>()));

            var props = info["properties"] as JArray;
            Assert.IsNotNull(props);
            Assert.Greater(props.Count, 0);

            // m_Gravity is a stable Vector3 on DynamicsManager across Unity 6.x.
            var gravity = props.FirstOrDefault(p => p["propertyPath"].Value<string>() == "m_Gravity");
            Assert.IsNotNull(gravity, "expected an m_Gravity property in DynamicsManager");
            Assert.AreEqual("Vector3", gravity["type"].Value<string>());
        }

        [Test]
        public void GetProperties_RawPath_Works()
        {
            var info = ParseJson(ProjectSettingsTools.GetProperties("ProjectSettings/TimeManager.asset"));
            var props = info["properties"] as JArray;
            Assert.Greater(props.Count, 0);
        }

        [Test]
        public void GetProperties_BogusAlias_ReturnsNotFound()
        {
            AssertError(ProjectSettingsTools.GetProperties("__no_such_settings__"), "NotFound");
        }

        // set_property

        [Test]
        public void SetProperty_Gravity_RoundTrips()
        {
            var value = new JObject { ["x"] = 1f, ["y"] = -5f, ["z"] = 2f };
            var info = ParseJson(ProjectSettingsTools.SetProperty("physics", "m_Gravity", value));
            Assert.AreEqual("m_Gravity", info["propertyPath"].Value<string>());

            Assert.AreEqual(1f, Physics.gravity.x, 0.001f);
            Assert.AreEqual(-5f, Physics.gravity.y, 0.001f);
            Assert.AreEqual(2f, Physics.gravity.z, 0.001f);
        }

        [Test]
        public void SetProperty_BadPath_ReturnsNotFound()
        {
            AssertError(
                ProjectSettingsTools.SetProperty("physics", "m_NoSuchProperty_xyz", new JValue(1)),
                "NotFound");
        }

        [Test]
        public void SetProperty_BogusAlias_ReturnsNotFound()
        {
            AssertError(
                ProjectSettingsTools.SetProperty("__no_such_settings__", "m_Gravity",
                    new JObject { ["x"] = 0f, ["y"] = -1f, ["z"] = 0f }),
                "NotFound");
        }

        // EnterPlayMode

        [Test]
        public void GetEnterPlayMode_ReturnsExpectedShape()
        {
            var info = ParseJson(ProjectSettingsTools.GetEnterPlayMode());
            Assert.IsNotNull(info["enabled"]);
            Assert.IsNotNull(info["disableDomainReload"]);
            Assert.IsNotNull(info["disableSceneReload"]);
        }

        [Test]
        public void SetEnterPlayMode_DisableDomainReload_RoundTrips()
        {
            EditorSettings.enterPlayModeOptionsEnabled = false;
            EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.None;

            // Unity 6 reports a non None default while fast enter is off, so an omitted scene flag would inherit it.
            var info = ParseJson(ProjectSettingsTools.SetEnterPlayMode(
                enabled: true, disableDomainReload: true, disableSceneReload: false));

            Assert.IsTrue(info["enabled"].Value<bool>());
            Assert.IsTrue(info["disableDomainReload"].Value<bool>());
            Assert.IsFalse(info["disableSceneReload"].Value<bool>());

            Assert.IsTrue(EditorSettings.enterPlayModeOptionsEnabled);
            Assert.AreNotEqual(0,
                EditorSettings.enterPlayModeOptions & EnterPlayModeOptions.DisableDomainReload);
        }

        [Test]
        public void SetEnterPlayMode_OmittedFlags_LeaveExistingUnchanged()
        {
            EditorSettings.enterPlayModeOptionsEnabled = true;
            EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableSceneReload;

            // Flip only the master switch. The scene reload flag must survive.
            AssertSuccess(ProjectSettingsTools.SetEnterPlayMode(enabled: false));

            Assert.IsFalse(EditorSettings.enterPlayModeOptionsEnabled);
            Assert.AreNotEqual(0,
                EditorSettings.enterPlayModeOptions & EnterPlayModeOptions.DisableSceneReload);
        }
    }
}
