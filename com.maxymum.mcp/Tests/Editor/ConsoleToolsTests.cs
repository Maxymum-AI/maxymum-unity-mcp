// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class ConsoleToolsTests : ToolTestBase
    {
        [Test]
        public void GetLogs_ReturnsExpectedShape()
        {
            var info = ParseJson(ConsoleTools.GetLogs(limit: 5));
            Assert.IsNotNull(info["entries"]);
            Assert.IsNotNull(info["totalCount"]);
            Assert.IsNotNull(info["returned"]);
        }

        [Test]
        public void GetErrorCount_ReturnsExpectedKeys()
        {
            var info = ParseJson(ConsoleTools.GetErrorCount());
            Assert.IsNotNull(info["errors"]);
            Assert.IsNotNull(info["warnings"]);
            Assert.IsNotNull(info["logs"]);
        }

        [Test]
        public void Log_ThenGetLogs_FindsTheMessage()
        {
            var marker = "__mcp_test_log_marker_" + System.Guid.NewGuid().ToString("N");
            AssertSuccess(ConsoleTools.Log(marker));

            var info = ParseJson(ConsoleTools.GetLogs(limit: 100, newest: true));
            var entries = (Newtonsoft.Json.Linq.JArray)info["entries"];

            // A lenient check would hide a Debug.Log lost behind the Console window's Log toggle.
            var entry = FindByMarker(entries, marker);
            Assert.IsNotNull(entry, "the line console_log just wrote should come back");
            Assert.AreEqual("Log", entry["type"]?.Value<string>());
        }

        [Test]
        public void Log_Warning_ThenGetLogs_IsTypedWarning()
        {
            var marker = "__mcp_test_warn_marker_" + System.Guid.NewGuid().ToString("N");
            UnityEngine.Debug.LogWarning(marker);

            var entry = FindByMarker((JArray)ParseJson(ConsoleTools.GetLogs(limit: 100, newest: true))["entries"], marker);
            Assert.IsNotNull(entry);
            Assert.AreEqual("Warning", entry["type"]?.Value<string>(),
                "a Debug.LogWarning must not be reported as an Error");
        }

        /// <summary>
        /// The Console window's filters must hide nothing from the agent, and the read must leave them as the person set them.
        /// </summary>
        [Test]
        public void GetLogs_SeesEntriesTheConsoleWindowHides_AndLeavesItsViewUntouched()
        {
            var bf = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public;
            var logEntries = typeof(UnityEditor.Editor).Assembly.GetType("UnityEditor.LogEntries");
            var flagsProperty = logEntries.GetProperty("consoleFlags", bf);
            var getText = logEntries.GetMethod("GetFilteringText", bf);
            var setText = logEntries.GetMethod("SetFilteringText", bf);

            var originalFlags = (int)flagsProperty.GetValue(null);
            var originalText = (string)getText.Invoke(null, null);
            var hiddenFlags = (originalFlags & ~LogEntriesBridge.ConsoleFlagLogLevelLog) | LogEntriesBridge.ConsoleFlagCollapse;
            const string searchText = "__mcp_no_entry_matches_this__";
            try
            {
                flagsProperty.SetValue(null, hiddenFlags);
                setText.Invoke(null, new object[] { searchText });

                var marker = "__mcp_test_hidden_marker_" + System.Guid.NewGuid().ToString("N");
                UnityEngine.Debug.Log(marker);

                var entry = FindByMarker((JArray)ParseJson(ConsoleTools.GetLogs(limit: 100, newest: true))["entries"], marker);
                Assert.IsNotNull(entry, "a Debug.Log hidden by the Console window's own filters should still come back");

                Assert.AreEqual(hiddenFlags, (int)flagsProperty.GetValue(null), "the Console window's toggles were changed");
                Assert.AreEqual(searchText, (string)getText.Invoke(null, null), "the Console window's search text was changed");
            }
            finally
            {
                setText.Invoke(null, new object[] { originalText });
                flagsProperty.SetValue(null, originalFlags);
            }
        }

        private static JToken FindByMarker(JArray entries, string marker)
        {
            Assert.IsNotNull(entries);
            foreach (var e in entries)
                if ((e["message"]?.Value<string>() ?? "").Contains(marker)) return e;
            return null;
        }

        [Test]
        public void GetLogs_ErrorEntry_SplitsMessageFromStackTrace()
        {
            var marker = "__mcp_test_err_marker_" + System.Guid.NewGuid().ToString("N");
            UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Error, marker);
            UnityEngine.Debug.LogError(marker);

            var info = ParseJson(ConsoleTools.GetLogs(limit: 100, newest: true, logType: "Error"));
            var e = FindByMarker((JArray)info["entries"], marker);
            Assert.IsNotNull(e, "the error just logged should come back under logType Error");

            // message holds the first line only, and the stack arrives structured.
            var message = e["message"].Value<string>();
            Assert.IsFalse(message.Contains("\n"), "message should be single-line");
            if (e["stackTrace"] != null)
                StringAssert.Contains("ConsoleToolsTests", e["stackTrace"].Value<string>());
        }

        [Test]
        public void TailEditorLog_ReturnsExpectedShapeOrFileNotFound()
        {
            // Batch runs may point -logFile anywhere, so FileNotFound is accepted.
            var result = ConsoleTools.TailEditorLog(lines: 10);
            var normalized = Normalize(result);
            if (normalized.IsError)
            {
                AssertError(result, "FileNotFound");
                return;
            }

            var info = ParseJson(result);
            Assert.IsNotNull(info["path"]);
            Assert.IsNotNull(info["fileSizeBytes"]);
            Assert.IsNotNull(info["returnedLines"]);
            Assert.IsNotNull(info["text"]);
        }

        // Clear has no test, because clearing the console during a run can drop output the runner needs.
    }
}
