// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class BuildToolsTests : ToolTestBase
    {
        EditorBuildSettingsScene[] _savedScenes;

        [SetUp]
        public override void SetUp()
        {
            base.SetUp();
            _savedScenes = EditorBuildSettings.scenes;
        }

        [TearDown]
        public override void TearDown()
        {
            EditorBuildSettings.scenes = _savedScenes;
            base.TearDown();
        }

        [Test]
        public void GetSettings_ReturnsExpectedKeys()
        {
            var info = ParseJson(BuildTools.GetSettings());
            Assert.IsNotNull(info["activeBuildTarget"]);
            Assert.IsNotNull(info["scenes"]);
        }

        // build_add_scene takes only a scene that exists, so these save a copy of the open scene.
        string MakeScene(string name)
        {
            var path = EnsureScratchFolder("BuildToolsTests") + "/" + name + ".unity";
            Assert.IsTrue(UnityEditor.SceneManagement.EditorSceneManager.SaveScene(
                UnityEngine.SceneManagement.SceneManager.GetActiveScene(), path, saveAsCopy: true));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            return path;
        }

        [OneTimeTearDown]
        public void DeleteScenes() => DeleteScratchFolder("BuildToolsTests");

        [Test]
        public void AddScene_NewScene_AppearsInSettings()
        {
            var scene = MakeScene("Added");
            AssertSuccess(BuildTools.AddScene(scene));

            bool found = false;
            foreach (var s in EditorBuildSettings.scenes)
                if (s.path == scene) { found = true; break; }
            Assert.IsTrue(found);
        }

        [Test]
        public void AddScene_DuplicateScene_ReturnsConflict()
        {
            var scene = MakeScene("Twice");
            AssertSuccess(BuildTools.AddScene(scene));
            AssertError(BuildTools.AddScene(scene), "Conflict");
        }

        [Test]
        public void RemoveScene_UnknownScene_ReturnsNotFound()
        {
            AssertError(
                BuildTools.RemoveScene("Assets/__definitely_not_in_build_settings__.unity"),
                "NotFound");
        }

        [Test]
        public void SetSceneOrder_SetsTheGivenOrder()
        {
            var paths = new[]
            {
                "Assets/__test_scene_a__.unity",
                "Assets/__test_scene_b__.unity"
            };
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(paths[1], true), new EditorBuildSettingsScene(paths[0], true) };
            AssertSuccess(BuildTools.SetSceneOrder(paths));

            var scenes = EditorBuildSettings.scenes;
            Assert.AreEqual(2, scenes.Length);
            Assert.AreEqual(paths[0], scenes[0].path);
            Assert.AreEqual(paths[1], scenes[1].path);
        }

        [Test]
        public void SetSceneOrder_RefusesAPathNotInBuildSettings()
        {
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene("Assets/__test_scene_a__.unity", true) };
            AssertError(BuildTools.SetSceneOrder(new[] { "Assets/__test_scene_a__.unity", "Assets/__typo__.unity" }), "InvalidArgument");
            Assert.AreEqual(1, EditorBuildSettings.scenes.Length);
        }

        [Test]
        public void GetPlayerSettings_ReturnsExpectedKeys()
        {
            var info = ParseJson(BuildTools.GetPlayerSettings());
            Assert.IsNotNull(info["companyName"]);
            Assert.IsNotNull(info["productName"]);
            Assert.IsNotNull(info["bundleVersion"]);
            // Fields the tool description says it reads.
            Assert.IsNotNull(info["applicationIdentifier"]);
            Assert.IsNotNull(info["scriptingBackend"]);
            Assert.IsNotNull(info["managedStrippingLevel"]);
            Assert.IsNotNull(info["androidBundleVersionCode"]);
            Assert.IsNotNull(info["hasIcons"]);
            Assert.IsNotNull(info["iconCount"]);
        }

        // Player settings writers
        // These write the project's ProjectSettings, so each test restores the original value in
        // a finally.

        static NamedBuildTarget ActiveNamedTarget()
            => NamedBuildTarget.FromBuildTargetGroup(EditorUserBuildSettings.selectedBuildTargetGroup);

        [Test]
        public void SetIdentity_Roundtrips_AndRestoresGlobalState()
        {
            var named = ActiveNamedTarget();
            var origId = PlayerSettings.GetApplicationIdentifier(named);
            var origVersion = PlayerSettings.bundleVersion;
            try
            {
                // Unity rewrites underscores in an identifier, so the test uses one that is already valid.
                var info = ParseJson(BuildTools.SetIdentity(
                    applicationIdentifier: "com.example.testapp",
                    bundleVersion: "9.9.9-test"));
                Assert.AreEqual("com.example.testapp", info["applicationIdentifier"]?.Value<string>());
                Assert.AreEqual("9.9.9-test", info["bundleVersion"]?.Value<string>());
                Assert.AreEqual("9.9.9-test", PlayerSettings.bundleVersion);
            }
            finally
            {
                PlayerSettings.SetApplicationIdentifier(named, origId);
                PlayerSettings.bundleVersion = origVersion;
            }
        }

        [Test]
        public void SetScripting_InvalidBackend_ReturnsInvalidArgument()
        {
            AssertError(BuildTools.SetScripting(scriptingBackend: "NotARealBackend"), "InvalidArgument");
        }

        [Test]
        public void SetScripting_InvalidStrippingLevel_ReturnsInvalidArgument()
        {
            AssertError(BuildTools.SetScripting(managedStrippingLevel: "Ultra"), "InvalidArgument");
        }

        [Test]
        public void SetScripting_BadBuildTargetGroup_ReturnsInvalidArgument()
        {
            AssertError(
                BuildTools.SetScripting(scriptingBackend: "Mono2x", buildTargetGroup: "NotARealGroup"),
                "InvalidArgument");
        }

        [Test]
        public void SetScripting_Roundtrips_AndRestoresGlobalState()
        {
            var named = ActiveNamedTarget();
            var origStripping = PlayerSettings.GetManagedStrippingLevel(named);
            try
            {
                var info = ParseJson(BuildTools.SetScripting(managedStrippingLevel: "Low"));
                Assert.AreEqual("Low", info["managedStrippingLevel"]?.Value<string>());
                Assert.AreEqual(ManagedStrippingLevel.Low,
                    PlayerSettings.GetManagedStrippingLevel(named));
            }
            finally
            {
                PlayerSettings.SetManagedStrippingLevel(named, origStripping);
            }
        }

        [Test]
        public void SetAndroid_MinSdk_Roundtrips_AndRestoresGlobalState()
        {
            var origMin = PlayerSettings.Android.minSdkVersion;
            try
            {
                // Unity 6 clamps an Android API level below 25 and logs an error.
                var info = ParseJson(BuildTools.SetAndroid(minSdkVersion: 26));
                Assert.AreEqual(26, info["minSdkVersion"]?.Value<int>());
                Assert.AreEqual(26, (int)PlayerSettings.Android.minSdkVersion);
            }
            finally
            {
                PlayerSettings.Android.minSdkVersion = origMin;
            }
        }

        [Test]
        public void SetAndroid_BadArchitecture_ReturnsInvalidArgument()
        {
            AssertError(BuildTools.SetAndroid(targetArchitectures: "x86_64_nope"), "InvalidArgument");
        }

        // Build report
        // No build runs in a test session, so GetLatestReport finds no report.

        [Test]
        public void GetBuildReport_BadGroupBy_ReturnsInvalidArgument()
        {
            AssertError(BuildTools.GetBuildReport(groupBy: "nonsense"), "InvalidArgument");
        }

        [Test]
        public void GetBuildReport_NoReport_ReturnsConflict()
        {
            var result = BuildTools.GetBuildReport();
            // A build earlier in the session leaves a report, and then the call succeeds.
            var r = Normalize(result);
            if (r.IsError)
                AssertError(result, "Conflict");
            else
                Assert.Pass("A build report exists in this session; Conflict path not exercised.");
        }

        // Build profiles

        [Test]
        public void BuildProfileList_ReturnsArray()
        {
            var info = ParseJson(BuildTools.ListBuildProfiles());
            Assert.IsNotNull(info["profiles"]);
            Assert.AreEqual(JTokenType.Array, info["profiles"].Type);
        }

        [Test]
        public void BuildProfileActivate_MissingPath_ReturnsNotFound()
        {
            // On Unity 6 the type resolves, so a missing asset answers NotFound.
            var result = BuildTools.ActivateBuildProfile("Assets/__no_such_build_profile__.asset");
            var r = Normalize(result);
            Assert.IsTrue(r.IsError, "expected an error for a missing build profile path");
            var kind = JObject.Parse(r.Content[0].Text)["kind"]?.Value<string>();
            Assert.IsTrue(kind == "NotFound" || kind == "Unsupported",
                "expected NotFound (Unity 6) or Unsupported (older), got: " + kind);
        }

        [Test]
        public void GetSolutionPath_ReturnsExpectedShape()
        {
            var info = ParseJson(BuildTools.GetSolutionPath());
            Assert.IsNotNull(info["projectRoot"]);
            Assert.IsNotNull(info["solutionExists"]);
            Assert.IsNotNull(info["dotnetAvailable"]);
        }

        [Test]
        public void SwitchPlatform_BadPlatform_ReturnsInvalidArgument()
        {
            AssertError(BuildTools.SwitchPlatform("NotARealPlatform"), "InvalidArgument");
        }

        [Test]
        public void SwitchPlatform_PreflightsModuleAvailability()
        {
            // Only a machine without WebGL support reaches the Conflict. A real switch would reimport everything.
            if (BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.WebGL, BuildTarget.WebGL))
            {
                Assert.Pass("WebGL build support is installed; unsupported-target Conflict path not exercised.");
                return;
            }
            AssertError(BuildTools.SwitchPlatform("WebGL"), "Conflict");
        }

        // BuildPlayer errors
        // These cover only the checks before BuildPipeline.BuildPlayer, since a real build is slow
        // and writes files.

        [Test]
        public async System.Threading.Tasks.Task BuildPlayer_EmptyOutputPath_ReturnsInvalidArgument()
        {
            AssertError(await BuildTools.BuildPlayer(""), "InvalidArgument");
        }

        [Test]
        public async System.Threading.Tasks.Task BuildPlayer_NullOutputPath_ReturnsInvalidArgument()
        {
            AssertError(await BuildTools.BuildPlayer(null), "InvalidArgument");
        }

        [Test]
        public async System.Threading.Tasks.Task BuildPlayer_BadTarget_ReturnsInvalidArgument()
        {
            AssertError(
                await BuildTools.BuildPlayer("Build/output", target: "NotARealPlatform"),
                "InvalidArgument");
        }

        [Test]
        public async System.Threading.Tasks.Task BuildPlayer_NoScenes_ReturnsConflict()
        {
            // SetUp saved the scene list, so emptying it here is safe.
            EditorBuildSettings.scenes = new EditorBuildSettingsScene[0];
            AssertError(await BuildTools.BuildPlayer("Build/output"), "Conflict");
        }

        // Scripting define symbols
        // The add, remove and set tools are not called, because SetScriptingDefineSymbols reloads
        // the domain.

        [Test]
        public void GetScriptingDefines_ReturnsShape()
        {
            var info = ParseJson(BuildTools.GetScriptingDefines());
            Assert.IsNotNull(info["defines"]);
            Assert.IsNotNull(info["buildTargetGroup"]);
        }

        [Test]
        public void ComputeDefines_AddsAndDedups()
        {
            var r = BuildTools.ComputeDefines(new[] { "A", "B" }, new[] { "B", "C" }, null);
            CollectionAssert.AreEquivalent(new[] { "A", "B", "C" }, r);
        }

        [Test]
        public void ComputeDefines_Removes()
        {
            var r = BuildTools.ComputeDefines(new[] { "A", "B", "C" }, null, new[] { "B" });
            CollectionAssert.AreEquivalent(new[] { "A", "C" }, r);
        }

        [Test]
        public void ComputeDefines_TrimsAndDropsEmpty()
        {
            var r = BuildTools.ComputeDefines(new[] { " A ", "", "  " }, new[] { "A" }, null);
            CollectionAssert.AreEquivalent(new[] { "A" }, r);
        }

        [Test]
        public void ComputeDefines_SetReplacesAll()
        {
            var r = BuildTools.ComputeDefines(null, new[] { "X", "Y", "X" }, null);
            CollectionAssert.AreEquivalent(new[] { "X", "Y" }, r);
        }
    }
}
