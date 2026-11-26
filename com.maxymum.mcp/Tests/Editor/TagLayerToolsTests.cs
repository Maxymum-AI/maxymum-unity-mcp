// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    // These tools edit ProjectSettings/TagManager.asset, so TearDown removes the test names even after a failure.
    [TestFixture]
    public class TagLayerToolsTests : ToolTestBase
    {
        const string TestTag = "__McpTestTag__";
        const string TestLayer = "__McpTestLayer__";
        const string TestSortLayer = "__McpTestSortLayer__";

        [TearDown]
        public override void TearDown()
        {
            if (InternalEditorUtility.tags.Contains(TestTag)) InternalEditorUtility.RemoveTag(TestTag);
            LayerTools.Remove(TestLayer);            // returns NotFound if already gone
            SortingLayerTools.Remove(TestSortLayer);
            base.TearDown();
        }

        static bool SortingLayerExistsFresh(string name)
        {
            // SortingLayer.layers can be cached, so read a fresh SerializedObject.
            var so = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset")[0]);
            var sl = so.FindProperty("m_SortingLayers");
            for (int i = 0; i < sl.arraySize; i++)
                if (sl.GetArrayElementAtIndex(i).FindPropertyRelative("name").stringValue == name) return true;
            return false;
        }

        // Tags

        [Test]
        public void TagCreate_AddsTag()
        {
            AssertSuccess(TagTools.Create(TestTag));
            Assert.Contains(TestTag, InternalEditorUtility.tags);
        }

        [Test]
        public void TagCreate_Duplicate_ReturnsConflict()
        {
            AssertSuccess(TagTools.Create(TestTag));
            AssertError(TagTools.Create(TestTag), "Conflict");
        }

        [Test]
        public void TagRemove_Builtin_ReturnsInvalidArgument()
        {
            AssertError(TagTools.Remove("MainCamera"), "InvalidArgument");
        }

        [Test]
        public void TagRemove_Unknown_ReturnsNotFound()
        {
            AssertError(TagTools.Remove("__no_such_tag_xyz__"), "NotFound");
        }

        [Test]
        public void TagCreateThenRemove_RoundTrips()
        {
            AssertSuccess(TagTools.Create(TestTag));
            AssertSuccess(TagTools.Remove(TestTag));
            Assert.IsFalse(InternalEditorUtility.tags.Contains(TestTag));
        }

        // Layers

        [Test]
        public void LayerCreate_AddsLayer()
        {
            AssertSuccess(LayerTools.Create(TestLayer));
            Assert.Contains(TestLayer, InternalEditorUtility.layers);
        }

        [Test]
        public void LayerCreate_Duplicate_ReturnsConflict()
        {
            AssertSuccess(LayerTools.Create(TestLayer));
            AssertError(LayerTools.Create(TestLayer), "Conflict");
        }

        [Test]
        public void LayerCreate_BadSlot_ReturnsInvalidArgument()
        {
            AssertError(LayerTools.Create(TestLayer, slot: 3), "InvalidArgument");
        }

        [Test]
        public void LayerRemove_Builtin_ReturnsInvalidArgument()
        {
            // Default is layer 0, which Unity does not let anyone remove.
            AssertError(LayerTools.Remove("Default"), "InvalidArgument");
        }

        [Test]
        public void LayerCreateThenRemove_RoundTrips()
        {
            AssertSuccess(LayerTools.Create(TestLayer));
            AssertSuccess(LayerTools.Remove(TestLayer));
            Assert.IsFalse(InternalEditorUtility.layers.Contains(TestLayer));
        }

        // Sorting layers

        [Test]
        public void SortingLayerList_ReturnsArray()
        {
            ParseJsonArray(SortingLayerTools.List());
        }

        [Test]
        public void SortingLayerCreate_AddsLayer()
        {
            var info = ParseJson(SortingLayerTools.Create(TestSortLayer));
            Assert.AreEqual(TestSortLayer, info["name"].Value<string>());
            Assert.AreNotEqual(0, info["uniqueID"].Value<int>());
            Assert.IsTrue(SortingLayerExistsFresh(TestSortLayer));
        }

        [Test]
        public void SortingLayerRemove_Default_ReturnsInvalidArgument()
        {
            AssertError(SortingLayerTools.Remove("Default"), "InvalidArgument");
        }

        [Test]
        public void SortingLayerCreateThenRemove_RoundTrips()
        {
            AssertSuccess(SortingLayerTools.Create(TestSortLayer));
            AssertSuccess(SortingLayerTools.Remove(TestSortLayer));
            Assert.IsFalse(SortingLayerExistsFresh(TestSortLayer));
        }

        [Test]
        public void RemovingALayerCountsTheObjectsStillOnIt()
        {
            AssertSuccess(LayerTools.Create(TestLayer));
            var go = Spawn("Ly2", _root.transform);
            go.layer = LayerMask.NameToLayer(TestLayer);

            var text = ResultText(LayerTools.Remove(TestLayer));

            StringAssert.Contains("1", text);
            StringAssert.Contains("still", text, "objects keep the layer index after removal and nothing said so: " + text);
        }
    }
}
