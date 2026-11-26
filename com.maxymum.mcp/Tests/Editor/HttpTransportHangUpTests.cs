// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp.Core.Handlers;
using Maxymum.Mcp.Core.Registration;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks a client that hangs up cancels its tool call, so a call queued behind a frozen editor does not run after the client left.
    /// Only a failed write reveals a vanished HTTP client, so the test uses a real socket.
    /// </summary>
    public partial class HttpTransportTests
    {
        [Test]
        public async Task AClientThatHangsUpCancelsItsToolCall()
        {
            var toolSawCancel = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var tool = new CoreToolRegistration("__hangup_probe", "test", new JObject { ["type"] = "object" },
                async (args, ct) =>
                {
                    try { await Task.Delay(Timeout.Infinite, ct); }
                    catch (OperationCanceledException) { toolSawCancel.TrySetResult(true); throw; }
                    return McpToolResult.Success("unreachable");
                });
            var tools = new List<CoreToolRegistration> { tool };

            // Short intervals so the SSE upgrade and keep alives come fast.
            _transport = StartTransport(PickFreePort(BasePort + 170), sseUpgradeAfterMs: 100, sseKeepAliveMs: 100,
                configure: router => new ToolsHandler(() => tools, n => n == tool.Name ? tool : null).Register(router));

            var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(60) };
            var message = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{_transport.BoundPort}{TestPath}")
            {
                Content = new StringContent(
                    "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"__hangup_probe\",\"arguments\":{}}}",
                    Encoding.UTF8, "application/json"),
            };
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            // Only a streamed reply writes while the tool runs.
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

            // Headers arrive once the reply upgrades to SSE, which means the tool is running.
            var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead);
            await Task.Delay(300);   // several keep alives with the client connected
            Assert.IsFalse(toolSawCancel.Task.IsCompleted, "the tool was cancelled while its client was still connected");

            // The client hangs up, as when its own tool timeout fires.
            response.Dispose();
            client.Dispose();

            var finished = await Task.WhenAny(toolSawCancel.Task, Task.Delay(5000));
            Assert.AreSame(toolSawCancel.Task, finished,
                "the client hung up and its tool call was never cancelled — a call queued behind a frozen "
                + "editor would run later for nobody");
        }
    }
}
