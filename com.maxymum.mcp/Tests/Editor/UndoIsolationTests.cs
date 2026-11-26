// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Tools;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// What one undo step covers. Each MCP call is its own undo group, a read-only script_evaluate
    /// keeps the redo stack, and undo and redo say when there is nothing to do.
    /// </summary>
    [TestFixture]
    public class UndoIsolationTests : ToolTestBase
    {
        public override void SetUp()
        {
            base.SetUp();
            Undo.ClearAll();
            if (!UndoRecords.TryRead(out _, out _))
                Assert.Ignore("Undo.GetRecords is not available on this Unity version");
        }

        static int UndoCount() { UndoRecords.TryRead(out var u, out _); return u.Count; }
        static int RedoCount() { UndoRecords.TryRead(out _, out var r); return r.Count; }

        [Test]
        public async Task EachDispatchedCallIsItsOwnUndoStep()
        {
            var create = typeof(GameObjectTools).GetMethod(nameof(GameObjectTools.Create));
            AssertSuccess(await InvokeAsync(create, new { name = "UndoIso_A", parentPath = PathOf(_root) }));
            AssertSuccess(await InvokeAsync(create, new { name = "UndoIso_B", parentPath = PathOf(_root) }));
            Assert.IsNotNull(_root.transform.Find("UndoIso_A"));
            Assert.IsNotNull(_root.transform.Find("UndoIso_B"));

            Undo.PerformUndo();

            Assert.IsNull(_root.transform.Find("UndoIso_B"), "the second call was not undone");
            Assert.IsNotNull(_root.transform.Find("UndoIso_A"),
                "one undo reverted BOTH calls — they shared an undo group");
        }

        [Test]
        public void AGroupNothingWasRecordedIntoLeavesTheRedoStackAlone()
        {
            var go = new GameObject("UndoIso_Redo");
            Undo.RegisterCreatedObjectUndo(go, "create for redo");
            go.transform.SetParent(_root.transform);
            Undo.IncrementCurrentGroup();
            Undo.PerformUndo();
            var redoBefore = RedoCount();
            Assert.Greater(redoBefore, 0, "precondition: something to redo");

            var group = ConditionalUndoGroup.Open();
            // A read only evaluation runs here and records nothing.
            Assert.IsFalse(group.Close("MCP Evaluate"), "nothing was recorded, so there is no group to roll back");

            Assert.AreEqual(redoBefore, RedoCount(), "a read-only evaluation wiped the redo stack");
        }

        // Control for the test above. Without it, that test would pass on a Unity version where naming the group is harmless.
        [Test]
        public void Control_NamingAnEmptyGroupUpFrontDoesWipeTheRedoStack()
        {
            var go = new GameObject("UndoIso_Control");
            Undo.RegisterCreatedObjectUndo(go, "create for control");
            Undo.IncrementCurrentGroup();
            Undo.PerformUndo();
            Assert.Greater(RedoCount(), 0, "precondition: something to redo");

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("MCP Evaluate");

            if (RedoCount() > 0)
                Assert.Inconclusive("On this Unity version naming an empty group keeps the redo stack.");
            Assert.AreEqual(0, RedoCount());
        }

        // An undo inside the group shrinks the undo list, which a count check reads as a recording. Naming that empty group would wipe the redo entry the undo made.
        [Test]
        public void AGroupThatOnlyUndoesLeavesTheRedoStackAlone()
        {
            var go = new GameObject("UndoIso_UndoOnly");
            Undo.RegisterCreatedObjectUndo(go, "create for undo-only");
            go.transform.SetParent(_root.transform);
            Undo.IncrementCurrentGroup();

            var group = ConditionalUndoGroup.Open();
            Undo.IncrementCurrentGroup(); // the dispatcher's own group for the editor_undo_op step
            Undo.PerformUndo();
            var redoBefore = RedoCount();
            Assert.Greater(redoBefore, 0, "precondition: the undo made a redo entry");

            Assert.IsFalse(group.Close("Batch execute"), "an undo is not a recording, so there is no group to name");
            Assert.AreEqual(redoBefore, RedoCount(), "a batch wiped the redo entry of the step it had just undone");

            Undo.PerformRedo();
            var restored = GameObject.Find("UndoIso_UndoOnly");
            Assert.IsNotNull(restored, "the undone step could no longer be redone");
            Object.DestroyImmediate(restored);
        }

        // An undo then a recording leaves the count level, which a count check reads as nothing recorded. A snippet that then throws must still roll back.
        [Test]
        public void AGroupThatUndoesThenRecordsIsStillOneStepToRollBack()
        {
            var undone = new GameObject("UndoIso_Undone");
            Undo.RegisterCreatedObjectUndo(undone, "create before the group");
            undone.transform.SetParent(_root.transform);
            Undo.IncrementCurrentGroup();
            var countAtOpen = UndoCount();

            var group = ConditionalUndoGroup.Open();
            Undo.PerformUndo();
            var made = new GameObject("UndoIso_MadeInGroup");
            Undo.RegisterCreatedObjectUndo(made, "create inside the group");
            made.transform.SetParent(_root.transform);
            Assert.AreEqual(countAtOpen, UndoCount(), "precondition: one step undone and one recorded");

            Assert.IsTrue(group.Close("MCP Evaluate"), "the group recorded a step, so there is one to roll back");
            Undo.PerformUndo();
            Assert.IsTrue(made == null, "one undo must revert what the group recorded");
        }

        [Test]
        public void ARecordedGroupIsOneNamedStepThatRevertsEverythingInIt()
        {
            var group = ConditionalUndoGroup.Open();
            var a = new GameObject("UndoIso_C1");
            Undo.RegisterCreatedObjectUndo(a, "c1");
            Undo.IncrementCurrentGroup();
            var b = new GameObject("UndoIso_C2");
            Undo.RegisterCreatedObjectUndo(b, "c2");
            Assert.IsTrue(group.Close("MCP Evaluate"));
            Assert.AreEqual("MCP Evaluate", Undo.GetCurrentGroupName());

            Undo.PerformUndo();
            Assert.IsTrue(a == null && b == null, "one undo must revert everything the group recorded");
        }

        [Test]
        public void RedoWithNothingToRedoSaysSo()
        {
            AssertError(EditorTools.RedoOp(), "Conflict");
        }

        [Test]
        public void UndoWithNothingToUndoSaysSo()
        {
            AssertError(EditorTools.UndoOp(), "Conflict");
        }

        [Test]
        public void UndoAndRedoReportTheStepTheyActedOn()
        {
            var go = new GameObject("UndoIso_Named");
            Undo.RegisterCreatedObjectUndo(go, "Create UndoIso_Named");
            Undo.IncrementCurrentGroup();

            StringAssert.Contains("Create UndoIso_Named", ResultText(EditorTools.UndoOp()));
            Assert.IsTrue(go == null);
            StringAssert.Contains("Create UndoIso_Named", ResultText(EditorTools.RedoOp()));
            var restored = GameObject.Find("UndoIso_Named");
            Assert.IsNotNull(restored);
            Object.DestroyImmediate(restored);
        }
    }
}
