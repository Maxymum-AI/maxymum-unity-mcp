// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

#if MAXYMUM_HAS_TEST_FRAMEWORK
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.TestTools.TestRunner.Api;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Feeds TestRunnerApi callbacks into TestRunResultStore. The static constructor registers again on every domain load because a reload drops the old registration.</summary>
    [InitializeOnLoad]
    // Run state lives in SessionState, and RunEnded's listeners subscribe again on every domain load.
    [global::Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
    internal static class TestRunListener
    {
        /// <summary>True between a run's start and its end. Kept in SessionState because an EditMode run reloads scripts when a fixture writes assets. A run that ends with no callback stops counting after ActivityTimeout without test activity.</summary>
        internal static bool RunInProgress =>
            CountsAsRunning(SessionState.GetBool(RunInProgressKey, false),
                            new DateTime(long.TryParse(SessionState.GetString(LastActivityKey, "0"), out var t) ? t : 0, DateTimeKind.Utc),
                            DateTime.UtcNow);

        const string RunInProgressKey = "MaxymumMcp.TestRunInProgress";
        const string LastActivityKey = "MaxymumMcp.TestRunLastActivityUtc";
        static readonly TimeSpan ActivityTimeout = TimeSpan.FromMinutes(10);

        internal static bool CountsAsRunning(bool flag, DateTime lastActivityUtc, DateTime nowUtc) =>
            flag && nowUtc - lastActivityUtc < ActivityTimeout;

        static void SetRunInProgress(bool running)
        {
            // A fixture's fake run must not start or end the real one.
            if (TestRunResultStore.IsRedirectedForTesting) return;
            SessionState.SetBool(RunInProgressKey, running);
            NoteActivity();
        }

        static void NoteActivity() => SessionState.SetString(LastActivityKey, DateTime.UtcNow.Ticks.ToString());

        /// <summary>Raised on the main thread when a run ends.</summary>
        internal static event Action RunEnded;

        internal static void NoteRunEnded()
        {
            if (TestRunResultStore.IsRedirectedForTesting) return;
            if (!SessionState.GetBool(RunInProgressKey, false)) return;
            SetRunInProgress(false);
            try { RunEnded?.Invoke(); }
            catch (Exception ex) { Debug.LogWarning($"[Maxymum MCP] Something waiting for the test run to end failed. {ex}"); }
        }

        static TestRunListener()
        {
            var api = ScriptableObject.CreateInstance<TestRunnerApi>();
            api.RegisterCallbacks(new Callbacks());
        }

        internal sealed class Callbacks : ICallbacks
        {
            public void RunStarted(ITestAdaptor testsToRun)
            {
                SetRunInProgress(true);
                TestRunResultStore.BeginRun(testsToRun?.TestMode.ToString());
            }

            public void RunFinished(ITestResultAdaptor result)
            {
                if (result == null) return;
                // Per test events can be lost across a domain reload, so collect failures from the full tree.
                var failures = new List<TestRunResultStore.TestEntry>();
                CollectFailures(result, failures);
                TestRunResultStore.CompleteRun(
                    result.PassCount, result.FailCount, result.SkipCount, result.InconclusiveCount,
                    result.Duration, failures);
                NoteRunEnded();
            }

            public void TestStarted(ITestAdaptor test) => NoteActivity();

            public void TestFinished(ITestResultAdaptor result)
            {
                NoteActivity();
                if (result?.Test == null || result.Test.HasChildren) return; // leaf results only
                TestRunResultStore.RecordTest(ToEntry(result));
            }

            static void CollectFailures(ITestResultAdaptor node, List<TestRunResultStore.TestEntry> into)
            {
                if (node == null) return;
                if (node.Test != null && !node.Test.HasChildren)
                {
                    if (node.TestStatus == TestStatus.Failed) into.Add(ToEntry(node));
                    return;
                }
                if (node.Children == null) return;
                foreach (var child in node.Children) CollectFailures(child, into);
            }

            static TestRunResultStore.TestEntry ToEntry(ITestResultAdaptor result) =>
                new TestRunResultStore.TestEntry
                {
                    name = result.Test?.Name,
                    fullName = result.FullName,
                    status = result.TestStatus.ToString(),
                    durationSeconds = result.Duration,
                    message = result.Message,
                    stackTrace = result.StackTrace,
                };
        }
    }
}
#else
using System;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Stands in for the listener in a project without the Test Framework, where no test run can start or end.</summary>
    internal static class TestRunListener
    {
        internal static bool RunInProgress => false;

        internal static event Action RunEnded { add { } remove { } }

        internal static void NoteRunEnded() { }
    }
}
#endif
