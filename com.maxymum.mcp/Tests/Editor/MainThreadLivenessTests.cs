// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Reflection;
using Maxymum.Mcp.Core.Server;
using Maxymum.Mcp.Editor.Unity.Threading;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks a frozen editor reports the stall. A modal dialog stops EditorApplication.update, so every queued call waits behind it.
    /// Unity shows a Missing Signature dialog for an unsigned .unitypackage even with interactive false, and no setting turns it off.
    /// The heartbeat is driven directly, since a test runner cannot dismiss a modal.
    /// </summary>
    [TestFixture]
    [NoAutoStaticsCleanup]
    public partial class MainThreadLivenessTests
    {
        /// <summary>Backdate the heartbeat so a stall shows without one. The field stays private so production code cannot set the clock.</summary>
        private static void Backdate(TimeSpan by)
        {
            var f = typeof(MainThreadLiveness).GetField("s_lastTickUtcTicks",
                BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(f, "the heartbeat field was renamed — this test can no longer drive it");
            f.SetValue(null, DateTime.UtcNow.Ticks - by.Ticks);
        }

        [TearDown]
        public void RestoreHeartbeat() => MainThreadLiveness.NoteTick();

        [Test]
        public void ATickingEditorReportsNothing()
        {
            MainThreadLiveness.NoteTick();

            Assert.IsNull(MainThreadLiveness.DescribeIfStalled(),
                "a healthy editor must produce NO line. A reassuring line on every timeout is how "
                + "a reader learns to skip the one that matters.");
        }

        [Test]
        public void AStalledEditorSaysSoAndSaysWhereToLook()
        {
            Backdate(MainThreadLiveness.StallThreshold + TimeSpan.FromSeconds(5));

            var text = MainThreadLiveness.DescribeIfStalled();
            Assert.IsNotNull(text);
            StringAssert.Contains("main thread", text);
            StringAssert.Contains("editor window", text,
                "the message must send the reader to the editor window. The Project window is the "
                + "wrong place to look for a frozen editor.");
        }

        /// <summary>An unfocused editor or one with Auto Refresh off ticks slowly, so the threshold sits far above a dropped frame.</summary>
        [Test]
        public void ABriefGapIsNotAStall()
        {
            Backdate(TimeSpan.FromSeconds(2));

            Assert.IsNull(MainThreadLiveness.DescribeIfStalled());
        }

        /// <summary>An empty queue is the normal state, so the heartbeat comes from the drain tick and not from dispatched work.</summary>
        [Test]
        public void DrainingAnEmptyQueueStillCountsAsAlive()
        {
            Backdate(MainThreadLiveness.StallThreshold + TimeSpan.FromSeconds(5));
            Assert.IsNotNull(MainThreadLiveness.DescribeIfStalled(), "precondition");

            MainThreadDispatcher.DrainQueue();   // nothing queued

            Assert.IsNull(MainThreadLiveness.DescribeIfStalled(),
                "the heartbeat is gated on there being work to do, so an idle editor reads as "
                + "frozen and every long call would claim the editor is blocked");
        }

        /// <summary>Editor/Core has no Unity dependency, so the transport asks through a hook. An unfilled hook in the editor turns the check off with no sign.</summary>
        [Test]
        public void TheTransportHookIsActuallyFilled()
        {
            Assert.IsNotNull(HttpTransport.StallDescriber,
                "HttpTransport.StallDescriber was never assigned — MainThreadDispatcher's static "
                + "constructor is what fills it, so either it moved or it stopped running.");

            MainThreadLiveness.NoteTick();
            Assert.IsNull(HttpTransport.StallDescriber(), "a ticking editor reports nothing");

            Backdate(MainThreadLiveness.StallThreshold + TimeSpan.FromSeconds(5));
            Assert.IsNotNull(HttpTransport.StallDescriber(),
                "the hook is wired to something that does not observe the heartbeat");
        }
    }
}
