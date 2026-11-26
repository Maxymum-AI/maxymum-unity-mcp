// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class SceneToolsTests : ToolTestBase
    {
        const string FixtureFolder = "SceneToolsTests";
        string _scratchFolder;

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

        [Test]
        public void GetActive_ReturnsExpectedKeys()
        {
            var info = ParseJson(SceneTools.GetActive());
            Assert.IsNotNull(info["name"]);
            Assert.IsNotNull(info["isLoaded"]);
            Assert.IsNotNull(info["rootCount"]);
        }

        [Test]
        public void ListAll_HasAtLeastOneScene()
        {
            var arr = ParseJsonArray(SceneTools.ListAll());
            Assert.GreaterOrEqual(arr.Count, 1);
        }

        [Test]
        public void ListBuild_ReturnsArray()
        {
            ParseJsonArray(SceneTools.ListBuild());
        }

        [Test]
        public void GetHierarchy_ListsTheRoot()
        {
            var arr = (JArray)ParseJson(SceneTools.GetHierarchy(maxDepth: 2))["nodes"];

            bool foundRoot = false;
            foreach (var item in arr)
                if (item["name"].Value<string>() == _root.name) { foundRoot = true; break; }
            Assert.IsTrue(foundRoot);
        }

        [Test]
        public void SetActive_UnknownScene_ReturnsNotFound()
        {
            AssertError(SceneTools.SetActive("__no_such_scene_xyz__"), "NotFound");
        }

        [Test]
        public void Unload_UnknownScene_ReturnsNotFound()
        {
            AssertError(SceneTools.Unload("__no_such_scene_xyz__"), "NotFound");
        }

        // MoveGameObject

        [Test]
        public void MoveGameObject_ParentedObject_ReturnsConflict()
        {
            var child = Spawn("child", _root.transform);
            AssertError(SceneTools.MoveGameObject(child, SceneManager.GetActiveScene().name), "Conflict");
        }

        [Test]
        public void MoveGameObject_UnknownScene_ReturnsNotFound()
        {
            var go = new GameObject("__moveMeNotFound__");
            try
            {
                AssertError(SceneTools.MoveGameObject(go, "__no_such_scene_xyz__"), "NotFound");
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void MoveGameObject_RootObject_MovesToAdditiveScene()
        {
            // Unity forbids a new additive scene beside an untitled one, so open a saved copy additively.
            var originalActive = SceneManager.GetActiveScene();
            var scenePath = _scratchFolder + "/McpMoveTarget.unity";
            Assert.IsTrue(EditorSceneManager.SaveScene(originalActive, scenePath, saveAsCopy: true),
                "save-as-copy must produce a scene asset");
            AssetDatabase.ImportAsset(scenePath, ImportAssetOptions.ForceSynchronousImport);
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<SceneAsset>(scenePath));

            // Create the root after the copy, so the copy holds no duplicate of it.
            var go = new GameObject("__moveMe__");
            var extra = default(Scene);
            try
            {
                extra = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
                Assert.AreEqual(originalActive.handle, go.scene.handle, "precondition: object starts in the active scene");

                AssertSuccess(SceneTools.MoveGameObject(go, "McpMoveTarget"));

                Assert.AreEqual("McpMoveTarget", go.scene.name);
                Assert.AreEqual(extra.handle, go.scene.handle);
            }
            finally
            {
                if (SceneManager.GetActiveScene() != originalActive)
                    SceneManager.SetActiveScene(originalActive);
                // Close without saving. A moved object dies with the scene, and a failed move leaves it in the active scene.
                if (extra.IsValid() && extra.isLoaded)
                    EditorSceneManager.CloseScene(extra, true);
                if (go != null)
                    Object.DestroyImmediate(go);
            }
        }

        // Save with sceneName

        [Test]
        public void Save_UnknownSceneName_ReturnsNotFound()
        {
            // Fails on the scene lookup, so nothing is written.
            AssertError(SceneTools.Save(sceneName: "__no_such_scene_xyz__"), "NotFound");
        }

        /// <summary>The refusal also says what is kept, or the model overcorrects. The mode is a parameter, since an EditMode test cannot enter play mode.</summary>
        [Test]
        public void Save_InPlayMode_SaysItCannotAndThatSceneChangesAreReverted()
        {
            Assert.IsNull(SceneTools.SaveRefusedInPlayMode(isPlaying: false), "edit mode must not be refused");

            var body = JObject.Parse(SceneTools.SaveRefusedInPlayMode(isPlaying: true).Content[0].Text);
            Assert.AreEqual("WrongMode", body["kind"]?.Value<string>());
            StringAssert.Contains("play mode", body["message"]?.Value<string>());
            StringAssert.Contains("cannot be saved", body["message"]?.Value<string>());

            var hint = body["hint"]?.Value<string>();
            StringAssert.Contains("reverted when play mode ends", hint);
            StringAssert.Contains("editor_stop", hint, "and the way out");
            StringAssert.Contains("Asset and script files written during play mode are kept", hint);
        }

        /// <summary>
        /// "Immediately" means before the approval prompt, and that is where a precheck runs. In the
        /// tool body, a save the editor cannot perform would first be put to the person as a yes or no.
        /// </summary>
        [Test]
        public void Save_RefusesPlayModeAsAPrecheck()
        {
            var tool = (McpToolAttribute)System.Attribute.GetCustomAttribute(
                typeof(SceneTools).GetMethod(nameof(SceneTools.Save)), typeof(McpToolAttribute));
            Assert.AreEqual("SavePrecheck", tool.Precheck,
                "scene_save's play-mode refusal has to run as its precheck, before anyone is asked to approve it");
        }
    }
}
