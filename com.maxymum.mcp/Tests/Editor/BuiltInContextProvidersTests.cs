// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class BuiltInContextProvidersTests
    {
        private GameObject _root;

        [SetUp]
        public void SetUp()
        {
            UnityEditor.Selection.objects = new Object[0];
            _root = new GameObject("__BuiltInContextProvidersTestRoot__");
        }

        [TearDown]
        public void TearDown()
        {
            UnityEditor.Selection.objects = new Object[0];
            if (_root != null) Object.DestroyImmediate(_root);
        }

        [Test]
        public void Selection_WithNothingSelected_ReturnsNull()
        {
            Assert.IsNull(BuiltInContextProviders.Selection());
        }

        [Test]
        public void Selection_WithOneGameObject_FormatsAsGameObjectLine()
        {
            UnityEditor.Selection.objects = new Object[] { _root };

            var output = BuiltInContextProviders.Selection();

            Assert.IsNotNull(output);
            StringAssert.Contains("GameObject", output);
            StringAssert.Contains("__BuiltInContextProvidersTestRoot__", output);
        }

        [Test]
        public void Selection_WithMoreThanTen_AppendsTruncationLine()
        {
            var children = new Object[15];
            for (int i = 0; i < 15; i++)
            {
                var child = new GameObject($"sel-{i}");
                child.transform.SetParent(_root.transform, worldPositionStays: false);
                children[i] = child;
            }
            UnityEditor.Selection.objects = children;

            var output = BuiltInContextProviders.Selection();

            Assert.IsNotNull(output);
            StringAssert.Contains("…and 5 more", output);
        }

        [Test]
        public void ActiveScene_ReturnsAStringMentioningTheScene()
        {
            // The loaded scene varies, so the test checks only the "Active:" label.
            var output = BuiltInContextProviders.ActiveScene();
            Assert.IsNotNull(output);
            StringAssert.Contains("Active:", output);
        }

        [Test]
        public void PlayMode_InEditMode_ReportsEditMode()
        {
            Assert.AreEqual("Edit mode", BuiltInContextProviders.PlayMode());
        }

        [Test]
        public void UnityInfo_IncludesVersionTargetAndPipeline()
        {
            var output = BuiltInContextProviders.UnityInfo();
            Assert.IsNotNull(output);
            StringAssert.Contains("Unity ", output);
            StringAssert.Contains("Target:", output);
            StringAssert.Contains("Pipeline:", output);
        }

        [Test]
        public void OpenPrefab_OutsidePrefabMode_ReturnsNull()
        {
            Assume.That(PrefabStageUtility.GetCurrentPrefabStage(), Is.Null,
                "This test assumes no prefab stage is active");

            Assert.IsNull(BuiltInContextProviders.OpenPrefab());
        }

        [Test]
        public void SceneRoots_IncludesTestRoot()
        {
            // SetUp put _root in the active scene. The test bed scene may add other roots.
            var output = BuiltInContextProviders.SceneRoots();

            Assert.IsNotNull(output);
            StringAssert.Contains("__BuiltInContextProvidersTestRoot__", output);
        }

        [Test]
        public void Inspector_WithNothingSelected_ReturnsNull()
        {
            Assert.IsNull(BuiltInContextProviders.Inspector());
        }

        [Test]
        public void Inspector_WithGameObjectSelected_DescribesItsComponents()
        {
            UnityEditor.Selection.activeGameObject = _root;
            // Every GameObject has a Transform, so the output always names one.
            var output = BuiltInContextProviders.Inspector();

            Assert.IsNotNull(output);
            StringAssert.Contains("Transform", output);
        }

        [Test]
        public void ConsoleErrors_WithNoErrorsOrWarnings_IsTolerant()
        {
            // Other tests may log warnings, so this checks only that the result is null or not empty.
            var output = BuiltInContextProviders.ConsoleErrors();
            if (output != null)
                Assert.IsNotEmpty(output);
        }

        [Test]
        public void GameViewScreenshot_ReturnsAResult()
        {
            // With a main camera the result is an image, otherwise text. Capture cannot run under nographics.
            if (Camera.main != null && SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("Test scene has a main camera but graphics are unavailable (-nographics)");

            var result = BuiltInContextProviders.GameViewScreenshot();
            Assert.IsNotNull(result);
        }
    }
}
