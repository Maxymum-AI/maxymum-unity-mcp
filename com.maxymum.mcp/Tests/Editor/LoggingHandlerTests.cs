// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using Maxymum.Mcp.Core;
using Maxymum.Mcp.Core.Handlers;
using Maxymum.Mcp.Core.JsonRpc;
using Maxymum.Mcp.Core.Server;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Tests logging/setLevel and <see cref="McpLogLevels"/>. Session filtering is <see cref="McpLogLevels.ShouldSend"/>, so the matrix covers it without SSE.</summary>
    [TestFixture]
    public class LoggingHandlerTests
    {
        private JsonRpcRouter _router;
        private JsonRpcProcessor _processor;
        private SessionManager _sessionManager;

        [SetUp]
        public void SetUp()
        {
            _sessionManager = new SessionManager();
            _router = new JsonRpcRouter();
            _processor = new JsonRpcProcessor(_router);

            var handler = new LoggingHandler(_sessionManager);
            handler.Register(_router);

            McpContext.SetSessionId(null);
        }

        [TearDown]
        public void TearDown()
        {
            McpContext.SetSessionId(null);
        }

        // McpLogLevel is internal, so the expected level goes in as its int.
        [TestCase("debug", (int)McpLogLevel.Debug)]
        [TestCase("info", (int)McpLogLevel.Info)]
        [TestCase("notice", (int)McpLogLevel.Notice)]
        [TestCase("warning", (int)McpLogLevel.Warning)]
        [TestCase("error", (int)McpLogLevel.Error)]
        [TestCase("critical", (int)McpLogLevel.Critical)]
        [TestCase("alert", (int)McpLogLevel.Alert)]
        [TestCase("emergency", (int)McpLogLevel.Emergency)]
        public async Task SetLevel_ValidLevel_SucceedsAndStoresOnSession(string wire, int expected)
        {
            var session = _sessionManager.CreateSession();
            McpContext.SetSessionId(session.Id);

            var request = $@"{{""jsonrpc"":""2.0"",""id"":1,""method"":""logging/setLevel"",""params"":{{""level"":""{wire}""}}}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            Assert.IsNull(response["error"], $"Level '{wire}' must be accepted.");
            var resultObj = response["result"] as JObject;
            Assert.IsNotNull(resultObj, "Spec: setLevel returns an empty object result.");
            Assert.AreEqual(0, resultObj.Count);

            Assert.IsTrue(session.MinLogLevel.HasValue);
            Assert.AreEqual((McpLogLevel)expected, session.MinLogLevel.Value);
        }

        [Test]
        public async Task SetLevel_InvalidLevel_ReturnsInvalidParams()
        {
            var session = _sessionManager.CreateSession();
            McpContext.SetSessionId(session.Id);

            var request = @"{""jsonrpc"":""2.0"",""id"":2,""method"":""logging/setLevel"",""params"":{""level"":""verbose""}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            Assert.IsNotNull(response["error"]);
            Assert.AreEqual(JsonRpcError.InvalidParams, response["error"]["code"].Value<int>());
            Assert.IsNull(session.MinLogLevel, "A rejected level must not change the session.");
        }

        [Test]
        public async Task SetLevel_MissingLevel_ReturnsInvalidParams()
        {
            var session = _sessionManager.CreateSession();
            McpContext.SetSessionId(session.Id);

            var request = @"{""jsonrpc"":""2.0"",""id"":3,""method"":""logging/setLevel"",""params"":{}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            Assert.IsNotNull(response["error"]);
            Assert.AreEqual(JsonRpcError.InvalidParams, response["error"]["code"].Value<int>());
            Assert.IsNull(session.MinLogLevel);
        }

        [Test]
        public async Task SetLevel_NoSessionInContext_ReturnsInvalidRequest()
        {
            var request = @"{""jsonrpc"":""2.0"",""id"":4,""method"":""logging/setLevel"",""params"":{""level"":""info""}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            Assert.IsNotNull(response["error"]);
            Assert.AreEqual(JsonRpcError.InvalidRequest, response["error"]["code"].Value<int>());
        }

        [Test]
        public async Task SetLevel_UnknownSessionId_ReturnsInvalidRequest()
        {
            McpContext.SetSessionId("no-such-session");

            var request = @"{""jsonrpc"":""2.0"",""id"":5,""method"":""logging/setLevel"",""params"":{""level"":""info""}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            Assert.IsNotNull(response["error"]);
            Assert.AreEqual(JsonRpcError.InvalidRequest, response["error"]["code"].Value<int>());
        }

        // ShouldSend matrix

        [Test]
        public void ShouldSend_NullMin_SendsEveryLevel()
        {
            // Null means the client never set a level, so the server sends everything.
            for (var level = McpLogLevel.Debug; level <= McpLogLevel.Emergency; level++)
            {
                Assert.IsTrue(McpLogLevels.ShouldSend(null, level),
                    $"Null min must send '{McpLogLevels.ToWire(level)}'.");
            }
        }

        [Test]
        public void ShouldSend_MinWarning_BlocksBelowAndSendsAtOrAbove()
        {
            Assert.IsFalse(McpLogLevels.ShouldSend(McpLogLevel.Warning, McpLogLevel.Debug));
            Assert.IsFalse(McpLogLevels.ShouldSend(McpLogLevel.Warning, McpLogLevel.Info));
            Assert.IsFalse(McpLogLevels.ShouldSend(McpLogLevel.Warning, McpLogLevel.Notice));

            Assert.IsTrue(McpLogLevels.ShouldSend(McpLogLevel.Warning, McpLogLevel.Warning));
            Assert.IsTrue(McpLogLevels.ShouldSend(McpLogLevel.Warning, McpLogLevel.Error));
            Assert.IsTrue(McpLogLevels.ShouldSend(McpLogLevel.Warning, McpLogLevel.Critical));
            Assert.IsTrue(McpLogLevels.ShouldSend(McpLogLevel.Warning, McpLogLevel.Alert));
            Assert.IsTrue(McpLogLevels.ShouldSend(McpLogLevel.Warning, McpLogLevel.Emergency));
        }

        [Test]
        public void ShouldSend_MinEmergency_SendsOnlyEmergency()
        {
            for (var level = McpLogLevel.Debug; level < McpLogLevel.Emergency; level++)
            {
                Assert.IsFalse(McpLogLevels.ShouldSend(McpLogLevel.Emergency, level),
                    $"Min=emergency must block '{McpLogLevels.ToWire(level)}'.");
            }
            Assert.IsTrue(McpLogLevels.ShouldSend(McpLogLevel.Emergency, McpLogLevel.Emergency));
        }

        // TryParse and ToWire

        [Test]
        public void TryParse_IsCaseInsensitive()
        {
            Assert.IsTrue(McpLogLevels.TryParse("WARNING", out var level));
            Assert.AreEqual(McpLogLevel.Warning, level);

            Assert.IsTrue(McpLogLevels.TryParse("Error", out level));
            Assert.AreEqual(McpLogLevel.Error, level);
        }

        [Test]
        public void TryParse_UnknownLevel_ReturnsFalse()
        {
            Assert.IsFalse(McpLogLevels.TryParse("verbose", out _));
            Assert.IsFalse(McpLogLevels.TryParse("", out _));
            Assert.IsFalse(McpLogLevels.TryParse(null, out _));
        }

        [Test]
        public void ToWire_RoundTripsEveryLevel()
        {
            for (var level = McpLogLevel.Debug; level <= McpLogLevel.Emergency; level++)
            {
                var wire = McpLogLevels.ToWire(level);
                Assert.IsTrue(McpLogLevels.TryParse(wire, out var parsed),
                    $"ToWire('{level}') = '{wire}' must parse back.");
                Assert.AreEqual(level, parsed);
            }
        }
    }
}
