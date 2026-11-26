// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using Maxymum.Mcp.Core.JsonRpc;
using Maxymum.Mcp.Editor.Unity;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Covers the editor's answer to the relay's question about a call a reload cut off. A test simulates a
    /// reload by changing the store's domain id. Every test runs in a store of its own, so the call that
    /// started the test run keeps its record.
    /// </summary>
    [TestFixture]
    public class TransportCallRecordsTests
    {
        private IDisposable _isolation;

        [SetUp]
        public void SetUp()
        {
            _isolation = TransportCallRecords.IsolateForTests();
            TransportCallRecords.SetDomainForTests("before");
        }

        [TearDown]
        public void TearDown() => _isolation.Dispose();

        private static JToken Id => new JValue(7);

        private static JArray Text(string text) => new JArray { new JObject { ["type"] = "text", ["text"] = text } };

        private static string Status(JObject outcome) => outcome["status"]?.Value<string>();

        private static string ResultText(JObject outcome) => outcome["result"]?["content"]?[0]?["text"]?.Value<string>();

        [Test]
        public void ACallThatFinished_IsAnsweredWithWhatTheServerSent_EvenAfterAReload()
        {
            var key = TransportCallRecords.Begin("s1", Id, "asset_refresh");
            TransportCallRecords.Finish(key, JsonRpcResponse.Success(Id, new JObject { ["content"] = Text("AssetDatabase refreshed") }));
            TransportCallRecords.SetDomainForTests("after");

            var outcome = TransportCallRecords.Outcome("s1", Id);

            Assert.AreEqual(TransportCallRecords.StatusFinished, Status(outcome));
            Assert.AreEqual("AssetDatabase refreshed", ResultText(outcome));
        }

        [Test]
        public void ACallStillRunningInThisDomain_IsReportedRunning()
        {
            TransportCallRecords.Begin("s1", Id, "asset_refresh");

            Assert.AreEqual(TransportCallRecords.StatusRunning, Status(TransportCallRecords.Outcome("s1", Id)));
        }

        [Test]
        public void ACallTheReloadEndedAfterItsBodyStarted_IsUnknown()
        {
            // Its body started, so it may have changed something.
            var key = TransportCallRecords.Begin("s1", Id, McpToolNames.AssetRefresh);
            TransportCallRecords.NoteHandedOver(key);
            TransportCallRecords.NoteQueued(key);
            TransportCallRecords.NoteRan(key);
            TransportCallRecords.SetDomainForTests("after");

            var outcome = TransportCallRecords.Outcome("s1", Id);

            Assert.AreEqual(TransportCallRecords.StatusUnknown, Status(outcome));
        }

        [Test]
        public void ACallTheApprovalGateWasHoldingWhenTheReloadCame_NeverRan_AndSaysSo()
        {
            // A call waiting in the approval gate during a reload was never handed to its tool.
            TransportCallRecords.Begin("s1", Id, McpToolNames.AssetRefresh);
            TransportCallRecords.SetDomainForTests("after");

            var outcome = TransportCallRecords.Outcome("s1", Id);

            Assert.AreEqual(TransportCallRecords.StatusNotRun, Status(outcome));
        }

        [Test]
        public void ACallQueuedWhenTheReloadCame_NeverRan_AndSaysSo()
        {
            var key = TransportCallRecords.Begin("s1", Id, McpToolNames.AssetRefresh);
            TransportCallRecords.NoteHandedOver(key);
            TransportCallRecords.NoteQueued(key);
            TransportCallRecords.SetDomainForTests("after");

            var outcome = TransportCallRecords.Outcome("s1", Id);

            Assert.AreEqual(TransportCallRecords.StatusNotRun, Status(outcome));
        }

        [Test]
        public void ACallWhoseBodyStarted_IsNeverReportedAsNotRun()
        {
            var key = TransportCallRecords.Begin("s1", Id, "write_thing");
            TransportCallRecords.NoteHandedOver(key);
            TransportCallRecords.NoteQueued(key);
            TransportCallRecords.NoteRan(key);
            TransportCallRecords.SetDomainForTests("after");

            Assert.AreEqual(TransportCallRecords.StatusUnknown, Status(TransportCallRecords.Outcome("s1", Id)),
                "it ran, so sending it again could run it twice");
        }

        [Test]
        public void ACallTheDispatcherNeverQueued_IsNeverReportedAsNotRun()
        {
            // A tool reached without the dispatcher never gets NoteRan, so a missing mark proves nothing.
            var key = TransportCallRecords.Begin("s1", Id, "write_thing");
            TransportCallRecords.NoteHandedOver(key);
            TransportCallRecords.SetDomainForTests("after");

            Assert.AreEqual(TransportCallRecords.StatusUnknown, Status(TransportCallRecords.Outcome("s1", Id)));
        }

        [Test]
        public void AQueuedCallInThisDomain_IsRunningNotNotRun()
        {
            // In the same domain the call may still start.
            var key = TransportCallRecords.Begin("s1", Id, "write_thing");
            TransportCallRecords.NoteQueued(key);

            Assert.AreEqual(TransportCallRecords.StatusRunning, Status(TransportCallRecords.Outcome("s1", Id)));
        }

        [Test]
        public void ASessionCanOnlyAskAboutItsOwnCalls()
        {
            var key = TransportCallRecords.Begin("s1", Id, "asset_refresh");
            TransportCallRecords.Finish(key, JsonRpcResponse.Success(Id, new JObject { ["content"] = Text("secret") }));

            var outcome = TransportCallRecords.Outcome("s2", Id);

            Assert.AreEqual(TransportCallRecords.StatusUnknown, Status(outcome));
            Assert.IsNull(outcome["result"]);
        }

        [Test]
        public void TheIdsJsonSpellingIsTheKey()
        {
            var key = TransportCallRecords.Begin("s1", new JValue(7), "asset_refresh");
            TransportCallRecords.Finish(key, JsonRpcResponse.Success(Id, new JObject()));

            Assert.AreEqual(TransportCallRecords.StatusUnknown, Status(TransportCallRecords.Outcome("s1", new JValue("7"))),
                "7 and \"7\" are different requests");
            Assert.AreEqual(TransportCallRecords.StatusFinished, Status(TransportCallRecords.Outcome("s1", JToken.Parse("7"))),
                "the relay's id, parsed from the wire, names the same call");
        }

        [Test]
        public void AnErrorAnswerIsKeptAsAnError()
        {
            var key = TransportCallRecords.Begin("s1", Id, "asset_refresh");
            TransportCallRecords.Finish(key, JsonRpcResponse.Failure(Id, JsonRpcError.InvalidParams, "Unknown tool: x."));

            var outcome = TransportCallRecords.Outcome("s1", Id);

            Assert.AreEqual(TransportCallRecords.StatusFinished, Status(outcome));
            Assert.AreEqual(JsonRpcError.InvalidParams, outcome["error"]?["code"]?.Value<int>());
            Assert.IsNull(outcome["result"]);
        }

        [Test]
        public void ACancelledResultFromAClosedConnection_IsNeverTheAnswer()
        {
            // The server's shutdown answers a call a reload cut with a cancelled result no client asked for.
            var key = TransportCallRecords.Begin("s1", Id, "script_create");
            TransportCallRecords.Interrupt(key);
            TransportCallRecords.Finish(key, JsonRpcResponse.Success(Id, new JObject { ["content"] = Text("Tool call cancelled by client"), ["isError"] = true }));

            var outcome = TransportCallRecords.Outcome("s1", Id);

            Assert.AreEqual(TransportCallRecords.StatusUnknown, Status(outcome), "in this domain: stopped, outcome unknown");
            Assert.IsNull(outcome["result"]);
        }

    }
}
