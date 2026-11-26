// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using Maxymum.Mcp.Core.JsonRpc;
using Maxymum.Mcp.Core.Server;
using Newtonsoft.Json.Linq;

namespace Maxymum.Mcp.Core.Handlers
{
    /// <summary>Stores the minimum log level a session asks for with logging/setLevel. A session that never asks gets every message.</summary>
    internal sealed class LoggingHandler
    {
        private readonly SessionManager _sessionManager;

        public LoggingHandler(SessionManager sessionManager)
        {
            _sessionManager = sessionManager;
        }

        public void Register(JsonRpcRouter router)
        {
            router.RegisterRequest("logging/setLevel", HandleSetLevel);
        }

        private Task<JsonRpcResponse> HandleSetLevel(JToken id, JObject @params)
        {
            var levelString = @params?["level"]?.Value<string>();
            if (levelString == null || !McpLogLevels.TryParse(levelString, out var level))
            {
                return Task.FromResult(JsonRpcResponse.Failure(id, JsonRpcError.InvalidParams,
                    $"Invalid level '{levelString ?? "(missing)"}'. Valid levels: {string.Join("|", McpLogLevels.WireNames)}"));
            }

            var session = _sessionManager.GetSession(McpContext.SessionId);
            if (session == null)
            {
                return Task.FromResult(JsonRpcResponse.Failure(id, JsonRpcError.InvalidRequest,
                    "No session — send Mcp-Session-Id (initialize first)."));
            }

            session.MinLogLevel = level;
            McpLogger.Log($"[Maxymum MCP] Session {session.Id} log level set to '{McpLogLevels.ToWire(level)}'");
            return Task.FromResult(JsonRpcResponse.Success(id, new JObject()));
        }
    }
}
