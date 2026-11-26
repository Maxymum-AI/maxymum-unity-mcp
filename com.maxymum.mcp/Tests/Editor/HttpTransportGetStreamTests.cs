// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp.Core.JsonRpc;
using Maxymum.Mcp.Core.Server;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks the session's GET stream, which carries every server notification and resets Claude Code's idle timer on progress.
    /// The server writes a comment at once, since HttpListener sends headers only on first write. A lock on each connection stops notifications interleaving.
    /// </summary>
    public partial class HttpTransportTests
    {
        private static (HttpTransport transport, SessionState session) StartWithSession(int port)
        {
            var router = new JsonRpcRouter();
            var sessions = new SessionManager();
            var session = sessions.CreateSession();
            var transport = new HttpTransport(port, TestPathSegment, new JsonRpcProcessor(router, logRequests: false),
                sessions, new OriginValidator(null), allowRemoteAccess: false, tokenValidator: new TokenValidator(false, null));
            transport.Start();
            return (transport, session);
        }

        private static async Task<Stream> OpenGetStream(HttpClient client, int port, string sessionId)
        {
            var get = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}{TestPath}");
            get.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            get.Headers.Add("Mcp-Session-Id", sessionId);
            var response = await client.SendAsync(get, HttpCompletionOption.ResponseHeadersRead);
            return await response.Content.ReadAsStreamAsync();
        }

        private static async Task<string> ReadUntil(Stream stream, Func<string, bool> done, int timeoutMs)
        {
            var sb = new StringBuilder();
            var buffer = new byte[4096];
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (!done(sb.ToString()))
            {
                var left = deadline - DateTime.UtcNow;
                if (left <= TimeSpan.Zero) break;
                var read = stream.ReadAsync(buffer, 0, buffer.Length);
                if (await Task.WhenAny(read, Task.Delay(left)) != read) break;
                if (read.Result == 0) break;
                sb.Append(Encoding.UTF8.GetString(buffer, 0, read.Result));
            }
            return sb.ToString();
        }

        [Test]
        public async Task TheGetStreamDeliversBytesAtOnceAndEventsIntact()
        {
            var (transport, session) = StartWithSession(PickFreePort(BasePort + 190));
            _transport = transport;
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(30) };

            var stream = await OpenGetStream(client, transport.BoundPort, session.Id);
            var opened = await ReadUntil(stream, s => s.Contains("\n\n"), 3000);
            StringAssert.Contains(": stream open", opened,
                "the GET stream delivered nothing — every notification sent on it is lost");

            // Write from many senders at once, as a log notification and a progress report can.
            for (var i = 0; i < 50 && session.GetOpenConnections().Count == 0; i++) await Task.Delay(20);
            var conn = session.GetOpenConnections().Single();
            const int n = 20;
            await Task.WhenAll(Enumerable.Range(1, n).Select(i => Task.Run(() =>
                conn.WriteEventAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/progress\",\"params\":{\"n\":" + i + "}}"))));

            var text = await ReadUntil(stream, s => s.Split(new[] { "\n\n" }, StringSplitOptions.None).Count(e => e.Contains("data: ")) >= n, 5000);
            var events = text.Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries).Where(e => e.Contains("data: ")).ToList();
            Assert.AreEqual(n, events.Count, "events were lost or run together on the wire:\n" + text);

            var ids = events.Select(e =>
            {
                var lines = e.Split('\n');
                Assert.AreEqual(2, lines.Length, "an event is not exactly one id line and one data line:\n" + e);
                StringAssert.StartsWith("id: ", lines[0], e);
                StringAssert.StartsWith("data: {", lines[1], e);
                return int.Parse(lines[0].Substring(4));
            }).ToList();
            CollectionAssert.AreEqual(Enumerable.Range(1, n).ToList(), ids, "event ids arrived out of order");
        }
    }
}
