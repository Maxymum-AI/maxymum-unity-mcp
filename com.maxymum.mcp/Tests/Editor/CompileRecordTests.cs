// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks script_get_compile_errors never claims a clean compile it has no record of. compilationFinished fires just before a domain reload, so a record in plain statics is wiped.
    /// </summary>
    [TestFixture]
    public class CompileRecordTests
    {
        private static JObject Report(bool known, bool succeeded, DateTime finished,
            List<UnityEventBridge.CompilerMessageInfo> messages = null, bool includeWarnings = true)
            => JObject.FromObject(ScriptTools.BuildCompileReport(
                known, succeeded, finished,
                messages ?? new List<UnityEventBridge.CompilerMessageInfo>(),
                includeWarnings, isCompiling: false));

        private static UnityEventBridge.CompilerMessageInfo Msg(bool isError, string text = "boom")
            => new UnityEventBridge.CompilerMessageInfo
            { Message = text, File = "Assets/X.cs", Line = 3, Column = 5, IsError = isError };

        // A script_evaluate build must not replace the project's compile record, or
        // script_get_compile_errors would report success over a failed compile.
        [Test]
        public async System.Threading.Tasks.Task AnEvalDoesNotReplaceTheProjectsCompileRecord()
        {
            var (succeeded, messages, finished) = (UnityEventBridge.LastCompilationSucceeded,
                UnityEventBridge.LastCompilationMessages, UnityEventBridge.LastCompilationFinishedUtc);
            try
            {
                UnityEventBridge.SetCompilationRecordForTests(false,
                    new List<UnityEventBridge.CompilerMessageInfo> { Msg(true, "planted") },
                    new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

                var eval = await EvalTools.Evaluate("return 1;");
                Assert.IsFalse(eval.IsError, "arrangement: the eval failed: " + eval.Content[0].Text);

                Assert.IsFalse(UnityEventBridge.LastCompilationSucceeded, "the eval's own build replaced the project's failed compile");
                Assert.AreEqual("planted", UnityEventBridge.LastCompilationMessages[0].Message);
            }
            finally
            {
                UnityEventBridge.SetCompilationRecordForTests(succeeded, messages, finished);
            }
        }

        // The eval test above sees the problem only when its eval is the first build after a domain
        // reload. This drives the two compile callbacks directly, the way Unity calls them for a
        // sandbox-only build.
        [Test]
        public void ABuildOfOnlySandboxAssemblies_LeavesTheRecordAlone()
        {
            var (succeeded, messages, finished) = (UnityEventBridge.LastCompilationSucceeded,
                UnityEventBridge.LastCompilationMessages, UnityEventBridge.LastCompilationFinishedUtc);
            try
            {
                UnityEventBridge.SetCompilationRecordForTests(false,
                    new List<UnityEventBridge.CompilerMessageInfo> { Msg(true, "planted") },
                    new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

                UnityEventBridge.OnAssemblyCompilationFinished(McpPaths.Temp("CompileRecordTests", "Eval.dll"),
                    new UnityEditor.Compilation.CompilerMessage[0]);
                UnityEventBridge.OnCompilationFinished(null);

                Assert.IsFalse(UnityEventBridge.LastCompilationSucceeded, "a sandbox-only build replaced the project's failed compile");
                Assert.AreEqual("planted", UnityEventBridge.LastCompilationMessages[0].Message);
            }
            finally
            {
                UnityEventBridge.SetCompilationRecordForTests(succeeded, messages, finished);
            }
        }

        [Test]
        public void WithNoRecordTheOutcomeFieldsAreNullNotDefaults()
        {
            var r = Report(known: false, succeeded: true, finished: default);

            Assert.IsTrue(r["lastCompilationSucceeded"].Type == JTokenType.Null,
                "Reporting `true` here is a clean-compile claim with no evidence behind it.");
            Assert.IsTrue(r["lastCompilationUtc"].Type == JTokenType.Null,
                "0001-01-01 must never be emitted as though it were a real timestamp.");
        }

        [Test]
        public void WithNoRecordTheNoteSaysUnknownRatherThanClean()
        {
            var note = Report(known: false, succeeded: true, finished: default)["compileRecord"].Value<string>();

            Assert.IsNotEmpty(note);
            StringAssert.Contains("UNKNOWN", note);
            StringAssert.Contains("NOT because the project is verified clean", note,
                "The counts being 0 is the trap — say so outright.");
        }

        [Test]
        public void TheNoteRecommendsTheCompileThatDoesNotReloadTheDomain()
        {
            // asset_refresh reloads the domain and interrupts calls in flight, so the note leads with script_compile_check.
            var note = Report(known: false, succeeded: true, finished: default)["compileRecord"].Value<string>();

            StringAssert.Contains("script_compile_check", note);
            StringAssert.Contains("no domain reload", note);
            StringAssert.Contains("interrupt any tool call", note);
        }

        [Test]
        public void WithARecordTheOutcomeFieldsAreReported()
        {
            var when = new DateTime(2026, 9, 7, 8, 30, 0, DateTimeKind.Utc);
            var r = Report(known: true, succeeded: true, finished: when);

            Assert.AreEqual(true, r["lastCompilationSucceeded"].Value<bool>());
            StringAssert.StartsWith("2026-09-07T08:30:00", r["lastCompilationUtc"].Value<string>());
            Assert.IsTrue(r["compileRecord"].Type == JTokenType.Null,
                "The note is for the unknown case only — always-on advice is advice nobody reads.");
        }

        [Test]
        public void AFailedCompileIsReportedAsFailedWithItsErrors()
        {
            var r = Report(known: true, succeeded: false, finished: DateTime.UtcNow,
                messages: new List<UnityEventBridge.CompilerMessageInfo> { Msg(true), Msg(false) });

            Assert.AreEqual(false, r["lastCompilationSucceeded"].Value<bool>());
            Assert.AreEqual(1, r["errorCount"].Value<int>());
            Assert.AreEqual(1, r["warningCount"].Value<int>());
            Assert.AreEqual(2, ((JArray)r["entries"]).Count);
        }

        [Test]
        public void WarningsAreCountedEvenWhenNotListed()
        {
            // includeWarnings filters only the listing, so the count still reports every warning.
            var r = Report(known: true, succeeded: true, finished: DateTime.UtcNow,
                messages: new List<UnityEventBridge.CompilerMessageInfo> { Msg(false), Msg(false) },
                includeWarnings: false);

            Assert.AreEqual(2, r["warningCount"].Value<int>());
            Assert.AreEqual(0, ((JArray)r["entries"]).Count);
        }

        [Test]
        public void HasCompilationRecordAgreesWithTheTimestamp()
        {
            // The known flag comes from this property alone, so the two must agree in any session.
            Assert.AreEqual(
                UnityEventBridge.LastCompilationFinishedUtc != default,
                UnityEventBridge.HasCompilationRecord);
        }

        [Test]
        public void NullMessagesAreTreatedAsEmptyRatherThanThrowing()
        {
            // A failed restore leaves the list unset, and the report must still answer then.
            var r = JObject.FromObject(ScriptTools.BuildCompileReport(
                known: false, succeeded: false, finishedUtc: default,
                messages: null, includeWarnings: true, isCompiling: false));

            Assert.AreEqual(0, r["errorCount"].Value<int>());
        }
    }
}
