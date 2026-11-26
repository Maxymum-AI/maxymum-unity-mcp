// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    [McpToolGroup("Test")]
    [AutoStaticsCleanup]
    internal static partial class TestTools
    {
        [McpTool("Run all tests of given mode. EditMode awaits completion and returns per-test results inline; PlayMode returns immediately (domain reload) — poll test_get_results.", RequiresApproval = true)]
        public static Task<object> RunAll(
            [McpDescription("'EditMode' or 'PlayMode'")] string testMode = "EditMode",
            [McpDescription("Max seconds to wait for EditMode results before returning a still-running note")] [McpRange(5, 600)] int timeoutSeconds = 120,
            CancellationToken cancellationToken = default)
        {
            return RunInternal(testMode, testName: null, timeoutSeconds, cancellationToken);
        }

        [McpTool("Run tests by whole name: a namespace, fixture or single test (not part of one; a name that matches no test is refused). EditMode awaits completion and returns results inline; PlayMode returns immediately (domain reload) — poll test_get_results.", RequiresApproval = true)]
        public static Task<object> RunByName(
            [McpDescription("Full test name, e.g. 'My.Namespace.MyFixture.MyTest'")] string testName,
            [McpDescription("'EditMode' or 'PlayMode'")] string testMode = "EditMode",
            [McpDescription("Max seconds to wait for EditMode results before returning a still-running note")] [McpRange(5, 600)] int timeoutSeconds = 120,
            [McpDescription("NUnit categories: a name runs only tests in it, '!name' leaves them out, e.g. ['!EntersPlayMode']. Pass the same list to test_count to compare totals.")] string[] categories = null,
            CancellationToken cancellationToken = default)
        {
            return RunInternal(testMode, testName, timeoutSeconds, cancellationToken, categories);
        }

        [McpTool("Cancel the test run started with test_run_all / test_run_by_name. The run stops " +
                 "after its current test and test_get_results then reports status 'cancelled'. A " +
                 "run started from Unity's Test Runner window cannot be cancelled here.",
                 Effect = McpToolEffect.Mutates)]
        public static object CancelRun()
        {
            var apiType = GetTestRunnerApiType();
            if (apiType == null)
                return ToolError.MissingPackage("com.unity.test-framework",
                    hint: "Install Test Framework via Package Manager.");
            return CancelRunWith(ResolveCancelMethod(apiType));
        }

        /// <summary>Find TestRunnerApi.CancelTestRun(string guid), added in Test Framework 1.4.0.</summary>
        internal static MethodInfo ResolveCancelMethod(Type apiType)
            => apiType?.GetMethod("CancelTestRun", BindingFlags.Static | BindingFlags.Public,
                null, new[] { typeof(string) }, null);

        /// <summary>Cancel the current run through the given Test Framework method.</summary>
        internal static object CancelRunWith(MethodInfo cancelMethod)
        {
            var snap = TestRunResultStore.Read();
            if (snap.status != "running")
                return ToolError.NotFound("Test run in progress", $"the last run is {snap.status}",
                    hint: "Nothing to cancel. test_get_results shows the last run.");
            if (string.IsNullOrEmpty(snap.runGuid))
                return ToolError.Conflict(
                    "These tests were started outside this tool, so it cannot cancel them.",
                    hint: $"Only runs started with {ToolName.Of(typeof(TestTools), nameof(RunAll))} or {ToolName.Of(typeof(TestTools), nameof(RunByName))} can be cancelled here; ask the user to stop this one from Unity's Test Runner window.");
            if (cancelMethod == null)
                return ToolError.UnsupportedVersion("Test Framework", "Cancelling needs Test Framework 1.4.0 or newer (TestRunnerApi.CancelTestRun).");

            var accepted = cancelMethod.Invoke(null, new object[] { snap.runGuid }) is bool ok && ok;
            // The framework refuses a repeat cancel and never reports the end, so complete the run here.
            if (!accepted && !snap.cancelRequested)
                return ToolError.Conflict(
                    "The Test Framework did not accept the cancel: it reports no such run in progress.",
                    hint: "Poll test_get_results; the run may have just finished.");

            TestRunResultStore.CompleteCancelled();
            Maxymum.Mcp.Editor.Unity.TestRunListener.NoteRunEnded();
            return new
            {
                cancelled = true,
                snap.testMode,
                testsCompletedSoFar = snap.total,
                note = "The run is cancelled; test_get_results reports status 'cancelled'. The test " +
                       "that was running when you cancelled may still finish and be counted."
            };
        }

        static async Task<object> RunInternal(
            string testMode, string testName, int timeoutSeconds,
            CancellationToken cancellationToken, string[] categories = null)
        {
            var existing = TestRunResultStore.Read();
            if (existing.status == "running" && !IsStaleRun(existing))
                return ToolError.Conflict("A test run is already in progress.",
                    hint: "poll test_get_results until status is 'finished' or 'cancelled', or stop it with test_cancel_run");

            var unsaved = UnsavedScenesRefusal(LoadedScenes());
            if (unsaved != null) return unsaved;

            // A name matching nothing runs 0 tests and reads as green. An unreadable tree leaves it to the runner.
            if (!string.IsNullOrEmpty(testName))
            {
                var noMatch = await NoTestMatchesRefusal(testMode, testName, categories);
                if (noMatch != null) return noMatch;
            }

            var startError = TryStartRun(testMode, testName, categories);
            if (startError != null) return startError;

            if (testMode.Equals("PlayMode", StringComparison.OrdinalIgnoreCase))
            {
                // A PlayMode run reloads the domain, which would kill an await here.
                return new
                {
                    started = true,
                    testMode,
                    note = "PlayMode runs reload the domain. Poll test_get_results until status == 'finished'."
                };
            }

            var tcs = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            void OnCompleted() => tcs.TrySetResult(true);
            TestRunResultStore.RunCompleted += OnCompleted;
            try
            {
                var timeout = Task.Delay(
                    TimeSpan.FromSeconds(timeoutSeconds), cancellationToken);
                var completed = await Task.WhenAny(tcs.Task, timeout);
                if (completed != tcs.Task)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return new
                    {
                        status = "running",
                        note = $"Tests still running after {timeoutSeconds}s — poll test_get_results."
                    };
                }
            }
            finally
            {
                TestRunResultStore.RunCompleted -= OnCompleted;
            }

            return GetResults();
        }

        /// <summary>Refuse a run while a loaded scene has unsaved changes.</summary>
        /// <remarks>The Test Runner would ask with a modal that blocks the main thread until a person clicks it.</remarks>
        internal static McpToolResult UnsavedScenesRefusal(
            IEnumerable<(string name, string path, bool isDirty)> scenes)
        {
            var dirty = scenes.Where(s => s.isDirty)
                .Select(s => string.IsNullOrEmpty(s.path) ? $"'{(string.IsNullOrEmpty(s.name) ? "Untitled" : s.name)}' (never saved)" : s.path)
                .ToList();
            if (dirty.Count == 0) return null;
            return ToolError.Conflict(
                $"Cannot start tests: {dirty.Count} loaded scene(s) have unsaved changes: {string.Join(", ", dirty)}. " +
                "Unity's Test Runner would stop on a modal save dialog that blocks the editor.",
                hint: "Save them with scene_save (a never-saved scene needs a 'path'), or ask the user whether " +
                      "to save or discard the changes, then start the run again.");
        }

        static IEnumerable<(string name, string path, bool isDirty)> LoadedScenes()
        {
            for (var i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
            {
                var scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                if (scene.isLoaded) yield return (scene.name, scene.path, scene.isDirty);
            }
        }

        /// <summary>Check whether a recorded run is stale.</summary>
        /// <remarks>An editor crash leaves a run marked running on disk, so a run older than 30 minutes stops blocking new ones.</remarks>
        static bool IsStaleRun(TestRunResultStore.Snapshot snap)
        {
            if (!DateTime.TryParse(snap.startedAtUtc, null,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var started))
                return true;
            return DateTime.UtcNow - started > TimeSpan.FromMinutes(30);
        }

        /// <summary>Start a run through TestRunnerApi by reflection, which works before the MAXYMUM_HAS_TEST_FRAMEWORK define regenerates.</summary>
        static McpToolResult TryStartRun(string testMode, string testName, string[] categories = null)
        {
            var apiType = GetTestRunnerApiType();
            if (apiType == null)
                return ToolError.MissingPackage("com.unity.test-framework",
                    hint: "Install Test Framework via Package Manager.");

            var filterType = GetFilterType();
            if (filterType == null)
                return ToolError.UnsupportedVersion("Test Framework", "Test filter type not found in the installed Test Framework version");

            var filter = Activator.CreateInstance(filterType);
            SetTestMode(filter, filterType, testMode);

            if (!string.IsNullOrEmpty(testName))
            {
                var testNamesField = filterType.GetField("testNames");
                if (testNamesField != null)
                    testNamesField.SetValue(filter, new[] { testName });
            }
            if (categories != null && categories.Length > 0)
            {
                var categoryField = filterType.GetField("categoryNames");
                if (categoryField == null)
                    return ToolError.UnsupportedVersion("Test Framework", "this Test Framework's Filter has no categoryNames, so categories cannot be applied");
                categoryField.SetValue(filter, categories);
            }

            var executeMethod = apiType.GetMethod("Execute", BindingFlags.Instance | BindingFlags.Public);
            var executionSettingsType = GetExecutionSettingsType();
            if (executeMethod == null || executionSettingsType == null)
                return ToolError.UnsupportedVersion("Test Framework", "TestRunnerApi.Execute not found in the installed Test Framework version");

            var filterArray = Array.CreateInstance(filterType, 1);
            filterArray.SetValue(filter, 0);

            // From Test Framework 1.5 ExecutionSettings has no parameterless constructor, only (params Filter[]).
            object settings;
            if (executionSettingsType.GetConstructor(Type.EmptyTypes) != null)
            {
                settings = Activator.CreateInstance(executionSettingsType);
                var filtersField = executionSettingsType.GetField("filters") ?? executionSettingsType.GetField("filter");
                filtersField?.SetValue(settings, filterArray);
            }
            else
            {
                settings = Activator.CreateInstance(executionSettingsType, new object[] { filterArray });
            }

            var api = ScriptableObject.CreateInstance(apiType);
            // Execute returns the run id, which test_cancel_run needs.
            TestRunResultStore.RecordRunGuid(executeMethod.Invoke(api, new[] { settings }) as string);
            return null;
        }

        [McpTool("Results of the last test run: status (none/running/finished/cancelled), totals, and failures with messages + stack traces. Poll after PlayMode runs.")]
        public static object GetResults(
            [McpDescription("Max failures to include")] [McpRange(1, 100)] int maxFailures = 25)
        {
            var snap = TestRunResultStore.Read();
            if (snap.status == "none")
            {
                if (GetTestRunnerApiType() == null)
                    return ToolError.MissingPackage("com.unity.test-framework",
                        hint: "Install Test Framework via Package Manager.");
                return new
                {
                    status = "none",
                    note = "No test run recorded — start one with test_run_all / test_run_by_name."
                };
            }

            double? ageSeconds = null;
            var stamp = snap.finishedAtUtc ?? snap.startedAtUtc;
            if (DateTime.TryParse(stamp, null, System.Globalization.DateTimeStyles.RoundtripKind, out var parsed))
                ageSeconds = Math.Round((DateTime.UtcNow - parsed).TotalSeconds, 1);

            var failures = new System.Collections.Generic.List<object>();
            foreach (var failure in snap.failures)
            {
                if (failures.Count >= maxFailures) break;
                failures.Add(new
                {
                    failure.fullName,
                    failure.message,
                    failure.stackTrace,
                    failure.durationSeconds
                });
            }

            return new
            {
                snap.status,
                snap.testMode,
                startedAt = snap.startedAtUtc,
                finishedAt = snap.finishedAtUtc,
                snap.durationSeconds,
                snap.total,
                snap.passed,
                snap.failed,
                snap.skipped,
                snap.inconclusive,
                failureCount = snap.failures.Count,
                failures,
                ageSeconds,
                note = snap.status == "running"
                    ? "Run in progress — poll again. A very large ageSeconds may mean the editor crashed mid-run."
                    : snap.status == "cancelled"
                        ? "The run was cancelled; totals cover the tests that ran before it stopped."
                        : null
            };
        }

        [McpTool(
            "List the tests the runner WOULD ACTUALLY EXECUTE, read from the Test Framework's own " +
            "test tree — so it includes [TestCase]/[TestCaseSource] cases and honours testMode. " +
            "Returns a total plus per-assembly counts; pass includeNames for the names themselves, " +
            "or filter to narrow to a namespace/fixture/test (its whole name, the same scope " +
            "test_run_by_name uses). Use test_count when you only need the number.")]
        public static async Task<object> List(
            [McpDescription("'EditMode' or 'PlayMode'.")] string testMode = "EditMode",
            [McpDescription("Optional whole name of a namespace, fixture or single test (not part of " +
                            "one). Same matching as test_run_by_name, so list and run agree on scope.")]
            string filter = null,
            [McpDescription("Include the test names, not just counts. A large suite has thousands " +
                            "of names.")]
            bool includeNames = false,
            [McpDescription("Cap on returned names when includeNames is set.")]
            int maxNames = 300,
            [McpDescription("NUnit categories, as test_run_by_name takes them: a name keeps only tests in it, '!name' leaves them out.")]
            string[] categories = null)
        {
            var (err, pairs) = await EnumerateTestsAsync(testMode, filter, categories);
            if (err != null) return err;
            return Summarise(testMode, filter, pairs, includeNames, Math.Max(1, maxNames), categories);
        }

        [McpTool(
            "Count the tests the runner would execute, grouped by assembly and by fixture. Same " +
            "source of truth as test_list — this is that call without the names, for when the " +
            "question is 'how many?'. Compare against test_get_results' total to see whether a run " +
            "covered everything: a gated sub-assembly that failed to load shows up as a shortfall " +
            "here rather than as a failure there.")]
        public static async Task<object> Count(
            [McpDescription("'EditMode' or 'PlayMode'.")] string testMode = "EditMode",
            [McpDescription("Optional whole name of a namespace, fixture or test to count a subset (not part of one).")] string filter = null,
            [McpDescription("NUnit categories, as test_run_by_name takes them: a name keeps only tests in it, '!name' leaves them out.")]
            string[] categories = null)
        {
            var (err, pairs) = await EnumerateTestsAsync(testMode, filter, categories);
            if (err != null) return err;
            return Summarise(testMode, filter, pairs, includeNames: false, maxNames: 0, categories);
        }

        [McpTool("Read JSON summary produced by com.unity.testtools.codecoverage's ReportGenerator. Returns total line/branch coverage, per-assembly breakdown, report path. Requires tests run with code coverage enabled (Window > Analysis > Code Coverage, or -enableCodeCoverage in batch).")]
        public static object GetCoverageSummary(
            [McpDescription("Report folder or Summary.json path. Default: <project>/CodeCoverage/Report.")] string reportPath = null)
        {
            var projectRoot = System.IO.Path.GetDirectoryName(Application.dataPath);

            string summaryFile = null;
            if (!string.IsNullOrEmpty(reportPath))
            {
                var resolved = System.IO.Path.IsPathRooted(reportPath)
                    ? reportPath
                    : System.IO.Path.Combine(projectRoot, reportPath);

                if (System.IO.Directory.Exists(resolved))
                    summaryFile = System.IO.Path.Combine(resolved, "Summary.json");
                else if (System.IO.File.Exists(resolved))
                    summaryFile = resolved;
            }
            else
            {
                // Probe standard locations the Code Coverage package writes to.
                var candidates = new[]
                {
                    System.IO.Path.Combine(projectRoot, "CodeCoverage", "Report", "Summary.json"),
                    System.IO.Path.Combine(projectRoot, "CodeCoverage", "Report-history-Latest", "Summary.json"),
                    System.IO.Path.Combine(projectRoot, "CodeCoverage", "Summary.json")
                };
                foreach (var c in candidates)
                {
                    if (System.IO.File.Exists(c)) { summaryFile = c; break; }
                }
            }

            if (summaryFile == null || !System.IO.File.Exists(summaryFile))
                return ToolError.NotFound("Coverage Summary.json", reportPath ?? "<default locations>",
                    hint: "A coverage report exists only after tests ran with Code Coverage on (Window > Analysis > Code Coverage > Generate from Test Runner). Ask the user to do that, or pass reportPath if the report is elsewhere.");

            string raw;
            try { raw = System.IO.File.ReadAllText(summaryFile); }
            catch (System.Exception ex)
            {
                return ToolError.Conflict($"Failed to read {summaryFile}: {ex.Message}");
            }

            JObject parsed;
            try { parsed = JObject.Parse(raw); }
            catch
            {
                return ToolError.Conflict("Coverage report is not valid JSON",
                    hint: $"file: {summaryFile}");
            }

            // ReportGenerator nests the totals under "summary", and the Unity package may write them flat.
            var summary = parsed["summary"] as JObject ?? parsed;

            double? Get(string key) => summary[key]?.Value<double>();
            int GetInt(string key) => summary[key]?.Value<int>() ?? 0;

            var assembliesOut = new System.Collections.Generic.List<object>();
            var assemblies = summary["assemblies"] as JArray;
            if (assemblies != null)
            {
                foreach (var a in assemblies.OfType<JObject>())
                {
                    assembliesOut.Add(new
                    {
                        name = a["name"]?.Value<string>(),
                        coveredLines = a["coveredlines"]?.Value<int>() ?? 0,
                        coverableLines = a["coverablelines"]?.Value<int>() ?? 0,
                        totalLines = a["totallines"]?.Value<int>() ?? 0,
                        coveredBranches = a["coveredbranches"]?.Value<int>() ?? a["branchescovered"]?.Value<int>() ?? 0,
                        totalBranches = a["totalbranches"]?.Value<int>() ?? 0,
                        lineCoverage = a["linecoverage"]?.Value<double>(),
                        branchCoverage = a["branchcoverage"]?.Value<double>()
                    });
                }
            }

            return new
            {
                reportPath = summaryFile,
                lineCoverage = Get("linecoverage"),
                branchCoverage = Get("branchcoverage"),
                coveredLines = GetInt("coveredlines"),
                coverableLines = GetInt("coverablelines"),
                totalLines = GetInt("totallines"),
                coveredBranches = summary["coveredbranches"]?.Value<int>() ?? summary["branchescovered"]?.Value<int>() ?? 0,
                totalBranches = GetInt("totalbranches"),
                assemblyCount = assembliesOut.Count,
                assemblies = assembliesOut
            };
        }

        /// <summary>Refuse a run whose test name matches no test, suggesting close names.</summary>
        private static async Task<McpToolResult> NoTestMatchesRefusal(string testMode, string testName, string[] categories)
        {
            var (err, pairs) = await EnumerateTestsAsync(testMode, testName, categories, timeoutSeconds: 20);
            if (err != null || pairs == null || pairs.Count > 0) return null;

            // Suggest names that start with the string, cut at the next segment.
            var (_, all) = await EnumerateTestsAsync(testMode, null, null, timeoutSeconds: 20);
            var close = (all ?? new List<string>())
                .Select(p => p.Substring(p.IndexOf('|') + 1))
                .Where(n => n.StartsWith(testName, StringComparison.Ordinal))
                .Select(n => { var cut = n.IndexOfAny(new[] { '.', '(' }, testName.Length); return cut < 0 ? n : n.Substring(0, cut); })
                .Distinct().Take(5).ToList();
            var hint = "testName must be a whole namespace, fixture or test name (test_list shows them)"
                + (categories != null && categories.Length > 0 ? "; the categories may also leave everything out" : "")
                + (close.Count > 0 ? ". Did you mean: " + string.Join(", ", close) + "?" : ".")
                + " Nothing was run.";
            return ToolError.InvalidArgument($"No {testMode} test matches '{testName}'", hint: hint);
        }

        /// <summary>Read the tests the runner would execute from the Test Framework's own tree.</summary>
        /// <remarks>An attribute scan sees every loaded assembly, ignores testMode and misses [TestCase] cases.</remarks>
        private static async Task<(McpToolResult err, List<string> pairs)> EnumerateTestsAsync(
            string testMode, string filter, string[] categories = null, int timeoutSeconds = 60)
        {
            var names = new List<string>();

            var apiType = GetTestRunnerApiType();
            if (apiType == null)
                return (ToolError.MissingPackage("com.unity.test-framework",
                    hint: "Install Test Framework via Package Manager."), null);

            var adaptorType = FindTestFrameworkType("UnityEditor.TestTools.TestRunner.Api.ITestAdaptor");
            var retrieve = apiType.GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .FirstOrDefault(m => m.Name == "RetrieveTestList"
                                     && m.GetParameters().Length == 2
                                     && m.GetParameters()[0].ParameterType.IsEnum);

            if (adaptorType == null || retrieve == null)
                return (ToolError.UnsupportedVersion("Test Framework", "TestRunnerApi.RetrieveTestList(TestMode, Action<ITestAdaptor>) not found in the installed Test Framework version"), null);

            Delegate callback;
            try
            {
                // This assembly cannot name ITestAdaptor, so the sink takes object and binds by reference conversion.
                var actionType = typeof(Action<>).MakeGenericType(adaptorType);
                var sink = typeof(TestTools).GetMethod(nameof(CaptureTestTree),
                    BindingFlags.NonPublic | BindingFlags.Static);
                callback = Delegate.CreateDelegate(actionType, sink);
            }
            catch (Exception ex)
            {
                return (ToolError.UnityRefused("Could not bind the RetrieveTestList callback: " + ex.Message), null);
            }

            var modeEnum = retrieve.GetParameters()[0].ParameterType;
            var modeValue = testMode != null && testMode.Equals("PlayMode", StringComparison.OrdinalIgnoreCase) ? 2 : 1;

            // RetrieveTestList calls back on a later editor tick, so blocking here would deadlock.
            var tcs = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            s_treeTcs = tcs;
            try
            {
                var api = ScriptableObject.CreateInstance(apiType);
                retrieve.Invoke(api, new[] { Enum.ToObject(modeEnum, modeValue), (object)callback });
                var finished = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(timeoutSeconds)));
                if (finished != tcs.Task)
                    return (ToolError.Conflict(
                        $"The Test Framework did not return a test tree within {timeoutSeconds}s.",
                        hint: "a compile or an in-flight test run can hold it up; retry once the editor is idle"), null);
                CollectLeaves(await tcs.Task, null, filter, categories, names);
            }
            catch (Exception ex)
            {
                return (ToolError.UnityRefused("RetrieveTestList threw: " + ex.Message), null);
            }
            finally { s_treeTcs = null; }

            names.Sort(StringComparer.Ordinal);
            return (null, names);
        }

        /// <summary>Check whether a full test name falls under a filter the way the Test Framework's testNames filter reads it.</summary>
        /// <remarks>The filter names a whole node, so a fixture name one letter short matches nothing.</remarks>
        internal static bool MatchesTestName(string fullName, string filter)
        {
            if (!fullName.StartsWith(filter, StringComparison.Ordinal)) return false;
            if (fullName.Length == filter.Length) return true;
            var next = fullName[filter.Length];
            return next == '.' || next == '(';
        }

        private static TaskCompletionSource<object> s_treeTcs;

        /// <summary>Receive the RetrieveTestList callback.</summary>
        private static void CaptureTestTree(object root) => s_treeTcs?.TrySetResult(root);

        /// <summary>Walk the adaptor tree to its leaves, carrying the enclosing assembly down.</summary>
        private static void CollectLeaves(object node, string assembly, string filter, string[] categories, List<string> into)
        {
            if (node == null) return;
            var t = node.GetType();
            var name = t.GetProperty("Name")?.GetValue(node) as string;
            var fullName = t.GetProperty("FullName")?.GetValue(node) as string;

            if (!string.IsNullOrEmpty(name) && name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                assembly = name.Substring(0, name.Length - 4);

            var children = t.GetProperty("Children")?.GetValue(node) as System.Collections.IEnumerable;
            var hasChildren = false;
            if (children != null)
            {
                foreach (var child in children)
                {
                    hasChildren = true;
                    CollectLeaves(child, assembly, filter, categories, into);
                }
            }
            if (hasChildren) return;

            if (string.IsNullOrEmpty(fullName)) return;
            if (!string.IsNullOrEmpty(filter) && !MatchesTestName(fullName, filter)) return;
            if (!MatchesCategories(t.GetProperty("Categories")?.GetValue(node) as string[], categories)) return;
            into.Add((assembly ?? "?") + "|" + fullName);
        }

        private static Type FindTestFrameworkType(string fullName)
        {
            foreach (var assembly in LoadedAssemblies.All())
            {
                var type = assembly.GetType(fullName);
                if (type != null) return type;
            }
            return null;
        }

        /// <summary>Check whether a test's categories are in scope, as the Test Framework reads categoryNames. A name includes and "!name" excludes.</summary>
        internal static bool MatchesCategories(string[] testCategories, string[] categories)
        {
            if (categories == null || categories.Length == 0) return true;
            var has = new HashSet<string>(testCategories ?? Array.Empty<string>(), StringComparer.Ordinal);
            var include = categories.Where(c => !c.StartsWith("!", StringComparison.Ordinal)).ToList();
            if (categories.Any(c => c.StartsWith("!", StringComparison.Ordinal) && has.Contains(c.Substring(1))))
                return false;
            return include.Count == 0 || include.Any(has.Contains);
        }

        /// <summary>Group "assembly|Full.Test.Name" pairs into counts.</summary>
        private static object Summarise(string testMode, string filter, List<string> pairs, bool includeNames, int maxNames, string[] categories = null)
        {
            var byAssembly = new Dictionary<string, int>(StringComparer.Ordinal);
            var byFixture = new Dictionary<string, int>(StringComparer.Ordinal);
            var plain = new List<string>(pairs.Count);

            foreach (var p in pairs)
            {
                var bar = p.IndexOf('|');
                var asm = bar > 0 ? p.Substring(0, bar) : "?";
                var full = bar > 0 ? p.Substring(bar + 1) : p;
                plain.Add(full);
                byAssembly.TryGetValue(asm, out var a); byAssembly[asm] = a + 1;
                var dot = full.LastIndexOf('.');
                var fixture = dot > 0 ? full.Substring(0, dot) : full;
                byFixture.TryGetValue(fixture, out var f); byFixture[fixture] = f + 1;
            }

            var result = new Dictionary<string, object>
            {
                ["testMode"] = string.IsNullOrEmpty(testMode) ? "EditMode" : testMode,
                ["total"] = pairs.Count,
                ["assemblyCount"] = byAssembly.Count,
                ["fixtureCount"] = byFixture.Count,
                ["assemblies"] = byAssembly.OrderByDescending(kv => kv.Value)
                    .Select(kv => new { name = kv.Key, count = kv.Value }).ToArray(),
            };
            if (!string.IsNullOrEmpty(filter)) result["filter"] = filter;
            if (categories != null && categories.Length > 0) result["categories"] = categories;

            if (includeNames)
            {
                result["names"] = plain.Take(maxNames).ToArray();
                if (plain.Count > maxNames)
                    result["namesOmitted"] = plain.Count - maxNames;
            }
            else
            {
                // Fixtures show where a count comes from at a fraction of the size of every name.
                result["fixtures"] = byFixture.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .Select(kv => new { name = kv.Key, count = kv.Value }).ToArray();
            }
            return result;
        }

        static Type GetTestRunnerApiType()
        {
            foreach (var assembly in LoadedAssemblies.All())
            {
                var type = assembly.GetType("UnityEditor.TestTools.TestRunner.Api.TestRunnerApi");
                if (type != null) return type;
            }
            return null;
        }

        static Type GetFilterType()
        {
            foreach (var assembly in LoadedAssemblies.All())
            {
                var type = assembly.GetType("UnityEditor.TestTools.TestRunner.Api.Filter");
                if (type != null) return type;
            }
            return null;
        }

        static Type GetExecutionSettingsType()
        {
            foreach (var assembly in LoadedAssemblies.All())
            {
                var type = assembly.GetType("UnityEditor.TestTools.TestRunner.Api.ExecutionSettings");
                if (type != null) return type;
            }
            return null;
        }

        static void SetTestMode(object filter, Type filterType, string mode)
        {
            var testModeProperty = filterType.GetProperty("testMode");
            if (testModeProperty != null)
            {
                var testModeEnum = testModeProperty.PropertyType;
                var modeValue = mode.Equals("PlayMode", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
                testModeProperty.SetValue(filter, Enum.ToObject(testModeEnum, modeValue));
            }
            else
            {
                var testModeField = filterType.GetField("testMode");
                if (testModeField != null)
                {
                    var modeValue = mode.Equals("PlayMode", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
                    testModeField.SetValue(filter, Enum.ToObject(testModeField.FieldType, modeValue));
                }
            }
        }
    }
}
