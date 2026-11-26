// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp.Core.Server;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class McpContextTests
    {
        [SetUp]
        public void SetUp()
        {
            McpContext.SetSessionId(null);
            McpContext.SetClientInfo(null, null);
        }

        [TearDown]
        public void TearDown()
        {
            McpContext.SetSessionId(null);
            McpContext.SetClientInfo(null, null);
        }

        [Test]
        public void SessionId_IsNullByDefault()
        {
            Assert.IsNull(McpContext.SessionId);
        }

        [Test]
        public void SetSessionId_StoresAndRetrieves()
        {
            McpContext.SetSessionId("test-session-123");
            Assert.AreEqual("test-session-123", McpContext.SessionId);
        }

        [Test]
        public void SetSessionId_CanBeCleared()
        {
            McpContext.SetSessionId("session-a");
            McpContext.SetSessionId(null);
            Assert.IsNull(McpContext.SessionId);
        }

        [Test]
        public async Task AsyncLocal_FlowsToChildTasks()
        {
            McpContext.SetSessionId("parent-session");

            string childValue = null;
            await Task.Run(() =>
            {
                childValue = McpContext.SessionId;
            });

            Assert.AreEqual("parent-session", childValue);
        }

        [Test]
        public async Task AsyncLocal_ChildModificationDoesNotAffectParent()
        {
            McpContext.SetSessionId("parent-session");

            await Task.Run(() =>
            {
                McpContext.SetSessionId("child-session");
            });

            Assert.AreEqual("parent-session", McpContext.SessionId);
        }

        [Test]
        public void ClientNameAndVersion_AreNullByDefault()
        {
            Assert.IsNull(McpContext.ClientName);
            Assert.IsNull(McpContext.ClientVersion);
        }

        [Test]
        public void SetClientInfo_PopulatesNameAndVersion()
        {
            McpContext.SetClientInfo("claude", "1.2.3");
            Assert.AreEqual("claude", McpContext.ClientName);
            Assert.AreEqual("1.2.3", McpContext.ClientVersion);
        }

        [Test]
        public void PushRequest_SetsTheRequestStream_AndPutsBackThePriorOneWhenDisposed()
        {
            var outer = new RequestStream("outer-session");
            var inner = new RequestStream("inner-session");
            McpContext.SetRequestStream(outer);
            try
            {
                using (McpContext.PushRequest("inner-session", "claude", "1.0", null, inner))
                {
                    Assert.AreSame(inner, McpContext.RequestStream);
                    Assert.AreEqual("inner-session", McpContext.SessionId);
                    Assert.AreEqual("claude", McpContext.ClientName);
                }
                Assert.AreSame(outer, McpContext.RequestStream, "the pushed stream outlived its request");
                Assert.IsNull(McpContext.SessionId);
                Assert.IsNull(McpContext.ClientName);
            }
            finally { McpContext.SetRequestStream(null); }
        }

        [Test]
        public async Task ConcurrentTasks_HaveIndependentContexts()
        {
            const int n = 8;
            var ready = new ManualResetEventSlim(false);
            var tasks = new Task<string>[n];

            for (int i = 0; i < n; i++)
            {
                int captured = i;
                tasks[i] = Task.Run(() =>
                {
                    McpContext.SetSessionId($"sess-{captured}");
                    ready.Wait();
                    return McpContext.SessionId;
                });
            }
            ready.Set();
            var results = await Task.WhenAll(tasks);

            for (int i = 0; i < n; i++)
                Assert.AreEqual($"sess-{i}", results[i],
                    $"Task {i} should observe its own session id, not another task's");
        }
    }
}
