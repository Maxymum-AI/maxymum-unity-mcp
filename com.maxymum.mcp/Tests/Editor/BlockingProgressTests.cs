// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// build_player blocks the main thread for the whole build. A client's idle timeout resets on a
    /// progress notification, so progress comes from a pool thread for as long as the main thread
    /// is busy.
    /// </summary>
    [TestFixture]
    public class BlockingProgressTests
    {
        [Test]
        public void ProgressKeepsComingWhileTheMainThreadIsBlocked_InIncreasingOrder()
        {
            var sent = new List<(int number, string message, int thread)>();
            var mainThread = Thread.CurrentThread.ManagedThreadId;
            using (var progress = BlockingProgress.Start((n, m) => { lock (sent) sent.Add((n, m, Thread.CurrentThread.ManagedThreadId)); },
                       since => $"busy {since.TotalMilliseconds:0} ms", TimeSpan.FromMilliseconds(80)))
            {
                progress.Report("started");
                Thread.Sleep(450);   // stands in for the build, which holds the main thread
                progress.Finish("finished");
            }
            int countAtEnd;
            lock (sent) countAtEnd = sent.Count;
            Thread.Sleep(250);

            lock (sent)
            {
                Assert.AreEqual(countAtEnd, sent.Count, "progress kept coming after the work was over");
                Assert.GreaterOrEqual(sent.Count, 4, "no progress while the main thread was blocked: " + sent.Count);
                Assert.AreEqual("started", sent[0].message);
                Assert.AreEqual("finished", sent[sent.Count - 1].message);
                for (int i = 1; i < sent.Count; i++)
                    Assert.Greater(sent[i].number, sent[i - 1].number, "MCP requires progress to increase");
                Assert.IsTrue(sent.Exists(s => s.thread != mainThread && s.message.StartsWith("busy")), "the keep-alives did not come from another thread");
            }
        }

        [Test]
        public void BuildPlayerReportsWhileItBuilds()
        {
            var source = File.ReadAllText(Path.Combine(ToolNameReferenceTests.PackageRoot(), "Editor", "Tools", "BuildTools.Defines.cs"));
            StringAssert.Contains("BlockingProgress.ForCurrentCall(", source, "build_player does not report progress while it builds");
        }
    }
}
