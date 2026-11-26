// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Threading.Tasks;
using Maxymum.Mcp.Core;
using Maxymum.Mcp.Core.Server;

namespace Maxymum.Mcp
{
    /// <summary>
    /// Progress reporting for tools, which does nothing unless the client sent a progress token.
    /// Progress must stop once the response is sent, so a tool that returns at once and keeps working
    /// reports through a status tool instead.
    /// </summary>
    public static class McpProgress
    {
        /// <summary>True when the calling client supplied _meta.progressToken on this request.</summary>
        public static bool IsEnabled =>
            McpContext.ProgressToken != null && !string.IsNullOrEmpty(McpContext.SessionId);

        /// <summary>Report progress to the requesting session. Failures are logged, because progress must never fail a tool.</summary>
        public static async Task TryReportAsync(double progress, double? total = null, string message = null)
        {
            if (!IsEnabled) return;
            try
            {
                await McpNotify.ProgressAsync(McpContext.SessionId, McpContext.ProgressToken, progress, total, message);
            }
            catch (Exception ex)
            {
                McpLogger.Warn($"[Maxymum MCP] Could not send a progress update to the client: {ex.Message}");
            }
        }
    }
}
