// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp;
using Maxymum.Mcp.Core.Server;
using Maxymum.Mcp.Core.Types;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks batch_execute holds a <see cref="ToolBatch"/> scope across its steps, so script
    /// writes in a batch share one compile.
    /// The tests use read only tools, because creating a script reloads the domain under the runner.
    /// </summary>
    [TestFixture]
    public class BatchCompileScopeTests
    {
        private Func<McpServer> _savedResolver;
        private McpServer _server;
        private McpServer _savedNotifyServer;
        private McpServer _savedElicitationServer;
        private int _calls;
        private int _depthInside;

        /// <summary>
        /// Scope depth at SetUp. Other work may hold a scope, so assertions compare against this.
        /// </summary>
        private int _depthAtSetUp;

        [SetUp]
        public void SetUp()
        {
            _savedNotifyServer = McpNotify.Server;
            _savedElicitationServer = McpElicitation.Server;
            _calls = 0;
            _depthInside = -1;
            _depthAtSetUp = ToolBatch.OpenScopeCountForTest;

            _server = new McpServer(new McpServerConfig());
            _server.RegisterTool("__scope_ok", "read-only fixture", new JObject(),
                (_, __) => { _calls++; return Task.FromResult(McpToolResult.Success("ok")); });
            _server.RegisterTool("__scope_observe", "reports whether a batch scope is open", new JObject(),
                (_, __) =>
                {
                    _depthInside = ToolBatch.OpenScopeCountForTest;
                    return Task.FromResult(McpToolResult.Success("ok"));
                });
            _server.RegisterTool("__scope_throw", "always throws", new JObject(),
                (_, __) => throw new InvalidOperationException("boom"));

            _savedResolver = BatchTools.ServerResolver;
            BatchTools.ServerResolver = () => _server;
        }

        [TearDown]
        public void TearDown()
        {
            BatchTools.ServerResolver = _savedResolver;
            _server?.Dispose();
            _server = null;
            McpNotify.Server = _savedNotifyServer;
            McpElicitation.Server = _savedElicitationServer;

            AssertScopeBalanced();
        }

        /// <summary>
        /// Assert the test closed every scope it opened, relative to the depth at SetUp.
        /// A leak is permanent. Every later script write then reports a batch compile that never runs.
        /// </summary>
        private void AssertScopeBalanced()
        {
            Assert.AreEqual(_depthAtSetUp, ToolBatch.OpenScopeCountForTest,
                "this batch did not close its own scope — a leaked refcount is silent and "
                + "permanent: every later script write reports 'queued for batch compile' with no "
                + "batch left to compile it. (Scope depth is process wide and other work may "
                + "legitimately hold one, which is why this compares against the depth at SetUp "
                + "rather than against zero.)");
        }

        private static JArray Calls(params string[] names)
        {
            var arr = new JArray();
            foreach (var n in names)
                arr.Add(new JObject { ["name"] = n, ["arguments"] = new JObject() });
            return arr;
        }

        [Test]
        public async Task TheScopeIsOpenWhileSubCallsRunAndClosedAfter()
        {
            await BatchTools.Execute(Calls("__scope_observe"), cancellationToken: CancellationToken.None);

            Assert.AreEqual(_depthAtSetUp + 1, _depthInside,
                "a script write inside the batch must see the batch's OWN scope open, so it defers "
                + "its compile instead of running one per file. Asserting depth rather than "
                + "IsActive matters, because with an outer scope open IsActive is true inside the batch "
                + "whether or not batch_execute opened anything, so the bool version of this "
                + "assertion could pass while the thing it checks was broken.");
            AssertScopeBalanced();
        }

        [Test]
        public async Task AThrowingSubCallStillClosesTheScope()
        {
            // A step that throws logs an error to the Console.
            UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Error, new System.Text.RegularExpressions.Regex("__scope_throw"));
            await BatchTools.Execute(Calls("__scope_throw"), cancellationToken: CancellationToken.None);
            AssertScopeBalanced();
        }

        [Test]
        public async Task AnAbortedBatchStillClosesTheScope()
        {
            // A step that throws logs an error to the Console.
            UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Error, new System.Text.RegularExpressions.Regex("__scope_throw"));
            // stopOnError leaves the loop early, and the scope must still close.
            var result = await BatchTools.Execute(
                Calls("__scope_throw", "__scope_ok"), stopOnError: true,
                cancellationToken: CancellationToken.None);

            AssertScopeBalanced();
            Assert.AreEqual(0, _calls, "precondition: the second call never ran");
            Assert.IsNotNull(result);
        }

        [Test]
        public async Task ACancelledBatchStillClosesTheScope()
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await BatchTools.Execute(Calls("__scope_ok"), cancellationToken: cts.Token);
            AssertScopeBalanced();
        }

        [Test]
        public async Task NestedInsideAnOuterBatch_TheInnerScopeDoesNotEndIt()
        {
            // A batch inside a caller's open batch must leave that scope open, or each later write compiles alone.
            await ToolBatch.BeginAsync();
            try
            {
                await BatchTools.Execute(Calls("__scope_ok"), cancellationToken: CancellationToken.None);
                Assert.AreEqual(_depthAtSetUp + 1, ToolBatch.OpenScopeCountForTest,
                    "the outer scope must survive the inner batch");
            }
            finally
            {
                await ToolBatch.EndAsync();
            }
            AssertScopeBalanced();
        }

        [Test]
        public async Task ANoChangeBatchAddsNoCompileSectionToTheResult()
        {
            // Read only steps change nothing, so the result carries no compile note.
            var result = await BatchTools.Execute(Calls("__scope_ok", "__scope_ok"),
                cancellationToken: CancellationToken.None);

            var json = JObject.FromObject(result);
            Assert.AreEqual(2, json["succeeded"]?.Value<int>(), "precondition: the batch ran");
            Assert.IsNull(json["compile"],
                "nothing recompiled, so the result must carry no compile section");
        }
    }
}
