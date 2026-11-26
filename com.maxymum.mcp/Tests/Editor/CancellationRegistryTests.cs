// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading;
using Maxymum.Mcp.Core.Handlers;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// A request id is unique only to one client, so the registry keys by client and id. Only the
    /// owning frame disposes its source, because it reads <c>cts.Token</c> after its await.
    /// They test the rules directly, because a passing race test proves nothing.
    /// </summary>
    [TestFixture]
    public class CancellationRegistryTests
    {
        // Every test runs against a private store. ClearAll on the real store would cancel every
        // request in flight, including the test run that runs this fixture.
        private System.IDisposable _isolation;

        [SetUp]
        public void SetUp() => _isolation = CancellationRegistry.IsolateForTests();

        [TearDown]
        public void TearDown() => _isolation?.Dispose();

        // Run work on a new thread, as ToolsHandler calls Begin off the main thread.
        // Task.Run(...).Wait() can inline the task onto the main thread.
        private static void OnAnotherThread(System.Action work)
        {
            System.Exception failure = null;
            var thread = new Thread(() =>
            {
                try { work(); }
                catch (System.Exception ex) { failure = ex; }
            });
            thread.Start();
            thread.Join();   // safe on the main thread, since the work never waits for it
            if (failure != null) throw new System.InvalidOperationException("the other thread threw", failure);
        }

        [Test]
        public void ARealRequestInFlightSurvivesATestsClearAll()
        {
            _isolation.Dispose();                                  // step outside, as a real request would be
            var real = CancellationRegistry.Begin("real-in-flight");
            try
            {
                using (CancellationRegistry.IsolateForTests())
                {
                    CancellationRegistry.Begin("test-owned");
                    CancellationRegistry.ClearAll();
                }

                Assert.IsFalse(real.IsCancellationRequested,
                    "a test's ClearAll cancelled a request that was already in flight");
                Assert.IsTrue(CancellationRegistry.Cancel("real-in-flight"),
                    "the real request is no longer registered, so notifications/cancelled can no longer reach it");
            }
            finally
            {
                CancellationRegistry.End("real-in-flight", real);
                _isolation = CancellationRegistry.IsolateForTests();   // TearDown disposes this one
            }
        }

        /// <summary>
        /// The request also stays reachable by notifications/cancelled.
        /// </summary>
        [Test]
        public void ARealRequestThatBeginsDuringATestSurvivesItsClearAll()
        {
            CancellationTokenSource real = null;
            OnAnotherThread(() => real = CancellationRegistry.Begin("real-mid-test"));
            try
            {
                CancellationRegistry.Begin("test-owned");
                CancellationRegistry.ClearAll();

                Assert.IsFalse(real.IsCancellationRequested,
                    "a test's ClearAll cancelled a real request that began while the test was running");
                var reached = false;
                OnAnotherThread(() => reached = CancellationRegistry.Cancel("real-mid-test"));
                Assert.IsTrue(reached,
                    "the real request is not in the real store, so notifications/cancelled can no longer reach it");
            }
            finally
            {
                OnAnotherThread(() => CancellationRegistry.End("real-mid-test", real));
            }
        }

        /// <summary>
        /// An owner's finally runs wherever its last await resumed, not where it called Begin, so End
        /// searches every store.
        /// </summary>
        [Test]
        public void End_FromAnotherThread_StillDeregisters()
        {
            var before = CancellationRegistry.InFlightCount;
            var cts = CancellationRegistry.Begin("ends-elsewhere");

            OnAnotherThread(() => CancellationRegistry.End("ends-elsewhere", cts));

            Assert.AreEqual(before, CancellationRegistry.InFlightCount,
                "End left its entry registered because it ran on a different thread from Begin");
        }

        [Test]
        public void Cancel_DoesNotDispose_SoTheOwningFrameCanStillReadItsToken()
        {
            // After a cancel the handler still reads cts.Token on the way out.
            var cts = CancellationRegistry.Begin("req-a");

            Assert.IsTrue(CancellationRegistry.Cancel("req-a"));

            Assert.DoesNotThrow(() => { var _ = cts.Token; },
                "Cancel must not dispose — the owner is still holding this source and reads its token after the await");
            Assert.IsTrue(cts.IsCancellationRequested, "the cancellation must actually have been signalled");

            CancellationRegistry.End("req-a", cts);
        }

        [Test]
        public void ClearAll_CancelsWithoutDisposing()
        {
            // ClearAll runs from beforeAssemblyReload, while requests are still in flight.
            var cts = CancellationRegistry.Begin("req-reload");

            CancellationRegistry.ClearAll();

            Assert.IsTrue(cts.IsCancellationRequested);
            Assert.DoesNotThrow(() => { var _ = cts.Token; },
                "a reload must leave in-flight frames able to observe cancellation, not throw at them");

            CancellationRegistry.End("req-reload", cts);
        }

        [Test]
        public void End_DisposesItsOwnSource()
        {
            var cts = CancellationRegistry.Begin("req-b");
            CancellationRegistry.End("req-b", cts);

            Assert.Throws<System.ObjectDisposedException>(() => { var _ = cts.Token; },
                "the owner disposes on the way out, or every request leaks a source");
        }

        [Test]
        public void End_OfASupersededRequest_DoesNotEvictTheLiveOne()
        {
            // A duplicate id or two clients without a session share a key. The first End must not evict the second.
            var first = CancellationRegistry.Begin("dup");
            var second = CancellationRegistry.Begin("dup");   // same key, replaces the entry

            CancellationRegistry.End("dup", first);

            Assert.IsTrue(CancellationRegistry.Cancel("dup"),
                "the still-running request must remain addressable after an earlier one ended");
            Assert.IsTrue(second.IsCancellationRequested);
            Assert.IsFalse(first.IsCancellationRequested,
                "and the one that already ended must not be cancelled retroactively");

            CancellationRegistry.End("dup", second);
        }

        [Test]
        public void End_IsSafeWhenTheEntryWasAlreadyCleared()
        {
            // ClearAll drops entries, and every owner still runs its finally afterwards.
            var cts = CancellationRegistry.Begin("req-c");
            CancellationRegistry.ClearAll();

            Assert.DoesNotThrow(() => CancellationRegistry.End("req-c", cts));
        }

        [Test]
        public void Begin_WithNoRequestId_IsNotRegisteredButIsStillOwned()
        {
            // Nothing can address it, so registering would only leak. The caller still disposes it.
            var before = CancellationRegistry.InFlightCount;
            var cts = CancellationRegistry.Begin(null);

            Assert.AreEqual(before, CancellationRegistry.InFlightCount);
            Assert.IsFalse(CancellationRegistry.Cancel(null));
            Assert.DoesNotThrow(() => CancellationRegistry.End(null, cts));
        }

        [Test]
        public void Cancel_OfAnUnknownRequest_ReportsFalse()
        {
            // The handler logs "already completed?" on false, so only a cancel that found its request answers true.
            Assert.IsFalse(CancellationRegistry.Cancel("never-began"));
        }
    }
}
