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

namespace Maxymum.Mcp.Core.Server
{
    internal sealed partial class HttpTransport : IDisposable
    {
        // Ports tried upward from the configured one, so several Unity instances can run side by side.
        private const int MaxPortFallbackTries = 20;

        /// <summary>Ports this process has bound across domain reloads. Null in a plain unit test.</summary>
        internal static IMcpPortHistory PortHistory;

        /// <summary>
        /// Ports held by a live transport in this domain. A reload clears it, so a port in the session history
        /// but not here is an orphan. Locked because the main thread and a pool thread both write it.
        /// </summary>
        private static readonly System.Collections.Generic.HashSet<int> s_livePorts =
            new System.Collections.Generic.HashSet<int>();

        private static void NoteLive(int port) { lock (s_livePorts) s_livePorts.Add(port); }
        private static void NoteNotLive(int port) { lock (s_livePorts) s_livePorts.Remove(port); }
        private static bool IsLiveInThisDomain(int port) { lock (s_livePorts) return s_livePorts.Contains(port); }

        private HttpListener _listener;
        private CancellationTokenSource _cts;
        private Task _listenLoopTask;
        private readonly JsonRpcProcessor _processor;
        private readonly SessionManager _sessionManager;
        private readonly OriginValidator _originValidator;
        private readonly TokenValidator _tokenValidator;
        private readonly int _configuredPort;
        private readonly bool _allowRemoteAccess;
        private readonly string _expectedPath;
        private bool _disposed;

        public bool IsRunning { get; private set; }
        /// <summary>The port the listener bound, which differs from the configured one after a fallback.</summary>
        public int BoundPort { get; private set; }

        /// <summary>URL path the server accepts, unique to the project so two editors cannot shadow each other when ports shift.</summary>
        public string Path => _expectedPath;

        public HttpTransport(int port, string pathSegment, JsonRpcProcessor processor, SessionManager sessionManager, OriginValidator originValidator, bool allowRemoteAccess = false, TokenValidator tokenValidator = null)
        {
            if (string.IsNullOrWhiteSpace(pathSegment))
                throw new ArgumentException("pathSegment must be a non-empty URL-safe string.", nameof(pathSegment));
            _configuredPort = port;
            _expectedPath = "/mcp/" + pathSegment;
            _processor = processor;
            _sessionManager = sessionManager;
            _originValidator = originValidator;
            _tokenValidator = tokenValidator ?? new TokenValidator(false, null);
            _allowRemoteAccess = allowRemoteAccess;
        }

        public void Start()
        {
            if (IsRunning) return;

            _cts = new CancellationTokenSource();

            var host = _allowRemoteAccess ? "+" : "127.0.0.1";

            // Try each port once with no wait, since a sleep on the main thread freezes the editor.
            // Start stays synchronous because .mcp.json needs BoundPort at once.
            Exception lastBindError = null; // so the final message says why every port refused

            for (int offset = 0; offset < MaxPortFallbackTries; offset++)
            {
                var port = _configuredPort + offset;
                var prefix = $"http://{host}:{port}/";
                var listener = new HttpListener();
                listener.Prefixes.Add(prefix);
                try
                {
                    listener.Start();
                    _listener = listener;
                    BoundPort = port;
                    IsRunning = true;
                    // Record it before anything else can throw, or a held port escapes the orphan history.
                    try { PortHistory?.NoteBound(port); } catch { }
                    NoteLive(port);
                    if (offset > 0)
                        McpLogger.Log($"[Maxymum MCP] Configured port {_configuredPort} unavailable; using port {port} instead (fallback +{offset}).");
                    var bindMsg = _allowRemoteAccess
                        ? $"[Maxymum MCP] Server started on http://0.0.0.0:{port}{_expectedPath} (remote access enabled)"
                        : $"[Maxymum MCP] Server started on http://127.0.0.1:{port}{_expectedPath}";
                    McpLogger.Log(bindMsg);
                    if (_allowRemoteAccess)
                        McpLogger.Warn("[Maxymum MCP] Remote access is enabled — the server is reachable from other machines on the network.");
                    _listenLoopTask = ListenLoopAsync(_cts.Token);
                    _listenLoopTask.ContinueWith(t =>
                    {
                        if (t.IsFaulted)
                            McpLogger.Error($"[Maxymum MCP] The MCP server stopped accepting connections: {t.Exception?.GetBaseException().Message}");
                    }, TaskContinuationOptions.OnlyOnFaulted);
                    return;
                }
                catch (HttpListenerException hlex)
                {
                    lastBindError = hlex;

                    // A port this session bound that no live transport holds is an orphan from a reload.
                    bool oursAndOrphaned = false;
                    try
                    {
                        oursAndOrphaned = PortHistory?.WasBoundEarlierThisSession(port) == true
                                          && !IsLiveInThisDomain(port);
                    }
                    catch { }
                    if (oursAndOrphaned)
                        McpLogger.Error(
                            $"[Maxymum MCP] Port {port} is still held by an ORPHANED listener from this same " +
                            "editor session — a domain reload lost the reference before it could be " +
                            "closed. Nothing can release it but restarting Unity. It still ACCEPTS " +
                            "connections and never answers them, so any client pinned to that port " +
                            "will hang rather than fail; re-read .mcp.json for the port actually in use.");
                    // Never retry a port. Mono keys prefixes by string process wide, so closing a failed
                    // listener can drop the owner's registration and a retry would steal its port.
                    try { listener.Stop(); } catch { }
                    try { listener.Close(); } catch { }
                }
                catch (Exception ex) when (IsPortUnavailable(ex))
                {
                    // On Mono a taken port can also arrive as a SocketException, sometimes wrapped.
                    lastBindError = ex;
                    try { listener.Stop(); } catch { }
                    try { listener.Close(); } catch { }
                }
                catch (Exception ex)
                {
                    // Not a port problem, such as a bad host, so stop.
                    try { listener.Stop(); } catch { }
                    try { listener.Close(); } catch { }
                    IsRunning = false;
                    BoundPort = 0;
                    _listener = null;
                    McpLogger.Error($"[Maxymum MCP] Failed to start on port {port}: {ex.Message}. " +
                                   $"Set a different _port in ProjectSettings/McpServerSettings.asset, then reload the editor (restart Unity) to apply it.");
                    return;
                }
            }

            IsRunning = false;
            BoundPort = 0;
            _listener = null;
            McpLogger.Error(
                $"[Maxymum MCP] Failed to bind: ports {_configuredPort}..{_configuredPort + MaxPortFallbackTries - 1} all unavailable. " +
                $"Change _port in ProjectSettings/McpServerSettings.asset and reload the editor (restart Unity) to apply it, or close other MCP servers." +
                (lastBindError == null ? "" : $" Last error: {lastBindError.GetType().Name}: {lastBindError.Message}"));
        }

        /// <summary>
        /// Decide whether a bind failure means the port is taken, so the scan moves on.
        /// Mono reports this both directly and nested, so the chain is unwrapped.
        /// </summary>
        private static bool IsPortUnavailable(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
            {
                // Any HttpListenerException counts as port related, matching the dedicated catch in Start.
                if (e is HttpListenerException) return true;

                if (e is System.Net.Sockets.SocketException se)
                {
                    switch (se.SocketErrorCode)
                    {
                        case System.Net.Sockets.SocketError.AddressAlreadyInUse:
                        case System.Net.Sockets.SocketError.AccessDenied:
                        case System.Net.Sockets.SocketError.AddressNotAvailable:
                            return true;
                    }
                    // Any other socket error is a real fault, and more ports would only delay the report.
                    return false;
                }
            }
            return false;
        }

        /// <summary>
        /// Release the listener and let the listen loop drain.
        /// There is no finalizer, because a running transport is rooted by its pending accept and cannot be collected.
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            IsRunning = false;
            CleanupListener();
        }

        private void CleanupListener()
        {
            // Detach first, so the listen loop never sees half cleared fields.
            var cts = _cts;
            var listener = _listener;
            var loop = _listenLoopTask;
            _cts = null;
            _listener = null;
            _listenLoopTask = null;

            try { cts?.Cancel(); } catch { }
            // Stop and Close are synchronous, so the port is free when this returns.
            try { listener?.Stop(); } catch { }
            try { listener?.Close(); } catch { }
            if (listener != null)
            {
                try { PortHistory?.NoteReleased(BoundPort); } catch { }
                NoteNotLive(BoundPort);
            }
            IsRunning = false;

            // Never wait for the loop, which can deadlock the main thread. Closing the listener ends it.
            // Dispose the CTS after the loop, so an unwinding iteration never sees it disposed.
            if (loop != null) loop.ContinueWith(_ => { try { cts?.Dispose(); } catch { } });
            else { try { cts?.Dispose(); } catch { } }
        }

        /// <summary>Consecutive accept failures before the loop stops, about twenty seconds with the backoff.</summary>
        private const int MaxConsecutiveAcceptFailures = 10;

        /// <summary>Ceiling for the accept backoff. Long enough to stop a spin, short enough that
        /// recovery is not perceptible to someone waiting on a tool call.</summary>
        private const int MaxAcceptBackoffMs = 5000;

        /// <summary>Compute the wait after a run of accept failures, doubling up to MaxAcceptBackoffMs.</summary>
        internal static int AcceptBackoffMs(int consecutiveFailures)
        {
            if (consecutiveFailures <= 0) return 0;
            // Clamp the shift so a raised threshold cannot overflow into a negative delay.
            var shift = Math.Min(consecutiveFailures - 1, 20);
            return Math.Min(100 << shift, MaxAcceptBackoffMs);
        }

        private async Task ListenLoopAsync(CancellationToken ct)
        {
            // Failures since the last accepted request. The backoff stops a wedged listener spinning.
            var consecutiveFailures = 0;

            try
            {
            while (!ct.IsCancellationRequested && _listener?.IsListening == true)
            {
                var backoffMs = 0;

                try
                {
                    // ConfigureAwait(false) keeps the accept loop off the main thread, so a busy tool blocks no other request.
                    var context = await _listener.GetContextAsync().ConfigureAwait(false);
                    consecutiveFailures = 0;
                    _ = HandleRequestAsync(context, ct).ContinueWith(t =>
                    {
                        if (t.IsFaulted)
                            McpLogger.Error($"[Maxymum MCP] Handling an MCP request crashed: {t.Exception?.GetBaseException().Message}");
                    }, TaskContinuationOptions.OnlyOnFaulted);
                }
                catch (HttpListenerException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (ct.IsCancellationRequested) break;

                    consecutiveFailures++;

                    if (consecutiveFailures >= MaxConsecutiveAcceptFailures)
                    {
                        IsRunning = false;
                        McpLogger.Error(
                            $"[Maxymum MCP] Listen loop failed {consecutiveFailures} times in a row and has stopped. " +
                            $"Last error: {ex.GetType().Name}: {ex.Message}. " +
                            "The server restarts when the editor reloads its scripts, so restart Unity to bring it back.");
                        break;
                    }

                    // Log the first few in full, then go quiet so the console stays readable.
                    if (consecutiveFailures <= 3)
                        McpLogger.Error($"[Maxymum MCP] The MCP server could not accept a connection (attempt {consecutiveFailures}). {ex}");
                    else if (consecutiveFailures == 4)
                        McpLogger.Warn("[Maxymum MCP] The MCP server still cannot accept connections; further attempts are not logged until it recovers.");

                    backoffMs = AcceptBackoffMs(consecutiveFailures);
                }

                // Waits outside the catch so cancellation during the wait breaks the loop.
                if (backoffMs > 0)
                {
                    try { await Task.Delay(backoffMs, ct); }
                    catch (OperationCanceledException) { break; }
                }
            }
            }
            finally
            {
                // Any exit but teardown must release the listener, or it stays bound and never answers.
                // This runs on a pool thread, so it touches no Unity API and no PortHistory.
                ReleaseListenerAfterLoopExit();
            }
        }

        /// <summary>Close the listener after the accept loop stops on its own. Teardown has already detached it.</summary>
        private void ReleaseListenerAfterLoopExit()
        {
            var listener = _listener;
            if (listener == null) return;   // teardown already took it
            _listener = null;
            IsRunning = false;
            NoteNotLive(BoundPort);
            try { listener.Stop(); } catch { }
            try { listener.Close(); } catch { }
            McpLogger.Warn(
                $"[Maxymum MCP] The accept loop stopped, so port {BoundPort} has been released rather than " +
                "left bound and unanswering. The server is DOWN. It restarts when the editor " +
                "reloads its scripts, so restart Unity to bring it back.");
        }
    }
}
