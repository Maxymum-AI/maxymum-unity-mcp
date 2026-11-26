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
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class BatchToolsTests
    {
        [Test]
        public async Task Execute_EmptyCalls_ReturnsInvalidArgument()
        {
            var result = ToolTestBase.Normalize(await BatchTools.Execute(new JArray()));
            Assert.IsTrue(result.IsError);
            var body = JObject.Parse(result.Content[0].Text);
            Assert.AreEqual("InvalidArgument", body["kind"].Value<string>());
        }

        [Test]
        public async Task Execute_NullCalls_ReturnsInvalidArgument()
        {
            var result = ToolTestBase.Normalize(await BatchTools.Execute(null));
            Assert.IsTrue(result.IsError);
            var body = JObject.Parse(result.Content[0].Text);
            Assert.AreEqual("InvalidArgument", body["kind"].Value<string>());
        }

        // Transactional batch
        // These use an isolated McpServer with fixture tools, so they do not depend on AutoStart
        // or enabled groups.

        private Func<McpServer> _savedResolver;
        private McpServer _server;
        private GameObject _root;
        private McpServer _savedNotifyServer;
        private McpServer _savedElicitationServer;

        [SetUp]
        public void SetUp()
        {
            // Dispose clears the global McpNotify and McpElicitation servers, so TearDown restores them.
            _savedNotifyServer = McpNotify.Server;
            _savedElicitationServer = McpElicitation.Server;

            _root = new GameObject("__BatchToolsTestRoot__");

            _server = new McpServer(new McpServerConfig());
            _server.RegisterTool("__batch_make", "create a child object", new JObject(),
                MakeChildHandler, requiresApproval: true, undoable: true);
            // A transaction refuses any tool that cannot be undone.
            _server.RegisterTool("__batch_assetwrite", "non-undoable write", new JObject(),
                NoopHandler, requiresApproval: true, undoable: false);
            // Fails to force a rollback part way through a transaction.
            _server.RegisterTool("__batch_fail", "always fails", new JObject(),
                FailHandler, requiresApproval: true, undoable: true);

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
            if (_root != null) { UnityEngine.Object.DestroyImmediate(_root); _root = null; }
            Undo.ClearAll();
        }

        private static Task<McpToolResult> NoopHandler(JObject args, CancellationToken ct)
            => Task.FromResult(McpToolResult.Success("ok"));

        private static Task<McpToolResult> FailHandler(JObject args, CancellationToken ct)
            => Task.FromResult(ToolError.Conflict("intentional failure"));

        // Create a child of the test root, registered with Undo so a transaction can revert it.
        private Task<McpToolResult> MakeChildHandler(JObject args, CancellationToken ct)
        {
            var name = args["name"]?.Value<string>() ?? "child";
            var go = new GameObject(name);
            Undo.RegisterCreatedObjectUndo(go, "make " + name);
            if (_root != null) Undo.SetTransformParent(go.transform, _root.transform, "parent " + name);
            return Task.FromResult(McpToolResult.Success("created " + name));
        }

        private static JArray Calls(params (string name, JObject args)[] entries)
        {
            var arr = new JArray();
            foreach (var (name, args) in entries)
                arr.Add(new JObject { ["name"] = name, ["arguments"] = args ?? new JObject() });
            return arr;
        }

        private GameObject FindChild(string name)
            => _root != null ? _root.transform.Find(name)?.gameObject : null;

        [Test]
        public async Task Transactional_HappyPath_AllSucceed_SingleCollapsedGroup()
        {
            int beforeGroup = Undo.GetCurrentGroup();

            var calls = Calls(
                ("__batch_make", new JObject { ["name"] = "alpha" }),
                ("__batch_make", new JObject { ["name"] = "beta" }));

            var result = ToolTestBase.Normalize(await BatchTools.Execute(calls, transactional: true));
            Assert.IsFalse(result.IsError, "transactional happy path should succeed: " + result.Content[0].Text);

            var body = JObject.Parse(result.Content[0].Text);
            Assert.AreEqual(2, body["succeeded"].Value<int>());
            Assert.AreEqual(0, body["failed"].Value<int>());
            Assert.IsTrue(body["transactional"].Value<bool>());

            Assert.IsNotNull(FindChild("alpha"), "alpha should exist after success");
            Assert.IsNotNull(FindChild("beta"), "beta should exist after success");

            // One undo removes both children.
            Assert.Greater(Undo.GetCurrentGroup(), beforeGroup, "batch should have advanced the undo group");
            Undo.PerformUndo();
            Assert.IsNull(FindChild("alpha"), "single undo should roll back the whole collapsed batch");
            Assert.IsNull(FindChild("beta"), "single undo should roll back the whole collapsed batch");
        }

        [Test]
        public async Task Transactional_NonUndoableTool_RejectedUpFront_NothingExecuted()
        {
            var calls = Calls(
                ("__batch_make", new JObject { ["name"] = "gamma" }),
                ("__batch_assetwrite", null));

            var result = ToolTestBase.Normalize(await BatchTools.Execute(calls, transactional: true));
            Assert.IsTrue(result.IsError, "transaction with a non-undoable tool must be rejected");

            var body = JObject.Parse(result.Content[0].Text);
            Assert.AreEqual("InvalidArgument", body["kind"].Value<string>());
            StringAssert.Contains("__batch_assetwrite", body["message"].Value<string>(),
                "rejection should name the offending non-undoable tool");

            Assert.IsNull(FindChild("gamma"), "no sub-call should execute when pre-flight rejects the batch");
        }

        [Test]
        public async Task Transactional_LaterCallFails_EarlierMutationsReverted()
        {
            var calls = Calls(
                ("__batch_make", new JObject { ["name"] = "delta" }),
                ("__batch_fail", null));

            var result = ToolTestBase.Normalize(await BatchTools.Execute(calls, transactional: true));
            Assert.IsTrue(result.IsError == false, "runner returns a structured rollback body, not an MCP error");

            var body = JObject.Parse(result.Content[0].Text);
            Assert.IsTrue(body["rolledBack"].Value<bool>(), "later failure should roll the transaction back");
            Assert.AreEqual(1, body["failedAtIndex"].Value<int>());
            Assert.AreEqual("__batch_fail", body["failedTool"].Value<string>());

            Assert.IsNull(FindChild("delta"),
                "the first object's creation must be rolled back when a later call fails");
        }

        [Test]
        public async Task AStepThatThrows_PlainSentenceForThePerson_NextStepForTheCaller()
        {
            _server.RegisterTool("__batch_throw", "always throws", new JObject(),
                (args, ct) => throw new InvalidOperationException("Something went wrong"), requiresApproval: true, undoable: true);
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("__batch_throw"));

            var result = ToolTestBase.Normalize(await BatchTools.Execute(Calls(("__batch_throw", null)), stopOnError: false));
            var error = JObject.Parse(result.Content[0].Text)["calls"][0]["error"];

            var message = error["message"].Value<string>();
            StringAssert.DoesNotContain("Exception", message, "the person is shown an exception name");
            StringAssert.Contains("Console", message, "the person is not told where the details are");
            var hint = error["hint"]?.Value<string>();
            Assert.IsNotNull(hint, "the caller is not told what to do");
            StringAssert.Contains("InvalidOperationException: Something went wrong", hint);
        }

        [Test]
        public async Task Transactional_UnknownTool_RejectedUpFront()
        {
            var calls = Calls(
                ("__batch_make", new JObject { ["name"] = "epsilon" }),
                ("__no_such_tool", null));

            var result = ToolTestBase.Normalize(await BatchTools.Execute(calls, transactional: true));
            Assert.IsTrue(result.IsError);
            var body = JObject.Parse(result.Content[0].Text);
            Assert.AreEqual("NotFound", body["kind"].Value<string>());
            Assert.IsNull(FindChild("epsilon"), "unknown-tool pre-flight must run nothing");
        }

        [Test]
        public async Task Transactional_ANestedBatchInAnySpelling_IsRefusedAsNested()
        {
            // Any spelling of the batch tool is refused as nested, not answered NotFound.
            var calls = Calls(
                ("__batch_make", new JObject { ["name"] = "theta" }),
                ("BatchExecute", null));

            var result = ToolTestBase.Normalize(await BatchTools.Execute(calls, transactional: true));
            Assert.IsTrue(result.IsError);
            var body = JObject.Parse(result.Content[0].Text);
            Assert.AreEqual("Conflict", body["kind"].Value<string>());
            // The message says what is wrong and the hint names the tool to call.
            StringAssert.Contains("itself a batch", body["message"].Value<string>());
            StringAssert.Contains(McpToolNames.BatchExecute, body["hint"].Value<string>());
            Assert.IsNull(FindChild("theta"), "a refused transaction runs nothing");
        }

        // Steps the batch refuses

        private static JObject FirstSubCall(object batchResult)
            => (JObject)JObject.Parse(ToolTestBase.Normalize(batchResult).Content[0].Text)["calls"][0];

        [TestCase("BatchExecute")]
        [TestCase("batch-execute")]
        [TestCase("mcp__maxymum-unity__batch_execute")]
        public async Task ANestedBatchInAnySpelling_IsRefusedAsNested_NeverSuggested(string spelling)
        {
            // Suggesting batch_execute only earns another refusal. The stand in lists it as the live server does.
            _server.RegisterTool(McpToolNames.BatchExecute, "stand-in", new JObject(), NoopHandler, requiresApproval: true);

            var sub = FirstSubCall(await BatchTools.Execute(Calls((spelling, new JObject()))));
            var message = sub["error"]?["message"]?.Value<string>() ?? "";
            StringAssert.Contains("nested batch_execute is not allowed", message);
            StringAssert.DoesNotContain("Did you mean batch_execute", message);
            Assert.AreEqual("Conflict", sub["error"]?["kind"]?.Value<string>());
        }

        [Test]
        public async Task ANearMissOfTheBatchRunner_IsNeverSuggestedIt()
        {
            // Nothing maps batch_exec to batch_execute, so it answers NotFound. Only ToolNameSuggester could offer batch_execute.
            _server.RegisterTool(McpToolNames.BatchExecute, "stand-in", new JObject(), NoopHandler, requiresApproval: true);

            var sub = FirstSubCall(await BatchTools.Execute(Calls(("batch_exec", new JObject()))));
            Assert.AreEqual("NotFound", sub["error"]?["kind"]?.Value<string>());
            StringAssert.DoesNotContain(McpToolNames.BatchExecute, sub["error"]?["message"]?.Value<string>() ?? "");
            StringAssert.DoesNotContain(McpToolNames.BatchExecute, sub["error"]?["hint"]?.Value<string>() ?? "");
        }

        [Test]
        public async Task AnUnknownStep_TellsThePersonPlainly_AndTheCallerWhatItMeant()
        {
            // The message is for the person, so tool names go in the hint.
            _server.RegisterTool("gameobject_create", "stand-in", new JObject(), NoopHandler);

            var sub = FirstSubCall(await BatchTools.Execute(Calls(("gameobject_creat", new JObject()))));
            var message = sub["error"]?["message"]?.Value<string>() ?? "";
            var hint = sub["error"]?["hint"]?.Value<string>() ?? "";
            StringAssert.DoesNotContain("gameobject_", message);
            StringAssert.Contains("gameobject_creat", hint);
            StringAssert.Contains("gameobject_create", hint.Replace("gameobject_creat'", ""));
        }

        [Test]
        public async Task NonTransactional_LaterCallFails_EarlierMutationsKept()
        {
            var calls = Calls(
                ("__batch_make", new JObject { ["name"] = "zeta" }),
                ("__batch_fail", null));

            var result = ToolTestBase.Normalize(await BatchTools.Execute(calls)); // transactional defaults false
            Assert.IsFalse(result.IsError);
            var body = JObject.Parse(result.Content[0].Text);
            Assert.AreEqual(1, body["succeeded"].Value<int>());
            Assert.AreEqual(1, body["failed"].Value<int>());
            Assert.IsTrue(body["stopped"].Value<bool>());

            Assert.IsNotNull(FindChild("zeta"), "non-transactional batch keeps earlier successes");
        }
    }
}
