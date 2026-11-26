// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using System.Linq;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// A tool applies every input it accepts and reports what the project holds.
    /// Unity recomputes blend tree thresholds while useAutomaticThresholds is on, so only reading the asset back shows a dropped one.
    /// </summary>
    /// <remarks>
    /// Teardown destroys the fixture's objects and clears the dirty flag only if the scene started clean.
    /// A dirty scene raises a save modal that blocks every MCP call, and Unity refuses an additive scene beside the unsaved untitled one.
    /// </remarks>
    [TestFixture]
    public class SilentlyDroppedInputTests : ToolTestBase
    {
        const string FixtureFolder = "SilentlyDroppedInputTests";
        private string _folder;
        private AnimatorController _controller;
        private UnityEngine.SceneManagement.Scene _scene;
        private bool _sceneWasAlreadyDirty;

        [SetUp]
        public override void SetUp()
        {
            // Read the dirty flag before base.SetUp, which creates a scene object.
            _scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            _sceneWasAlreadyDirty = _scene.isDirty;

            base.SetUp();

            _folder = EnsureScratchFolder(FixtureFolder);
            _controller = AnimatorController.CreateAnimatorControllerAtPath(_folder + "/T.controller");
        }

        [TearDown]
        public override void TearDown()
        {
            // Base first, so clearing the dirty flag also covers the base's scene object.
            base.TearDown();

            try
            {
                // Destroy by name so a developer's objects survive. Prefab instances take their file's name.
                foreach (var name in new[] { "Parent", "Root", "P", "P2", "P3" })
                    foreach (var go in _scene.GetRootGameObjects())
                        if (go != null && go.name == name) UnityEngine.Object.DestroyImmediate(go);

                if (!_sceneWasAlreadyDirty && _scene.IsValid()) ClearDirtiness(_scene);
            }
            catch (Exception) { /* never fail a test over scene teardown */ }

            DeleteScratchFolder(FixtureFolder);
        }

        /// <summary>Create a scene object with DontSave so it does not dirty the scene.</summary>
        private static GameObject Owned(string name)
        {
            var go = new GameObject(name) { hideFlags = HideFlags.DontSave };
            return go;
        }

        /// <summary>Clear the scene's dirty flag through the non-public EditorSceneManager.ClearSceneDirtiness.</summary>
        /// <remarks>The prefab tests need it because the tool creates their instances. A missing method logs a warning and leaves the scene dirty.</remarks>
        private static void ClearDirtiness(UnityEngine.SceneManagement.Scene scene)
        {
            var m = typeof(UnityEditor.SceneManagement.EditorSceneManager).GetMethod(
                "ClearSceneDirtiness",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.Public);
            if (m == null)
            {
                UnityEngine.Debug.LogWarning(
                    "[tests] EditorSceneManager.ClearSceneDirtiness is gone — this fixture will "
                    + "leave the scene dirty, which puts a save modal before the next run.");
                return;
            }
            m.Invoke(null, new object[] { scene });
        }

        private AnimationClip Clip(string name)
        {
            var clip = new AnimationClip { name = name };
            AssetDatabase.CreateAsset(clip, $"{_folder}/{name}.anim");
            return clip;
        }

        // Blend tree thresholds

        [Test]
        public void ExplicitBlendTreeThresholdsSurviveIntoTheAsset()
        {
            var children = new JArray
            {
                new JObject { ["motion"] = $"{_folder}/a.anim", ["threshold"] = 0f },
                new JObject { ["motion"] = $"{_folder}/b.anim", ["threshold"] = 2f },
                new JObject { ["motion"] = $"{_folder}/c.anim", ["threshold"] = 5.335f },
            };
            Clip("a"); Clip("b"); Clip("c");

            var result = AnimationTools.AddBlendTree(_controller, "Blend1D", children: children);
            Assert.IsNotInstanceOf<McpToolResult>(result, "the call failed: " + result);

            var state = _controller.layers[0].stateMachine.states
                .FirstOrDefault(s => s.state.name == "Blend1D").state;
            Assert.IsNotNull(state, "the blend-tree state was not created.");
            var tree = state.motion as BlendTree;
            Assert.IsNotNull(tree, "the state's motion is not a BlendTree.");

            Assert.IsFalse(tree.useAutomaticThresholds,
                "useAutomaticThresholds is still on, so Unity recomputes every threshold to an even "
                + "0…1 spread AFTER AddChild — the values passed in are accepted and then silently "
                + "replaced. This is the defect, and it is invisible from the AddChild call.");

            CollectionAssert.AreEqual(new[] { 0f, 2f, 5.335f }, tree.children.Select(c => c.threshold).ToArray(),
                "the thresholds in the asset are not the ones that were asked for.");
        }

        /// <summary>The parse defaults a missing threshold to its index, so keying on whether thresholds exist would turn off automatic mode for everyone.</summary>
        [Test]
        public void OmittingThresholdsLeavesUnityInChargeOfThem()
        {
            Clip("a"); Clip("b");
            var children = new JArray
            {
                new JObject { ["motion"] = $"{_folder}/a.anim" },
                new JObject { ["motion"] = $"{_folder}/b.anim" },
            };

            AnimationTools.AddBlendTree(_controller, "Auto1D", children: children);

            var tree = _controller.layers[0].stateMachine.states
                .FirstOrDefault(s => s.state.name == "Auto1D").state?.motion as BlendTree;
            Assert.IsNotNull(tree);
            Assert.IsTrue(tree.useAutomaticThresholds,
                "automatic thresholds were switched off for a caller who never mentioned thresholds. "
                + "The parse defaults a missing one to its index, so 'has thresholds' is always true "
                + "and is the wrong question to key on.");
        }

        /// <summary>
        /// Without thresholds a blend tree cannot be checked, since a count does not show them.
        /// </summary>
        [Test]
        public void ControllerInfoReportsBlendTreeThresholds()
        {
            Clip("a"); Clip("b");
            AnimationTools.AddBlendTree(_controller, "Blend1D", children: new JArray
            {
                new JObject { ["motion"] = $"{_folder}/a.anim", ["threshold"] = 0f },
                new JObject { ["motion"] = $"{_folder}/b.anim", ["threshold"] = 7f },
            });

            var json = JObject.FromObject(
                AnimationTools.GetControllerInfo(_controller));
            var text = json.ToString();

            StringAssert.Contains("threshold", text,
                "animation_get_controller_info reports only a child COUNT, so a wrong "
                + "threshold cannot be seen from any tool in this package.");
            StringAssert.Contains("7", text, "the actual threshold value is not in the report.");
        }

        // prefab_instantiate coordinate space

        [Test]
        public void InstantiatingUnderAParentWithNoCoordinatesLandsAtTheParent()
        {
            var parent = Owned("Parent");
            parent.transform.position = new Vector3(10, 20, 30);
            // Not Owned, since SaveAsPrefabAsset returns null for a DontSave source. TearDown clears the dirty flag.
            var prefabSrc = new GameObject("P");
            var prefabPath = $"{_folder}/P.prefab";
            var prefab = PrefabUtility.SaveAsPrefabAsset(prefabSrc, prefabPath);
            UnityEngine.Object.DestroyImmediate(prefabSrc);

            try
            {
                PrefabTools.Instantiate(prefab, parent);

                var child = parent.transform.GetChild(0);
                Assert.AreEqual(Vector3.zero, child.localPosition,
                    "the instance was not placed at the parent. Setting transform.position puts it at "
                    + "the WORLD origin instead.");
                Assert.AreEqual(new Vector3(10, 20, 30), child.position,
                    "and its world position should therefore be the parent's.");
            }
            finally { UnityEngine.Object.DestroyImmediate(parent); }
        }

        [Test]
        public void CoordinatesAreLocalToTheParent()
        {
            var parent = Owned("Parent");
            parent.transform.position = new Vector3(10, 0, 0);
            // Not Owned, since SaveAsPrefabAsset returns null for a DontSave source. TearDown clears the dirty flag.
            var prefabSrc = new GameObject("P");
            var prefab = PrefabUtility.SaveAsPrefabAsset(prefabSrc, $"{_folder}/P2.prefab");
            UnityEngine.Object.DestroyImmediate(prefabSrc);

            try
            {
                PrefabTools.Instantiate(prefab, parent, 1, 0, 0);

                var child = parent.transform.GetChild(0);
                Assert.AreEqual(new Vector3(1, 0, 0), child.localPosition);
                Assert.AreEqual(new Vector3(11, 0, 0), child.position,
                    "coordinates are documented as LOCAL, so (1,0,0) under a parent at x=10 is "
                    + "world x=11.");
            }
            finally { UnityEngine.Object.DestroyImmediate(parent); }
        }

        /// <summary>For a root object, local and world position are the same value.</summary>
        [Test]
        public void WithNoParentTheCoordinatesAreStillWorld()
        {
            // Not Owned, since SaveAsPrefabAsset returns null for a DontSave source. TearDown clears the dirty flag.
            var prefabSrc = new GameObject("P");
            var prefab = PrefabUtility.SaveAsPrefabAsset(prefabSrc, $"{_folder}/P3.prefab");
            UnityEngine.Object.DestroyImmediate(prefabSrc);

            // Find the instance by difference in this scene, since it takes the file name P3.
            var before = _scene.GetRootGameObjects().ToHashSet();
            PrefabTools.Instantiate(prefab, null, 5, 6, 7);

            var made = _scene.GetRootGameObjects().FirstOrDefault(g => !before.Contains(g));
            Assert.IsNotNull(made,
                "no new root object appeared. prefab_instantiate with no parent targets the ACTIVE "
                + "scene, which is the one this fixture reads.");
            try
            {
                Assert.AreEqual(new Vector3(5, 6, 7), made.transform.position,
                    "an unparented instance moved. Root objects have localPosition == position, so "
                    + "this case must not move.");
            }
            finally { UnityEngine.Object.DestroyImmediate(made); }
        }

        // gameobject_set_layer

        [Test]
        public void SetLayerLeavesChildrenAloneByDefaultAndSaysSo()
        {
            var root = Owned("Root");
            var child = Owned("Child");
            child.transform.SetParent(root.transform);

            try
            {
                var json = JObject.FromObject(
                    GameObjectTools.SetLayer(root, "UI"));

                Assert.AreEqual(LayerMask.NameToLayer("UI"), root.layer);
                Assert.AreNotEqual(LayerMask.NameToLayer("UI"), child.layer,
                    "the default changed to include children — that moves physics and culling for "
                    + "every existing caller.");
                Assert.AreEqual(1, json["changed"]?.Value<int>(),
                    "the result must report HOW MANY objects changed. That count is what tells a "
                    + "caller who expected a hierarchy that they got one object.");
                StringAssert.Contains("includeChildren", json["note"]?.Value<string>() ?? "");
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [Test]
        public void SetLayerReachesEveryDescendantWhenAsked()
        {
            var root = Owned("Root");
            var child = Owned("Child");
            var grandchild = Owned("Grandchild");
            child.transform.SetParent(root.transform);
            grandchild.transform.SetParent(child.transform);

            try
            {
                var json = JObject.FromObject(
                    GameObjectTools.SetLayer(root, "UI", includeChildren: true));

                var ui = LayerMask.NameToLayer("UI");
                Assert.AreEqual(ui, root.layer);
                Assert.AreEqual(ui, child.layer);
                Assert.AreEqual(ui, grandchild.layer, "nested descendants must be included, not just direct children.");
                Assert.AreEqual(3, json["changed"]?.Value<int>());
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }
    }
}
