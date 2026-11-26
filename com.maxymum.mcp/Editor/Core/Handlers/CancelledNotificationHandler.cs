// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using Maxymum.Mcp.Core.JsonRpc;
using Newtonsoft.Json.Linq;

namespace Maxymum.Mcp.Core.Handlers
{
    /// <summary>Handles notifications/cancelled by cancelling the matching in-flight request.</summary>
    internal static class CancelledNotificationHandler
    {
        public static void Register(JsonRpcRouter router)
        {
            router.RegisterNotification("notifications/cancelled", HandleCancelled);
        }

        private static Task HandleCancelled(JObject @params)
        {
            var requestId = @params?["requestId"]?.ToString();
            if (string.IsNullOrEmpty(requestId))
            {
                McpLogger.Warn("[Maxymum MCP] A client cancelled a request without saying which one; ignored.");
                return Task.CompletedTask;
            }

            var cancelled = CancellationRegistry.Cancel(requestId);
            if (!cancelled)
                McpLogger.Log($"[Maxymum MCP] notifications/cancelled for unknown requestId={requestId} (already completed?)");
            else
                McpLogger.Log($"[Maxymum MCP] Cancelled request {requestId}");

            return Task.CompletedTask;
        }
    }
}
