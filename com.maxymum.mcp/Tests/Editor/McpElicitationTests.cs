// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Threading.Tasks;
using Maxymum.Mcp;
using Maxymum.Mcp.Core.Server;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    // Covers the synchronous error paths of McpElicitation.RequestAsync. The success path needs a live SSE connection.
    [TestFixture]
    public class McpElicitationTests
    {
        private Maxymum.Mcp.Core.Server.McpServer _savedServer;

        [SetUp]
        public void SetUp()
        {
            _savedServer = McpElicitation.Server;
            McpElicitation.Server = null;
            McpContext.SetSessionId(null);
        }

        [TearDown]
        public void TearDown()
        {
            McpElicitation.Server = _savedServer;
            McpContext.SetSessionId(null);
        }

        [Test]
        public void RequestAsync_NoSessionContext_ThrowsInvalidOperation()
        {
            var ex = Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await McpElicitation.RequestAsync("question?", new JObject()));

            StringAssert.Contains("session context", ex.Message);
        }

        [Test]
        public void RequestAsync_WithSessionButNoServer_ThrowsInvalidOperation()
        {
            McpContext.SetSessionId("sess-x");
            var ex = Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await McpElicitation.RequestAsync("sess-x", "question?", new JObject()));

            StringAssert.Contains("server", ex.Message.ToLowerInvariant());
        }

        [Test]
        public void RequestAsync_WithSessionContextDispatchesToOverload()
        {
            // The context session id path must also reach the null server check.
            McpContext.SetSessionId("sess-y");
            Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await McpElicitation.RequestAsync("question?", new JObject()));
        }
    }
}
