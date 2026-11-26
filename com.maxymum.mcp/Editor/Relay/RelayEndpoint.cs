// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Maxymum.Mcp.Relay
{
    /// <summary>What the editor's MCP server is doing, as far as the relay can tell.</summary>
    internal enum UnityAvailability
    {
        /// <summary>The server says it is listening. A connection can still be refused for a moment.</summary>
        Running,
        /// <summary>The editor is reloading its scripts. The server comes back on its own.</summary>
        Reloading,
        /// <summary>The editor is open but its MCP server is not running, because it is switched off or failed to bind.</summary>
        Stopped,
        /// <summary>No editor has this project open. There is no endpoint file, or the editor that wrote it is gone.</summary>
        NotRunning,
        /// <summary>The editor writes a newer endpoint format than this relay reads. The client must start the current relay.</summary>
        NewerEditor,
    }

    /// <summary>
    /// The file through which the editor tells the relay where its server is, <c>Temp/MaxymumMcp/endpoint.json</c>.
    /// The relay reads it whenever it has to connect, so it follows a port that moved between reloads. The file
    /// sits under <c>Temp/</c> because Unity empties that folder when it closes. A file left by a crash names a
    /// process that no longer exists, which <see cref="Classify"/> checks.
    /// </summary>
    internal sealed class RelayEndpoint
    {
        public const int FormatVersion = 1;

        public const string StateRunning = "running";
        public const string StateReloading = "reloading";
        public const string StateStopped = "stopped";

        public int Version;
        public string State;
        public int Port;
        public string Path;
        public int Pid;
        public bool Auth;
        public string Reason;

        public string Url => "http://127.0.0.1:" + Port.ToString(CultureInfo.InvariantCulture) + Path;

        public static string FilePath(string projectRoot) =>
            System.IO.Path.Combine(projectRoot, "Temp", "MaxymumMcp", "endpoint.json");

        public static string AuthTokenPath(string projectRoot) =>
            System.IO.Path.Combine(projectRoot, "Library", "McpAuthToken");

        /// <summary>Build the path of the file that keeps the editor's last initialize result.</summary>
        public static string InitializeCachePath(string projectRoot) =>
            System.IO.Path.Combine(projectRoot, "Library", "MaxymumMcp", "relay", "initialize.json");

        public string Serialize()
        {
            var o = new Dictionary<string, object>
            {
                ["version"] = FormatVersion,
                ["state"] = State,
                ["port"] = Port,
                ["path"] = Path,
                ["pid"] = Pid,
                ["auth"] = Auth,
            };
            if (!string.IsNullOrEmpty(Reason)) o["reason"] = Reason;
            return RelayJson.Serialize(o);
        }

        public static RelayEndpoint Parse(string json)
        {
            if (!RelayJson.TryParse(json, out var parsed)) return null;
            var o = RelayJson.AsObject(parsed);
            if (o == null) return null;
            var e = new RelayEndpoint
            {
                Version = ReadInt(o, "version"),
                State = RelayJson.GetString(o, "state"),
                Path = RelayJson.GetString(o, "path"),
                Reason = RelayJson.GetString(o, "reason"),
                Port = ReadInt(o, "port"),
                Pid = ReadInt(o, "pid"),
                Auth = RelayJson.Get(o, "auth") is bool b && b,
            };
            return e.State == null ? null : e;
        }

        private static int ReadInt(Dictionary<string, object> o, string key)
        {
            var n = RelayJson.Get(o, key) as JsonNumber;
            return n != null && int.TryParse(n.Raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;
        }

        /// <summary>
        /// Read the file and classify it. A file that cannot be read right now counts as reloading, because the
        /// editor replaces it in one step and the next read sees a whole file.
        /// </summary>
        public static UnityAvailability Read(string projectRoot, Func<int, bool> processAlive, out RelayEndpoint endpoint)
        {
            endpoint = null;
            string text;
            var path = FilePath(projectRoot);
            try
            {
                if (!File.Exists(path)) return UnityAvailability.NotRunning;
                text = File.ReadAllText(path);
            }
            catch (IOException) { return UnityAvailability.Reloading; }
            catch (UnauthorizedAccessException) { return UnityAvailability.Reloading; }

            endpoint = Parse(text);
            return Classify(endpoint, processAlive);
        }

        /// <summary>Classify a parsed endpoint. It is separate from the file read so a test can call it.</summary>
        public static UnityAvailability Classify(RelayEndpoint endpoint, Func<int, bool> processAlive)
        {
            if (endpoint == null) return UnityAvailability.Reloading;
            if (endpoint.Pid > 0 && processAlive != null && !processAlive(endpoint.Pid)) return UnityAvailability.NotRunning;
            if (endpoint.Version > FormatVersion) return UnityAvailability.NewerEditor;
            switch (endpoint.State)
            {
                case StateRunning:
                    return endpoint.Port > 0 && !string.IsNullOrEmpty(endpoint.Path)
                        ? UnityAvailability.Running
                        : UnityAvailability.Reloading;
                case StateReloading: return UnityAvailability.Reloading;
                case StateStopped: return UnityAvailability.Stopped;
                default: return UnityAvailability.Reloading;
            }
        }

        public static bool ProcessAlive(int pid)
        {
            try
            {
                using (var p = System.Diagnostics.Process.GetProcessById(pid))
                    return !p.HasExited;
            }
            catch (ArgumentException) { return false; }   // no such process
            catch (Exception) { return true; } // cannot tell, so do not declare the editor gone
        }
    }
}
