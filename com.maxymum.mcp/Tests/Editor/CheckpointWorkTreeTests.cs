// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Unity rewrites a fresh .meta with an exclusive open, and git reading the same file holds it
    /// open. A checkpoint runs whenever a client opens an MCP session, so a call that changes things
    /// waits for the snapshot, and a session snapshot asked for during a test run is taken when the
    /// run ends.
    /// </summary>
    [TestFixture]
    public class CheckpointWorkTreeTests : ToolTestBase
    {
        const string ProbeName = "__CheckpointGateProbe__";

        [TearDown]
        public void RemoveProbe()
        {
            var go = GameObject.Find(ProbeName);
            if (go != null) UnityEngine.Object.DestroyImmediate(go);
        }

        static Task<McpToolResult> CreateProbe() =>
            InvokeAsync(typeof(GameObjectTools).GetMethod(nameof(GameObjectTools.Create)), new JObject { ["name"] = ProbeName });

        static IEnumerator Frames(int n) { for (int i = 0; i < n; i++) yield return null; }

        static IEnumerator Until(Func<bool> done, double seconds = 20)
        {
            var until = DateTime.UtcNow.AddSeconds(seconds);
            while (!done() && DateTime.UtcNow < until) yield return null;
            Assert.IsTrue(done(), "timed out");
        }

        [UnityTest]
        public IEnumerator AWriteWaitsWhileTheCheckpointStoreReadsTheProject()
        {
            var held = new ManualResetEventSlim();
            var release = new ManualResetEventSlim();
            var holder = Task.Run(() => { using (GitCheckpointStore.Hold("a test holding the store")) { held.Set(); release.Wait(10000); } });
            Assert.IsTrue(held.Wait(5000), "the store was not taken");

            Task<McpToolResult> call = null;
            try
            {
                call = CreateProbe();
                yield return Frames(10);
                Assert.IsNull(GameObject.Find(ProbeName), "the tool ran while the store was reading the project");
            }
            finally
            {
                release.Set();
            }
            yield return Until(() => call.IsCompleted && holder.IsCompleted);
            AssertSuccess(call.Result);
            Assert.IsNotNull(GameObject.Find(ProbeName), "the tool never ran after the store was free");
        }

        [UnityTest]
        public IEnumerator AReadOnlyCallDoesNotWait()
        {
            var held = new ManualResetEventSlim();
            var release = new ManualResetEventSlim();
            var holder = Task.Run(() => { using (GitCheckpointStore.Hold("a test holding the store")) { held.Set(); release.Wait(10000); } });
            Assert.IsTrue(held.Wait(5000), "the store was not taken");
            try
            {
                var call = InvokeAsync(typeof(SceneTools).GetMethod(nameof(SceneTools.GetActive)), new JObject());
                yield return Until(() => call.IsCompleted, seconds: 5);
                AssertSuccess(call.Result);
            }
            finally
            {
                release.Set();
            }
            yield return Until(() => holder.IsCompleted);
        }

        // A script reload during a run resets a static, so the run-in-progress flag is kept in
        // SessionState, which a reload keeps.
        [Test]
        public void TheRunInProgressSurvivesAScriptReload()
        {
            Assert.IsTrue(UnityEditor.SessionState.GetBool("MaxymumMcp.TestRunInProgress", false),
                "a test run in progress is not recorded where a script reload keeps it");
        }

        // Another fixture's fake run uses a redirected results store and must not end the real run's flag.
        [Test]
        public void AFixturesFakeRunDoesNotEndTheRealRun()
        {
            const string key = "MaxymumMcp.TestRunInProgress";
            var wasRunning = UnityEditor.SessionState.GetBool(key, false);
            var temp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fake-run-" + Guid.NewGuid().ToString("N") + ".json");
            TestRunResultStore.OverridePathForTesting(temp);
            try
            {
                new TestRunListener.Callbacks().RunStarted(null);
                TestRunListener.NoteRunEnded();
                Assert.AreEqual(wasRunning, UnityEditor.SessionState.GetBool(key, false), "a fixture's fake run changed the real run's state");
            }
            finally
            {
                TestRunResultStore.ClearForTesting();
                TestRunResultStore.OverridePathForTesting(null);
                UnityEditor.SessionState.SetBool(key, wasRunning);
                try { System.IO.File.Delete(temp); } catch (System.IO.IOException) { }
            }
        }

        // A run that ends with no callback (cancelled from the Test Runner window) must not hold
        // session checkpoints back for the rest of the editor session.
        [Test]
        public void ARunWithNoTestActivityForTenMinutesNoLongerCounts()
        {
            var now = new DateTime(2026, 10, 6, 12, 0, 0, DateTimeKind.Utc);
            Assert.IsTrue(TestRunListener.CountsAsRunning(true, now.AddMinutes(-9), now));
            Assert.IsFalse(TestRunListener.CountsAsRunning(true, now.AddMinutes(-11), now));
            Assert.IsFalse(TestRunListener.CountsAsRunning(false, now, now));
        }

        [UnityTest]
        public IEnumerator ASessionCheckpointAskedForDuringATestRunWaitsForTheRunToEnd()
        {
            if (!McpServerBootstrap.AutoCheckpointEnabled || !GitCheckpointStore.IsGitAvailable)
                Assert.Ignore("automatic checkpoints are off, or git is missing");
            var state = typeof(CheckpointTools).GetField("s_sessionCheckpoint", BindingFlags.NonPublic | BindingFlags.Static);
            yield return Until(() => (int)state.GetValue(null) == 0, seconds: 60);   // none of ours or a client's running

            // This is a test run, so the request must not start git now.
            CheckpointTools.RequestSessionCheckpoint();
            var started = (int)state.GetValue(null) != 0;
            yield return Until(() => (int)state.GetValue(null) == 0, seconds: 120);   // never leave git running into later tests
            Assert.IsFalse(started, "a session checkpoint started in the middle of a test run");
        }
    }
}
