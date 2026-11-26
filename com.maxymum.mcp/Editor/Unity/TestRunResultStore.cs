// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Stores the last test run's results without test framework types. Persisted under Temp so results survive domain reloads and editor restarts.</summary>
    [NoAutoStaticsCleanup]
    internal static partial class TestRunResultStore
    {
        internal sealed class TestEntry
        {
            public string name;
            public string fullName;
            public string status;
            public double durationSeconds;
            public string message;
            public string stackTrace;
        }

        internal sealed class Snapshot
        {
            public string status = "none";
            public string testMode;
            // Id TestRunnerApi.Execute returned. Only runs started through test_run_* have one, and a run can be cancelled only by it.
            public string runGuid;
            public bool cancelRequested;
            public string startedAtUtc;
            public string finishedAtUtc;
            public double durationSeconds;
            public int total;
            public int passed;
            public int failed;
            public int skipped;
            public int inconclusive;
            public List<TestEntry> failures = new List<TestEntry>();
        }

        const int MaxStoredFailures = 100;
        const int MaxTextLength = 4000;
        static readonly TimeSpan WriteThrottle = TimeSpan.FromSeconds(1);

        static Snapshot s_current;
        static string s_pathOverride;
        static DateTime s_lastWriteUtc;
        // Execute may report the run start before or after it returns the id, so the id waits here until BeginRun takes it. It sits in SessionState because entering play mode reloads the domain between the two.
        const string PendingRunGuidKey = "MaxymumMcp.TestRuns.PendingRunGuid";

        // A redirected store parks under a key of its own, so a fixture can never take or erase
        // the id of the real run executing the suite.
        static string PendingRunGuidSessionKey =>
            s_pathOverride == null ? PendingRunGuidKey : PendingRunGuidKey + "|" + s_pathOverride;

        /// <summary>Fired on the main thread when a run completes, after the snapshot is persisted.</summary>
        internal static event Action RunCompleted;

        static string FilePath => s_pathOverride ?? McpPaths.Temp("test-results.json");

        internal static void BeginRun(string testMode)
        {
            s_current = new Snapshot
            {
                status = "running",
                testMode = testMode,
                startedAtUtc = DateTime.UtcNow.ToString("o"),
                runGuid = TakePendingRunGuid(),
            };
            Write(force: true);
        }

        // Erased on read so a later run from the Test Runner window cannot inherit it.
        static string TakePendingRunGuid()
        {
            var guid = UnityEditor.SessionState.GetString(PendingRunGuidSessionKey, "");
            UnityEditor.SessionState.EraseString(PendingRunGuidSessionKey);
            return string.IsNullOrEmpty(guid) ? null : guid;
        }

        /// <summary>Record the id TestRunnerApi.Execute returned for a run we started.</summary>
        internal static void RecordRunGuid(string guid)
        {
            if (string.IsNullOrEmpty(guid)) return;
            if (s_current != null && s_current.status == "running" && s_current.runGuid == null)
            {
                // The run was reported as started before Execute returned.
                s_current.runGuid = guid;
                Write(force: true);
                return;
            }
            UnityEditor.SessionState.SetString(PendingRunGuidSessionKey, guid);
        }

        /// <summary>End the run as cancelled once the Test Framework accepts a cancel. The framework never calls RunFinished for a cancelled run.</summary>
        internal static void CompleteCancelled()
        {
            var snap = CurrentOrLoad();
            snap.cancelRequested = true;
            snap.status = "cancelled";
            snap.finishedAtUtc = DateTime.UtcNow.ToString("o");
            if (DateTime.TryParse(snap.startedAtUtc, null,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var started))
                snap.durationSeconds = (DateTime.UtcNow - started).TotalSeconds;
            Write(force: true);
            if (s_pathOverride == null || RaiseRunCompletedForTesting) RunCompleted?.Invoke();
        }

        internal static void RecordTest(TestEntry entry)
        {
            if (entry == null) return;
            var snap = CurrentOrLoad();
            snap.total++;
            switch (entry.status)
            {
                case "Passed": snap.passed++; break;
                case "Failed": snap.failed++; break;
                case "Skipped": snap.skipped++; break;
                case "Inconclusive": snap.inconclusive++; break;
            }
            if (entry.status == "Failed" && snap.failures.Count < MaxStoredFailures)
            {
                entry.message = Truncate(entry.message);
                entry.stackTrace = Truncate(entry.stackTrace);
                snap.failures.Add(entry);
            }
            Write(force: false);
        }

        internal static void CompleteRun(int passed, int failed, int skipped, int inconclusive,
            double durationSeconds, List<TestEntry> failures = null)
        {
            var snap = CurrentOrLoad();
            snap.status = snap.cancelRequested ? "cancelled" : "finished";
            snap.finishedAtUtc = DateTime.UtcNow.ToString("o");
            snap.durationSeconds = durationSeconds;
            // RunFinished totals win, because per test counts can be lost across a domain reload.
            snap.passed = passed;
            snap.failed = failed;
            snap.skipped = skipped;
            snap.inconclusive = inconclusive;
            snap.total = passed + failed + skipped + inconclusive;
            if (failures != null)
            {
                foreach (var failure in failures)
                {
                    failure.message = Truncate(failure.message);
                    failure.stackTrace = Truncate(failure.stackTrace);
                }
                snap.failures = failures.Count > MaxStoredFailures
                    ? failures.GetRange(0, MaxStoredFailures)
                    : failures;
            }
            Write(force: true);
            // A fixture's fake run must not end the real test_run_* call waiting on this event.
            if (s_pathOverride == null || RaiseRunCompletedForTesting) RunCompleted?.Invoke();
        }

        /// <summary>Lets the one test that checks the event itself see it while redirected.</summary>
        internal static bool RaiseRunCompletedForTesting;

        /// <summary>Read the current snapshot from memory, or from disk after a reload or restart.</summary>
        internal static Snapshot Read()
        {
            if (s_current != null) return s_current;
            try
            {
                if (File.Exists(FilePath))
                {
                    var loaded = JsonConvert.DeserializeObject<Snapshot>(File.ReadAllText(FilePath));
                    if (loaded != null) return loaded;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Maxymum MCP] Could not read the saved test results: {ex.Message}");
            }
            return new Snapshot();
        }

        static Snapshot CurrentOrLoad()
        {
            if (s_current == null)
            {
                // A domain reload cleared the snapshot, so continue from disk.
                var loaded = Read();
                s_current = loaded.status == "none" ? new Snapshot { status = "running" } : loaded;
            }
            return s_current;
        }

        static void Write(bool force)
        {
            if (s_current == null) return;
            var now = DateTime.UtcNow;
            if (!force && now - s_lastWriteUtc < WriteThrottle) return;
            s_lastWriteUtc = now;
            try
            {
                var dir = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(FilePath, JsonConvert.SerializeObject(s_current, Formatting.Indented));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Maxymum MCP] Could not save the test results: {ex.Message}");
            }
        }

        static string Truncate(string text)
            => text != null && text.Length > MaxTextLength
                ? text.Substring(0, MaxTextLength) + "…[truncated]"
                : text;

        // Test hooks

        /// <summary>True while a test points the store at its own file, so its runs are fakes.</summary>
        internal static bool IsRedirectedForTesting => s_pathOverride != null;

        // Pointing again at the same path mimics a domain reload. The statics reset while the file and the parked run id stay.
        internal static void OverridePathForTesting(string path)
        {
            s_pathOverride = path;
            s_current = null;
            s_lastWriteUtc = default;
        }

        // Also resets RaiseRunCompletedForTesting, so a test that skips its finally cannot leak it into the next.
        internal static void ClearForTesting()
        {
            // Erase only a fixture's key. The live key may hold the id of a run just started.
            if (s_pathOverride != null) UnityEditor.SessionState.EraseString(PendingRunGuidSessionKey);
            s_current = null;
            s_pathOverride = null;
            s_lastWriteUtc = default;
            RaiseRunCompletedForTesting = false;
        }
    }
}
