// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections;
using System.IO;
using System.Linq;
using Maxymum.Mcp.Tools;
using NUnit.Framework;
using UnityEditor;
using UnityEngine.TestTools;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// delayCall does not fire in an unfocused editor, and update does. A terminal session leaves the editor unfocused, so tools must not wait on delayCall.
    /// </summary>
    [TestFixture]
    public class EditorTickSchedulingTests
    {
        /// <summary>
        /// Under the test runner delayCall fires even when unfocused, so this checks only the later tick. <see cref="NoToolSchedulesWorkOnDelayCall"/> covers delayCall.
        /// </summary>
        [UnityTest]
        public IEnumerator TheImportLaunchRunsOnALaterTickNotTheCallingFrame()
        {
            var ran = false;
            PackageImportJobs.ScheduleOnNextTick(() => ran = true);
            Assert.IsFalse(ran, "the launch ran on the calling frame — it must wait for the next tick");

            for (var i = 0; i < 10 && !ran; i++) yield return null;
            Assert.IsTrue(ran, "the scheduled launch never ran");
        }

        [UnityTest]
        public IEnumerator TheLaunchRunsOnceNotEveryTick()
        {
            var runs = 0;
            PackageImportJobs.ScheduleOnNextTick(() => runs++);
            for (var i = 0; i < 10; i++) yield return null;
            Assert.AreEqual(1, runs, "the one-shot handler did not unsubscribe itself");
        }

        /// <summary>Reads the source, so it catches a tool using delayCall whether or not this editor has focus.</summary>
        [Test]
        public void NoToolSchedulesWorkOnDelayCall()
        {
            var root = SceneOnlyToolTests.FindToolsRoot();
            Assert.IsNotNull(root, "package sources not locatable — a skip here would read as a pass");

            var offenders = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories)
                .SelectMany(f => TestSourceCache.Text(f).Split('\n')
                    .Select((line, i) => (file: Path.GetFileName(f), line: i + 1, text: line.Trim())))
                .Where(l => !l.text.StartsWith("//") && !l.text.StartsWith("///") && !l.text.StartsWith("*"))
                .Where(l => l.text.Contains("EditorApplication.delayCall"))
                .Select(l => $"{l.file}:{l.line}")
                .ToList();

            Assert.IsEmpty(offenders,
                "tool code schedules on EditorApplication.delayCall, which never fires while the editor is "
                + "unfocused — use the next update tick or MainThreadDispatcher: " + string.Join(", ", offenders));
        }
    }
}
