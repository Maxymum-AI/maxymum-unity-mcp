// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Maxymum.Mcp.Core.Server
{
    /// <summary>
    /// Saves and restores MCP sessions across a domain reload, so a reconnecting client keeps its session id.
    /// Event streams do not survive, so the client reopens its GET stream. Malformed input restores nothing.
    /// </summary>
    internal static class SessionPersistence
    {
        /// <summary>Serialize the manager's sessions to a compact JSON array.</summary>
        public static string Capture(SessionManager sessions)
        {
            if (sessions == null) return null;

            var arr = new JArray();
            foreach (var s in sessions.GetAllSessions())
            {
                var entry = new JObject
                {
                    ["id"] = s.Id,
                    ["clientName"] = s.ClientName,
                    ["clientVersion"] = s.ClientVersion,
                    ["createdAt"] = s.CreatedAt.ToString("o", CultureInfo.InvariantCulture)
                };
                // A reload must not silently un-mute a client that asked for error-only logs.
                if (s.MinLogLevel.HasValue)
                    entry["minLogLevel"] = McpLogLevels.ToWire(s.MinLogLevel.Value);
                if (s.ClientDeclaredElicitation)
                    entry["clientDeclaredElicitation"] = true;
                arr.Add(entry);
            }

            return arr.Count == 0 ? null : arr.ToString(Formatting.None);
        }

        /// <summary>Restore the sessions in <see cref="Capture"/> output and count them.</summary>
        public static int Restore(SessionManager sessions, string json)
        {
            if (sessions == null || string.IsNullOrEmpty(json)) return 0;

            JArray arr;
            try { arr = JArray.Parse(json); }
            catch { return 0; }

            var restored = 0;
            foreach (var token in arr)
            {
                if (!(token is JObject o)) continue;
                var id = o["id"]?.Value<string>();
                if (string.IsNullOrEmpty(id)) continue;

                var session = sessions.RestoreSession(
                    id,
                    o["clientName"]?.Value<string>(),
                    o["clientVersion"]?.Value<string>(),
                    ParseCreatedAt(o["createdAt"]?.Value<string>()));
                if (session != null)
                {
                    var wireLevel = o["minLogLevel"]?.Value<string>();
                    if (wireLevel != null && McpLogLevels.TryParse(wireLevel, out var level))
                        session.MinLogLevel = level;
                    session.ClientDeclaredElicitation = o["clientDeclaredElicitation"]?.Value<bool>() ?? false;
                }
                restored++;
            }
            return restored;
        }

        private static DateTime ParseCreatedAt(string value)
        {
            if (!string.IsNullOrEmpty(value)
                && DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
                return dt;
            return DateTime.UtcNow;
        }
    }
}
