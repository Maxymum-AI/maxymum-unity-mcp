// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using Maxymum.Mcp.Core;
using Maxymum.Mcp.Core.JsonRpc;
using Maxymum.Mcp.Core.Server;
using Maxymum.Mcp.Core.Serialization;
using Newtonsoft.Json.Linq;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp
{
    [NoAutoStaticsCleanup]
    public static partial class McpNotify
    {
        internal static Maxymum.Mcp.Core.Server.McpServer Server { get; set; }

        public static Task LogAsync(string level, string message, string logger = null)
        {
            var @params = new JObject
            {
                ["level"] = level,
                ["data"] = message
            };
            if (logger != null)
                @params["logger"] = logger;

            // An unknown level counts as Info, so it still reaches clients that asked for Info and above.
            if (!McpLogLevels.TryParse(level, out var parsedLevel))
                parsedLevel = McpLogLevel.Info;

            var server = Server;
            if (server == null) return Task.CompletedTask;

            var notification = JsonRpcNotification.Create("notifications/message", @params);
            var json = McpJsonSerializer.Serialize(notification);
            return server.BroadcastLogAsync(json, parsedLevel);
        }

        /// <summary>Send a progress notification to the session whose tools/call supplied the token. Tools call McpProgress.TryReportAsync instead.</summary>
        public static Task ProgressAsync(string sessionId, JToken progressToken, double progress, double? total = null, string message = null)
        {
            if (string.IsNullOrEmpty(sessionId) || progressToken == null) return Task.CompletedTask;

            var @params = new JObject
            {
                ["progressToken"] = progressToken,
                ["progress"] = progress
            };
            if (total.HasValue)
                @params["total"] = total.Value;
            if (message != null)
                @params["message"] = message;

            // Progress travels on its own request's response stream when there is one.
            var requestStream = McpContext.RequestStream;
            if (requestStream != null && string.Equals(requestStream.SessionId, sessionId, System.StringComparison.Ordinal)
                && requestStream.TryEnqueue(McpJsonSerializer.Serialize(JsonRpcNotification.Create("notifications/progress", @params))))
                return Task.CompletedTask;

            return SendToSessionAsync(sessionId, "notifications/progress", @params);
        }

        public static Task SendToSessionAsync(string sessionId, string method, JObject @params = null)
        {
            var server = Server;
            if (server == null) return Task.CompletedTask;

            var notification = JsonRpcNotification.Create(method, @params);
            var json = McpJsonSerializer.Serialize(notification);

            return server.SendSseToSessionAsync(sessionId, json);
        }
    }
}
