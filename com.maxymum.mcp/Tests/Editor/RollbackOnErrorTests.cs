// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Threading.Tasks;
using Maxymum.Mcp.Editor.Unity;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Checks an error result means nothing changed. A failed call has its Undo records rolled back and its hint says so, and a call that changed nothing leaves the history alone.</summary>
    [TestFixture]
    public class RollbackOnErrorTests : ToolTestBase
    {
        const string Original = "RollbackProbe";
        GameObject _target;

        public override void SetUp()
        {
            base.SetUp();
            Undo.ClearAll();
            if (!UndoRecords.TryRead(out _, out _))
                Assert.Ignore("Undo.GetRecords is not available on this Unity version");
            _target = new GameObject(Original);
            _target.transform.SetParent(_root.transform);
            Probes.Target = _target;
        }

        public override void TearDown()
        {
            Probes.Target = null;
            base.TearDown();
        }

        static JObject Body(McpToolResult r)
        {
            Assert.IsTrue(r.IsError, "expected an error result");
            return JObject.Parse(r.Content[0].Text);
        }

        static Task<McpToolResult> Call(string probe) =>
            InvokeAsync(typeof(Probes).GetMethod(probe), null);

        [Test]
        public async Task ACallThatChangesSomethingThenFails_IsRolledBack_AndTheHintSaysSo()
        {
            var body = Body(await Call(nameof(Probes.RenameThenFail)));

            Assert.AreEqual(Original, _target.name, "the failed call's change was left in place");
            StringAssert.Contains("undone", body["hint"]?.Value<string>() ?? "", "the caller is not told the change was undone");
            StringAssert.StartsWith("Bad value", body["hint"].Value<string>(), "the tool's own hint must come first");
        }

        [Test]
        public async Task AToolThatOpensItsOwnUndoGroups_IsRolledBackWhole()
        {
            Body(await Call(nameof(Probes.TwoGroupsThenFail)));

            Assert.AreEqual(Original, _target.name);
            Assert.AreEqual(0, _target.transform.childCount, "the child created in the tool's second group was left behind");
        }

        [Test]
        public async Task AnAsyncCallThatFailsAfterAnAwait_IsRolledBack()
        {
            var body = Body(await Call(nameof(Probes.RenameAwaitThenFail)));

            Assert.AreEqual(Original, _target.name);
            StringAssert.Contains("undone", body["hint"]?.Value<string>() ?? "");
        }

        [Test]
        public async Task ACallThatThrowsAfterChangingSomething_IsRolledBack_AndTheUnexpectedHintSaysSo()
        {
            Exception thrown = null;
            try { await Call(nameof(Probes.RenameThenThrow)); }
            catch (Exception ex) { thrown = ex; }

            Assert.IsNotNull(thrown, "the exception must still reach the handler that reports it");
            Assert.AreEqual(Original, _target.name, "the throwing call's change was left in place");
            var cause = thrown.InnerException ?? thrown;
            StringAssert.Contains("undone", ToolError.UnexpectedHint(cause));
        }

        [Test]
        public async Task AFailedCallThatChangedNothing_SaysNothingAboutUndo_AndKeepsTheRedoStack()
        {
            var made = new GameObject("RollbackRedo");
            Undo.RegisterCreatedObjectUndo(made, "create for redo");
            Undo.IncrementCurrentGroup();
            Undo.PerformUndo();
            UndoRecords.TryRead(out _, out var redoBefore);
            Assert.Greater(redoBefore.Count, 0, "precondition: something to redo");

            var body = Body(await Call(nameof(Probes.FailWithoutChanging)));

            StringAssert.DoesNotContain("undone", body["hint"]?.Value<string>() ?? "");
            UndoRecords.TryRead(out _, out var redoAfter);
            Assert.AreEqual(redoBefore.Count, redoAfter.Count, "a failed read-only call touched the redo stack");
        }

        [Test]
        public async Task ASuccessfulCallIsNotRolledBack()
        {
            var result = await Call(nameof(Probes.RenameAndSucceed));

            Assert.IsFalse(result.IsError);
            Assert.AreEqual("Renamed", _target.name);
        }

        [Test]
        public async Task AFailureAfterAnotherCallRanMeanwhile_UndoesNothing_AndSaysSo()
        {
            // Rolling back down to this call's group would also revert the other call's work.
            var body = Body(await Call(nameof(Probes.RenameLetAnotherCallRunThenFail)));

            Assert.AreEqual("Renamed by the other call", _target.transform.GetChild(0).name,
                "the other call's change was rolled back with the failed one");
            StringAssert.Contains(CallRollback.KeptMixedNote, body["hint"]?.Value<string>() ?? "");
        }

        // A person working while an async tool waits

        // Unity advances the undo group on every mouse down and key down.
        static void PersonActs(System.Action act)
        {
            Undo.IncrementCurrentGroup();
            act();
            Undo.FlushUndoRecordObjects();
        }

        async Task<JObject> CallAndActWhileItWaits(System.Action personActs)
        {
            Probes.Release = new TaskCompletionSource<bool>();
            // Resume asynchronously, or the person would act inside the tool body.
            Probes.Waiting = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var call = Call(nameof(Probes.RenameWaitThenFail));
            await Probes.Waiting.Task;
            personActs();
            Probes.Release.SetResult(true);
            return Body(await call);
        }

        [Test]
        public async Task APersonsEditWhileTheCallWaits_SurvivesItsFailure()
        {
            var made = (GameObject)null;
            var body = await CallAndActWhileItWaits(() => PersonActs(() =>
            {
                made = new GameObject("PersonsObject");
                Undo.RegisterCreatedObjectUndo(made, "Create PersonsObject");
            }));

            Assert.IsTrue(made != null, "the person's object was deleted by the call's rollback");
            Assert.AreEqual("Changed", _target.name, "nothing may be reverted when the records are mixed");
            StringAssert.Contains(CallRollback.KeptMixedNote, body["hint"]?.Value<string>() ?? "");
            UnityEngine.Object.DestroyImmediate(made);
        }

        [Test]
        public async Task AnUndoThenASameNamedRecord_IsNotMistakenForTheCalls()
        {
            // The undo list ends as it did after the body, so only the moved group tells the records apart.
            var body = await CallAndActWhileItWaits(() =>
            {
                PersonActs(() => Undo.PerformUndo());
                PersonActs(() => { Undo.RecordObject(_target, "probe rename"); _target.name = "ByPerson"; });
            });

            Assert.AreEqual("ByPerson", _target.name, "the person's rename was reverted as if it were the call's");
            StringAssert.Contains(CallRollback.KeptDisturbedNote, body["hint"]?.Value<string>() ?? "");
        }

        // Not [McpTool]s: CreateHandler binds any static method, and these must not be discovered.
        // Target is set and cleared by each test.
        [NoAutoStaticsCleanup]
        public static class Probes
        {
            public static GameObject Target;
            public static TaskCompletionSource<bool> Waiting, Release;

            public static async Task<object> RenameWaitThenFail()
            {
                Rename("Changed");
                Waiting.SetResult(true);
                await Release.Task;
                return ToolError.InvalidArgument("Something was wrong.");
            }

            static void Rename(string to)
            {
                Undo.RecordObject(Target, "probe rename");
                Target.name = to;
            }

            public static object RenameThenFail()
            {
                Rename("Changed");
                return ToolError.InvalidArgument("Something was wrong.", hint: "Bad value; pass another.");
            }

            public static object TwoGroupsThenFail()
            {
                Rename("Changed");
                Undo.IncrementCurrentGroup();
                var child = new GameObject("ProbeChild");
                Undo.RegisterCreatedObjectUndo(child, "probe child");
                Undo.SetTransformParent(child.transform, Target.transform, "probe child");
                return ToolError.InvalidArgument("Something was wrong.");
            }

            public static async Task<object> RenameAwaitThenFail()
            {
                Rename("Changed");
                await Task.Delay(10);
                return ToolError.InvalidArgument("Something was wrong.");
            }

            public static object RenameThenThrow()
            {
                Rename("Changed");
                throw new InvalidOperationException("probe failure");
            }

            public static object FailWithoutChanging() =>
                ToolError.InvalidArgument("Something was wrong.");

            public static object RenameAndSucceed()
            {
                Rename("Renamed");
                return "ok";
            }

            public static object RenameChild()
            {
                var child = Target.transform.GetChild(0).gameObject;
                Undo.RecordObject(child, "other call");
                child.name = "Renamed by the other call";
                return "ok";
            }

            public static async Task<object> RenameLetAnotherCallRunThenFail()
            {
                var child = new GameObject("ProbeChild");
                child.transform.SetParent(Target.transform);
                Rename("Changed");
                await UnityToolRegistration.CreateHandler(typeof(Probes).GetMethod(nameof(RenameChild)))
                    .Invoke(new JObject(), default);
                return ToolError.InvalidArgument("Something was wrong.");
            }
        }
    }
}
