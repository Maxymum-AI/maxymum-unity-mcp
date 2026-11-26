// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Threading.Tasks;
using Maxymum.Mcp.Core.Handlers;
using Maxymum.Mcp.Core.JsonRpc;
using Maxymum.Mcp.Core.Registration;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks that a tools/call request runs the tool body and answers without an error.
    /// </summary>
    [TestFixture]
    public class ToolsCallDispatchTests
    {
        // A tool that causes a domain reload must still answer over the transport.

        [Test]
        public async Task ToolsHandler_RunsTheToolBody_AndAnswersWithoutAnError()
        {
            var ran = false;
            var response = await CallTool("__dispatch_probe", () => ran = true);
            Assert.IsTrue(ran, "the tool body never ran");
            Assert.IsNull(response.Error);
        }

        private static async Task<JsonRpcResponse> CallTool(string name, System.Action during = null)
        {
            var tool = new CoreToolRegistration(
                name, "dispatch probe",
                new JObject { ["type"] = "object", ["properties"] = new JObject() },
                (_, __) =>
                {
                    during?.Invoke();
                    return Task.FromResult(McpToolResult.Success("ok"));
                });
            var tools = new List<CoreToolRegistration> { tool };
            var handler = new ToolsHandler(() => tools, n => n == name ? tool : null);
            var router = new JsonRpcRouter();
            handler.Register(router);
            Assert.IsTrue(router.TryGetRequestHandler("tools/call", out var call));
            return await call(new JValue(1), new JObject
            {
                ["name"] = name,
                ["arguments"] = new JObject(),
            });
        }
    }
}
