// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

namespace Maxymum.Mcp.Editor.Unity.Settings
{
    /// <summary>
    /// Logging switches, stored in <c>ProjectSettings/MaxymumMcpSettings.asset</c>. See
    /// <see cref="McpSettingsStore"/> for why they are project scoped.
    /// </summary>
    internal static class LoggingSettings
    {
        /// <summary>Turns on McpLogger.Log and Warn output. When off, only errors reach the console.</summary>
        public static bool Verbose => McpSettingsStore.Get().LoggingVerbose;

        /// <summary>Log every incoming request. Read when the server is built, so a change applies after a domain reload.</summary>
        public static bool LogRequests => McpSettingsStore.Get().LoggingLogRequests;
    }
}
