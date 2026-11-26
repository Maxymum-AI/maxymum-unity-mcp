// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using Maxymum.Mcp.Core.Server;
using Maxymum.Mcp.Core.Types;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// A question a tool call asks its client travels on that call's own POST response, as MCP
    /// asks, when the client accepts an event stream there. Some clients read a request's messages
    /// only on its own stream, so a question sent on the session's GET stream is never shown and
    /// the call waits until it times out.
    /// </summary>
    public partial class HttpTransportTests
    {
        private static IEnumerable<string> DataLines(string sse) =>
            sse.Split('\n').Where(l => l.StartsWith("data: ", StringComparison.Ordinal)).Select(l => l.Substring(6));

        private static async Task<string> InitializeDeclaringElicitation(HttpClient client, string url)
        {
            var message = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(
                    "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\"," +
                    "\"capabilities\":{\"elicitation\":{}},\"clientInfo\":{\"name\":\"probe\",\"version\":\"1\"}}}",
                    Encoding.UTF8, "application/json"),
            };
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            var response = await client.SendAsync(message);
            Assert.IsTrue(response.Headers.TryGetValues("Mcp-Session-Id", out var ids), "initialize returned no session id");
            return ids.First();
        }

        [Test]
        public async Task AnElicitationDuringAToolCall_ArrivesOnThatPostsStream_BeforeTheResult()
        {
            var savedNotifyServer = McpNotify.Server;
            var savedElicitationServer = McpElicitation.Server;
            var server = new McpServer(new McpServerConfig { Port = PickFreePort(BasePort + 300), PathSegment = TestPathSegment });
            try
            {
                server.RegisterTool("__ask_probe", "asks its client one question", new JObject { ["type"] = "object" },
                    async (args, ct) =>
                    {
                        var schema = new JObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JObject { ["allow"] = new JObject { ["type"] = "boolean" } },
                        };
                        var answer = await McpElicitation.RequestAsync(McpContext.SessionId, "Allow __ask_probe?", schema,
                            TimeSpan.FromSeconds(20), ct);
                        return McpToolResult.Success("answered " + answer.Action);
                    });
                server.Start();

                var url = $"http://127.0.0.1:{server.BoundPort}{TestPath}";
                using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(30) };
                var sessionId = await InitializeDeclaringElicitation(client, url);

                var call = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(
                        "{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"tools/call\",\"params\":{\"name\":\"__ask_probe\",\"arguments\":{}}}",
                        Encoding.UTF8, "application/json"),
                };
                call.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                call.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                call.Headers.Add("Mcp-Session-Id", sessionId);
                var response = await client.SendAsync(call, HttpCompletionOption.ResponseHeadersRead);
                Assert.AreEqual("text/event-stream", response.Content.Headers.ContentType?.MediaType,
                    "the POST was not upgraded to an event stream when its call asked a question");
                var stream = await response.Content.ReadAsStreamAsync();

                var asked = await ReadUntil(stream, s => s.Contains("elicitation/create"), 10000);
                var questionJson = DataLines(asked).FirstOrDefault(d => d.Contains("elicitation/create"));
                Assert.IsNotNull(questionJson, "the question never arrived as a data event on the POST's own stream:\n" + asked);
                StringAssert.DoesNotContain("answered", asked, "the result arrived before the question was answered");

                var question = JObject.Parse(questionJson);
                Assert.AreEqual("Allow __ask_probe?", question["params"]?["message"]?.Value<string>());
                var reply = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(new JObject
                    {
                        ["jsonrpc"] = "2.0",
                        ["id"] = question["id"],
                        ["result"] = new JObject { ["action"] = "accept", ["content"] = new JObject { ["allow"] = true } },
                    }.ToString(Formatting.None), Encoding.UTF8, "application/json"),
                };
                reply.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                reply.Headers.Add("Mcp-Session-Id", sessionId);
                var replied = await client.SendAsync(reply);
                Assert.IsTrue(replied.IsSuccessStatusCode, "the answer was refused: " + (int)replied.StatusCode);

                var rest = await ReadUntil(stream, s => s.Contains("answered accept"), 10000);
                var all = asked + rest;
                var result = DataLines(all).Select(JObject.Parse)
                    .FirstOrDefault(m => m["id"]?.Type == JTokenType.Integer && m["id"].Value<int>() == 7);
                Assert.IsNotNull(result, "the result never arrived as a data event:\n" + all);
                StringAssert.Contains("answered accept", result.ToString(Formatting.None));
                Assert.Less(all.IndexOf("elicitation/create", StringComparison.Ordinal),
                    all.IndexOf("answered accept", StringComparison.Ordinal),
                    "the question must come before the result on the stream");
            }
            finally
            {
                server.Dispose();
                McpNotify.Server = savedNotifyServer;
                McpElicitation.Server = savedElicitationServer;
            }
        }
    }
}
