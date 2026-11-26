// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.TestTools;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks the three properties <see cref="ChildProcess"/> rests on. A killed child takes every process holding its output with it. A stop leaves nothing running and lets nothing start. A process whose output stays open is never disposed.
    /// The tests use git -c alias.zz=!sleep N zz, since on Windows git, sh and sleep sit behind the launcher holding the pipes.
    /// Every stop uses the test's own registry, because the editor's may hold a checkpoint's git.
    /// </summary>
    [TestFixture]
    [NoAutoStaticsCleanup]
    public class ChildProcessTests
    {
        const string SleepSixty = "-c \"alias.zz=!sleep 60\" zz";

        static ProcessStartInfo Git(string arguments) =>
            new ProcessStartInfo { FileName = "git", Arguments = arguments };

        [SetUp]
        public void SetUp()
        {
            if (!GitCheckpointStore.IsGitAvailable)
                Assert.Ignore("git is not installed — these tests use it to build a process tree.");
        }

        [Test]
        public void ItReturnsWhatTheChildWroteAndHowItExited()
        {
            var undisposedBefore = ChildProcess.LeftUndisposedForTests;
            var r = ChildProcess.Run(Git("--version"), 30000, "git --version");

            Assert.AreEqual(0, r.ExitCode, r.StdErr);
            StringAssert.StartsWith("git version", r.StdOut);
            Assert.IsFalse(r.TimedOut);
            Assert.IsFalse(r.Stopped);
            Assert.AreEqual(DateTime.MinValue, r.KilledUtc, "nothing was killed, so nothing may be reported as killed");
            Assert.AreEqual(undisposedBefore, ChildProcess.LeftUndisposedForTests,
                "both streams ended, so the process had to be disposed rather than left to the collector");
        }

        /// <summary>
        /// A descendant beyond the tree kill holds the pipes open, so Run must return without disposing and must not report a kill.
        /// The shell starts sleep in the background and exits, so no tree walk finds sleep.
        /// </summary>
        [Test]
        public void AProcessWhoseOutputIsStillOpenIsLeftUndisposed()
        {
            var undisposedBefore = ChildProcess.LeftUndisposedForTests;
            ChildProcess.SetDrainMsForTests(300);
            try
            {
                LogAssert.Expect(LogType.Warning, new Regex("still holds its output open"));

                var clock = Stopwatch.StartNew();
                var r = ChildProcess.Run(Git("-c \"alias.zz=!sleep 5 &\" zz"), 30000, "git zz (sleep 5 &)");
                clock.Stop();

                Assert.IsFalse(r.TimedOut, "the shell exits at once; only the sleep it left behind is still running");
                Assert.AreEqual(0, r.ExitCode, "the shell exited by itself, so its own exit code comes back");
                Assert.AreEqual(DateTime.MinValue, r.KilledUtc,
                    "the shell exited by itself, so the tree kill found nothing to kill, yet a kill was reported. "
                    + "The checkpoint store answers a reported kill by deleting its lock files, and the only git "
                    + "that could still hold one is whatever is holding these pipes.");
                Assert.Less(clock.Elapsed.TotalSeconds, 4,
                    $"Run took {clock.Elapsed.TotalSeconds:0.0}s, so it waited for the background sleep instead of "
                    + "giving up on the drain: the sleep never held the pipes, and this proves nothing");
                Assert.AreEqual(undisposedBefore + 1, ChildProcess.LeftUndisposedForTests,
                    "Run disposed a process whose readers were still waiting on its pipes. On a thread a script "
                    + "reload has aborted, that dispose never returns and the reload never completes.");
            }
            finally
            {
                ChildProcess.SetDrainMsForTests(0);
            }
        }

        /// <summary>
        /// A stop that finds the child gone kills nothing and must say so. The call then gives up after one drain.
        /// </summary>
        [Test]
        public void AStopThatFindsTheChildGoneReportsNoKill()
        {
            var reg = ChildProcess.NewRegistryForTests();
            ChildProcess.SetDrainMsForTests(2000);
            try
            {
                LogAssert.Expect(LogType.Warning, new Regex("still holds its output open"));

                // Stop from another thread during Run, as a reload does. By then the call drains the shell's leftover sleep.
                var liveAtStop = 0;
                var stopper = Task.Run(() =>
                {
                    var deadline = DateTime.UtcNow.AddSeconds(10);
                    while (reg.LiveCount == 0 && DateTime.UtcNow < deadline) Thread.Sleep(20);
                    Thread.Sleep(1000);
                    liveAtStop = reg.LiveCount;
                    reg.StopAll(ChildProcess.ReloadWaitMs);
                });

                var clock = Stopwatch.StartNew();
                var r = ChildProcess.Run(Git("-c \"alias.zz=!sleep 5 &\" zz"), 30000, "git zz (sleep 5 &)", reg);
                clock.Stop();

                Assert.IsTrue(stopper.Wait(TimeSpan.FromSeconds(10)), "the stop never returned");
                Assert.Greater(liveAtStop, 0, "the stop landed after the call had returned, so this proves nothing");
                Assert.AreEqual(DateTime.MinValue, r.KilledUtc,
                    "the stop found the shell already gone and killed nothing, yet a kill was reported. The "
                    + "checkpoint store answers a reported kill by deleting the store's lock files.");
                Assert.Less(clock.Elapsed.TotalSeconds, 3.5,
                    $"Run took {clock.Elapsed.TotalSeconds:0.0}s against a 2s drain: after a kill that killed "
                    + "nothing it waited a second drain out, on a process no kill reached");
            }
            finally
            {
                ChildProcess.SetDrainMsForTests(0);
                reg.ResumeAfterStopForTests();
            }
        }

        /// <summary>
        /// End of stream arrives only when every process holding the pipes has gone, so a prompt return after the timeout proves the grandchild died.
        /// Killing only the started process takes about 11.5s against the 10s bound. The margin is thin, so <see cref="ChildProcess.DrainMs"/> and the bound change together.
        /// </summary>
        [Test]
        public void ATimedOutChildIsKilledWithEveryProcessHoldingItsOutput()
        {
            var clock = Stopwatch.StartNew();
            var r = ChildProcess.Run(Git(SleepSixty), 1500, "git zz (sleep 60)");
            clock.Stop();

            Assert.IsTrue(r.TimedOut, "the child should have outlived its 1.5s timeout");
            Assert.AreNotEqual(DateTime.MinValue, r.KilledUtc,
                "a killed child has to say when, or the locks it left cannot be told from live ones");
            Assert.Less(clock.Elapsed.TotalSeconds, 10,
                $"Run took {clock.Elapsed.TotalSeconds:0.0}s to come back from a 1.5s timeout, so something "
                + "kept the child's output open after the kill: only the process started was killed, not "
                + "its tree. That is the state in which a script reload hangs for good.");
        }

        /// <summary>
        /// A test's stop must not reach the editor's registry, which may hold a checkpoint's git. Stopping it would kill that git and block every later child.
        /// </summary>
        [Test]
        public void ATestsStopLeavesTheEditorsOwnChildrenRunning()
        {
            var reg = ChildProcess.NewRegistryForTests();
            try
            {
                // Started the way production code starts every child, as a checkpoint's git is.
                var editors = Task.Run(() =>
                    ChildProcess.Run(Git("-c \"alias.zz=!sleep 2\" zz"), 30000, "git zz (the editor's)"));
                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (ChildProcess.LiveCountForTests == 0 && DateTime.UtcNow < deadline) Thread.Sleep(20);
                Assert.Greater(ChildProcess.LiveCountForTests, 0, "the editor's child never started, so this proves nothing");

                reg.StopAll(ChildProcess.ReloadWaitMs);

                Assert.IsFalse(ChildProcess.IsStopping,
                    "a test's stop left the editor refusing every new child, which only a reload may do");
                var during = ChildProcess.Run(Git("--version"), 30000, "git --version");
                Assert.IsFalse(during.Stopped, "the editor refused a child because a test had stopped");
                Assert.AreEqual(0, during.ExitCode, during.StdErr);

                Assert.IsTrue(editors.Wait(TimeSpan.FromSeconds(15)), "the editor's child never finished");
                Assert.IsFalse(editors.Result.Stopped, "a test's stop killed a child the test never started");
                Assert.AreEqual(0, editors.Result.ExitCode, editors.Result.StdErr);
            }
            finally
            {
                reg.ResumeAfterStopForTests();
            }
        }

        /// <summary>
        /// A stop kills the child's tree, says when, and waits for the call that started it.
        /// </summary>
        [Test]
        public void StoppingKillsARunningChildAndLetsNothingStartAfterIt()
        {
            var reg = ChildProcess.NewRegistryForTests();
            try
            {
                var running = Task.Run(() => ChildProcess.Run(Git(SleepSixty), 120000, "git zz (sleep 60)", reg));
                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (reg.LiveCount == 0 && DateTime.UtcNow < deadline) Thread.Sleep(20);
                Assert.Greater(reg.LiveCount, 0, "the child never started, so this proves nothing");
                // Let git start its shell. A sooner stop leaves no tree, so the test would pass without the tree kill.
                Thread.Sleep(1500);

                var clock = Stopwatch.StartNew();
                reg.StopAll(ChildProcess.ReloadWaitMs);
                clock.Stop();

                // StopAll waits for the call's finally, and the Task completes just after.
                Assert.IsTrue(running.Wait(TimeSpan.FromSeconds(2)),
                    "StopAll returned while the call it stopped was still running. Before a reload, that is the hang.");
                Assert.Less(clock.Elapsed.TotalMilliseconds, ChildProcess.ReloadWaitMs,
                    "the stop only finished by running out its deadline");
                Assert.IsTrue(running.Result.Stopped, "a call cut short by a stop must say so, not report a git failure");
                Assert.AreNotEqual(DateTime.MinValue, running.Result.KilledUtc,
                    "a stop that killed a live child has to say when, or the locks it left cannot be told from live ones");
                Assert.AreEqual(0, reg.LiveCount);

                var after = ChildProcess.Run(Git("--version"), 30000, "git --version", reg);
                Assert.IsTrue(after.Stopped, "a child was started after the stop, in a domain that is going away");
            }
            finally
            {
                // reg comes from NewRegistryForTests, never the editor's, so this clears only its own stop.
                reg.ResumeAfterStopForTests();
            }
        }
    }
}
