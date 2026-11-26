// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Core
{
    /// <summary>MCP logging levels in RFC 5424 order, where a higher value is more severe.</summary>
    internal enum McpLogLevel
    {
        Debug = 0,
        Info = 1,
        Notice = 2,
        Warning = 3,
        Error = 4,
        Critical = 5,
        Alert = 6,
        Emergency = 7,
    }

    [NoAutoStaticsCleanup]
    internal static partial class McpLogLevels
    {
        internal static readonly string[] WireNames =
            { "debug", "info", "notice", "warning", "error", "critical", "alert", "emergency" };

        public static bool TryParse(string wire, out McpLogLevel level)
        {
            for (var i = 0; i < WireNames.Length; i++)
            {
                if (WireNames[i].Equals(wire, StringComparison.OrdinalIgnoreCase))
                {
                    level = (McpLogLevel)i;
                    return true;
                }
            }
            level = default;
            return false;
        }

        public static string ToWire(McpLogLevel level) => WireNames[(int)level];

        /// <summary>Decide whether a message meets the session's level. A session that never set one gets everything.</summary>
        public static bool ShouldSend(McpLogLevel? min, McpLogLevel message)
            => !min.HasValue || message >= min.Value;
    }
}
