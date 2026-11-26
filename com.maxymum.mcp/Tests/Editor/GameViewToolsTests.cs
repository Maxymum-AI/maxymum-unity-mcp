// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class GameViewToolsTests : ToolTestBase
    {
        [Test]
        public void SetResolution_ThenGet_RoundTrips()
        {
            using (GameViewSizeListProbe.Capture())
            {
                var set = ParseJson(GameViewTools.SetResolution(640, 480));
                Assert.AreEqual(640, set["width"].Value<int>());
                Assert.AreEqual(480, set["height"].Value<int>());

                var get = ParseJson(GameViewTools.GetResolution());
                Assert.AreEqual(640, get["width"].Value<int>());
                Assert.AreEqual(480, get["height"].Value<int>());
            }
        }

        // An existing entry of the size is reused whatever its name.
        [Test]
        public void AnEntryOfTheSizeTheUserMadeIsSelected_NotAddedAgain()
        {
            using (var list = GameViewSizeListProbe.Capture())
            {
                list.RequireNoEntryOf(1237, 571);
                list.AddCustom("MCP test tablet", 1237, 571);

                var result = ParseJson(GameViewTools.SetResolution(1237, 571));

                Assert.AreEqual(1, list.CountOf(1237, 571), "a second 1237x571 entry was added beside the user's own");
                Assert.AreEqual(1237, result["width"].Value<int>());
                Assert.AreEqual(571, result["height"].Value<int>());
                Assert.AreEqual("MCP test tablet (1237x571)", (string)result["entry"]);
                Assert.IsFalse(result["created"].Value<bool>());
            }
        }

        // Unity resizes the first entry whose name starts with the given label, so "MCP 1237x571" would resize "MCP 1237x5710".
        [Test]
        public void AnEntryWhoseNameStartsWithTheNewLabelIsNotResized()
        {
            using (var list = GameViewSizeListProbe.Capture())
            {
                list.RequireNoEntryOf(1237, 571);
                list.RequireNoEntryOf(1237, 5710);
                list.AddCustom("MCP 1237x5710", 1237, 5710);

                var result = ParseJson(GameViewTools.SetResolution(1237, 571));

                Assert.AreEqual(1, list.CountOf(1237, 5710), "the 1237x5710 entry was resized to the new size");
                Assert.AreEqual(1, list.CountOf(1237, 571));
                Assert.AreEqual(571, result["height"].Value<int>());
                Assert.IsTrue(result["created"].Value<bool>());
            }
        }

        // An entry whose name an earlier entry's name starts with cannot be picked by name, so a new entry is made.
        [Test]
        public void AnEntryHiddenBehindAnEarlierNameIsNotSelectedByName()
        {
            using (var list = GameViewSizeListProbe.Capture())
            {
                list.RequireNoEntryOf(1237, 571);
                list.RequireNoEntryOf(1237, 5710);
                list.AddCustom("", 1237, 5710); // shown as "1237x5710"
                list.AddCustom("", 1237, 571);  // shown as "1237x571", which "1237x5710" starts with

                var result = ParseJson(GameViewTools.SetResolution(1237, 571));

                Assert.AreEqual(1, list.CountOf(1237, 5710), "the 1237x5710 entry was resized to the new size");
                Assert.AreEqual(571, result["height"].Value<int>());
            }
        }
    }

    /// <summary>
    /// Reads the Game view's size list by reflection and restores it on dispose, removing added entries, resetting resized ones and restoring the selection.
    /// The list is saved too, since Unity saves it on every SetCustomRenderingResolution and an unsaved removal leaves test entries behind.
    /// </summary>
    internal sealed class GameViewSizeListProbe : IDisposable
    {
        readonly Assembly _editor = typeof(PlayModeWindow).Assembly;
        readonly object _sizes;
        readonly object _group;
        readonly Type _groupType;
        readonly List<(int width, int height)> _before = new List<(int, int)>();
        readonly EditorWindow _gameView;
        readonly PropertyInfo _selected;
        readonly int _selectedBefore = -1;

        GameViewSizeListProbe(Type sizesType)
        {
            _sizes = typeof(ScriptableSingleton<>).MakeGenericType(sizesType).GetProperty("instance").GetValue(null);
            _group = sizesType.GetProperty("currentGroup").GetValue(_sizes);
            _groupType = _group.GetType();
            for (int i = 0; i < Count; i++) _before.Add((Entry(i).Width, Entry(i).Height));

            var gameViewType = _editor.GetType("UnityEditor.GameView");
            _gameView = gameViewType == null ? null : Resources.FindObjectsOfTypeAll(gameViewType).FirstOrDefault() as EditorWindow;
            _selected = gameViewType?.GetProperty("selectedSizeIndex", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (_gameView != null && _selected != null) _selectedBefore = (int)_selected.GetValue(_gameView);
        }

        public static GameViewSizeListProbe Capture()
        {
            var sizesType = typeof(PlayModeWindow).Assembly.GetType("UnityEditor.GameViewSizes");
            if (sizesType == null) Assert.Ignore("this Unity version has no GameViewSizes to read");
            return new GameViewSizeListProbe(sizesType);
        }

        public int Count => (int)_groupType.GetMethod("GetTotalCount").Invoke(_group, null);

        public (string Text, bool IsFixed, int Width, int Height) Entry(int index)
        {
            var size = _groupType.GetMethod("GetGameViewSize").Invoke(_group, new object[] { index });
            var t = size.GetType();
            return ((string)t.GetProperty("displayText").GetValue(size),
                t.GetProperty("sizeType").GetValue(size).ToString() == "FixedResolution",
                (int)t.GetProperty("width").GetValue(size),
                (int)t.GetProperty("height").GetValue(size));
        }

        public int CountOf(int width, int height) =>
            Enumerable.Range(0, Count).Select(Entry).Count(e => e.IsFixed && e.Width == width && e.Height == height);

        // An entry of the size left by an earlier, interrupted run would change what these tests see.
        public void RequireNoEntryOf(int width, int height)
        {
            var found = Enumerable.Range(0, Count).Select(Entry).FirstOrDefault(e => e.IsFixed && e.Width == width && e.Height == height);
            if (found.Text != null)
                Assert.Fail($"arrangement: the Game view's size list already holds '{found.Text}'; remove it from the Game view's size menu");
        }

        public void AddCustom(string label, int width, int height)
        {
            var sizeType = _editor.GetType("UnityEditor.GameViewSize");
            var kindType = _editor.GetType("UnityEditor.GameViewSizeType");
            var size = sizeType.GetConstructor(new[] { kindType, typeof(int), typeof(int), typeof(string) })
                .Invoke(new object[] { Enum.Parse(kindType, "FixedResolution"), width, height, label });
            _groupType.GetMethod("AddCustomSize").Invoke(_group, new[] { size });
        }

        public void Dispose()
        {
            for (int i = Count - 1; i >= _before.Count; i--)
                _groupType.GetMethod("RemoveCustomSize").Invoke(_group, new object[] { i });
            for (int i = 0; i < _before.Count; i++)
            {
                var size = _groupType.GetMethod("GetGameViewSize").Invoke(_group, new object[] { i });
                var t = size.GetType();
                if ((int)t.GetProperty("width").GetValue(size) != _before[i].width) t.GetProperty("width").SetValue(size, _before[i].width);
                if ((int)t.GetProperty("height").GetValue(size) != _before[i].height) t.GetProperty("height").SetValue(size, _before[i].height);
            }
            _sizes.GetType().GetMethod("SaveToHDD").Invoke(_sizes, null);
            if (_selectedBefore >= 0 && _selectedBefore < Count)
            {
                _selected.SetValue(_gameView, _selectedBefore);
                _gameView.Repaint();
            }
        }
    }
}
