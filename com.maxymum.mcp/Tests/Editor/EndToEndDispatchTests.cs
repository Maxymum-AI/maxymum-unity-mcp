// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Maxymum.Mcp;
using Maxymum.Mcp.Core.Handlers;
using Maxymum.Mcp.Core.JsonRpc;
using Maxymum.Mcp.Core.Registration;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

// The __e2e_ prefix keeps these apart from real tools.
public static class EndToEndTestTools
{
    [McpTool("__e2e_echo", "test")]
    public static McpToolResult Echo([McpDescription("text to echo back")] string text)
        => McpToolResult.Success(text);

    [McpTool("__e2e_vec", "test")]
    public static McpToolResult VecCheck(Vector3? position = null)
        => McpToolResult.Success(position?.ToString("F2") ?? "null");
}

namespace Maxymum.Mcp.Editor.Tests
{
    // Each test goes through the public protocol as a real MCP client does.
    [TestFixture]
    public class EndToEndDispatchTests
    {
        private JsonRpcProcessor _processor;
        private List<CoreToolRegistration> _tools;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            // Test assemblies are scanned only on request, so the __e2e_ tools need the opt in.
            var registry = new MethodRegistry();
            var discovered = registry.ScanAll(includeTestAssemblies: true);

            _tools = new List<CoreToolRegistration>();
            foreach (var d in discovered.Where(t => t.Name.StartsWith("__e2e_")))
            {
                var handler = UnityToolRegistration.CreateHandler(d.Method);
                var schema = JsonSchemaGenerator.GenerateToolSchema(d.Method.GetParameters(), d.Name);
                _tools.Add(new CoreToolRegistration(d.Name, d.Description, schema, handler,
                    d.RequiresApproval));
            }

            Assert.AreEqual(2, _tools.Count,
                "expected exactly 2 __e2e_ tools to be discovered (echo + vec); got " + _tools.Count);

            var router = new JsonRpcRouter();
            var toolsHandler = new ToolsHandler(
                () => _tools,
                name => _tools.FirstOrDefault(t => t.Name == name));
            toolsHandler.Register(router);
            _processor = new JsonRpcProcessor(router);
        }

        // tools/list

        [Test]
        public async Task ToolsList_IncludesEchoToolWithSchema()
        {
            var response = await Dispatch(@"{""jsonrpc"":""2.0"",""id"":1,""method"":""tools/list"",""params"":{}}");

            var tools = response["result"]["tools"] as JArray;
            var echo = tools.FirstOrDefault(t => t["name"].Value<string>() == "__e2e_echo") as JObject;
            Assert.IsNotNull(echo, "tools/list missing __e2e_echo");

            Assert.AreEqual("test", echo["description"].Value<string>());

            var schema = echo["inputSchema"] as JObject;
            Assert.IsNotNull(schema);
            Assert.AreEqual("string", schema["properties"]["text"]["type"].Value<string>());
            Assert.AreEqual("text to echo back", schema["properties"]["text"]["description"].Value<string>());

            // The binder refuses a call without `text`, so the schema must list it as required.
            var required = schema["required"] as JArray;
            Assert.IsNotNull(required);
            CollectionAssert.Contains(required.Select(r => r.Value<string>()).ToList(), "text");
        }

        // tools/call happy path

        [Test]
        public async Task ToolsCall_Echo_ReturnsTextContent()
        {
            var response = await Dispatch(
                @"{""jsonrpc"":""2.0"",""id"":2,""method"":""tools/call"",""params"":{""name"":""__e2e_echo"",""arguments"":{""text"":""hi""}}}");

            Assert.IsNull(response["error"]);
            var content = response["result"]["content"] as JArray;
            Assert.AreEqual("hi", content[0]["text"].Value<string>());
            var isError = response["result"]["isError"];
            Assert.IsTrue(isError == null || isError.Value<bool>() == false);
        }

        [Test]
        public async Task ToolsCall_Vec_DeserializesVector3FromObject()
        {
            var response = await Dispatch(
                @"{""jsonrpc"":""2.0"",""id"":3,""method"":""tools/call"",""params"":{""name"":""__e2e_vec"",""arguments"":{""position"":{""x"":1,""y"":2,""z"":3}}}}");

            Assert.IsNull(response["error"]);
            var text = response["result"]["content"][0]["text"].Value<string>();
            // Vector3.ToString("F2") format is "(1.00, 2.00, 3.00)"
            StringAssert.Contains("1.00", text);
            StringAssert.Contains("2.00", text);
            StringAssert.Contains("3.00", text);
        }

        [Test]
        public async Task ToolsCall_Vec_OmittedNullableUsesDefault()
        {
            var response = await Dispatch(
                @"{""jsonrpc"":""2.0"",""id"":4,""method"":""tools/call"",""params"":{""name"":""__e2e_vec"",""arguments"":{}}}");

            Assert.IsNull(response["error"]);
            Assert.AreEqual("null", response["result"]["content"][0]["text"].Value<string>());
        }

        // tools/call errors

        [Test]
        public async Task ToolsCall_UnknownTool_ReturnsInvalidParams()
        {
            var response = await Dispatch(
                @"{""jsonrpc"":""2.0"",""id"":5,""method"":""tools/call"",""params"":{""name"":""__e2e_does_not_exist""}}");

            Assert.IsNotNull(response["error"]);
            Assert.AreEqual(JsonRpcError.InvalidParams, response["error"]["code"].Value<int>());
        }

        // Helpers

        private async Task<JObject> Dispatch(string requestJson)
        {
            var result = await _processor.ProcessAsync(requestJson);
            return JObject.Parse(result.ResponseJson);
        }
    }
}
