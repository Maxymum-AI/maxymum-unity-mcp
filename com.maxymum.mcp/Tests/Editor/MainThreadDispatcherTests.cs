// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp.Editor.Unity.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Maxymum.Mcp.Editor.Tests
{
    // These call DrainQueue() directly, so they skip update tick timing and cannot deadlock waiting on the main thread.
    [TestFixture]
    public class MainThreadDispatcherTests
    {
        [SetUp]
        public void SetUp()
        {
            MainThreadDispatcher.DrainQueue();
        }

        [Test]
        public void InvokeAsync_FuncReturnsValueAfterDrain()
        {
            var task = MainThreadDispatcher.InvokeAsync(() => 42);
            Assert.IsFalse(task.IsCompleted, "Task should not complete until the queue drains");

            MainThreadDispatcher.DrainQueue();

            Assert.IsTrue(task.IsCompletedSuccessfully);
            Assert.AreEqual(42, task.Result);
        }

        [Test]
        public void InvokeAsync_Action_CompletesAfterDrain()
        {
            int sideEffect = 0;
            var task = MainThreadDispatcher.InvokeAsync(() => sideEffect = 7);
            Assert.IsFalse(task.IsCompleted);

            MainThreadDispatcher.DrainQueue();

            Assert.IsTrue(task.IsCompletedSuccessfully);
            Assert.AreEqual(7, sideEffect);
        }

        [Test]
        public void InvokeAsync_FuncThrowing_FaultsTaskWithSameException()
        {
            var task = MainThreadDispatcher.InvokeAsync<int>(() => throw new InvalidOperationException("boom"));
            MainThreadDispatcher.DrainQueue();

            Assert.IsTrue(task.IsFaulted);
            var ex = Assert.ThrowsAsync<InvalidOperationException>(async () => await task);
            Assert.AreEqual("boom", ex.Message);
        }

        [Test]
        public void InvokeAsync_ActionThrowing_FaultsTaskWithSameException()
        {
            var task = MainThreadDispatcher.InvokeAsync(() => throw new InvalidOperationException("nope"));
            MainThreadDispatcher.DrainQueue();

            Assert.IsTrue(task.IsFaulted);
            var ex = Assert.ThrowsAsync<InvalidOperationException>(async () => await task);
            Assert.AreEqual("nope", ex.Message);
        }

        [Test]
        public void DrainQueue_PreservesEnqueueOrder()
        {
            var observed = new List<int>();
            for (int i = 0; i < 10; i++)
            {
                int captured = i;
                MainThreadDispatcher.InvokeAsync(() => observed.Add(captured));
            }

            MainThreadDispatcher.DrainQueue();

            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 }, observed);
        }

        [Test]
        public void DrainQueue_ProcessesAtMostMaxActionsPerFrame()
        {
            int total = MainThreadDispatcher.MaxActionsPerFrame + 10;
            var tasks = new List<Task>(total);
            for (int i = 0; i < total; i++)
                tasks.Add(MainThreadDispatcher.InvokeAsync(() => { }));

            MainThreadDispatcher.DrainQueue();

            int completedAfterFirstDrain = 0;
            foreach (var t in tasks) if (t.IsCompleted) completedAfterFirstDrain++;

            Assert.AreEqual(MainThreadDispatcher.MaxActionsPerFrame, completedAfterFirstDrain,
                "First drain should process exactly MaxActionsPerFrame items");

            MainThreadDispatcher.DrainQueue();

            int completedAfterSecondDrain = 0;
            foreach (var t in tasks) if (t.IsCompleted) completedAfterSecondDrain++;

            Assert.AreEqual(total, completedAfterSecondDrain,
                "Second drain should process the remaining items");
        }

        [Test]
        public void DrainQueue_ContinuesAfterAnIndividualActionThrows()
        {
            // The dispatcher logs the exception, and its LogAssert format differs across Unity versions.
            LogAssert.ignoreFailingMessages = true;
            try
            {
                int ranBefore = 0;
                int ranAfter = 0;

                MainThreadDispatcher.InvokeAsync(() => ranBefore++);
                MainThreadDispatcher.InvokeAsync(() => throw new InvalidOperationException("expected-throw-from-test"));
                MainThreadDispatcher.InvokeAsync(() => ranAfter++);

                MainThreadDispatcher.DrainQueue();

                Assert.AreEqual(1, ranBefore, "Action before the throwing one should have run");
                Assert.AreEqual(1, ranAfter, "Action after the throwing one should also have run");
            }
            finally
            {
                LogAssert.ignoreFailingMessages = false;
            }
        }

        [Test]
        public void InvokeAsync_FromBackgroundThread_QueuesOntoMainThread()
        {
            // Queue from a pool thread as a tool handler does. Awaiting there would deadlock, since the action needs the main thread.
            Task<int> queued = null;
            Task.Run(() => { queued = MainThreadDispatcher.InvokeAsync(() => 99); }).Wait();

            Assert.IsNotNull(queued);
            Assert.IsFalse(queued.IsCompleted, "Task should not complete until the main thread drains");

            MainThreadDispatcher.DrainQueue();

            Assert.IsTrue(queued.IsCompletedSuccessfully);
            Assert.AreEqual(99, queued.Result);
        }

        // Calls behind a frozen editor
        // A queued call waits while the editor is blocked, since a big import can hold the thread that long. It never runs after its caller left. These run on the main thread, so only DrainQueue() drains the queue.

        private static Func<TimeSpan> Frozen => () => TimeSpan.FromSeconds(99);
        private static Func<TimeSpan> Healthy => () => TimeSpan.Zero;

        [Test]
        public void AQueuedCallBehindAFrozenEditorWaitsAndThenRuns()
        {
            var task = MainThreadDispatcher.InvokeUnlessCancelledAsync(() => 1, CancellationToken.None,
                sinceLastTick: Frozen, pollMs: 10);

            Thread.Sleep(300);   // pool thread watchers run while the main thread stays frozen
            Assert.IsFalse(task.IsCompleted, "a call waiting behind a frozen editor was answered instead of waiting");

            MainThreadDispatcher.DrainQueue();   // the dialog closes and the queue drains
            Assert.AreEqual(1, task.Result);
        }

        [Test]
        public void ACancelledQueuedCallIsAnsweredAndNeverRunsLater()
        {
            var ran = false;
            using var cts = new CancellationTokenSource();
            var task = MainThreadDispatcher.InvokeUnlessCancelledAsync(() => { ran = true; return 1; }, cts.Token,
                sinceLastTick: Frozen, pollMs: 10);

            cts.Cancel();   // the client sent notifications/cancelled, or hung up
            Assert.IsTrue(task.IsCanceled, "the caller left, and the call was not answered as cancelled");

            MainThreadDispatcher.DrainQueue();
            Assert.IsFalse(ran, "the call RAN after its caller left — an edit landing with nobody watching");
        }

        [Test]
        public void AnAlreadyCancelledTokenNeverRuns()
        {
            var ran = false;
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var task = MainThreadDispatcher.InvokeUnlessCancelledAsync(() => { ran = true; return 1; }, cts.Token);

            MainThreadDispatcher.DrainQueue();
            Assert.IsTrue(task.IsCanceled);
            Assert.IsFalse(ran);
        }

        /// <summary>A started call may be the one holding the thread, so a late cancel must not abandon it.</summary>
        [Test]
        public void ACallThatAlreadyStartedIsNotAbandonedByALateCancel()
        {
            using var cts = new CancellationTokenSource();
            var task = MainThreadDispatcher.InvokeUnlessCancelledAsync(() => 3, cts.Token);
            MainThreadDispatcher.DrainQueue();   // runs to completion
            cts.Cancel();

            Assert.IsFalse(task.IsCanceled, "a call that had run was reported as cancelled");
            Assert.AreEqual(3, task.Result);
        }

        [Test]
        public void TheStallIsReportedWhileQueuedAndStopsOnceTheCallRuns()
        {
            var reports = 0;
            var task = MainThreadDispatcher.InvokeUnlessCancelledAsync(() => 5, CancellationToken.None,
                whileStalled: _ => Interlocked.Increment(ref reports), reportEvery: TimeSpan.FromMilliseconds(20),
                sinceLastTick: Frozen, pollMs: 10);

            Thread.Sleep(300);
            Assert.Greater(Volatile.Read(ref reports), 1, "a call queued behind a frozen editor said nothing about why");

            MainThreadDispatcher.DrainQueue();
            Assert.AreEqual(5, task.Result);
            Thread.Sleep(100);
            var after = Volatile.Read(ref reports);
            Thread.Sleep(200);
            Assert.AreEqual(after, Volatile.Read(ref reports), "the stall was still reported after the call ran");
        }

        [Test]
        public void AHealthyEditorRunsTheCallAndReportsNothing()
        {
            var reports = 0;
            var task = MainThreadDispatcher.InvokeUnlessCancelledAsync(() => 7, CancellationToken.None,
                whileStalled: _ => Interlocked.Increment(ref reports), reportEvery: TimeSpan.FromMilliseconds(20),
                sinceLastTick: Healthy, pollMs: 10);
            Thread.Sleep(150);
            MainThreadDispatcher.DrainQueue();
            Assert.AreEqual(7, task.Result);
            Assert.AreEqual(0, reports, "a healthy editor was reported as stalled");
        }
    }
}
