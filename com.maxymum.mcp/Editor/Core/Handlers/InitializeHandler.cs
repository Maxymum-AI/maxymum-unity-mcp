// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp.Core.JsonRpc;
using Maxymum.Mcp.Core.Server;
using Newtonsoft.Json.Linq;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Core.Handlers
{
    // The request to session map is live through play mode changes, so automatic statics cleanup must not reset it.
    [NoAutoStaticsCleanup]
    internal sealed partial class InitializeHandler
    {
        /// <summary>Latest MCP protocol revision this server speaks, and the fallback for an unsupported request.</summary>
        public const string ProtocolVersion = "2025-06-18";

        /// <summary>Protocol revisions this server can negotiate, newest first.</summary>
        private static readonly string[] SupportedProtocolVersions = { "2025-06-18", "2025-03-26" };

        private readonly SessionManager _sessionManager;
        private readonly string _serverName;
        private readonly string _serverTitle;
        private readonly string _serverVersion;
        private readonly Action<string> _onSessionInitialized;

        private static readonly AsyncLocal<long> s_currentRequestId = new AsyncLocal<long>();
        private static readonly ConcurrentDictionary<long, string> s_sessionIdByRequest =
            new ConcurrentDictionary<long, string>();
        private static long s_nextRequestId;

        public InitializeHandler(SessionManager sessionManager, string serverName, Action<string> onSessionInitialized = null,
            string serverTitle = null, string serverVersion = null)
        {
            _sessionManager = sessionManager;
            _serverName = serverName;
            _serverTitle = serverTitle;
            _serverVersion = serverVersion;
            _onSessionInitialized = onSessionInitialized;
        }

        public void Register(JsonRpcRouter router)
        {
            router.RegisterRequest("initialize", HandleInitialize);
            router.RegisterNotification("notifications/initialized", HandleInitialized);
        }

        public static long BeginRequest()
        {
            var id = Interlocked.Increment(ref s_nextRequestId);
            s_currentRequestId.Value = id;
            return id;
        }

        public static string EndRequest(long requestId)
        {
            s_sessionIdByRequest.TryRemove(requestId, out var sessionId);
            return sessionId;
        }

        /// <summary>Drop the request to session map before a domain reload.</summary>
        public static void ClearAll()
        {
            s_sessionIdByRequest.Clear();
            s_nextRequestId = 0;
        }

        private Task<JsonRpcResponse> HandleInitialize(JToken id, JObject @params)
        {
            var session = _sessionManager.CreateSession();

            // Accept snake case too.
            var clientInfo = (@params?["clientInfo"] ?? @params?["client_info"]) as JObject;
            if (clientInfo != null)
            {
                session.ClientName = clientInfo["name"]?.Value<string>();
                session.ClientVersion = clientInfo["version"]?.Value<string>();
            }

            session.ClientDeclaredElicitation = (@params?["capabilities"] as JObject)?["elicitation"] != null;

            var requestedVersion = @params?["protocolVersion"]?.Value<string>();
            var negotiatedVersion = NegotiateProtocolVersion(requestedVersion);

            var reqId = s_currentRequestId.Value;
            if (reqId != 0)
            {
                s_sessionIdByRequest[reqId] = session.Id;
            }

            McpLogger.Log($"[Maxymum MCP] Session created: {session.Id} (client: {session.ClientName ?? "unknown"} {session.ClientVersion ?? ""})");

            try { _onSessionInitialized?.Invoke(session.Id); }
            catch (Exception ex) { McpLogger.Warn($"[Maxymum MCP] Something listening for new MCP sessions failed: {ex.Message}"); }

            var result = new JObject
            {
                ["protocolVersion"] = negotiatedVersion,
                ["capabilities"] = new JObject
                {
                    ["tools"] = new JObject { ["listChanged"] = true },
                    // Context providers are resources. Subscribe and resource templates are unsupported.
                    ["resources"] = new JObject { ["listChanged"] = false },
                    // The installed skills, as prompts (PromptsHandler).
                    ["prompts"] = new JObject { ["listChanged"] = false },
                    // Sends notifications/message and honors logging/setLevel. Elicitation is the client's to declare.
                    ["logging"] = new JObject()
                },
                ["serverInfo"] = new JObject
                {
                    ["name"] = _serverName,
                    ["version"] = _serverVersion ?? "unknown"
                }
            };
            // A client on protocol 2025-03-26 has no title field and shows the name instead.
            if (!string.IsNullOrEmpty(_serverTitle)) result["serverInfo"]["title"] = _serverTitle;

            result["instructions"] = ServerInstructions.Text;

            return Task.FromResult(JsonRpcResponse.Success(id, result));
        }

        /// <summary>Pick the requested protocol version when this server supports it.</summary>
        private static string NegotiateProtocolVersion(string requestedVersion)
        {
            if (!string.IsNullOrEmpty(requestedVersion))
            {
                foreach (var supported in SupportedProtocolVersions)
                {
                    if (supported == requestedVersion) return requestedVersion;
                }
            }
            return ProtocolVersion;
        }

        private Task HandleInitialized(JObject @params)
        {
            McpLogger.Log("[Maxymum MCP] Client initialization complete");
            return Task.CompletedTask;
        }
    }
}
