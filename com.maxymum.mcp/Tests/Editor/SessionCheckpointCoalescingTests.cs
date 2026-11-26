// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// However many sessions ask, one session checkpoint runs and at most one more is owed.
    /// Otherwise a client that opens a session every few seconds queues checkpoints behind one git process.
    /// The rule is pure, so it runs here without a store, a session or a save.
    /// </summary>
    [TestFixture]
    [NoAutoStaticsCleanup]
    public class SessionCheckpointCoalescingTests
    {
        [Test]
        public void TheFirstRequestStartsARun()
        {
            var state = CheckpointTools.Idle;
            Assert.IsTrue(CheckpointTools.TryBeginRun(ref state));
            Assert.AreEqual(CheckpointTools.Running, state);
        }

        [Test]
        public void AnyNumberOfRequestsDuringARunOweExactlyOneMore()
        {
            var state = CheckpointTools.Idle;
            Assert.IsTrue(CheckpointTools.TryBeginRun(ref state));

            for (int i = 0; i < 13; i++)
                Assert.IsFalse(CheckpointTools.TryBeginRun(ref state),
                    "a request during a run started a second one alongside it");

            Assert.IsTrue(CheckpointTools.FinishRun(ref state, mayRerun: true),
                "the sessions that started during the run were owed a checkpoint of their own and got none");
            Assert.AreEqual(CheckpointTools.Running, state);

            Assert.IsFalse(CheckpointTools.FinishRun(ref state, mayRerun: true),
                "thirteen requests produced more than one extra run");
            Assert.AreEqual(CheckpointTools.Idle, state);
        }

        [Test]
        public void ARunNobodyAskedAfterEndsIdle()
        {
            var state = CheckpointTools.Idle;
            Assert.IsTrue(CheckpointTools.TryBeginRun(ref state));
            Assert.IsFalse(CheckpointTools.FinishRun(ref state, mayRerun: true));
            Assert.AreEqual(CheckpointTools.Idle, state);
            Assert.IsTrue(CheckpointTools.TryBeginRun(ref state), "the next session after an idle store did not start one");
        }

        /// <summary>During a reload the owed run is dropped, and the next domain runs it.</summary>
        [Test]
        public void ADomainOnItsWayOutSettlesIdleWhateverWasOwed()
        {
            var state = CheckpointTools.Idle;
            Assert.IsTrue(CheckpointTools.TryBeginRun(ref state));
            Assert.IsFalse(CheckpointTools.TryBeginRun(ref state));

            Assert.IsFalse(CheckpointTools.FinishRun(ref state, mayRerun: false));
            Assert.AreEqual(CheckpointTools.Idle, state);
        }
    }
}
