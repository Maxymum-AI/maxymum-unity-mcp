// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using Maxymum.Mcp.Core.Server;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    // Covers the null server path. Tools call McpProgress.TryReportAsync unconditionally, so it must never throw. An AsyncLocal set in SetUp may not flow into an async test body, so each test sets the token and session itself.
    [TestFixture]
    public class McpProgressTests
    {
        private Maxymum.Mcp.Core.Server.McpServer _savedServer;

        [SetUp]
        public void SetUp()
        {
            _savedServer = McpNotify.Server;
            McpNotify.Server = null;
            McpContext.SetProgressToken(null);
            McpContext.SetSessionId(null);
        }

        [TearDown]
        public void TearDown()
        {
            McpNotify.Server = _savedServer;
            McpContext.SetProgressToken(null);
            McpContext.SetSessionId(null);
        }

        [Test]
        public async Task NoToken_IsDisabled_AndTryReportIsANoOp()
        {
            McpContext.SetProgressToken(null);
            McpContext.SetSessionId("s1");

            Assert.IsFalse(McpProgress.IsEnabled,
                "Without a client-supplied progress token, progress reporting must be disabled.");
            await McpProgress.TryReportAsync(0.5, total: 1.0, message: "halfway");
            Assert.Pass();
        }

        [Test]
        public async Task TokenWithoutSession_IsDisabled_AndTryReportIsANoOp()
        {
            McpContext.SetProgressToken(JToken.FromObject("tok"));
            McpContext.SetSessionId(null);

            Assert.IsFalse(McpProgress.IsEnabled,
                "A token with no session has nowhere to route — must be disabled.");
            await McpProgress.TryReportAsync(1.0);
            Assert.Pass();
        }

        [Test]
        public async Task TokenAndSession_IsEnabled_AndTryReportSurvivesNullServer()
        {
            McpContext.SetSessionId("s1");
            McpContext.SetProgressToken(JToken.FromObject("tok"));

            Assert.IsTrue(McpProgress.IsEnabled);

            // Progress must never fail a tool.
            await McpProgress.TryReportAsync(0.25);
            await McpProgress.TryReportAsync(0.75, total: 1.0, message: "almost there");
            Assert.Pass();
        }

        [Test]
        public async Task IntegerToken_IsEnabled()
        {
            McpContext.SetSessionId("s1");
            McpContext.SetProgressToken(JToken.FromObject(7));

            Assert.IsTrue(McpProgress.IsEnabled,
                "Integer progress tokens are valid per spec and must enable reporting.");
            await McpProgress.TryReportAsync(0.1);
            Assert.Pass();
        }
    }
}
