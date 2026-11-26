// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using Maxymum.Mcp;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    // Only the null server path runs here, since no real McpServer is stood up. Tools may call McpNotify before the server is ready, so it must not throw.
    [TestFixture]
    public class McpNotifyTests
    {
        private Maxymum.Mcp.Core.Server.McpServer _savedServer;

        [SetUp]
        public void SetUp()
        {
            // Some tests here build a real server, so clear it to reach the null path.
            _savedServer = McpNotify.Server;
            McpNotify.Server = null;
        }

        [TearDown]
        public void TearDown()
        {
            McpNotify.Server = _savedServer;
        }

        [Test]
        public async Task LogAsync_WithNullServer_CompletesSilently()
        {
            await McpNotify.LogAsync("info", "hello");
            Assert.Pass();
        }

        [Test]
        public async Task LogAsync_WithLogger_CompletesSilently()
        {
            await McpNotify.LogAsync("warning", "watch out", logger: "tools.foo");
            Assert.Pass();
        }

        [Test]
        public async Task ProgressAsync_WithNullServer_CompletesSilently()
        {
            await McpNotify.ProgressAsync("session-1", JToken.FromObject("token-1"), 0.5);
            await McpNotify.ProgressAsync("session-1", JToken.FromObject(42), 0.75, total: 1.0, message: "almost there");
            Assert.Pass();
        }

        [Test]
        public void ProgressAsync_NoSessionOrToken_CompletesSynchronously()
        {
            // Without a session or token there is nowhere to route, so it does nothing.
            Assert.IsTrue(McpNotify.ProgressAsync(null, JToken.FromObject("t"), 0.1).IsCompletedSuccessfully);
            Assert.IsTrue(McpNotify.ProgressAsync("session-1", null, 0.1).IsCompletedSuccessfully);
        }

        [Test]
        public async Task SendToSessionAsync_WithNullServer_CompletesSilently()
        {
            await McpNotify.SendToSessionAsync("sess-1", "notifications/custom", new JObject { ["x"] = 1 });
            Assert.Pass();
        }

        [Test]
        public void NullServer_TasksAreCompletedSynchronously()
        {
            // The null branch returns Task.CompletedTask, so callers skip the async state machine.
            Assert.IsTrue(McpNotify.LogAsync("info", "x").IsCompletedSuccessfully);
            Assert.IsTrue(McpNotify.ProgressAsync("s", JToken.FromObject("t"), 0.1).IsCompletedSuccessfully);
            Assert.IsTrue(McpNotify.SendToSessionAsync("s", "m").IsCompletedSuccessfully);
        }
    }
}
