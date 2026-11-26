// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Maxymum.Mcp.Core;
using Maxymum.Mcp.Core.JsonRpc;
using Maxymum.Mcp.Core.Server;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    // The base port sits well clear of the default 3100, so a running dev server does not collide.
    [TestFixture]
    [AutoStaticsCleanup]
    public partial class HttpTransportTests
    {
        private const int BasePort = 51800;
        private const string TestPathSegment = "test-id";
        private const string TestPath = "/mcp/" + TestPathSegment;
        private static HttpClient s_client = MakeClient();
        private HttpTransport _transport;

        private static HttpClient MakeClient()
        {
            var handler = new HttpClientHandler { UseProxy = false };
            return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        }

        [TearDown]
        public void TearDown()
        {
            _transport?.Dispose();
            _transport = null;
        }

        private static int PickFreePort(int start)
        {
            // The first free port from start keeps BoundPort assertions stable.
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

        private static HttpTransport StartTransport(int port, string[] allowedOrigins = null,
            string authToken = null, TaskCompletionSource<bool> block = null,
            int? sseUpgradeAfterMs = null, int? sseKeepAliveMs = null,
            Action<JsonRpcRouter> configure = null, SessionManager sessionManager = null)
        {
            var router = new JsonRpcRouter();
            // Echo handler, so requests work without initialize.
            router.RegisterRequest("echo", (id, @params) =>
                Task.FromResult(JsonRpcResponse.Success(id, @params ?? new Newtonsoft.Json.Linq.JObject())));
            // "slow" waits until the caller releases it, like a tool waiting on an approval.
            if (block != null)
                router.RegisterRequest("slow", async (id, @params) =>
                {
                    await block.Task;
                    return JsonRpcResponse.Success(id, new Newtonsoft.Json.Linq.JObject());
                });
            configure?.Invoke(router);
            var processor = new JsonRpcProcessor(router, logRequests: false);
            var sessions = sessionManager ?? new SessionManager();
            var origin = new OriginValidator(allowedOrigins);
            var transport = new HttpTransport(port, TestPathSegment, processor, sessions, origin,
                allowRemoteAccess: false, tokenValidator: new TokenValidator(!string.IsNullOrEmpty(authToken), authToken));
            // Set before Start, since a request can arrive as soon as the listener is up.
            if (sseUpgradeAfterMs.HasValue) transport.SseUpgradeAfterMs = sseUpgradeAfterMs.Value;
            if (sseKeepAliveMs.HasValue) transport.SseKeepAliveMs = sseKeepAliveMs.Value;
            transport.Start();
            return transport;
        }

        [Test]
        public void Start_BindsToConfiguredPort_AndIsRunning()
        {
            var port = PickFreePort(BasePort);
            _transport = StartTransport(port);

            Assert.IsTrue(_transport.IsRunning);
            Assert.AreEqual(port, _transport.BoundPort);
        }

        [Test]
        public void Start_PortInUse_FallsBackToNextFreePort()
        {
            var port = PickFreePort(BasePort + 10);
            _transport = StartTransport(port);

            using var second = StartTransport(port);

            Assert.IsTrue(second.IsRunning);
            Assert.AreEqual(port + 1, second.BoundPort,
                "Second transport should bind to configured port + 1");
        }

        /// <summary>
        /// Tell whether a bind failure may advance the port scan.
        /// On Mono a listener leaked from an earlier domain shows as a SocketException, which must advance.
        /// </summary>
        private static bool IsPortUnavailable(Exception ex)
        {
            var m = typeof(HttpTransport).GetMethod("IsPortUnavailable",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.IsNotNull(m, "IsPortUnavailable should exist — renamed?");
            return (bool)m.Invoke(null, new object[] { ex });
        }

        [Test]
        public void AnAddressInUseSocketErrorAdvancesTheScan()
        {
            Assert.IsTrue(IsPortUnavailable(new SocketException((int)SocketError.AddressAlreadyInUse)));
            Assert.IsTrue(IsPortUnavailable(new HttpListenerException(183 /* ERROR_ALREADY_EXISTS */)));
        }

        [Test]
        public void AWrappedAddressInUseIsStillRecognised()
        {
            // Mono sometimes wraps the socket error in another exception.
            var wrapped = new InvalidOperationException("bind failed",
                new SocketException((int)SocketError.AddressAlreadyInUse));
            Assert.IsTrue(IsPortUnavailable(wrapped));
        }

        [Test]
        public void AGenuineFaultDoesNotAdvanceTheScan()
        {
            // Scanning more ports for an unrelated fault only delays the error report.
            Assert.IsFalse(IsPortUnavailable(new ArgumentException("malformed prefix")));
            Assert.IsFalse(IsPortUnavailable(new SocketException((int)SocketError.NetworkDown)));
        }

        // Start runs on the main thread after every reload, so a busy port costs about 200ms. The 1.5s bound leaves slack.
        [Test]
        public void Start_PortInUse_FallsBackQuickly()
        {
            var port = PickFreePort(BasePort + 60);
            _transport = StartTransport(port);

            var sw = System.Diagnostics.Stopwatch.StartNew();
            using var second = StartTransport(port);
            sw.Stop();

            Assert.AreEqual(port + 1, second.BoundPort, "fallback must still work");
            Assert.Less(sw.ElapsedMilliseconds, 1500,
                $"Start took {sw.ElapsedMilliseconds}ms on a busy port. Start must not block on a busy port.");
        }

        // Accept failure backoff. Testing the loop needs a wedged HttpListener, so the policy is pinned. Without a backoff a repeating fault spins the CPU.

        [Test]
        public void AcceptBackoff_IsZeroWhileHealthy()
        {
            Assert.AreEqual(0, HttpTransport.AcceptBackoffMs(0));
            Assert.AreEqual(0, HttpTransport.AcceptBackoffMs(-1));
        }

        [Test]
        public void AcceptBackoff_DoublesThenClamps()
        {
            Assert.AreEqual(100, HttpTransport.AcceptBackoffMs(1));
            Assert.AreEqual(200, HttpTransport.AcceptBackoffMs(2));
            Assert.AreEqual(400, HttpTransport.AcceptBackoffMs(3));
            Assert.AreEqual(5000, HttpTransport.AcceptBackoffMs(9), "must clamp at the ceiling");
        }

        // Reaching the threshold must take long enough that a short burst cannot.
        [Test]
        public void AcceptBackoff_TotalWaitBeforeGivingUp_IsTensOfSeconds()
        {
            var total = 0;
            for (var i = 1; i < 10; i++) total += HttpTransport.AcceptBackoffMs(i);

            Assert.Greater(total, 15000,
                "ten consecutive failures must span >15s, or a brief burst could stop the server");
        }

        // A negative delay throws out of Task.Delay and faults the listen loop.
        [Test]
        public void AcceptBackoff_NeverNegative_EvenForAbsurdCounts()
        {
            foreach (var n in new[] { 31, 32, 33, 64, 1000, int.MaxValue })
                Assert.GreaterOrEqual(HttpTransport.AcceptBackoffMs(n), 0, $"n={n}");
        }

        // Dispose. Callers dispose on beforeAssemblyReload, on quit and on ProcessExit, so a second call is normal. The finalizer cannot be tested here.

        [Test]
        public void Dispose_IsIdempotent()
        {
            var transport = StartTransport(PickFreePort(BasePort + 30));

            transport.Dispose();
            Assert.DoesNotThrow(() => transport.Dispose(), "a second Dispose must be a no-op");
            Assert.IsFalse(transport.IsRunning);
        }

        // A port left bound pushes the next transport to port+1, which breaks every external client's config.
        [Test]
        public void Dispose_ReleasesThePort_SoTheSamePortBindsAgain()
        {
            var port = PickFreePort(BasePort + 50);

            var first = StartTransport(port);
            Assert.AreEqual(port, first.BoundPort);
            first.Dispose();

            _transport = StartTransport(port);

            Assert.AreEqual(port, _transport.BoundPort,
                "a disposed transport must free its port; drifting to port+1 means it did not");
        }

        [Test]
        public async Task GetUnknownPath_Returns404()
        {
            var port = PickFreePort(BasePort + 30);
            _transport = StartTransport(port);

            using var resp = await s_client.GetAsync($"http://127.0.0.1:{port}/not-mcp");

            Assert.AreEqual(HttpStatusCode.NotFound, resp.StatusCode);
        }

        [Test]
        public async Task GetMcpWithoutSseAccept_ReturnsJsonStatus()
        {
            var port = PickFreePort(BasePort + 40);
            _transport = StartTransport(port);

            using var resp = await s_client.GetAsync($"http://127.0.0.1:{port}{TestPath}");
            var body = await resp.Content.ReadAsStringAsync();

            Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
            Assert.AreEqual("application/json", resp.Content.Headers.ContentType?.MediaType);
            StringAssert.Contains("\"status\":\"running\"", body);
            StringAssert.Contains("\"endpoint\":", body);
        }

        [Test]
        public async Task GetMcpSse_WithUnknownSession_Returns404()
        {
            var port = PickFreePort(BasePort + 50);
            _transport = StartTransport(port);

            using var req = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}{TestPath}");
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            req.Headers.TryAddWithoutValidation("Mcp-Session-Id", "does-not-exist");

            using var resp = await s_client.SendAsync(req);

            Assert.AreEqual(HttpStatusCode.NotFound, resp.StatusCode);
        }

        [Test]
        public async Task PostMcpEmptyBody_Returns400()
        {
            var port = PickFreePort(BasePort + 60);
            _transport = StartTransport(port);

            using var content = new StringContent("", Encoding.UTF8, "application/json");
            using var resp = await s_client.PostAsync($"http://127.0.0.1:{port}{TestPath}", content);

            Assert.AreEqual(HttpStatusCode.BadRequest, resp.StatusCode);
        }

        [Test]
        public async Task PostMcpWithEchoRequest_Returns200WithEcho()
        {
            var port = PickFreePort(BasePort + 70);
            _transport = StartTransport(port);

            var rpc = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"echo\",\"params\":{\"text\":\"hi\"}}";
            using var content = new StringContent(rpc, Encoding.UTF8, "application/json");
            using var resp = await s_client.PostAsync($"http://127.0.0.1:{port}{TestPath}", content);
            var body = await resp.Content.ReadAsStringAsync();

            Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
            StringAssert.Contains("\"result\"", body);
            StringAssert.Contains("\"text\":\"hi\"", body);
        }

        [Test]
        public async Task PostMcpFromDisallowedOrigin_Returns403()
        {
            var port = PickFreePort(BasePort + 80);
            // By default only loopback and allowed origins pass.
            _transport = StartTransport(port);

            var rpc = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"echo\"}";
            using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}{TestPath}")
            {
                Content = new StringContent(rpc, Encoding.UTF8, "application/json")
            };
            req.Headers.TryAddWithoutValidation("Origin", "https://evil.example.com");

            using var resp = await s_client.SendAsync(req);

            Assert.AreEqual(HttpStatusCode.Forbidden, resp.StatusCode);
        }

        [Test]
        public async Task OptionsRequest_Returns204_WithCorsHeaders()
        {
            var port = PickFreePort(BasePort + 90);
            _transport = StartTransport(port);

            using var req = new HttpRequestMessage(HttpMethod.Options, $"http://127.0.0.1:{port}{TestPath}");
            req.Headers.TryAddWithoutValidation("Origin", "http://localhost:9999");

            using var resp = await s_client.SendAsync(req);

            Assert.AreEqual(HttpStatusCode.NoContent, resp.StatusCode);
            // CORS headers are set whenever Origin is present.
            Assert.IsTrue(resp.Headers.Contains("Access-Control-Allow-Origin"));
        }

        [Test]
        public async Task UnsupportedMethod_Returns405()
        {
            var port = PickFreePort(BasePort + 100);
            _transport = StartTransport(port);

            using var req = new HttpRequestMessage(new HttpMethod("PUT"), $"http://127.0.0.1:{port}{TestPath}")
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            };

            using var resp = await s_client.SendAsync(req);

            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, resp.StatusCode);
        }

        // Bearer token auth

        const string TestToken = "feedfacefeedfacefeedfacefeedfacefeedfacefeedfacefeedfacefeedface";

        [Test]
        public async Task TokenEnabled_PostWithoutAuthorization_Returns401()
        {
            var port = PickFreePort(BasePort + 200);
            _transport = StartTransport(port, authToken: TestToken);

            var rpc = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"echo\"}";
            using var content = new StringContent(rpc, Encoding.UTF8, "application/json");
            using var resp = await s_client.PostAsync($"http://127.0.0.1:{port}{TestPath}", content);

            Assert.AreEqual(HttpStatusCode.Unauthorized, resp.StatusCode);
            Assert.IsTrue(resp.Headers.Contains("WWW-Authenticate"));
        }

        [Test]
        public async Task TokenEnabled_PostWithWrongToken_Returns401()
        {
            var port = PickFreePort(BasePort + 210);
            _transport = StartTransport(port, authToken: TestToken);

            var rpc = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"echo\"}";
            using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}{TestPath}")
            {
                Content = new StringContent(rpc, Encoding.UTF8, "application/json")
            };
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer wrong-token");

            using var resp = await s_client.SendAsync(req);

            Assert.AreEqual(HttpStatusCode.Unauthorized, resp.StatusCode);
        }

        [Test]
        public async Task TokenEnabled_PostWithCorrectToken_Returns200()
        {
            var port = PickFreePort(BasePort + 220);
            _transport = StartTransport(port, authToken: TestToken);

            var rpc = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"echo\",\"params\":{\"text\":\"hi\"}}";
            using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}{TestPath}")
            {
                Content = new StringContent(rpc, Encoding.UTF8, "application/json")
            };
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + TestToken);

            using var resp = await s_client.SendAsync(req);
            var body = await resp.Content.ReadAsStringAsync();

            Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
            StringAssert.Contains("\"text\":\"hi\"", body);
        }

        [Test]
        public async Task TokenEnabled_OptionsPreflightWithoutToken_Returns204()
        {
            // CORS preflights cannot carry Authorization, so they pass the gate.
            var port = PickFreePort(BasePort + 230);
            _transport = StartTransport(port, authToken: TestToken);

            using var req = new HttpRequestMessage(HttpMethod.Options, $"http://127.0.0.1:{port}{TestPath}");
            req.Headers.TryAddWithoutValidation("Origin", "http://localhost:9999");

            using var resp = await s_client.SendAsync(req);

            Assert.AreEqual(HttpStatusCode.NoContent, resp.StatusCode);
        }

        [Test]
        public async Task NotFoundResponse_DoesNotEchoSecretPathSegment()
        {
            var port = PickFreePort(BasePort + 240);
            _transport = StartTransport(port);

            using var resp = await s_client.GetAsync($"http://127.0.0.1:{port}/not-mcp");
            var body = await resp.Content.ReadAsStringAsync();

            Assert.AreEqual(HttpStatusCode.NotFound, resp.StatusCode);
            StringAssert.DoesNotContain(TestPathSegment, body,
                "404 body must not leak the project-scoped path segment");
        }

        // Bounded body read

        [Test]
        public async Task ReadBodyBoundedAsync_ReturnsBody_WhenUnderCap()
        {
            const string text = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"echo\"}";
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes(text));

            var result = await HttpTransport.ReadBodyBoundedAsync(ms, maxChars: 4096, Encoding.UTF8);

            Assert.AreEqual(text, result);
        }

        [Test]
        public async Task ReadBodyBoundedAsync_ReturnsNull_WhenOverCap_WithoutDrainingWholeStream()
        {
            // The stream counts its own bytes because StreamReader disposes it.
            const int cap = 1000;
            var src = new CountingReadStream(totalBytes: cap * 50, unit: (byte)'x');

            var result = await HttpTransport.ReadBodyBoundedAsync(src, maxChars: cap, Encoding.UTF8);

            Assert.IsNull(result);
            Assert.Less(src.BytesRead, cap * 10,
                "reader consumed far more than the cap before bailing — the bound isn't limiting memory.");
        }

        // Shutdown during a call. A reload cancels the call in flight, which is routine and logs nothing.

        /// <summary>
        /// Drive a request still in flight when the transport is disposed.
        /// Below sseUpgradeAfterMs the cancel lands during the upgrade delay. Above it the keep alive writer is cancelled.
        /// </summary>
        private static async Task<string> ErrorsWhileCancellingInFlight(
            int msBeforeShutdown, int sseUpgradeAfterMs, int sseKeepAliveMs)
        {
            var logged = new StringBuilder();
            var priorError = McpLogger.Error;
            McpLogger.Error = m => logged.Append(m).Append('\n');
            var block = new TaskCompletionSource<bool>();
            var transport = StartTransport(PickFreePort(BasePort + 150), block: block,
                sseUpgradeAfterMs: sseUpgradeAfterMs, sseKeepAliveMs: sseKeepAliveMs);
            // Its own client, since the shared one times out before this request ends by shutdown.
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
            {
                Timeout = TimeSpan.FromSeconds(60),
            };
            try
            {
                var url = $"http://127.0.0.1:{transport.BoundPort}{TestPath}";
                var message = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(
                        "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"slow\",\"params\":{}}",
                        Encoding.UTF8, "application/json"),
                };
                // Accept SSE, or the transport never upgrades and the SSE path isn't exercised.
                message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

                // Dispose mid request, as a domain reload does.
                var inFlight = client.SendAsync(message);
                await Task.Delay(msBeforeShutdown);
                transport.Dispose();

                try { await inFlight; } catch { /* the client seeing a dead socket is expected */ }
                // Let the server's continuation run its catch block.
                await Task.Delay(300);
                return logged.ToString();
            }
            finally
            {
                McpLogger.Error = priorError;
                block.TrySetResult(true);
                try { transport.Dispose(); } catch { }
            }
        }

        [Test]
        public async Task Shutdown_BeforeSseUpgrade_LogsNoError()
        {
            // Cancelled during the upgrade delay.
            var errors = await ErrorsWhileCancellingInFlight(
                msBeforeShutdown: 150, sseUpgradeAfterMs: 1_000, sseKeepAliveMs: 200);
            Assert.IsEmpty(errors, "shutdown during a plain in-flight call logged: " + errors);
        }

        [Test]
        public async Task Shutdown_DuringSseKeepAlives_LogsNoError()
        {
            // Past the upgrade threshold the keep alive writer is cancelled instead.
            var errors = await ErrorsWhileCancellingInFlight(
                msBeforeShutdown: 600, sseUpgradeAfterMs: 200, sseKeepAliveMs: 100);
            Assert.IsEmpty(errors, "shutdown during SSE keep-alives logged: " + errors);
        }

        // Generates `unit` bytes up to totalBytes, then EOF. Tracks bytes handed out in a field
        // that survives the StreamReader disposing this stream.
        private sealed class CountingReadStream : Stream
        {
            private readonly byte _unit;
            private readonly long _total;
            private long _produced;

            public CountingReadStream(long totalBytes, byte unit) { _total = totalBytes; _unit = unit; }
            public long BytesRead => _produced;

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_produced >= _total) return 0;
                int n = 0;
                while (n < count && _produced < _total) { buffer[offset + n] = _unit; n++; _produced++; }
                return n;
            }

            public override System.Threading.Tasks.Task<int> ReadAsync(byte[] buffer, int offset, int count, System.Threading.CancellationToken ct)
                => System.Threading.Tasks.Task.FromResult(Read(buffer, offset, count));

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => _produced; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
