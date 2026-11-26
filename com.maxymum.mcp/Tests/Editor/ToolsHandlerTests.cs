// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Maxymum.Mcp.Core.Handlers;
using Maxymum.Mcp.Core.JsonRpc;
using Maxymum.Mcp.Core.Registration;
using Maxymum.Mcp.Core.Server;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class ToolsHandlerTests
    {
        private JsonRpcRouter _router;
        private JsonRpcProcessor _processor;
        private List<CoreToolRegistration> _tools;

        [SetUp]
        public void SetUp()
        {
            _tools = new List<CoreToolRegistration>();
            _router = new JsonRpcRouter();
            _processor = new JsonRpcProcessor(_router);

            var handler = new ToolsHandler(
                () => _tools,
                name =>
                {
                    foreach (var t in _tools)
                        if (t.Name == name) return t;
                    return null;
                });
            handler.Register(_router);

            // Clear the AsyncLocal progress token so another test's value cannot leak in.
            McpContext.SetProgressToken(null);
        }

        [TearDown]
        public void TearDown()
        {
            McpContext.SetProgressToken(null);
        }

        [Test]
        public async Task ToolsList_EmptyRegistry_ReturnsEmptyArray()
        {
            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""tools/list"",""params"":{}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            var tools = response["result"]["tools"] as JArray;
            Assert.IsNotNull(tools);
            Assert.AreEqual(0, tools.Count);
        }

        [Test]
        public async Task ToolsList_ReturnsRegisteredTools()
        {
            RegisterTool("my_tool", "A test tool", new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["name"] = new JObject { ["type"] = "string" }
                }
            });

            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""tools/list"",""params"":{}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            var tools = response["result"]["tools"] as JArray;
            Assert.AreEqual(1, tools.Count);
            Assert.AreEqual("my_tool", tools[0]["name"].Value<string>());
            Assert.AreEqual("A test tool", tools[0]["description"].Value<string>());
            Assert.IsNotNull(tools[0]["inputSchema"]);
        }

        [Test]
        public async Task ToolsList_MultipleTools_ReturnsAll()
        {
            RegisterTool("tool_a", "First tool", null);
            RegisterTool("tool_b", "Second tool", null);
            RegisterTool("tool_c", "Third tool", null);

            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""tools/list"",""params"":{}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            var tools = response["result"]["tools"] as JArray;
            Assert.AreEqual(3, tools.Count);
        }

        // tools/list is paged
        // The tool list is too large for one response. A page of 100 keeps every tool within
        // reach of a client that follows nextCursor for a limited number of pages.

        async Task<JObject> List(string cursor)
        {
            var p = cursor == null ? new JObject() : new JObject { ["cursor"] = cursor };
            var request = new JObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/list", ["params"] = p };
            return JObject.Parse((await _processor.ProcessAsync(request.ToString())).ResponseJson);
        }

        [Test]
        public async Task ToolsList_PagesALongList_AndEveryToolArrivesOnceInOrder()
        {
            for (int i = 0; i < 250; i++) RegisterTool($"t_{i:D3}", "x", null);

            var names = new List<string>();
            string cursor = null;
            int pages = 0;
            do
            {
                var result = (await List(cursor))["result"];
                Assert.IsNotNull(result, "a page answered with an error");
                Assert.LessOrEqual(((JArray)result["tools"]).Count, 100, "a page holds more than 100 tools");
                names.AddRange(result["tools"].Select(t => t["name"].Value<string>()));
                cursor = result["nextCursor"]?.Value<string>();
                pages++;
            } while (cursor != null && pages < 10);

            Assert.AreEqual(3, pages);
            CollectionAssert.AreEqual(_tools.Select(t => t.Name).ToList(), names);
        }

        [Test]
        public async Task ToolsList_AShortListIsOnePageWithNoCursor()
        {
            RegisterTool("only_tool", "x", null);
            Assert.IsNull((await List(null))["result"]["nextCursor"]);
        }

        [Test]
        public async Task ToolsList_ACursorItDidNotIssueIsInvalidParams()
        {
            for (int i = 0; i < 150; i++) RegisterTool($"t_{i:D3}", "x", null);
            Assert.AreEqual(JsonRpcError.InvalidParams, (await List("not-a-cursor"))["error"]?["code"]?.Value<int>());
        }

        [Test]
        public async Task ToolsList_AListThatChangedBetweenPagesRefusesTheOldCursor()
        {
            // A stale cursor could skip or repeat tools, so the client must list again.
            for (int i = 0; i < 150; i++) RegisterTool($"t_{i:D3}", "x", null);
            var cursor = (await List(null))["result"]["nextCursor"]?.Value<string>();
            Assert.IsNotNull(cursor);
            RegisterTool("a_new_tool", "x", null);
            Assert.AreEqual(JsonRpcError.InvalidParams, (await List(cursor))["error"]?["code"]?.Value<int>());
        }

        [Test]
        public async Task ToolsCall_InvokesHandlerAndReturnsResult()
        {
            RegisterTool("echo_tool", "Echoes input", null, args =>
            {
                var text = args?["name"]?.Value<string>() ?? "none";
                return Task.FromResult(McpToolResult.Success($"echo: {text}"));
            });

            var request = @"{""jsonrpc"":""2.0"",""id"":2,""method"":""tools/call"",""params"":{""name"":""echo_tool"",""arguments"":{""name"":""hello""}}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            Assert.IsNull(response["error"]);
            var content = response["result"]["content"] as JArray;
            Assert.IsNotNull(content);
            Assert.AreEqual("echo: hello", content[0]["text"].Value<string>());
        }

        [Test]
        public async Task ToolsCall_MissingName_ReturnsInvalidParams()
        {
            var request = @"{""jsonrpc"":""2.0"",""id"":3,""method"":""tools/call"",""params"":{}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            Assert.IsNotNull(response["error"]);
            Assert.AreEqual(JsonRpcError.InvalidParams, response["error"]["code"].Value<int>());
        }

        [Test]
        public async Task ToolsCall_UnknownTool_ReturnsInvalidParams()
        {
            var request = @"{""jsonrpc"":""2.0"",""id"":4,""method"":""tools/call"",""params"":{""name"":""nonexistent""}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            Assert.IsNotNull(response["error"]);
            Assert.AreEqual(JsonRpcError.InvalidParams, response["error"]["code"].Value<int>());
            Assert.IsTrue(response["error"]["message"].Value<string>().Contains("nonexistent"));
        }

        [Test]
        public async Task ToolsCall_HandlerThrows_ReturnsErrorResult()
        {
            RegisterTool("throwing_tool", "Always throws", null, _ =>
            {
                throw new InvalidOperationException("Something went wrong");
            });

            // NUnit fails a test on an unexpected error log, so the handler's error log is declared.
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex(@"\[Maxymum MCP\] The tool 'throwing_tool' failed"));

            var request = @"{""jsonrpc"":""2.0"",""id"":5,""method"":""tools/call"",""params"":{""name"":""throwing_tool"",""arguments"":{}}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            // MCP returns a tool error as a result with isError true, not as a JSON-RPC error.
            Assert.IsNull(response["error"]);
            Assert.IsTrue(response["result"]["isError"].Value<bool>());
            var content = response["result"]["content"] as JArray;
            Assert.IsTrue(content[0]["text"].Value<string>().Contains("Something went wrong"));
        }

        [Test]
        public async Task ToolsCall_HandlerThrows_PlainSentenceForThePerson_NextStepForTheCaller()
        {
            RegisterTool("throwing_tool", "Always throws", null, _ =>
            {
                throw new InvalidOperationException("Something went wrong");
            });
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex(@"\[Maxymum MCP\] The tool 'throwing_tool' failed"));

            var request = @"{""jsonrpc"":""2.0"",""id"":15,""method"":""tools/call"",""params"":{""name"":""throwing_tool"",""arguments"":{}}}";
            var response = JObject.Parse((await _processor.ProcessAsync(request)).ResponseJson);
            var body = JObject.Parse(response["result"]["content"][0]["text"].Value<string>());

            var message = body["message"].Value<string>();
            StringAssert.DoesNotContain("Exception", message, "the person is shown an exception name");
            StringAssert.Contains("Console", message, "the person is not told where the details are");
            var hint = body["hint"]?.Value<string>();
            Assert.IsNotNull(hint, "the caller is not told what to do");
            StringAssert.Contains("InvalidOperationException: Something went wrong", hint);
            StringAssert.Contains("not repeat", hint);
        }

        [Test]
        public async Task ToolsCall_MissingArguments_PassesEmptyObjectToHandler()
        {
            JObject receivedArgs = null;
            RegisterTool("null_args_tool", "Test null args", null, args =>
            {
                receivedArgs = args;
                return Task.FromResult(McpToolResult.Success("ok"));
            });

            var request = @"{""jsonrpc"":""2.0"",""id"":6,""method"":""tools/call"",""params"":{""name"":""null_args_tool""}}";
            await _processor.ProcessAsync(request);

            Assert.IsNotNull(receivedArgs);
            Assert.AreEqual(0, receivedArgs.Count);
        }

        [Test]
        public async Task ToolsCall_ErrorResult_SetsIsErrorFlag()
        {
            RegisterTool("error_tool", "Returns error", null, _ =>
                Task.FromResult(McpToolResult.Error("Custom error message")));

            var request = @"{""jsonrpc"":""2.0"",""id"":7,""method"":""tools/call"",""params"":{""name"":""error_tool"",""arguments"":{}}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            Assert.IsTrue(response["result"]["isError"].Value<bool>());
        }

        [Test]
        public async Task ToolsCall_PrecheckReturnsError_ShortCircuitsMainHandler()
        {
            bool mainHandlerRan = false;
            RegisterToolWithPrecheck("guarded_tool", "Tool guarded by a precheck",
                handler: _ =>
                {
                    mainHandlerRan = true;
                    return Task.FromResult(McpToolResult.Success("should not reach here"));
                },
                precheck: _ => Task.FromResult(McpToolResult.Error("would conflict", kind: "Conflict")));

            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""tools/call"",""params"":{""name"":""guarded_tool"",""arguments"":{}}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            Assert.IsFalse(mainHandlerRan, "Main handler must not run when precheck returned an error.");
            Assert.IsTrue(response["result"]["isError"].Value<bool>());
            var body = JObject.Parse(((JArray)response["result"]["content"])[0]["text"].Value<string>());
            Assert.AreEqual("Conflict", body["kind"].Value<string>());
            Assert.AreEqual("would conflict", body["message"].Value<string>());
        }

        [Test]
        public async Task ToolsCall_PrecheckReturnsNull_MainHandlerRuns()
        {
            bool mainHandlerRan = false;
            RegisterToolWithPrecheck("permissive_tool", "Precheck always passes",
                handler: _ =>
                {
                    mainHandlerRan = true;
                    return Task.FromResult(McpToolResult.Success("main ran"));
                },
                precheck: _ => Task.FromResult<McpToolResult>(null));

            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""tools/call"",""params"":{""name"":""permissive_tool"",""arguments"":{}}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            Assert.IsTrue(mainHandlerRan, "Main handler must run when precheck returns null.");
            Assert.IsFalse(response["result"]["isError"].Value<bool>());
            Assert.AreEqual("main ran", ((JArray)response["result"]["content"])[0]["text"].Value<string>());
        }

        [Test]
        public async Task ToolsCall_PrecheckReturnsSuccess_NotShortCircuited()
        {
            // Only an error from the precheck stops the call. A success result must not stand in for the tool's result.
            bool mainHandlerRan = false;
            RegisterToolWithPrecheck("non_error_precheck_tool", "Precheck returns success",
                handler: _ =>
                {
                    mainHandlerRan = true;
                    return Task.FromResult(McpToolResult.Success("main ran"));
                },
                precheck: _ => Task.FromResult(McpToolResult.Success("precheck said ok")));

            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""tools/call"",""params"":{""name"":""non_error_precheck_tool"",""arguments"":{}}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            Assert.IsTrue(mainHandlerRan, "Non-error precheck results must not short-circuit.");
            Assert.AreEqual("main ran", ((JArray)response["result"]["content"])[0]["text"].Value<string>());
        }

        [Test]
        public async Task ToolsCall_PrecheckThrows_FallsThroughToMainHandler()
        {
            bool mainHandlerRan = false;
            RegisterToolWithPrecheck("buggy_precheck_tool", "Precheck throws",
                handler: _ =>
                {
                    mainHandlerRan = true;
                    return Task.FromResult(McpToolResult.Success("main ran"));
                },
                precheck: _ => throw new InvalidOperationException("precheck blew up"));

            // The warning reaches the log only once McpServerBootstrap wires McpLogger, so only behaviour is asserted.
            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""tools/call"",""params"":{""name"":""buggy_precheck_tool"",""arguments"":{}}}";
            var result = await _processor.ProcessAsync(request);
            var response = JObject.Parse(result.ResponseJson);

            Assert.IsTrue(mainHandlerRan, "A buggy precheck must never prevent the tool from running.");
            Assert.IsFalse(response["result"]["isError"].Value<bool>());
        }

        [Test]
        public async Task ToolsCall_NoPrecheckRegistered_MainHandlerRuns()
        {
            bool mainHandlerRan = false;
            RegisterTool("no_precheck_tool", "No precheck registered", null, _ =>
            {
                mainHandlerRan = true;
                return Task.FromResult(McpToolResult.Success("main ran"));
            });

            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""tools/call"",""params"":{""name"":""no_precheck_tool"",""arguments"":{}}}";
            await _processor.ProcessAsync(request);

            Assert.IsTrue(mainHandlerRan);
        }

        // Progress token
        // The token lives in an AsyncLocal that does not flow back, so each test records it inside the handler.

        [Test]
        public async Task ToolsCall_StringProgressToken_VisibleToHandlerAsString()
        {
            JToken recorded = null;
            RegisterTool("progress_tool", "Records the ambient progress token", null, _ =>
            {
                recorded = McpContext.ProgressToken;
                return Task.FromResult(McpToolResult.Success("ok"));
            });

            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""tools/call"",""params"":{""name"":""progress_tool"",""arguments"":{},""_meta"":{""progressToken"":""tok-abc""}}}";
            await _processor.ProcessAsync(request);

            Assert.IsNotNull(recorded, "Handler should see the client's progress token.");
            Assert.AreEqual(JTokenType.String, recorded.Type,
                "A string token must be preserved in its original JSON type.");
            Assert.AreEqual("tok-abc", recorded.Value<string>());
        }

        [Test]
        public async Task ToolsCall_IntegerProgressToken_PreservedAsInteger()
        {
            JToken recorded = null;
            RegisterTool("progress_tool_int", "Records the ambient progress token", null, _ =>
            {
                recorded = McpContext.ProgressToken;
                return Task.FromResult(McpToolResult.Success("ok"));
            });

            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""tools/call"",""params"":{""name"":""progress_tool_int"",""arguments"":{},""_meta"":{""progressToken"":42}}}";
            await _processor.ProcessAsync(request);

            Assert.IsNotNull(recorded);
            Assert.AreEqual(JTokenType.Integer, recorded.Type,
                "An integer token must NOT be coerced to a string — the spec allows both types and notifications must echo the original.");
            Assert.AreEqual(42, recorded.Value<long>());
        }

        [Test]
        public async Task ToolsCall_NoMeta_ProgressTokenIsNull()
        {
            bool handlerRan = false;
            JToken recorded = JToken.FromObject("sentinel-not-null");
            RegisterTool("no_meta_tool", "Records the ambient progress token", null, _ =>
            {
                handlerRan = true;
                recorded = McpContext.ProgressToken;
                return Task.FromResult(McpToolResult.Success("ok"));
            });

            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""tools/call"",""params"":{""name"":""no_meta_tool"",""arguments"":{}}}";
            await _processor.ProcessAsync(request);

            Assert.IsTrue(handlerRan);
            Assert.IsNull(recorded, "Without _meta the handler must see no progress token.");
        }

        [Test]
        public async Task ToolsCall_NonScalarProgressToken_IsIgnored()
        {
            bool handlerRan = false;
            JToken recorded = JToken.FromObject("sentinel-not-null");
            RegisterTool("bad_token_tool", "Records the ambient progress token", null, _ =>
            {
                handlerRan = true;
                recorded = McpContext.ProgressToken;
                return Task.FromResult(McpToolResult.Success("ok"));
            });

            // The spec allows only a string or integer token, so an object reaches the handler as null.
            var request = @"{""jsonrpc"":""2.0"",""id"":1,""method"":""tools/call"",""params"":{""name"":""bad_token_tool"",""arguments"":{},""_meta"":{""progressToken"":{""x"":1}}}}";
            await _processor.ProcessAsync(request);

            Assert.IsTrue(handlerRan);
            Assert.IsNull(recorded, "A non-scalar progressToken must be ignored (treated as absent).");
        }

        private void RegisterTool(string name, string description, JObject schema,
            Func<JObject, Task<McpToolResult>> handler = null)
        {
            handler = handler ?? (args => Task.FromResult(McpToolResult.Success("ok")));
            _tools.Add(new CoreToolRegistration(name, description, schema, (args, _) => handler(args)));
        }

        private void RegisterToolWithPrecheck(string name, string description,
            Func<JObject, Task<McpToolResult>> handler,
            Func<JObject, Task<McpToolResult>> precheck)
        {
            _tools.Add(new CoreToolRegistration(
                name, description, null,
                handler: (args, _) => handler(args),
                precheckHandler: (args, _) => precheck(args)));
        }
    }
}
