// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp.Core.Handlers;
using Maxymum.Mcp.Core.JsonRpc;
using Maxymum.Mcp.Editor.Unity.Threading;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class ResourcesHandlerTests
    {
        private JsonRpcRouter _router;
        private JsonRpcProcessor _processor;

        // A built in text provider that is always present and never null, so it is safe in a headless test.
        private const string KnownTextProviderId = "unity_info";

        [SetUp]
        public void SetUp()
        {
            _router = new JsonRpcRouter();
            _processor = new JsonRpcProcessor(_router);
            new ResourcesHandler().Register(_router);
        }

        [Test]
        public async Task ResourcesList_ReturnsRegisteredProviders()
        {
            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""resources/list"",""params"":{}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            var resources = response["result"]["resources"] as JArray;
            Assert.IsNotNull(resources, "resources/list must return a resources array");

            // Listed holds every provider a client is offered, without the test fixtures' own.
            var providers = ContextRegistry.Listed;
            Assert.AreEqual(providers.Count, resources.Count,
                "one resource per registered context provider");

            foreach (var provider in providers)
            {
                var match = resources.FirstOrDefault(r =>
                    r["uri"]?.Value<string>() == "unity-context://" + provider.Id);
                Assert.IsNotNull(match, $"provider '{provider.Id}' must appear in resources/list");
                Assert.AreEqual(provider.DisplayName, match["name"]?.Value<string>());
                Assert.AreEqual(provider.Description, match["description"]?.Value<string>());
            }
        }

        [Test]
        public async Task ResourcesRead_KnownTextProvider_ReturnsContentBlocks()
        {
            Assert.IsNotNull(ContextRegistry.Find(KnownTextProviderId),
                $"expected built-in provider '{KnownTextProviderId}' to be registered");

            var uri = "unity-context://" + KnownTextProviderId;
            var request =
                $@"{{""jsonrpc"":""2.0"",""id"":1,""method"":""resources/read"",""params"":{{""uri"":""{uri}""}}}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            Assert.IsNull(response["error"], "read of a known provider must not error");

            var contents = response["result"]["contents"] as JArray;
            Assert.IsNotNull(contents, "resources/read must return a contents array");
            Assert.GreaterOrEqual(contents.Count, 1, "expected at least one content block");

            var first = contents[0];
            Assert.AreEqual(uri, first["uri"]?.Value<string>());
            Assert.AreEqual("text/plain", first["mimeType"]?.Value<string>());
            Assert.IsFalse(string.IsNullOrEmpty(first["text"]?.Value<string>()),
                "the text content block must carry the provider's text");
        }

        [Test]
        public void ResourcesRead_FromAPoolThread_RunsTheProviderOnTheMainThread()
        {
            // The transport handles requests on a pool thread. A provider that touches Unity API must still answer.
            var uri = "unity-context://active_scene";
            var request =
                $@"{{""jsonrpc"":""2.0"",""id"":1,""method"":""resources/read"",""params"":{{""uri"":""{uri}""}}}}";
            var task = Task.Run(() => _processor.ProcessAsync(request));

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!task.IsCompleted && DateTime.UtcNow < deadline)
            {
                MainThreadDispatcher.DrainQueue();
                Thread.Sleep(5);
            }
            Assert.IsTrue(task.IsCompleted, "resources/read did not answer within 5s");

            var response = JObject.Parse(task.Result.ResponseJson);
            Assert.IsNull(response["error"], "read of a known provider must not error");
            var contents = response["result"]["contents"] as JArray;
            Assert.IsNotNull(contents);
            Assert.GreaterOrEqual(contents.Count, 1, "active_scene read from a pool thread returned no contents");
        }

        [Test]
        public async Task ResourcesList_LeavesOutTheTestFixturesProviders()
        {
            // The test fixtures declare __test_* providers, which a client must never be offered.
            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""resources/list"",""params"":{}}";
            var result = await _processor.ProcessAsync(request);
            var uris = (JObject.Parse(result.ResponseJson)["result"]["resources"] as JArray)
                .Select(r => r["uri"].Value<string>()).ToList();

            Assert.IsEmpty(uris.Where(u => u.StartsWith("unity-context://__test_")).ToList());
        }

        [Test]
        public async Task ResourcesRead_UnknownUri_ReturnsError()
        {
            var request =
                @"{""jsonrpc"":""2.0"",""id"":1,""method"":""resources/read"",""params"":{""uri"":""unity-context://does_not_exist""}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            Assert.IsNotNull(response["error"], "unknown resource must return a JSON-RPC error");
            Assert.AreEqual(JsonRpcError.InvalidParams, response["error"]["code"].Value<int>());
            Assert.IsNull(response["result"], "an error response must not also carry a result");
        }

        [Test]
        public async Task ResourcesRead_WrongScheme_ReturnsError()
        {
            var request =
                @"{""jsonrpc"":""2.0"",""id"":1,""method"":""resources/read"",""params"":{""uri"":""file:///etc/passwd""}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            Assert.IsNotNull(response["error"], "a uri with the wrong scheme must return an error");
            Assert.AreEqual(JsonRpcError.InvalidParams, response["error"]["code"].Value<int>());
        }

        [Test]
        public async Task ResourcesRead_MissingUri_ReturnsError()
        {
            var request =
                @"{""jsonrpc"":""2.0"",""id"":1,""method"":""resources/read"",""params"":{}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            Assert.IsNotNull(response["error"], "a read without a uri must return an error");
            Assert.AreEqual(JsonRpcError.InvalidParams, response["error"]["code"].Value<int>());
        }
    }
}
