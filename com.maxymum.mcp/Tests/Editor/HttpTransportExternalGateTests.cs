// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using Maxymum.Mcp.Core.Handlers;
using Maxymum.Mcp.Core.Registration;
using Maxymum.Mcp.Editor.Unity;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// The approval gate end to end over HTTP. A call to a tool that needs approval is put to the
    /// gates before the tool runs, and a call to a tool that needs none never is.
    /// </summary>
    public partial class HttpTransportTests
    {
        private sealed class Probe
        {
            public int Ran;
            public readonly List<ToolCallGateRequest> Asked = new List<ToolCallGateRequest>();
        }

        private async Task<string> CallGatedProbe(Probe probe, bool requiresApproval, int portOffset)
        {
            var tool = new CoreToolRegistration("__gate_probe", "test", new JObject { ["type"] = "object" },
                (args, ct) => { probe.Ran++; return Task.FromResult(McpToolResult.Success("ran")); },
                requiresApproval: requiresApproval);
            var tools = new List<CoreToolRegistration> { tool };
            _transport = StartTransport(PickFreePort(BasePort + portOffset),
                configure: router => new ToolsHandler(() => tools, n => n == tool.Name ? tool : null).Register(router));

            using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(30) };
            var message = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{_transport.BoundPort}{TestPath}")
            {
                Content = new StringContent(
                    "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"__gate_probe\"," +
                    "\"arguments\":{\"path\":\"Assets/x.txt\"}}}",
                    Encoding.UTF8, "application/json"),
            };
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            var response = await client.SendAsync(message);
            return await response.Content.ReadAsStringAsync();
        }

        [Test]
        public async Task ACallThatNeedsApprovalIsPutToTheGatesBeforeTheToolRuns()
        {
            var probe = new Probe();
            using (ToolCallGate.IsolateForTests())
            {
                ToolCallGate.Add((request, ct) =>
                {
                    probe.Asked.Add(request);
                    return Task.FromResult(McpToolResult.Error("held by the gate"));
                });

                var body = await CallGatedProbe(probe, requiresApproval: true, 270);

                StringAssert.Contains("held by the gate", body);
                Assert.AreEqual(0, probe.Ran, "the tool ran although the gate held it");
                Assert.AreEqual(1, probe.Asked.Count);
                Assert.AreEqual("__gate_probe", probe.Asked[0].ToolName);
                Assert.AreEqual("Assets/x.txt", probe.Asked[0].Arguments["path"].Value<string>());
            }
        }

        [Test]
        public async Task AGateThatAllowsLetsTheToolRun()
        {
            var probe = new Probe();
            using (ToolCallGate.IsolateForTests())
            {
                ToolCallGate.Add((request, ct) =>
                {
                    probe.Asked.Add(request);
                    return Task.FromResult<McpToolResult>(null);
                });

                var body = await CallGatedProbe(probe, requiresApproval: true, 272);

                StringAssert.Contains("ran", body);
                Assert.AreEqual(1, probe.Ran);
                Assert.AreEqual(1, probe.Asked.Count);
            }
        }

        [Test]
        public async Task ACallThatNeedsNoApprovalNeverReachesTheGates()
        {
            var probe = new Probe();
            using (ToolCallGate.IsolateForTests())
            {
                ToolCallGate.Add((request, ct) =>
                {
                    probe.Asked.Add(request);
                    return Task.FromResult(McpToolResult.Error("held by the gate"));
                });

                var body = await CallGatedProbe(probe, requiresApproval: false, 274);

                StringAssert.Contains("ran", body);
                Assert.AreEqual(1, probe.Ran);
                Assert.IsEmpty(probe.Asked, "a call that needs no approval was put to the gate");
            }
        }
    }
}
