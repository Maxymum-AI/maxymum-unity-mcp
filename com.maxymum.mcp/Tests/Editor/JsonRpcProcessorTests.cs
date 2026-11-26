// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using Maxymum.Mcp.Core.JsonRpc;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class JsonRpcProcessorTests
    {
        private JsonRpcRouter _router;
        private JsonRpcProcessor _processor;

        [SetUp]
        public void SetUp()
        {
            _router = new JsonRpcRouter();
            _processor = new JsonRpcProcessor(_router);

            _router.RegisterRequest("echo", (id, @params) =>
            {
                var text = @params?["text"]?.Value<string>() ?? "";
                var result = new JObject { ["echo"] = text };
                return Task.FromResult(JsonRpcResponse.Success(id, result));
            });

            _router.RegisterNotification("test/notify", (@params) =>
            {
                return Task.CompletedTask;
            });
        }

        [Test]
        public async Task ProcessRequest_ReturnsResult()
        {
            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""echo"",""params"":{""text"":""hello""}}";
            var result = await _processor.ProcessAsync(request);

            Assert.IsFalse(result.IsNotification);
            var response = JObject.Parse(result.ResponseJson);
            Assert.AreEqual("2.0", response["jsonrpc"].Value<string>());
            Assert.AreEqual(1, response["id"].Value<int>());
            Assert.AreEqual("hello", response["result"]["echo"].Value<string>());
        }

        [Test]
        public async Task ProcessNotification_Returns202()
        {
            var notification = @"{""jsonrpc"":""2.0"",""method"":""test/notify"",""params"":{}}";
            var result = await _processor.ProcessAsync(notification);

            Assert.IsTrue(result.IsNotification);
        }

        [Test]
        public async Task UnknownMethod_ReturnsMethodNotFound()
        {
            var request = @"{""jsonrpc"":""2.0"",""id"":2,""method"":""nonexistent"",""params"":{}}";
            var result = await _processor.ProcessAsync(request);

            Assert.IsFalse(result.IsNotification);
            var response = JObject.Parse(result.ResponseJson);
            Assert.IsNotNull(response["error"]);
            Assert.AreEqual(JsonRpcError.MethodNotFound, response["error"]["code"].Value<int>());
        }

        [Test]
        public async Task InvalidJson_ReturnsParseError()
        {
            var result = await _processor.ProcessAsync("not json at all");

            Assert.IsFalse(result.IsNotification);
            var response = JObject.Parse(result.ResponseJson);
            Assert.AreEqual(JsonRpcError.ParseError, response["error"]["code"].Value<int>());
        }

        [Test]
        public async Task BatchRequest_ReturnsArrayOfResponses()
        {
            var batch = @"[
                {""jsonrpc"":""2.0"",""id"":1,""method"":""echo"",""params"":{""text"":""a""}},
                {""jsonrpc"":""2.0"",""id"":2,""method"":""echo"",""params"":{""text"":""b""}}
            ]";
            var result = await _processor.ProcessAsync(batch);

            Assert.IsFalse(result.IsNotification);
            var responses = JArray.Parse(result.ResponseJson);
            Assert.AreEqual(2, responses.Count);
        }

        [Test]
        public async Task EmptyBatch_ReturnsInvalidRequest()
        {
            var result = await _processor.ProcessAsync("[]");

            var response = JObject.Parse(result.ResponseJson);
            Assert.AreEqual(JsonRpcError.InvalidRequest, response["error"]["code"].Value<int>());
        }
    }
}
