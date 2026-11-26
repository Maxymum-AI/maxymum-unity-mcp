// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using Maxymum.Mcp.Core.Handlers;
using Maxymum.Mcp.Core.JsonRpc;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class PingHandlerTests
    {
        private JsonRpcRouter _router;
        private JsonRpcProcessor _processor;

        [SetUp]
        public void SetUp()
        {
            _router = new JsonRpcRouter();
            _processor = new JsonRpcProcessor(_router);
            PingHandler.Register(_router);
        }

        [Test]
        public async Task Ping_ReturnsEmptyResult()
        {
            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""ping"",""params"":{}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            Assert.IsNull(response["error"]);
            Assert.IsNotNull(response["result"]);
        }
    }
}
