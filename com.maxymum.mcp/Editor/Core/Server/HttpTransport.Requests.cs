// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp.Core.Handlers;
using Maxymum.Mcp.Core.JsonRpc;
using Newtonsoft.Json.Linq;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Core.Server
{
    /// <summary>
    /// Serves one POST, session GET stream or DELETE request, and reads the body up to a cap.
    /// A slow POST becomes SSE with keepalives on the POST response itself, because the client's idle
    /// timeout watches that socket. A client that drops mid response is normal traffic, not an error.
    /// </summary>
    [NoAutoStaticsCleanup]
    internal sealed partial class HttpTransport : IDisposable
    {
        private async Task HandleRequestAsync(HttpListenerContext context, CancellationToken ct)
        {
            var request = context.Request;
            var response = context.Response;

            try
            {
                var path = request.Url.AbsolutePath.TrimEnd('/');
                var origin = request.Headers["Origin"];

                McpLogger.Log($"[Maxymum MCP] {request.HttpMethod} {path} | Origin: {origin ?? "(none)"} | Session: {request.Headers["Mcp-Session-Id"] ?? "(none)"}");

                if (!path.Equals(_expectedPath, StringComparison.OrdinalIgnoreCase))
                {
                    // The path segment is a secret, so the body must not echo it.
                    response.StatusCode = 404;
                    WriteStringResponse(response, "Not found.");
                    return;
                }

                var remoteIsLoopback = request.RemoteEndPoint != null
                    && IPAddress.IsLoopback(request.RemoteEndPoint.Address);
                if (!_originValidator.IsAllowed(origin, remoteIsLoopback))
                {
                    McpLogger.Warn($"[Maxymum MCP] Rejected request from origin: {origin ?? "(none)"} (remote: {request.RemoteEndPoint})");
                    response.StatusCode = 403;
                    WriteStringResponse(response, "Forbidden: origin not allowed");
                    return;
                }

                // CORS preflights cannot carry Authorization, so OPTIONS skips the token check. Never log the token.
                if (request.HttpMethod != "OPTIONS" && !_tokenValidator.IsAuthorized(request.Headers["Authorization"]))
                {
                    McpLogger.Warn($"[Maxymum MCP] Rejected request (missing/invalid bearer token) from {request.RemoteEndPoint}");
                    response.StatusCode = 401;
                    response.Headers.Set("WWW-Authenticate", "Bearer");
                    WriteStringResponse(response, "Unauthorized");
                    return;
                }

                if (origin != null)
                {
                    response.Headers.Set("Access-Control-Allow-Origin", origin);
                    response.Headers.Set("Access-Control-Allow-Methods", "GET, POST, DELETE, OPTIONS");
                    response.Headers.Set("Access-Control-Allow-Headers", "Content-Type, Mcp-Session-Id, Accept, Last-Event-ID, Authorization");
                    response.Headers.Set("Access-Control-Expose-Headers", "Mcp-Session-Id");
                }

                switch (request.HttpMethod)
                {
                    case "OPTIONS":
                        response.StatusCode = 204;
                        response.Close();
                        break;
                    case "POST":
                        await HandlePostAsync(request, response, ct);
                        break;
                    case "GET":
                        await HandleGetAsync(request, response, ct);
                        break;
                    case "DELETE":
                        HandleDelete(request, response);
                        break;
                    default:
                        response.StatusCode = 405;
                        response.Headers.Set("Allow", "GET, POST, DELETE, OPTIONS");
                        WriteStringResponse(response, $"Method {request.HttpMethod} not allowed. Use POST to send JSON-RPC messages.");
                        break;
                }
            }
            catch (Exception ex) when (IsClientDisconnect(ex))
            {
                // A client that hangs up mid reply is normal, so log it quietly and send nothing.
                McpLogger.Log($"[Maxymum MCP] Client disconnected before the response was written: {ex.GetType().Name}");
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    McpLogger.Error($"[Maxymum MCP] An MCP request failed unexpectedly. {ex}");
                    try
                    {
                        response.StatusCode = 500;
                        WriteStringResponse(response, $"Internal server error: {ex.Message}");
                    }
                    catch (Exception writeEx)
                    {
                        McpLogger.Warn($"[Maxymum MCP] Could not send an error back to the client: {writeEx.Message}");
                    }
                }
            }
        }

        /// <summary>
        /// Check whether an exception means the client hung up rather than a server fault.
        /// Matches on type, because the OS localises the message. Inner exceptions are walked because async plumbing wraps the write.
        /// </summary>
        internal static bool IsClientDisconnect(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
            {
                if (e is System.Net.Sockets.SocketException) return true;
                if (e is HttpListenerException) return true;
                // The response stream closed under us.
                if (e is ObjectDisposedException) return true;
                // Mono can report a closed connection as a bare IOException. Its subclasses are real disk faults.
                if (e is IOException && e.GetType() == typeof(IOException)) return true;
            }
            return false;
        }

        /// <summary>Check whether the body or any batch item is an initialize request, which needs no session.</summary>
        private static bool ContainsInitializeRequest(JToken parsed)
        {
            if (parsed == null) return false;

            if (parsed is JObject obj)
                return obj["method"]?.Value<string>() == "initialize";

            if (parsed is JArray arr)
            {
                foreach (var item in arr)
                {
                    if (item is JObject o && o["method"]?.Value<string>() == "initialize")
                        return true;
                }
            }
            return false;
        }

        private const int MaxBodySize = 4 * 1024 * 1024;

        private async Task HandlePostAsync(HttpListenerRequest request, HttpListenerResponse response, CancellationToken ct)
        {
            if (request.ContentLength64 > MaxBodySize)
            {
                response.StatusCode = 413;
                WriteStringResponse(response, $"Request body too large (max {MaxBodySize / 1024 / 1024} MB)");
                return;
            }

            string body;
            try
            {
                // A chunked body has no length header, so the read itself stops at the cap.
                body = await ReadBodyBoundedAsync(request.InputStream, MaxBodySize, Encoding.UTF8);
                if (body == null)
                {
                    response.StatusCode = 413;
                    WriteStringResponse(response, $"Request body too large (max {MaxBodySize / 1024 / 1024} MB)");
                    return;
                }
            }
            catch (Exception ex)
            {
                McpLogger.Error($"[Maxymum MCP] Could not read a client's request. {ex}");
                response.StatusCode = 400;
                WriteStringResponse(response, "Failed to read request body");
                return;
            }

            if (string.IsNullOrWhiteSpace(body))
            {
                McpLogger.Warn("[Maxymum MCP] A client sent an empty request; ignored.");
                response.StatusCode = 400;
                WriteStringResponse(response, "Empty body. Send a JSON-RPC message.");
                return;
            }

            McpLogger.Log($"[Maxymum MCP] POST body: {body}");

            var sessionId = request.Headers["Mcp-Session-Id"];

            // Parsed here only to spot an initialize, which needs no session. The processor parses it again.
            JToken parsedBody = null;
            try { parsedBody = JToken.Parse(body); }
            catch { /* let the processor produce a proper JSON-RPC parse error */ }

            var hasInitialize = ContainsInitializeRequest(parsedBody);

            if (!hasInitialize && sessionId != null)
            {
                if (_sessionManager.GetSession(sessionId) == null)
                {
                    McpLogger.Warn($"[Maxymum MCP] A client used a session this server does not know ({sessionId}); it needs to reconnect.");
                    response.StatusCode = 404;
                    WriteStringResponse(response, "Session not found. Please re-initialize.");
                    return;
                }
            }

            if (sessionId != null)
            {
                McpContext.SetSessionId(sessionId);
                var session = _sessionManager.GetSession(sessionId);
                if (session != null)
                    McpContext.SetClientInfo(session.ClientName, session.ClientVersion);
            }

            // Cancelled when the client leaves, so a queued call never runs. Set before ProcessAsync so it flows in.
            // Never disposed, since processing can outlive this method and the source holds no timer.
            var connectionClosed = new CancellationTokenSource();
            McpContext.SetConnectionClosed(connectionClosed.Token);

            // A POST that accepts SSE gets its own messages, such as an approval question, on that stream.
            var acceptsSse = (request.Headers["Accept"] ?? "").Contains("text/event-stream");
            var requestStream = acceptsSse ? new RequestStream(sessionId) : null;
            McpContext.SetRequestStream(requestStream);

            ProcessResult result;
            var streamed = false;
            try
            {
                var processing = _processor.ProcessAsync(body);

                // Claude Code drops a request idle for about 60 seconds, so a slow call, or one with a message
                // to send, switches to an SSE reply with keepalives.
                if (requestStream != null)
                {
                    // ConfigureAwait(false) lets the upgrade happen while a tool blocks the main thread.
                    // Keepalives do not reset Claude Code's tool idle timeout. Only responses and progress do.
                    var messageQueued = requestStream.WaitForMessageAsync(ct);
                    var firstWait = await Task.WhenAny(processing, Task.Delay(SseUpgradeAfterMs, ct), messageQueued)
                        .ConfigureAwait(false);
                    if (firstWait != (Task)processing)
                    {
                        streamed = true;
                        await StreamResultAsSseAsync(response, processing, requestStream, messageQueued, ct);
                    }
                }

                result = await processing;
            }
            catch (OperationCanceledException)
            {
                // A reload, shutdown or departed client cancels the request, so close quietly.
                connectionClosed.Cancel();
                if (streamed) { try { response.Close(); } catch { } return; }
                try
                {
                    response.StatusCode = 499; // client closed request (nginx convention)
                    response.Close();
                }
                catch { }
                return;
            }
            catch (Exception ex) when (IsClientGone(ex))
            {
                // The client hung up, so no result can reach it. Close quietly.
                connectionClosed.Cancel();
                if (streamed) { try { response.Close(); } catch { } return; }
                try
                {
                    response.StatusCode = 499;
                    response.Close();
                }
                catch { }
                return;
            }
            catch (Exception ex)
            {
                McpLogger.Error($"[Maxymum MCP] Processing an MCP request failed. {ex}");
                if (streamed)
                {
                    try { response.Close(); } catch { }
                    return;
                }
                response.StatusCode = 500;
                WriteStringResponse(response, "Processing error");
                return;
            }
            finally
            {
                requestStream?.Complete();
                McpContext.SetSessionId(null);
                McpContext.SetClientInfo(null, null);
                McpContext.SetRequestStream(null);
            }

            if (streamed) return; // envelope already delivered on the SSE stream

            var newSessionId = result.NewSessionId;
            if (newSessionId != null)
            {
                McpLogger.Log($"[Maxymum MCP] Returning Mcp-Session-Id header: {newSessionId}");
                response.Headers.Set("Mcp-Session-Id", newSessionId);

                var newSession = _sessionManager.GetSession(newSessionId);
                if (newSession != null && string.IsNullOrEmpty(newSession.ClientName))
                {
                    var userAgent = request.Headers["User-Agent"];
                    if (!string.IsNullOrEmpty(userAgent))
                    {
                        newSession.ClientName = userAgent;
                        McpLogger.Log($"[Maxymum MCP] Client identified via User-Agent: {userAgent}");
                    }
                }
            }

            if (result.IsNotification)
            {
                response.StatusCode = 202;
                response.Close();
                return;
            }

            McpLogger.Log($"[Maxymum MCP] POST response: {result.ResponseJson}");

            response.StatusCode = 200;
            response.ContentType = "application/json";
            var responseBody = Encoding.UTF8.GetBytes(result.ResponseJson);
            response.ContentLength64 = responseBody.Length;
            await response.OutputStream.WriteAsync(responseBody, 0, responseBody.Length, ct);
            response.Close();
        }

        // The keepalive interval stays well under Claude Code's 60 second idle abort. The upgrade delay keeps fast calls on plain JSON.
        internal const int DefaultSseUpgradeAfterMs = 5_000;
        internal const int DefaultSseKeepAliveMs = 15_000;

        /// <summary>Settable so tests can cross the threshold without waiting.</summary>
        internal int SseUpgradeAfterMs { get; set; } = DefaultSseUpgradeAfterMs;

        /// <inheritdoc cref="SseUpgradeAfterMs"/>
        internal int SseKeepAliveMs { get; set; } = DefaultSseKeepAliveMs;

        /// <summary>Hook that describes a stalled main thread, set by the Unity layer because Editor/Core stays free of Unity.</summary>
        internal static Func<string> StallDescriber;

        /// <summary>Send keepalives until the result is ready, then send the JSON-RPC envelope as one SSE event.</summary>
        private async Task StreamResultAsSseAsync(HttpListenerResponse response, Task<ProcessResult> processing,
            RequestStream requestStream, Task messageQueued, CancellationToken ct)
        {
            response.StatusCode = 200;
            response.ContentType = "text/event-stream";
            response.Headers.Set("Cache-Control", "no-cache");
            response.Headers.Set("Connection", "keep-alive");
            response.SendChunked = true; // length is unknown until the tool returns

            var stream = response.OutputStream;

            // Every await here uses ConfigureAwait(false), so keepalives keep flowing while a tool holds the main thread.
            async Task WriteAsync(string text)
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                await stream.WriteAsync(bytes, 0, bytes.Length, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }

            async Task WriteQueuedMessagesAsync()
            {
                while (requestStream.TryDequeue(out var json))
                    await WriteAsync($"data: {json}\n\n").ConfigureAwait(false);
            }

            await WriteAsync(": mcp keep-alive stream open\n\n").ConfigureAwait(false);

            var stallReported = false;
            while (true)
            {
                var finished = await Task.WhenAny(processing, Task.Delay(SseKeepAliveMs, ct), messageQueued)
                    .ConfigureAwait(false);
                if (finished == messageQueued)
                {
                    await WriteQueuedMessagesAsync().ConfigureAwait(false);
                    messageQueued = requestStream.WaitForMessageAsync(ct);
                    continue;
                }
                if (finished == (Task)processing) break;
                // An SSE comment keeps the connection from idling out and never reaches the JSON-RPC layer.
                await WriteAsync(": keep-alive\n\n").ConfigureAwait(false);

                // A call that keeps needing keepalives may be stuck behind a frozen editor. Log that once, never to the stream.
                if (!stallReported)
                {
                    var stall = StallDescriber?.Invoke();
                    if (stall != null)
                    {
                        McpLogger.Warn("[Maxymum MCP] " + stall);
                        stallReported = true;
                    }
                }
            }

            ProcessResult result;
            try
            {
                result = await processing.ConfigureAwait(false);
            }
            catch
            {
                throw;
            }

            requestStream.Complete();
            await WriteQueuedMessagesAsync().ConfigureAwait(false);
            if (!result.IsNotification && !string.IsNullOrEmpty(result.ResponseJson))
                await WriteAsync($"data: {result.ResponseJson}\n\n").ConfigureAwait(false);

            try { response.Close(); } catch { }
        }

        private async Task HandleGetAsync(HttpListenerRequest request, HttpListenerResponse response, CancellationToken ct)
        {
            var accept = request.Headers["Accept"] ?? "";

            if (!accept.Contains("text/event-stream"))
            {
                // Only loopback callers see the endpoint URL, which holds the secret path segment.
                var callerIsLoopback = request.RemoteEndPoint != null
                    && IPAddress.IsLoopback(request.RemoteEndPoint.Address);
                object status = callerIsLoopback
                    ? new
                    {
                        status = "running",
                        endpoint = $"http://127.0.0.1:{BoundPort}{_expectedPath}",
                        transport = $"Streamable HTTP (MCP {InitializeHandler.ProtocolVersion})",
                        sessions = 0,
                        note = $"Connect via: claude mcp add --transport http {Maxymum.Mcp.Core.Types.McpServerConfig.DefaultName} http://127.0.0.1:{BoundPort}{_expectedPath}"
                    }
                    : (object)new
                    {
                        status = "running",
                        transport = $"Streamable HTTP (MCP {InitializeHandler.ProtocolVersion})"
                    };
                var json = Newtonsoft.Json.JsonConvert.SerializeObject(status);
                response.StatusCode = 200;
                response.ContentType = "application/json";
                WriteStringResponse(response, json);
                return;
            }

            var sessionId = request.Headers["Mcp-Session-Id"];
            var session = _sessionManager.GetSession(sessionId);
            if (session == null)
            {
                McpLogger.Warn($"[Maxymum MCP] A client opened its event stream with a session this server does not know ({sessionId}); it needs to reconnect.");
                response.StatusCode = 404;
                WriteStringResponse(response, "Session not found");
                return;
            }

            McpLogger.Log($"[Maxymum MCP] SSE stream opened for session {sessionId}");

            response.StatusCode = 200;
            response.ContentType = "text/event-stream";
            response.Headers.Set("Cache-Control", "no-cache");
            response.Headers.Set("Connection", "keep-alive");
            var sseCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var sseConn = new SseConnection(response.OutputStream, sseCts);

            // HttpListener sends not even the status line until the first write, so write now or the stream looks hung.
            var opened = Encoding.UTF8.GetBytes(": stream open\n\n");
            await response.OutputStream.WriteAsync(opened, 0, opened.Length, ct);
            await response.OutputStream.FlushAsync(ct);

            session.AddConnection(sseConn);

            try
            {
                await Task.Delay(Timeout.Infinite, sseCts.Token);
            }
            catch (OperationCanceledException)
            {
                // Expected on shutdown or session close
            }
            finally
            {
                sseConn.IsOpen = false;
                McpLogger.Log($"[Maxymum MCP] SSE stream closed for session {sessionId}");
                try { response.Close(); } catch (Exception closeEx) { McpLogger.Warn($"[Maxymum MCP] Closing a client's event stream failed: {closeEx.Message}"); }
            }

        }

        private void HandleDelete(HttpListenerRequest request, HttpListenerResponse response)
        {
            var sessionId = request.Headers["Mcp-Session-Id"];
            if (string.IsNullOrEmpty(sessionId) || _sessionManager.GetSession(sessionId) == null)
            {
                response.StatusCode = 404;
                WriteStringResponse(response, "Session not found");
                return;
            }

            _sessionManager.RemoveSession(sessionId);
            McpLogger.Log($"[Maxymum MCP] Session deleted: {sessionId}");
            response.StatusCode = 200;
            response.Close();
        }

        /// <summary>Check whether an exception, at any depth, means the client is gone.</summary>
        internal static bool IsClientGone(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
            {
                if (e is System.IO.IOException) return true;
                if (e is System.Net.Sockets.SocketException) return true;
                if (e is HttpListenerException) return true;
                if (e is ObjectDisposedException) return true;   // response closed under us
                if (e is OperationCanceledException) return true;
            }
            return false;
        }

        /// <summary>Read a request body, stopping once it passes the character cap.</summary>
        internal static async Task<string> ReadBodyBoundedAsync(Stream input, int maxChars, Encoding encoding)
        {
            using var reader = new StreamReader(input, encoding);
            var sb = new StringBuilder();
            var buffer = new char[8192];
            int read;
            while ((read = await reader.ReadAsync(buffer, 0, buffer.Length)) > 0)
            {
                sb.Append(buffer, 0, read);
                if (sb.Length > maxChars) return null; // Over the cap, so stop without draining the rest.
            }
            return sb.ToString();
        }

        private static void WriteStringResponse(HttpListenerResponse response, string text)
        {
            try
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                response.ContentLength64 = bytes.Length;
                response.OutputStream.Write(bytes, 0, bytes.Length);
                response.Close();
            }
            catch (Exception ex)
            {
                McpLogger.Warn($"[Maxymum MCP] Could not send a response to the client: {ex.Message}");
            }
        }
    }
}
