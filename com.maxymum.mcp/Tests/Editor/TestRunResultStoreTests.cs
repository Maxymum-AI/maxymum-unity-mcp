// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.IO;
using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class TestRunResultStoreTests
    {
        string _tempPath;

        [SetUp]
        public void SetUp()
        {
            _tempPath = Path.Combine(Path.GetTempPath(), "maxymum-mcp-test-results-" + System.Guid.NewGuid().ToString("N") + ".json");
            TestRunResultStore.OverridePathForTesting(_tempPath);
        }

        [TearDown]
        public void TearDown()
        {
            TestRunResultStore.ClearForTesting();
            if (File.Exists(_tempPath)) File.Delete(_tempPath);
        }

        static TestRunResultStore.TestEntry Entry(string name, string status, string message = null) =>
            new TestRunResultStore.TestEntry
            {
                name = name,
                fullName = "Fixture." + name,
                status = status,
                durationSeconds = 0.1,
                message = message,
            };

        [Test]
        public void BeginRecordComplete_RoundTrips()
        {
            TestRunResultStore.BeginRun("EditMode");
            Assert.AreEqual("running", TestRunResultStore.Read().status);

            TestRunResultStore.RecordTest(Entry("A", "Passed"));
            TestRunResultStore.RecordTest(Entry("B", "Failed", "expected 1 but was 2"));
            TestRunResultStore.CompleteRun(passed: 1, failed: 1, skipped: 0, inconclusive: 0, durationSeconds: 1.5);

            var snap = TestRunResultStore.Read();
            Assert.AreEqual("finished", snap.status);
            Assert.AreEqual("EditMode", snap.testMode);
            Assert.AreEqual(2, snap.total);
            Assert.AreEqual(1, snap.passed);
            Assert.AreEqual(1, snap.failed);
            Assert.AreEqual(1, snap.failures.Count);
            Assert.AreEqual("Fixture.B", snap.failures[0].fullName);
            StringAssert.Contains("expected 1", snap.failures[0].message);
            Assert.IsNotNull(snap.finishedAtUtc);
        }

        [Test]
        public void Read_AfterClear_FallsBackToPersistedFile()
        {
            TestRunResultStore.BeginRun("PlayMode");
            TestRunResultStore.CompleteRun(passed: 3, failed: 0, skipped: 1, inconclusive: 0, durationSeconds: 2.0);

            // Simulate a domain reload. Memory state goes and the file stays.
            TestRunResultStore.OverridePathForTesting(_tempPath);

            var snap = TestRunResultStore.Read();
            Assert.AreEqual("finished", snap.status);
            Assert.AreEqual(3, snap.passed);
            Assert.AreEqual(1, snap.skipped);
            Assert.AreEqual(4, snap.total);
        }

        [Test]
        public void RunCompleted_EventFires()
        {
            var fired = false;
            void Handler() => fired = true;
            TestRunResultStore.RunCompleted += Handler;
            TestRunResultStore.RaiseRunCompletedForTesting = true;
            try
            {
                TestRunResultStore.BeginRun("EditMode");
                TestRunResultStore.CompleteRun(1, 0, 0, 0, 0.5);
            }
            finally
            {
                TestRunResultStore.RunCompleted -= Handler;
                TestRunResultStore.RaiseRunCompletedForTesting = false;
            }
            Assert.IsTrue(fired);
        }

        [Test]
        public void CompleteRun_TotalsAreAuthoritative_AndFailureListReplaced()
        {
            TestRunResultStore.BeginRun("PlayMode");
            // Fewer test events than the totals, as when events are lost across a reload.
            TestRunResultStore.RecordTest(Entry("A", "Passed"));

            var treeFailures = new List<TestRunResultStore.TestEntry>
            {
                Entry("X", "Failed", "boom"),
                Entry("Y", "Failed", "bang"),
            };
            TestRunResultStore.CompleteRun(passed: 5, failed: 2, skipped: 0, inconclusive: 1,
                durationSeconds: 3.0, failures: treeFailures);

            var snap = TestRunResultStore.Read();
            Assert.AreEqual(8, snap.total);
            Assert.AreEqual(5, snap.passed);
            Assert.AreEqual(2, snap.failed);
            Assert.AreEqual(1, snap.inconclusive);
            Assert.AreEqual(2, snap.failures.Count);
        }

        [Test]
        public void RecordTest_TruncatesLongMessages_AndCapsFailureCount()
        {
            TestRunResultStore.BeginRun("EditMode");

            var longMessage = new string('x', 10_000);
            for (var i = 0; i < 150; i++)
                TestRunResultStore.RecordTest(Entry("T" + i, "Failed", longMessage));

            var snap = TestRunResultStore.Read();
            Assert.AreEqual(150, snap.failed);
            Assert.LessOrEqual(snap.failures.Count, 100, "stored failures must be capped");
            Assert.Less(snap.failures[0].message.Length, 5000, "messages must be truncated");
        }

        [Test]
        public void AFixturesFakeRun_DoesNotEndTheRealRunsWait()
        {
            var raised = false;
            void OnCompleted() => raised = true;
            TestRunResultStore.RunCompleted += OnCompleted;
            try
            {
                TestRunResultStore.BeginRun("EditMode");
                TestRunResultStore.CompleteRun(passed: 1, failed: 0, skipped: 0, inconclusive: 0, durationSeconds: 1);
            }
            finally { TestRunResultStore.RunCompleted -= OnCompleted; }

            Assert.IsFalse(raised, "a redirected store must not signal the real run as complete");
        }

        [Test]
        public void RunGuid_RecordedBeforeTheRunStarts_IsTakenOnce()
        {
            TestRunResultStore.RecordRunGuid("ours");
            TestRunResultStore.BeginRun("EditMode");
            Assert.AreEqual("ours", TestRunResultStore.Read().runGuid);

            // A later run started from the Test Runner window must not inherit it.
            TestRunResultStore.CompleteRun(passed: 1, failed: 0, skipped: 0, inconclusive: 0, durationSeconds: 1);
            TestRunResultStore.BeginRun("EditMode");
            Assert.IsNull(TestRunResultStore.Read().runGuid);
        }

        [Test]
        public void RunGuid_RecordedAfterTheRunStarted_IsStampedOnIt()
        {
            TestRunResultStore.BeginRun("EditMode");
            TestRunResultStore.RecordRunGuid("late");
            Assert.AreEqual("late", TestRunResultStore.Read().runGuid);
        }

        [Test]
        public void RunGuid_RecordedBeforeThePlayModeReload_SurvivesIt()
        {
            // The id arrives before the play mode reload, and the run reports its start after it.
            TestRunResultStore.RecordRunGuid("g");
            TestRunResultStore.OverridePathForTesting(_tempPath); // Simulates the reload, which drops memory state.
            TestRunResultStore.BeginRun("PlayMode");
            Assert.AreEqual("g", TestRunResultStore.Read().runGuid);

            // The next run after the next reload does not inherit it.
            TestRunResultStore.CompleteRun(passed: 1, failed: 0, skipped: 0, inconclusive: 0, durationSeconds: 1);
            TestRunResultStore.OverridePathForTesting(_tempPath);
            TestRunResultStore.BeginRun("PlayMode");
            Assert.IsNull(TestRunResultStore.Read().runGuid);
        }

        [Test]
        public void CancelledRun_SurvivesADomainReload()
        {
            TestRunResultStore.RecordRunGuid("g");
            TestRunResultStore.BeginRun("PlayMode");
            TestRunResultStore.CompleteCancelled();

            TestRunResultStore.OverridePathForTesting(_tempPath); // Memory state goes and the file stays.
            Assert.AreEqual("cancelled", TestRunResultStore.Read().status);
            TestRunResultStore.CompleteRun(passed: 2, failed: 0, skipped: 0, inconclusive: 0, durationSeconds: 1);

            var snap = TestRunResultStore.Read();
            Assert.AreEqual("cancelled", snap.status);
            Assert.AreEqual("g", snap.runGuid);
        }
    }
}
