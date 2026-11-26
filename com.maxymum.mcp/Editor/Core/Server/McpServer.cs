// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Maxymum.Mcp.Core.Handlers;
using Maxymum.Mcp.Core.JsonRpc;
using Maxymum.Mcp.Core.Registration;
using Maxymum.Mcp.Core.Serialization;
using Maxymum.Mcp.Core.Types;
using Newtonsoft.Json.Linq;
using McpNotifyClass = Maxymum.Mcp.McpNotify;
using McpElicitationClass = Maxymum.Mcp.McpElicitation;

namespace Maxymum.Mcp.Core.Server
{
    internal sealed class McpServer : IDisposable
    {
        private HttpTransport _transport;
        private SessionManager _sessionManager;
        private JsonRpcRouter _router;
        private JsonRpcProcessor _processor;
        private bool _disposed;

        /// <summary>The tool list and name map as one object, so a rebuild publishes both in one assignment.</summary>
        private sealed class ToolSet
        {
            public readonly List<CoreToolRegistration> Tools = new List<CoreToolRegistration>();
            public readonly Dictionary<string, CoreToolRegistration> ByName =
                new Dictionary<string, CoreToolRegistration>(StringComparer.Ordinal);
        }

        // Volatile because a rebuild publishes from the main thread and requests read from pool threads.
        private volatile ToolSet _live = new ToolSet();

        // Non-null only while a rebuild is open. Registrations go here instead of into the live
        // set, so the live one keeps serving the previous registry untouched until the swap.
        private ToolSet _rebuilding;

        private ToolSet Target => _rebuilding ?? _live;

        private readonly McpServerConfig _config;

        public IReadOnlyList<CoreToolRegistration> Tools => _live.Tools;
        public bool IsRunning => _transport?.IsRunning ?? false;

        /// <summary>The port the transport listens on, which differs from the configured one after a fallback.</summary>
        public int BoundPort => _transport?.BoundPort ?? 0;

        /// <summary>The full URL path the transport accepts requests on, e.g. <c>/mcp/abc123</c>.
        /// Null until the transport has been constructed (i.e. before the first <see cref="Start"/>).</summary>
        public string BoundPath => _transport?.Path;

        /// <summary>Fires with the new session id when a client completes initialize. It runs on a pool thread, not the main thread.</summary>
        public event Action<string> SessionInitialized;

        public McpServer(McpServerConfig config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
        }

        ~McpServer()
        {
            Dispose();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
            GC.SuppressFinalize(this);
        }

        public void RegisterTool(string name, string description, JObject inputSchema, Func<JObject, System.Threading.CancellationToken, Task<McpToolResult>> handler, bool requiresApproval = false, bool allowAlwaysAllow = true, Func<JObject, System.Threading.CancellationToken, Task<McpToolResult>> precheckHandler = null, bool undoable = false, JObject outputSchema = null, McpToolEffect effect = McpToolEffect.FromApproval)
        {
            var registration = new CoreToolRegistration(name, description, inputSchema, handler, requiresApproval, allowAlwaysAllow, precheckHandler, undoable);
            registration.OutputSchema = outputSchema;
            registration.Effect = effect;
            // Replace a duplicate in both the list and the map, so tools/list and FindTool agree.
            var target = Target;
            if (target.ByName.TryGetValue(name, out var existing))
            {
                McpLogger.Warn($"[Maxymum MCP] Tool '{name}' is already registered — replacing the prior registration.");
                target.Tools.Remove(existing);
            }
            target.Tools.Add(registration);
            target.ByName[name] = registration;
        }

        /// <summary>
        /// Start building a new tool registry beside the live one, published in one swap when the scope is disposed.
        /// Claude Code reads tools/list once at spawn, so a half built list loses tools for the whole session.
        /// Nested rebuilds are refused, because each would publish a registry missing the other's tools.
        /// </summary>
        public IDisposable BeginToolRebuild()
        {
            if (_rebuilding != null)
                throw new InvalidOperationException(
                    "A tool rebuild is already in progress — nesting them would publish a registry "
                    + "missing whichever set finished first.");
            _rebuilding = new ToolSet();
            return new ToolRebuildScope(this);
        }

        private sealed class ToolRebuildScope : IDisposable
        {
            private McpServer _server;
            public ToolRebuildScope(McpServer server) => _server = server;

            public void Dispose()
            {
                var server = _server;
                if (server == null) return;   // A using block and an explicit Dispose can both run.
                _server = null;
                var rebuilt = server._rebuilding;
                if (rebuilt == null) return;
                server._rebuilding = null;
                server._live = rebuilt;
            }
        }

        public CoreToolRegistration FindTool(string name)
        {
            _live.ByName.TryGetValue(name, out var tool);
            return tool;
        }

        public SessionState GetSession(string sessionId)
        {
            return _sessionManager?.GetSession(sessionId);
        }

        /// <summary>The session registry, which a domain reload captures and restores.</summary>
        internal SessionManager Sessions => _sessionManager;

        /// <summary>Start the listener, restoring the sessions a domain reload captured before it opens.</summary>
        public void Start(string restoreSessionsJson = null)
        {
            if (IsRunning)
            {
                McpLogger.Warn("[Maxymum MCP] Server is already running");
                return;
            }

            _sessionManager = new SessionManager();
            _router = new JsonRpcRouter();
            _processor = new JsonRpcProcessor(_router, _config.LogRequests);

            var originValidator = new OriginValidator(_config.AllowedOrigins);
            var tokenValidator = new TokenValidator(_config.AllowRemoteAccess, _config.AuthToken);
            _transport = new HttpTransport(_config.Port, _config.PathSegment, _processor, _sessionManager, originValidator, _config.AllowRemoteAccess, tokenValidator);

            var initHandler = new InitializeHandler(_sessionManager, _config.ServerName,
                onSessionInitialized: sessionId => SessionInitialized?.Invoke(sessionId),
                serverTitle: _config.ServerTitle, serverVersion: _config.ServerVersion);
            initHandler.Register(_router);
            PingHandler.Register(_router);
            CancelledNotificationHandler.Register(_router);
            new LoggingHandler(_sessionManager).Register(_router);
            new ToolsHandler(() => _live.Tools, FindTool).Register(_router);
            new ResourcesHandler().Register(_router);
            new PromptsHandler().Register(_router);

            McpNotifyClass.Server = this;
            McpElicitationClass.Server = this;

            if (!string.IsNullOrEmpty(restoreSessionsJson))
            {
                try
                {
                    var restored = SessionPersistence.Restore(_sessionManager, restoreSessionsJson);
                    if (restored > 0) McpLogger.Log($"[Maxymum MCP] Restored {restored} session(s) across domain reload");
                }
                catch (Exception ex)
                {
                    McpLogger.Warn($"[Maxymum MCP] Could not restore the sessions from before the reload, so clients will open new ones: {ex.Message}");
                }
            }

            _transport.Start();
        }

        public void Stop()
        {
            McpNotifyClass.Server = null;
            McpElicitationClass.Server = null;

            _sessionManager?.Clear();
            _transport?.Dispose();
            _transport = null;
            _sessionManager = null;
            _router = null;
            _processor = null;
        }

        internal async Task BroadcastSseAsync(string json)
        {
            if (_sessionManager == null) return;

            foreach (var session in _sessionManager.GetAllSessions())
            {
                await SendToSessionCoreAsync(session, json);
            }
        }

        /// <summary>Send a log notification to each session whose level lets it through. The unlocked level read can race setLevel, which is harmless for an advisory filter.</summary>
        internal async Task BroadcastLogAsync(string json, McpLogLevel level)
        {
            if (_sessionManager == null) return;

            foreach (var session in _sessionManager.GetAllSessions())
            {
                if (McpLogLevels.ShouldSend(session.MinLogLevel, level))
                    await SendToSessionCoreAsync(session, json);
            }
        }

        internal async Task SendSseToSessionAsync(string sessionId, string json)
        {
            var session = _sessionManager?.GetSession(sessionId);
            if (session == null) return;

            await SendToSessionCoreAsync(session, json);
        }

        private static async Task SendToSessionCoreAsync(SessionState session, string json)
        {
            foreach (var conn in session.GetOpenConnections())
            {
                try
                {
                    await conn.WriteEventAsync(json);
                }
                catch (Exception ex)
                {
                    conn.IsOpen = false;
                    McpLogger.Warn($"[Maxymum MCP] Sending to a client's event stream failed, so it was closed: {ex.Message}");
                }
            }
        }

        public async Task NotifyToolsChangedAsync()
        {
            try
            {
                var notification = McpJsonSerializer.Serialize(
                    JsonRpcNotification.Create("notifications/tools/list_changed"));

                await BroadcastSseAsync(notification);
            }
            catch (Exception ex)
            {
                McpLogger.Error($"[Maxymum MCP] Could not tell clients that the tool list changed: {ex.Message}");
            }
        }
    }
}
