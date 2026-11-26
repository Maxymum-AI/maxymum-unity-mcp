// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using Maxymum.Mcp.Core;
using Maxymum.Mcp.Relay;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>
    /// Writes <c>Temp/MaxymumMcp/endpoint.json</c>, which says where the server is and what it is doing.
    /// <see cref="RelayEndpoint"/> holds the format. The file is written on a bind, a stop and the start of a
    /// domain reload, and removed when the editor quits.
    /// </summary>
    internal static class McpEndpointFile
    {
        internal static string FilePath => McpPaths.Temp("endpoint.json");

        internal static void Write(string state, int port, string path, bool auth, string reason = null)
        {
            try
            {
                var endpoint = new RelayEndpoint
                {
                    State = state,
                    Port = port,
                    Path = path ?? "",
                    Pid = System.Diagnostics.Process.GetCurrentProcess().Id,
                    Auth = auth,
                    Reason = reason,
                };
                // Written in one step, because the relay polls this file and must never read half of it.
                AtomicFile.Write(McpPaths.EnsureDirFor(FilePath), endpoint.Serialize());
            }
            catch (Exception ex)
            {
                McpLogger.Warn("[Maxymum MCP] Could not write the endpoint file for the client relay: " + ex.Message);
            }
        }

        internal static void Delete()
        {
            try { if (File.Exists(FilePath)) File.Delete(FilePath); }
            catch { /* the editor is going away; Unity empties Temp/ itself */ }
        }
    }
}
