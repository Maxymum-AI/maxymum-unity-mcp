// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Threading.Tasks;
using Maxymum.Mcp.Core.JsonRpc;
using Maxymum.Mcp.Core.Server;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class JsonRpcProcessorElicitationTests
    {
        private JsonRpcRouter _router;
        private JsonRpcProcessor _processor;

        [SetUp]
        public void SetUp()
        {
            _router = new JsonRpcRouter();
            _processor = new JsonRpcProcessor(_router);
        }

        [Test]
        public async Task ClientResponse_WithIdNoMethod_RoutesToClientResponseRouter()
        {
            var (requestId, responseTask) = ClientResponseRouter.CreatePending(TimeSpan.FromSeconds(5));

            var clientResponse = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = requestId,
                ["result"] = new JObject
                {
                    ["action"] = "accept",
                    ["content"] = new JObject { ["choice"] = "production" }
                }
            }.ToString();

            var result = await _processor.ProcessAsync(clientResponse);

            // Accepted with 202 and no body.
            Assert.IsTrue(result.IsNotification);

            Assert.IsTrue(responseTask.IsCompleted);
            var response = await responseTask;
            Assert.AreEqual("accept", response["result"]["action"].Value<string>());
            Assert.AreEqual("production", response["result"]["content"]["choice"].Value<string>());
        }

        [Test]
        public async Task ClientResponse_FromAnotherSession_IsNotRouted()
        {
            // The transport sets the answering session first. An answer reaches only a request asked of that session.
            var (requestId, responseTask) = ClientResponseRouter.CreatePending(TimeSpan.FromSeconds(5), sessionId: "session-A");
            var answer = new JObject
            {
                ["jsonrpc"] = "2.0", ["id"] = requestId,
                ["result"] = new JObject { ["action"] = "accept", ["content"] = new JObject { ["allow"] = true } }
            }.ToString();
            try
            {
                McpContext.SetSessionId("session-B");
                await _processor.ProcessAsync(answer);
                Assert.IsFalse(responseTask.IsCompleted, "session B answered session A's question");

                McpContext.SetSessionId("session-A");
                await _processor.ProcessAsync(answer);
                Assert.IsTrue(responseTask.IsCompleted);
            }
            finally { McpContext.SetSessionId(null); }
        }

        [Test]
        public async Task ClientResponse_WithNoIdNoMethod_ReturnsAccepted()
        {
            var message = new JObject
            {
                ["jsonrpc"] = "2.0"
            }.ToString();

            var result = await _processor.ProcessAsync(message);
            Assert.IsTrue(result.IsNotification);
        }
    }
}
