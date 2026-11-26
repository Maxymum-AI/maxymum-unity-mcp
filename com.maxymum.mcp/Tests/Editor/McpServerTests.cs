// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp;
using Maxymum.Mcp.Core.Server;
using Maxymum.Mcp.Core.Types;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class McpServerTests
    {
        private const int BasePort = 51900;
        private Maxymum.Mcp.Core.Server.McpServer _savedNotifyServer;
        private Maxymum.Mcp.Core.Server.McpServer _savedElicitationServer;

        [SetUp]
        public void SetUp()
        {
            _savedNotifyServer = McpNotify.Server;
            _savedElicitationServer = McpElicitation.Server;
        }

        [TearDown]
        public void TearDown()
        {
            McpNotify.Server = _savedNotifyServer;
            McpElicitation.Server = _savedElicitationServer;
        }

        private static int PickFreePort(int start)
        {
            for (int p = start; p < start + 200; p++)
            {
                var probe = new TcpListener(IPAddress.Loopback, p);
                try
                {
                    probe.Start();
                    return p;
                }
                catch (SocketException) { }
                finally
                {
                    try { probe.Stop(); } catch { }
                }
            }
            throw new Exception($"Could not find a free loopback port near {start}");
        }

        private static Func<JObject, CancellationToken, Task<McpToolResult>> NoopHandler =>
            (_, __) => Task.FromResult(McpToolResult.Success("ok"));

        // Constructor and state

        [Test]
        public void Constructor_NullConfig_Throws()
        {
            Assert.Throws<ArgumentNullException>(() => new Maxymum.Mcp.Core.Server.McpServer(null));
        }

        [Test]
        public void NewServer_IsNotRunning()
        {
            using var server = new Maxymum.Mcp.Core.Server.McpServer(new McpServerConfig());
            Assert.IsFalse(server.IsRunning);
            Assert.AreEqual(0, server.BoundPort);
        }

        // Tool registration

        [Test]
        public void RegisterTool_AddsToToolsAndIsFindable()
        {
            using var server = new Maxymum.Mcp.Core.Server.McpServer(new McpServerConfig());
            server.RegisterTool("my_tool", "desc", new JObject(), NoopHandler);

            Assert.AreEqual(1, server.Tools.Count);
            Assert.AreEqual("my_tool", server.Tools[0].Name);
            Assert.AreEqual("desc", server.Tools[0].Description);

            var found = server.FindTool("my_tool");
            Assert.IsNotNull(found);
            Assert.AreEqual("my_tool", found.Name);
        }

        [Test]
        public void FindTool_UnknownName_ReturnsNull()
        {
            using var server = new Maxymum.Mcp.Core.Server.McpServer(new McpServerConfig());
            Assert.IsNull(server.FindTool("does-not-exist"));
        }

        [Test]
        public void RegisterTool_Undoable_PropagatesToRegistration()
        {
            // The approval policy reads Undoable from the registration FindTool returns.
            using var server = new Maxymum.Mcp.Core.Server.McpServer(new McpServerConfig());
            server.RegisterTool("undoable_tool", "desc", new JObject(), NoopHandler,
                requiresApproval: true, undoable: true);

            var found = server.FindTool("undoable_tool");
            Assert.IsNotNull(found);
            Assert.IsTrue(found.Undoable, "Undoable must round-trip through RegisterTool.");
            Assert.IsTrue(found.RequiresApproval);
        }

        [Test]
        public void RegisterTool_DefaultsUndoableFalse()
        {
            using var server = new Maxymum.Mcp.Core.Server.McpServer(new McpServerConfig());
            server.RegisterTool("plain_tool", "desc", new JObject(), NoopHandler);

            Assert.IsFalse(server.FindTool("plain_tool").Undoable,
                "Undoable must default to false when not specified.");
        }

        [Test]
        public void RegisterTool_SameNameTwice_OverwritesByNameLookup()
        {
            using var server = new Maxymum.Mcp.Core.Server.McpServer(new McpServerConfig());
            server.RegisterTool("dup", "first", new JObject(), NoopHandler);
            server.RegisterTool("dup", "second", new JObject(), NoopHandler);

            Assert.AreEqual("second", server.FindTool("dup").Description);
            // The second registration replaces the first, so tools/list and FindTool agree.
            Assert.AreEqual(1, server.Tools.Count);
            Assert.AreEqual("second", server.Tools[0].Description);
        }

        /// <summary>A client listing during a rebuild must never see an empty or partial registry. Clients such as Claude Code fetch tools/list once and refuse any name missing from it.</summary>
        [Test]
        public void ToolRebuild_TheLiveRegistryServesTheOldSetUntilTheSwap()
        {
            using var server = new Maxymum.Mcp.Core.Server.McpServer(new McpServerConfig());
            server.RegisterTool("old_tool", "old", new JObject(), NoopHandler);

            using (server.BeginToolRebuild())
            {
                server.RegisterTool("new_tool", "new", new JObject(), NoopHandler);

                Assert.AreEqual(1, server.Tools.Count, "a listing mid-rebuild must not be short");
                Assert.IsNotNull(server.FindTool("old_tool"), "the previous registry still serves");
                Assert.IsNull(server.FindTool("new_tool"), "the rebuilt set is not published yet");
            }

            Assert.AreEqual(1, server.Tools.Count);
            Assert.IsNotNull(server.FindTool("new_tool"), "the swap published the rebuilt set");
            Assert.IsNull(server.FindTool("old_tool"), "a rebuild REPLACES; it does not merge");
        }

        [Test]
        public void ToolRebuild_NestingIsRefusedRatherThanFlattened()
        {
            // Overlapping rebuilds would each publish a registry missing the other's tools.
            using var server = new Maxymum.Mcp.Core.Server.McpServer(new McpServerConfig());
            using (server.BeginToolRebuild())
            {
                Assert.Throws<System.InvalidOperationException>(() => server.BeginToolRebuild());
            }
        }

        [Test]
        public void ToolRebuild_DisposingTwiceDoesNotRepublishAStaleSet()
        {
            using var server = new Maxymum.Mcp.Core.Server.McpServer(new McpServerConfig());
            var scope = server.BeginToolRebuild();
            server.RegisterTool("only", "only", new JObject(), NoopHandler);
            scope.Dispose();

            server.RegisterTool("added_after", "after", new JObject(), NoopHandler);
            scope.Dispose();   // a using block plus an explicit Dispose must be harmless

            Assert.AreEqual(2, server.Tools.Count, "the second Dispose must not restore the snapshot");
            Assert.IsNotNull(server.FindTool("added_after"));
        }

        // Lifecycle

        [Test]
        public void Start_BringsTransportUp_AndPublishesBoundPort()
        {
            var port = PickFreePort(BasePort);
            using var server = new Maxymum.Mcp.Core.Server.McpServer(new McpServerConfig { Port = port, PathSegment = "test" });

            server.Start();
            try
            {
                Assert.IsTrue(server.IsRunning);
                Assert.AreEqual(port, server.BoundPort);
            }
            finally
            {
                server.Stop();
            }
        }

        [Test]
        public void Start_WiresMcpNotifyAndElicitationServers()
        {
            var port = PickFreePort(BasePort + 10);
            using var server = new Maxymum.Mcp.Core.Server.McpServer(new McpServerConfig { Port = port, PathSegment = "test" });

            server.Start();
            try
            {
                Assert.AreSame(server, McpNotify.Server);
                Assert.AreSame(server, McpElicitation.Server);
            }
            finally
            {
                server.Stop();
            }
        }

        [Test]
        public void Stop_ClearsMcpNotifyAndElicitationServers_AndIsRunningFlag()
        {
            var port = PickFreePort(BasePort + 20);
            using var server = new Maxymum.Mcp.Core.Server.McpServer(new McpServerConfig { Port = port, PathSegment = "test" });

            server.Start();
            server.Stop();

            Assert.IsFalse(server.IsRunning);
            Assert.IsNull(McpNotify.Server);
            Assert.IsNull(McpElicitation.Server);
        }

        [Test]
        public void GetSession_BeforeStart_ReturnsNull()
        {
            using var server = new Maxymum.Mcp.Core.Server.McpServer(new McpServerConfig());
            // SessionManager isn't constructed until Start.
            Assert.IsNull(server.GetSession("anything"));
        }

        [Test]
        public async Task NotifyToolsChangedAsync_WithNoSessions_DoesNotThrow()
        {
            var port = PickFreePort(BasePort + 30);
            using var server = new Maxymum.Mcp.Core.Server.McpServer(new McpServerConfig { Port = port, PathSegment = "test" });

            server.Start();
            try
            {
                await server.NotifyToolsChangedAsync();
                Assert.Pass();
            }
            finally
            {
                server.Stop();
            }
        }
    }
}
