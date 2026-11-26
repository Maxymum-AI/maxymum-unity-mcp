// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using System.Reflection;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// <c>test_cancel_run</c> without a live run: a test cannot start a nested run from inside the
    /// running EditMode suite, so the Test Framework method is passed in. Starting a real run and
    /// cancelling it is a manual check.
    /// </summary>
    [TestFixture]
    public class TestCancelRunTests : ToolTestBase
    {
        string _tempPath;
        // The fake Test Framework method is static, so its state is static and SetUp resets it.
        [NoAutoStaticsCleanup] static string s_cancelledGuid;
        [NoAutoStaticsCleanup] static bool s_accept;

        public static bool FakeCancelTestRun(string guid)
        {
            s_cancelledGuid = guid;
            return s_accept;
        }

        static MethodInfo FakeCancel =>
            typeof(TestCancelRunTests).GetMethod(nameof(FakeCancelTestRun));

        [SetUp]
        public void SetUpStore()
        {
            _tempPath = Path.Combine(Path.GetTempPath(),
                "maxymum-mcp-cancel-" + System.Guid.NewGuid().ToString("N") + ".json");
            TestRunResultStore.OverridePathForTesting(_tempPath);
            s_cancelledGuid = null;
            s_accept = true;
        }

        [TearDown]
        public void TearDownStore()
        {
            TestRunResultStore.ClearForTesting();
            if (File.Exists(_tempPath)) File.Delete(_tempPath);
        }

        static void StartOurRun(string guid)
        {
            TestRunResultStore.RecordRunGuid(guid);
            TestRunResultStore.BeginRun("EditMode");
        }

        [Test]
        public void NoRunInProgress_IsNotFound()
        {
            AssertError(TestTools.CancelRunWith(FakeCancel), "NotFound");
            Assert.IsNull(s_cancelledGuid, "nothing may be cancelled when no run is going");
        }

        [Test]
        public void ARunWeDidNotStart_IsRefusedWithoutCallingTheFramework()
        {
            TestRunResultStore.BeginRun("EditMode"); // Started elsewhere, so no id reached the tool.

            AssertError(TestTools.CancelRunWith(FakeCancel), "Conflict");
            Assert.IsNull(s_cancelledGuid);
        }

        [Test]
        public void AnOlderTestFramework_IsUnsupportedNotAnException()
        {
            StartOurRun("guid-1");

            AssertError(TestTools.CancelRunWith(null), "Unsupported");
        }

        [Test]
        public void OurRun_IsCancelledByItsOwnId_AndCompletesAsCancelled()
        {
            StartOurRun("guid-2");

            var result = JObject.FromObject(TestTools.CancelRunWith(FakeCancel));

            Assert.AreEqual(true, result["cancelled"]?.Value<bool>());
            Assert.AreEqual("guid-2", s_cancelledGuid);
            // The Test Framework never reports a cancelled run's end, so the tool ends it at once.
            Assert.AreEqual("cancelled", TestRunResultStore.Read().status);
            Assert.IsNotNull(TestRunResultStore.Read().finishedAtUtc);

            // A framework version that does report the end must not turn it back into "finished".
            TestRunResultStore.CompleteRun(passed: 3, failed: 0, skipped: 0, inconclusive: 0, durationSeconds: 1);
            Assert.AreEqual("cancelled", TestRunResultStore.Read().status);
        }

        [Test]
        public void ASecondCancel_OfARunAlreadyBeingStopped_CompletesIt()
        {
            StartOurRun("guid-4");
            TestRunResultStore.Read().cancelRequested = true; // Asked once and still reported running.
            s_accept = false; // the framework refuses a second cancel of a stopping run

            var result = JObject.FromObject(TestTools.CancelRunWith(FakeCancel));

            Assert.AreEqual(true, result["cancelled"]?.Value<bool>());
            Assert.AreEqual("cancelled", TestRunResultStore.Read().status);
        }

        [Test]
        public void ARefusedCancel_LeavesTheRunUncancelled()
        {
            StartOurRun("guid-3");
            s_accept = false;

            AssertError(TestTools.CancelRunWith(FakeCancel), "Conflict");
            TestRunResultStore.CompleteRun(passed: 1, failed: 0, skipped: 0, inconclusive: 0, durationSeconds: 1);
            Assert.AreEqual("finished", TestRunResultStore.Read().status);
        }

        [Test]
        public void APlayModeRun_IsCancellableAfterTheReloadThatEntersPlayMode()
        {
            // A PlayMode run reports its start only after the reload into play mode, so the id must survive it.
            TestRunResultStore.RecordRunGuid("guid-pm");
            TestRunResultStore.OverridePathForTesting(_tempPath); // Simulates the reload, which drops memory state.
            TestRunResultStore.BeginRun("PlayMode");

            AssertSuccess(TestTools.CancelRunWith(FakeCancel));
            Assert.AreEqual("guid-pm", s_cancelledGuid);
        }

        [Test]
        public void TheRealFrameworkMethod_IsFound()
        {
            // The tool needs Test Framework 1.4 or later. Null here means the tool never works.
            var apiType = System.Type.GetType(
                "UnityEditor.TestTools.TestRunner.Api.TestRunnerApi, UnityEditor.TestRunner");
            Assert.IsNotNull(apiType, "TestRunnerApi not found");
            Assert.IsNotNull(TestTools.ResolveCancelMethod(apiType),
                "TestRunnerApi.CancelTestRun(string) not found");
        }
    }
}
