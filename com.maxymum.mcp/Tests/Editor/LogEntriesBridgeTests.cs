// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Catches a Unity upgrade that renames the internal LogEntries fields, which the console tools would otherwise miss in silence.</summary>
    [TestFixture]
    public class LogEntriesBridgeTests
    {
        [Test]
        public void IsAvailable_OnThisUnityVersion()
        {
            Assert.IsTrue(LogEntriesBridge.IsAvailable);
        }

        [Test]
        public void CanReadEntries_OnThisUnityVersion()
        {
            Assert.IsTrue(LogEntriesBridge.CanReadEntries);
        }

        [Test]
        public void HasSourceInfo_OnThisUnityVersion()
        {
            Assert.IsTrue(LogEntriesBridge.HasSourceInfo,
                "LogEntry file/line/column/instanceID fields failed to bind — " +
                "Unity likely renamed them; update the fallback chains in LogEntriesBridge.");
        }

        // Mode values as the Console records them, with the type GetCountsByType counts them as.
        // Bit 9 (ScriptingWarning) and bit 14 (MayIgnoreLineNumber) are not error bits.
        [TestCase(0x804200, "Warning", TestName = "Classify_DebugLogWarning_IsWarning")]
        [TestCase(0x804100, "Error", TestName = "Classify_DebugLogError_IsError")]
        [TestCase(0x804400, "Log", TestName = "Classify_DebugLog_IsLog")]
        [TestCase(0x844400, "Log", TestName = "Classify_DebugLogWithoutStack_IsLog")]
        [TestCase(0x400200, "Warning", TestName = "Classify_Bit22Warning_IsWarning")]
        [TestCase(0x200, "Warning", TestName = "Classify_NativeScriptingWarning_IsWarning")]
        [TestCase(0x40, "Error", TestName = "Classify_AssetImportError_IsError")]
        [TestCase(0x1, "Error", TestName = "Classify_NativeError_IsError")]
        [TestCase(0x4, "Log", TestName = "Classify_NativeLog_IsLog")]
        public void Classify_ConsoleMode(int mode, string expected)
        {
            Assert.AreEqual(expected, LogEntriesBridge.Classify("plain message", mode));
        }

        [Test]
        public void Classify_ModeWinsOverMessageText()
        {
            // Mode bits decide, as in the Console, or console_get_logs and console_get_error_count disagree.
            Assert.AreEqual("Log", LogEntriesBridge.Classify("caught InvalidOperationException: x", 0x804400));
            Assert.AreEqual("Warning", LogEntriesBridge.Classify("Foo.cs(1,1): error CS0001: x", 0x804200));
        }

        [Test]
        public void Classify_ModeWithoutSeverity_FallsBackToMessageText()
        {
            Assert.AreEqual("Error", LogEntriesBridge.Classify("NullReferenceException: x", 0));
            Assert.AreEqual("Warning", LogEntriesBridge.Classify("Foo.cs(1,1): warning CS0168: x", 0));
            Assert.AreEqual("Log", LogEntriesBridge.Classify("hello", 0));
        }

        [Test]
        public void UnfilteredConsoleFlags_ShowsEverySeverity_UncollapsesAndKeepsTheRest()
        {
            // 1796 is the flags value with the Log toggle off. Collapse is added to prove it comes off.
            Assert.AreEqual(1924, LogEntriesBridge.UnfilteredConsoleFlags(1796 | LogEntriesBridge.ConsoleFlagCollapse));
        }

        /// <summary>Seeds one entry of each kind, so every bucket is checked against the Console's counts.</summary>
        [Test]
        public void Classify_OverEveryEntry_AgreesWithTheConsolesCountsByType()
        {
            var marker = "__mcp_bridge_counts_" + System.Guid.NewGuid().ToString("N");
            UnityEngine.Debug.Log(marker);
            UnityEngine.Debug.LogWarning(marker);
            UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Error, marker);
            UnityEngine.Debug.LogError(marker);

            int errors = 0, warnings = 0, logs = 0;
            using (var session = LogEntriesBridge.BeginRead())
            {
                Assert.IsTrue(session.IsUnfiltered, "the Console window's filters should be liftable on this Unity version");
                for (var i = 0; i < session.Count; i++)
                {
                    Assert.IsTrue(session.TryReadEntry(i, out LogEntriesBridge.LogEntryData data));
                    switch (LogEntriesBridge.Classify(data.Message, data.Mode))
                    {
                        case "Error": errors++; break;
                        case "Warning": warnings++; break;
                        default: logs++; break;
                    }
                }
            }

            LogEntriesBridge.GetCountsByType(out var e, out var w, out var l);
            Assert.AreEqual($"{e} errors / {w} warnings / {l} logs", $"{errors} errors / {warnings} warnings / {logs} logs");
        }

        /// <summary>
        /// With Collapse on, the Console counts collapsed rows. The counts must not depend on how
        /// someone left the window, and asking must leave the window as it was.
        /// </summary>
        [Test]
        public void CountsIgnoreTheConsolesCollapseAndLeaveItAsTheyFoundIt()
        {
            var flagsProperty = typeof(UnityEditor.Editor).Assembly.GetType("UnityEditor.LogEntries")
                ?.GetProperty("consoleFlags", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            if (flagsProperty == null) Assert.Ignore("the Console's flags are not reachable on this Unity version");

            var marker = "__mcp_collapse_" + System.Guid.NewGuid().ToString("N");
            UnityEngine.Debug.Log(marker);
            UnityEngine.Debug.Log(marker);   // two identical entries, one collapsed row

            var persons = (int)flagsProperty.GetValue(null);
            try
            {
                flagsProperty.SetValue(null, persons | LogEntriesBridge.ConsoleFlagCollapse);
                LogEntriesBridge.GetCountsByType(out var e, out var w, out var l);
                int read;
                using (var session = LogEntriesBridge.BeginRead()) read = session.Count;

                Assert.AreEqual(read, e + w + l, "the counts followed the Console's Collapse toggle instead of the entries");
                Assert.AreEqual(persons | LogEntriesBridge.ConsoleFlagCollapse, (int)flagsProperty.GetValue(null),
                    "counting changed the person's Console toggles");
            }
            finally { flagsProperty.SetValue(null, persons); }
        }

        [Test]
        public void ReadSession_DecodesEntriesWithoutThrowing()
        {
            using var session = LogEntriesBridge.BeginRead();
            for (var i = 0; i < System.Math.Min(session.Count, 10); i++)
            {
                Assert.IsTrue(session.TryReadEntry(i, out LogEntriesBridge.LogEntryData data));
                Assert.IsNotNull(data.Message);
            }
        }
    }
}
