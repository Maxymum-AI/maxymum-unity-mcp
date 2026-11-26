// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class EditorToolsTests : ToolTestBase
    {
        UnityEngine.Object[] _savedSelection;

        [SetUp]
        public override void SetUp()
        {
            base.SetUp();
            _savedSelection = Selection.objects;
        }

        [TearDown]
        public override void TearDown()
        {
            // Restore the selection after base.TearDown, once the objects under _root are gone.
            base.TearDown();
            Selection.objects = _savedSelection;
        }

        [Test]
        public void GetInfo_ReturnsUnityVersion()
        {
            var info = ParseJson(EditorTools.GetInfo());
            Assert.IsNotNull(info["unityVersion"]);
            Assert.IsNotNull(info["platform"]);
            Assert.AreEqual(EditorApplication.isPlaying, info["isPlaying"].Value<bool>());
        }

        [Test]
        public void GetSelection_ReturnsArray()
        {
            ParseJsonArray(EditorTools.GetSelection());
        }

        [Test]
        public void SetSelection_SelectsExistingGameObject()
        {
            var go = Spawn("selectable", _root.transform);
            AssertSuccess(EditorTools.SetSelection(new[] { PathOf(go) }));
            Assert.AreEqual(go, Selection.activeGameObject);
        }

        [Test]
        public void GetTags_ReturnsAtLeastUntagged()
        {
            var arr = ParseJsonArray(EditorTools.GetTags());
            bool hasUntagged = false;
            foreach (var t in arr)
                if (t.Value<string>() == "Untagged") { hasUntagged = true; break; }
            Assert.IsTrue(hasUntagged);
        }

        [Test]
        public void GetLayers_ReturnsAtLeastDefault()
        {
            var arr = ParseJsonArray(EditorTools.GetLayers());
            bool hasDefault = false;
            foreach (var l in arr)
                if ((string)l["name"] == "Default") { hasDefault = true; break; }
            Assert.IsTrue(hasDefault);
        }

        [Test]
        public void GetPlayModeState_InEditMode_IsPlayingFalse()
        {
            var info = ParseJson(EditorTools.GetPlayModeState());
            Assert.AreEqual(EditorApplication.isPlaying, info["isPlaying"].Value<bool>());
        }

        [Test]
        public void Step_InEditMode_ReturnsWrongMode()
        {
            if (EditorApplication.isPlaying) Assert.Ignore("test only meaningful in Edit mode");
            AssertError(EditorTools.Step(), "WrongMode");
        }

        // editor_step must say how it left the editor, so a model is not surprised by a pause or lost scene changes. The state is passed in, since an EditMode test cannot change play mode.

        [Test]
        public void Step_WhilePlayModeIsStarting_SaysToWait_NotThatTheEditorIsInEditMode()
        {
            var refusal = EditorTools.StepRefusal(isPlaying: false, willBePlaying: true);
            AssertError(refusal, "Conflict");
            StringAssert.Contains("starting", refusal.Content[0].Text);
        }

        [Test]
        public void Step_WhilePlayModeIsStopping_IsRefused()
        {
            var refusal = EditorTools.StepRefusal(isPlaying: true, willBePlaying: false);
            Assert.IsNotNull(refusal, "a step while play mode is stopping has no frame to run, and stepping pauses an exit");
            AssertError(refusal, "Conflict");
            StringAssert.Contains("stopping", refusal.Content[0].Text);
        }

        [Test]
        public void Step_InPlayMode_IsNotRefused()
        {
            Assert.IsNull(EditorTools.StepRefusal(isPlaying: true, willBePlaying: true));
        }

        [Test]
        public void Step_FromARunningGame_SaysItPausedIt()
        {
            var report = ParseJson(EditorTools.StepReport(wasPaused: false, compiling: false));
            Assert.IsFalse(report["wasPaused"].Value<bool>());
            Assert.IsTrue(report["isPaused"].Value<bool>(), "EditorApplication.Step pauses a running game");
            StringAssert.Contains("PAUSED it", report["note"].Value<string>());
            StringAssert.Contains("editor_pause", report["note"].Value<string>());
        }

        [Test]
        public void Step_SaysPlayModeSceneChangesAreDiscardedOnStop()
        {
            var note = ParseJson(EditorTools.StepReport(wasPaused: true, compiling: false))["note"].Value<string>();
            StringAssert.Contains("discarded when play mode stops", note);
            StringAssert.Contains("editor_stop", note);
        }

        [Test]
        public void Step_DuringACompile_WarnsThePlayingSceneMayReset()
        {
            var note = ParseJson(EditorTools.StepReport(wasPaused: true, compiling: true))["note"].Value<string>();
            StringAssert.Contains("compile", note);
        }

        [Test]
        public void ExecuteMenu_UnknownMenu_ReturnsNotFound()
        {
            // ExecuteMenuItem logs an error for a missing menu path.
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("ExecuteMenuItem failed"));
            AssertError(EditorTools.ExecuteMenu("NoSuchMenu/NoSuchItem_xyz"), "NotFound");
        }

        [Test]
        public void Undo_AndRedo_BothSucceed()
        {
            // An empty undo stack answers Conflict, so record a step first.
            var go = Spawn("undo_redo_target", _root.transform);
            Undo.RecordObject(go, "Rename for undo");
            go.name = "undo_redo_renamed";
            Undo.IncrementCurrentGroup();

            AssertSuccess(EditorTools.UndoOp());
            Assert.AreEqual("undo_redo_target", go.name);
            AssertSuccess(EditorTools.RedoOp());
            Assert.AreEqual("undo_redo_renamed", go.name);
        }

        // Undo stack depth

        [Test]
        public void GetUndoHistory_ReturnsCurrentGroupNameAndArrays()
        {
            var info = ParseJson(EditorTools.GetUndoHistory());
            // The arrays come from reflected GetRecords and may be empty, but they must be present.
            Assert.IsNotNull(info["currentGroupName"], "currentGroupName must be present");
            Assert.IsNotNull(info["currentGroup"], "currentGroup (int id) must be present");
            Assert.IsInstanceOf<JArray>(info["undoRecords"], "undoRecords must be an array");
            Assert.IsInstanceOf<JArray>(info["redoRecords"], "redoRecords must be an array");
        }

        [Test]
        public void GetUndoHistory_SeesARegisteredOperation()
        {
            // Where GetRecords is missing, the history says so in note.
            var go = Spawn("undo-history-probe", _root.transform);
            Undo.RegisterCreatedObjectUndo(go, "undo-history-probe-op");

            var info = ParseJson(EditorTools.GetUndoHistory());
            var hasRecords = info["note"] == null || info["note"].Type == JTokenType.Null;
            if (hasRecords)
            {
                var undoRecords = info["undoRecords"] as JArray;
                Assert.IsNotNull(undoRecords);
                Assert.GreaterOrEqual(undoRecords.Count, 1,
                    "a freshly-registered undo op should appear in undoRecords when GetRecords works");
            }
            else
            {
                Assert.Pass("GetRecords unavailable on this Unity version; degraded to currentGroupName only");
            }
        }

        [Test]
        public void RevertToGroup_RollsBackToTargetGroup()
        {
            int baseGroup = Undo.GetCurrentGroup();
            Undo.IncrementCurrentGroup();
            var go = Spawn("revert-probe", _root.transform);
            Undo.RegisterCreatedObjectUndo(go, "revert-probe-op");

            AssertSuccess(EditorTools.RevertToGroup(baseGroup));
            Assert.IsTrue(go == null, "RevertToGroup should roll back the created object");
        }

        // Editor attention and discovery

        [Test]
        public void PingObject_SceneObject_Succeeds()
        {
            var go = Spawn("ping-target", _root.transform);
            var info = ParseJson(EditorTools.PingObject(PathOf(go)));
            Assert.AreEqual("gameObject", info["kind"].Value<string>());
            Assert.AreEqual("ping-target", info["name"].Value<string>());
        }

        [Test]
        public void PingObject_Missing_ReturnsNotFound()
        {
            AssertError(EditorTools.PingObject("No/Such/Object_xyz"), "NotFound");
        }

        [Test]
        public void OpenAsset_Missing_ReturnsNotFound()
        {
            AssertError(EditorTools.OpenAsset("Assets/__definitely_missing__.cs"), "NotFound");
        }

        [Test]
        public void ListWindows_ReturnsAtLeastOneWindowWithTitleAndType()
        {
            var arr = ParseJsonArray(EditorTools.ListWindows());
            Assert.GreaterOrEqual(arr.Count, 1, "at least one editor window should be open during tests");
            var first = arr[0] as JObject;
            Assert.IsNotNull(first["title"], "window entry must have a title");
            Assert.IsNotNull(first["type"], "window entry must have a type");
        }

        [Test]
        public void MenuList_ReturnsNonEmptyList()
        {
            // Every real editor has at least one [MenuItem].
            var info = ParseJson(EditorTools.ListMenus());
            Assert.GreaterOrEqual(info["count"].Value<int>(), 1, "menu_list should find at least one [MenuItem]");
            Assert.IsInstanceOf<JArray>(info["menuPaths"]);
        }

        [Test]
        public void MenuList_FilterNarrowsResults()
        {
            var all = ParseJson(EditorTools.ListMenus());
            int allCount = all["count"].Value<int>();
            if (allCount == 0) Assert.Ignore("no menu items to filter");

            // The full list is not empty, so an empty filtered list proves the filter applies.
            var none = ParseJson(EditorTools.ListMenus("__no_menu_matches_this_filter_xyz__"));
            Assert.AreEqual(0, none["count"].Value<int>(), "a non-matching filter should narrow to zero");
            Assert.Less(none["count"].Value<int>(), allCount, "filtered count must be below the unfiltered count");
        }

        /// <summary>
        /// editor_list_menus is bounded, because every installed package adds menu paths. The bound
        /// can be walked past, since a cap alone would hide the tail.
        /// </summary>
        [Test]
        public void MenuList_IsBoundedAndPagesStablyPastTheBound()
        {
            var first = ParseJson(EditorTools.ListMenus(limit: 5));
            var total = first["totalCount"].Value<int>();
            Assume.That(total > 10, "too few menu items here to page over");

            Assert.AreEqual(5, first["count"].Value<int>(), "count must stay the length of menuPaths");
            Assert.AreEqual(5, ((JArray)first["menuPaths"]).Count);
            Assert.IsTrue(first["truncated"].Value<bool>(), "a capped page did not say there is more");

            var second = ParseJson(EditorTools.ListMenus(offset: 5, limit: 5));
            var seen = new System.Collections.Generic.HashSet<string>();
            foreach (var p in (JArray)first["menuPaths"]) seen.Add(p.Value<string>());
            foreach (var p in (JArray)second["menuPaths"])
                Assert.IsFalse(seen.Contains(p.Value<string>()), "pages overlap: " + p);

            var all = ParseJson(EditorTools.ListMenus(limit: 1000));
            Assert.AreEqual(total, all["totalCount"].Value<int>(), "totalCount moved between calls");
            Assert.LessOrEqual(ParseJson(EditorTools.ListMenus())["count"].Value<int>(), 200,
                "the default call is unbounded");
        }
    }
}
