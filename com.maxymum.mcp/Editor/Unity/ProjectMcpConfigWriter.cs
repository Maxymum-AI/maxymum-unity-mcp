// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Keeps the MCP client configs at the project root pointed at this editor's live server. A new
    /// client file goes in both WriteOrUpdate and Remove, or its URL goes stale. A file that fails to parse or
    /// holds comments is never rewritten.</summary>
    /// <remarks>The Claude Code and VS Code files hold a stdio entry that starts the relay once it is built.
    /// That entry names no port, so it stays while the server is down. Codex always gets the HTTP entry.</remarks>
    [NoAutoStaticsCleanup]
    internal static partial class ProjectMcpConfigWriter
    {
        /// <summary>Our server key in every client config. Client permission rules such as mcp__maxymum-unity__* depend on it.</summary>
        public const string ServerKey = Maxymum.Mcp.Core.Types.McpServerConfig.DefaultName;

        private const string FileName = ".mcp.json";

        /// <summary>Path of the VS Code workspace config, relative to the project root.</summary>
        internal const string VsCodeFileName = ".vscode/mcp.json";

        private const string ClaudeContainerKey = "mcpServers";
        private const string VsCodeContainerKey = "servers";

        /// <summary>Project root for tests. Null uses the open project's root.</summary>
        internal static string ProjectRootOverride { get; set; }

        /// <summary>Point our entry in every client config at the live endpoint, keeping other servers and keys.
        /// A token adds an Authorization header and null removes it.</summary>
        public static void WriteOrUpdate(int boundPort, string boundPath, string authToken = null)
        {
            var root = ResolveProjectRoot();
            if (root == null) return;
            WriteOrUpdateAt(Path.Combine(root, FileName), boundPort, boundPath, authToken);
            WriteOrUpdateJsonAt(Path.Combine(root, VsCodeFileName), VsCodeFileName, VsCodeContainerKey,
                boundPort, boundPath, authToken);
            WriteOrUpdateCodexAt(Path.Combine(root, CodexFileName), boundPort, boundPath, authToken);
        }

        /// <summary>Point the configs at the live endpoint, or remove our entries when the server is not running.
        /// A stale port may belong to another editor.</summary>
        public static void Sync(bool isRunning, int boundPort, string boundPath, string authToken = null)
        {
            var relay = CurrentRelay();
            if (relay != null)
            {
                WriteRelay(relay);
                var root = ResolveProjectRoot();
                if (root == null) return;
                if (isRunning) WriteOrUpdateCodexAt(Path.Combine(root, CodexFileName), boundPort, boundPath, authToken);
                else RemoveCodexAt(Path.Combine(root, CodexFileName));
                return;
            }
            if (isRunning) WriteOrUpdate(boundPort, boundPath, authToken);
            else Remove();
        }

        /// <summary>Relay launch for tests. Null uses the built relay and the setting.</summary>
        internal static RelayLaunch RelayOverride { get; set; }

        /// <summary>Force HTTP entries in tests even when a relay is built.</summary>
        internal static bool ForceDirectForTests { get; set; }

        /// <summary>Read the relay the configs point at. Null means HTTP entries.</summary>
        internal static RelayLaunch CurrentRelay()
        {
            if (ForceDirectForTests) return null;
            if (RelayOverride != null) return RelayOverride;
            if (Settings.McpServerSettings.instance.ClientsConnectDirectly) return null;
            return McpRelayBuilder.Launch;
        }

        /// <summary>Point the Claude Code and VS Code configs at the relay.</summary>
        public static void WriteRelay(RelayLaunch relay)
        {
            var root = ResolveProjectRoot();
            if (root == null) return;
            WriteRelayJsonAt(Path.Combine(root, FileName), FileName, ClaudeContainerKey, relay, root);
            WriteRelayJsonAt(Path.Combine(root, VsCodeFileName), VsCodeFileName, VsCodeContainerKey, relay, root);
        }

        /// <summary>Remove our entry from every client config, deleting a file and its folder when nothing else is left.</summary>
        public static void Remove()
        {
            var root = ResolveProjectRoot();
            if (root == null) return;
            RemoveAt(Path.Combine(root, FileName));
            RemoveJsonAt(Path.Combine(root, VsCodeFileName), VsCodeFileName, VsCodeContainerKey);
            RemoveCodexAt(Path.Combine(root, CodexFileName));
        }

        internal static void SyncAt(string path, bool isRunning, int boundPort, string boundPath, string authToken = null)
        {
            if (isRunning) WriteOrUpdateAt(path, boundPort, boundPath, authToken);
            else RemoveAt(path);
        }

        internal static void WriteOrUpdateAt(string path, int boundPort, string boundPath, string authToken = null)
            => WriteOrUpdateJsonAt(path, FileName, ClaudeContainerKey, boundPort, boundPath, authToken);

        internal static void RemoveAt(string path)
            => RemoveJsonAt(path, FileName, ClaudeContainerKey);

        /// <param name="displayName">File name shown in warnings.</param>
        /// <param name="containerKey">Top level key that holds the servers.</param>
        internal static void WriteOrUpdateJsonAt(string path, string displayName, string containerKey,
            int boundPort, string boundPath, string authToken = null)
        {
            if (boundPort <= 0 || string.IsNullOrEmpty(boundPath)) return;
            var endpointUrl = EndpointUrl(boundPort, boundPath);
            EditJsonEntryAt(path, displayName, containerKey, endpointUrl, entry =>
            {
                // Drop the stdio keys of an earlier relay entry, or the client reads both.
                entry.Remove("command");
                entry.Remove("args");
                if (entry["env"] is JObject env)
                {
                    env.Remove(RelayMonoPathVariable);
                    if (env.Count == 0) entry.Remove("env");
                }
                entry["type"] = "http";
                entry["url"] = endpointUrl;
                // This token shares Library's trust domain. Drop the header when auth is off, so none goes stale.
                if (!string.IsNullOrEmpty(authToken))
                    entry["headers"] = new JObject { ["Authorization"] = "Bearer " + authToken };
                else
                    entry.Remove("headers");
            });
        }

        internal const string RelayMonoPathVariable = "MONO_PATH";

        /// <summary>Write the stdio entry that starts the relay. It holds no port and no token, since the relay reads both.</summary>
        internal static void WriteRelayJsonAt(string path, string displayName, string containerKey,
            RelayLaunch relay, string projectRoot)
        {
            if (relay == null) return;
            var commandLine = relay.Command + " " + string.Join(" ", relay.Args(projectRoot));
            EditJsonEntryAt(path, displayName, containerKey, commandLine, entry =>
            {
                entry.Remove("url");
                entry.Remove("headers");
                entry["type"] = "stdio";
                entry["command"] = relay.Command;
                entry["args"] = new JArray(relay.Args(projectRoot));
                var env = entry["env"] as JObject ?? new JObject();
                env[RelayMonoPathVariable] = relay.MonoPath;
                entry["env"] = env;
            });
        }

        /// <param name="url">What the entry points at, named in the warnings that ask for a hand edit.</param>
        private static void EditJsonEntryAt(string path, string displayName, string containerKey, string url,
            Action<JObject> applyEntry)
        {
            try
            {
                if (!TryLoadRoot(path, displayName, url, out var root, out var hasComments))
                    return; // TryLoadRoot has already warned.

                // A commented file is never rewritten. Edit a copy to warn only when it does not match.
                var asFound = hasComments ? root.DeepClone() : null;

                var servers = root[containerKey] as JObject;
                if (servers == null)
                {
                    if (root[containerKey] != null)
                    {
                        Debug.LogWarning($"[Maxymum MCP] {displayName} has a non-object '{containerKey}'; leaving it untouched.");
                        return;
                    }
                    servers = new JObject();
                    root[containerKey] = servers;
                }

                var entry = servers[ServerKey] as JObject ?? new JObject();
                applyEntry(entry);
                servers[ServerKey] = entry;

                if (asFound != null)
                {
                    if (!JToken.DeepEquals(asFound, root))
                        Debug.LogWarning($"[Maxymum MCP] {displayName} contains comments; leaving it untouched so they are not lost. " +
                                         $"Point its '{ServerKey}' entry at {url} by hand.");
                    return;
                }

                WriteIfChanged(path, root.ToString(Formatting.Indented));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Maxymum MCP] Failed to write {displayName}: {ex.Message}");
            }
        }

        internal static void RemoveJsonAt(string path, string displayName, string containerKey)
        {
            try
            {
                if (!File.Exists(path)) return;
                if (!TryLoadRoot(path, displayName, url: null, out var root, out var hasComments)) return; // leave the user's file alone.

                var servers = root[containerKey] as JObject;
                if (servers == null || servers[ServerKey] == null)
                    return; // nothing of ours.

                // Warn only when there is an entry to remove. This runs on every domain reload while the server is off.
                if (hasComments)
                {
                    Debug.LogWarning($"[Maxymum MCP] {displayName} contains comments; leaving it untouched so they are not lost. " +
                                     $"Remove its '{ServerKey}' entry by hand.");
                    return;
                }

                servers.Remove(ServerKey);

                var onlyOurs = servers.Count == 0 && root.Properties().All(p => p.Name == containerKey);
                if (onlyOurs)
                {
                    DeleteFileAndEmptyFolder(path);
                    return;
                }

                AtomicWrite(path, root.ToString(Formatting.Indented));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Maxymum MCP] Failed to update {displayName} on cleanup: {ex.Message}");
            }
        }

        // Local clients use loopback even when remote access is on.
        private static string EndpointUrl(int boundPort, string boundPath) => $"http://127.0.0.1:{boundPort}{boundPath}";

        private static string ResolveProjectRoot()
        {
            var root = ProjectRootOverride ?? Path.GetDirectoryName(Application.dataPath);
            return string.IsNullOrEmpty(root) ? null : root;
        }

        /// <summary>Load a config's JSON root, treating a missing or blank file as empty. A file that does not parse
        /// to an object is warned about and never overwritten.</summary>
        private static bool TryLoadRoot(string path, string displayName, string url, out JObject root, out bool hasComments)
        {
            root = null;
            hasComments = false;
            if (!File.Exists(path))
            {
                root = new JObject();
                return true;
            }

            var raw = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(raw))
            {
                root = new JObject();
                return true;
            }

            // The warning names where the file breaks and the URL our entry must hold.
            JToken token;
            try { token = JToken.Parse(raw); }
            catch (Exception ex)
            {
                Debug.LogWarning(url != null
                    ? $"[Maxymum MCP] {displayName} is not valid JSON ({ex.Message}); leaving it untouched. " +
                      $"Fix it, or point its '{ServerKey}' entry at {url} by hand."
                    : $"[Maxymum MCP] {displayName} is not valid JSON ({ex.Message}); leaving it untouched. " +
                      $"Fix it, or remove its '{ServerKey}' entry by hand.");
                return false;
            }

            root = token as JObject;
            if (root == null)
            {
                Debug.LogWarning($"[Maxymum MCP] {displayName} top level is not a JSON object; leaving it untouched.");
                return false;
            }

            // JToken.Parse drops comments, so a rewrite deletes them. VS Code reads mcp.json as JSONC.
            hasComments = ContainsJsonComment(raw);
            return true;
        }

        private static bool ContainsJsonComment(string raw)
        {
            using (var reader = new JsonTextReader(new StringReader(raw)))
            {
                while (reader.Read())
                    if (reader.TokenType == JsonToken.Comment) return true;
            }
            return false;
        }

        /// <summary>Write the file only when its contents change, creating the parent folder if needed.</summary>
        private static void WriteIfChanged(string path, string contents)
        {
            if (File.Exists(path) && string.Equals(File.ReadAllText(path), contents, StringComparison.Ordinal))
                return;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            AtomicWrite(path, contents);
        }

        /// <summary>Delete the file, and its .vscode or .codex folder when that leaves it empty.</summary>
        private static void DeleteFileAndEmptyFolder(string path)
        {
            File.Delete(path);
            var dir = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            var name = Path.GetFileName(dir);
            if (name != ".vscode" && name != ".codex") return;
            if (!Directory.EnumerateFileSystemEntries(dir).Any())
                Directory.Delete(dir);
        }

        private static void AtomicWrite(string path, string json) => AtomicFile.Write(path, json);
    }
}
