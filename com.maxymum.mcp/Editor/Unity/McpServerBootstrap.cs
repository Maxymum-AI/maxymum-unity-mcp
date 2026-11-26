// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp.Core;
using Maxymum.Mcp.Core.Handlers;
using Maxymum.Mcp.Core.Registration;
using Maxymum.Mcp.Core.Server;
using Maxymum.Mcp.Core.Types;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Maxymum.Mcp.Editor.Unity.Settings;
using Maxymum.Mcp.Editor.Unity.Skills;
using UnityEditor;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Unity
{
    [InitializeOnLoad]
    [NoAutoStaticsCleanup]
    public static partial class McpServerBootstrap
    {
        private static McpServer s_server;
        private static List<DiscoveredTool> s_discovered = new List<DiscoveredTool>();

        // SessionState key for live MCP sessions. SessionState survives a domain reload, so
        // reconnecting clients keep their Mcp-Session-Id.
        private const string SessionPersistKey = "MaxymumMcp.PersistedSessions";

        internal static McpServer Server => s_server;

        // The bearer token of the running server, or null when remote access is off.
        private static string s_authToken;

        /// <summary>The version in this package's package.json. Read on the main thread.</summary>
        internal static string PackageVersion =>
            UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(McpServerBootstrap).Assembly)?.version ?? "unknown";

        /// <summary>The User-Agent sent with the package's own web requests.</summary>
        internal static string UserAgent => "MaxymumUnityMCP/" + PackageVersion;
        public static int ToolCount => s_server?.Tools?.Count ?? 0;

        /// <summary>Sorted groups of the tools this editor can run, enabled or not.</summary>
        public static IReadOnlyList<string> AllGroups => s_discovered
            .Where(t => t.IsAvailable)
            .Select(t => t.Group)
            .Distinct(System.StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g, System.StringComparer.OrdinalIgnoreCase)
            .ToList();

        /// <summary>Count of runnable tools per group, enabled or not.</summary>
        public static IReadOnlyDictionary<string, int> GroupCounts => s_discovered
            .Where(t => t.IsAvailable)
            .GroupBy(t => t.Group, System.StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), System.StringComparer.OrdinalIgnoreCase);

        /// <summary>Group that stays enabled whatever the settings say. It holds the meta tools.</summary>
        public static string AlwaysOnGroup => McpServerSettings.AlwaysOnGroup;

        /// <summary>Name of the checkpoint taken when a session starts.</summary>
        public static string AutoCheckpointName => McpServerSettings.AutoCheckpointName;

        public static bool AutoCheckpointEnabled => McpServerSettings.instance.AutoCheckpointOnSessionStart;

        /// <summary>Read the enabled group allow list. An empty list enables every group.</summary>
        public static string[] GetEnabledGroups() => McpServerSettings.instance.EnabledGroups;

        public static bool IsGroupEnabled(string group) => McpServerSettings.instance.IsGroupEnabled(group);

        /// <summary>Set the enabled groups and register the tools again. An empty list enables every group.</summary>
        public static void SetEnabledGroups(string[] groups)
        {
            McpServerSettings.instance.EnabledGroups = groups ?? new string[0];
            RefreshEnabledTools();
        }

        /// <summary>Raised with the new session id when a client finishes the MCP initialize handshake. It runs on
        /// the request thread, so marshal to the main thread before touching Unity APIs.</summary>
        public static event System.Action<string> SessionInitialized;

        /// <summary>True in an asset import worker. Workers run [InitializeOnLoad] too but must not bind the
        /// port the main editor owns.</summary>
        private static bool IsSubEditorProcess => AssetDatabase.IsAssetImportWorkerProcess();

        static McpServerBootstrap()
        {
            if (IsSubEditorProcess)
                return;

            McpLogger.Log = msg => { if (LoggingSettings.Verbose) Debug.Log(msg); };
            McpLogger.Warn = msg => { if (LoggingSettings.Verbose) Debug.LogWarning(msg); };
            McpLogger.Error = Debug.LogError;

            UnityJsonSchemaExtensions.RegisterUnityTypes();

            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeReload;
            AssemblyReloadEvents.afterAssemblyReload += OnAfterReload;
            McpRelayBuilder.Built += PublishServerState;
            EditorApplication.quitting += OnEditorQuitting;

            // ProcessExit covers shutdowns that skip quitting. OnEditorQuitting does its work only once.
            System.AppDomain.CurrentDomain.ProcessExit += (_, _) => OnEditorQuitting();
        }

        private static void OnBeforeReload()
        {
            // Save sessions before the server goes, so reconnecting clients keep their Mcp-Session-Id.
            try
            {
                var sessionsJson = SessionPersistence.Capture(s_server?.Sessions);
                if (!string.IsNullOrEmpty(sessionsJson))
                    UnityEditor.SessionState.SetString(SessionPersistKey, sessionsJson);
                else
                    UnityEditor.SessionState.EraseString(SessionPersistKey);
            }
            catch { }

            // Written before the listener closes, so the relay holds calls instead of reporting a stopped server.
            if (s_server != null && s_server.IsRunning)
                McpEndpointFile.Write(Maxymum.Mcp.Relay.RelayEndpoint.StateReloading, s_server.BoundPort, s_server.BoundPath,
                    auth: !string.IsNullOrEmpty(s_authToken));

            try
            {
                s_server?.Dispose();
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"[Maxymum MCP] Could not stop the MCP server cleanly before the reload: {ex.Message}");
            }
            s_server = null;

            // Fail pending client requests and cancel running tool calls before the domain unloads.
            try { ClientResponseRouter.ClearAll(); } catch { }
            try { CancellationRegistry.ClearAll(); } catch { }
            try { InitializeHandler.ClearAll(); } catch { }
        }

        private static void OnAfterReload()
        {
            try { s_server?.Dispose(); } catch { }
            s_server = null;

            JsonSchemaGenerator.ClearCache();

            s_discovered = new MethodRegistry().ScanAll();
            MigrateUndoableExceptions();

            var settings = McpServerSettings.instance;
            // Start restores the sessions saved in OnBeforeReload before the listener opens. A request
            // arriving first would get a 404 for its session.
            string sessionsJson = null;
            try { sessionsJson = UnityEditor.SessionState.GetString(SessionPersistKey, null); }
            catch { }
            try
            {
                BuildServerFromCurrentSettings(startIfAutoStart: settings.AutoStart, restoreSessionsJson: sessionsJson);
            }
            finally
            {
                try { UnityEditor.SessionState.EraseString(SessionPersistKey); } catch { }
            }

            // Install the default skills on first run or when their folder is gone, given a PackageSkillsRoot.
            var skillsRootMissing = !System.IO.Directory.Exists(SkillManager.SkillsRoot);
            if ((!settings.DefaultSkillsInstalled || skillsRootMissing)
                && SkillManager.PackageSkillsRoot != null)
            {
                try
                {
                    var count = SkillManager.InstallDefaultSkills();
                    settings.DefaultSkillsInstalled = true;
                    if (count > 0)
                        McpLogger.Log($"[Maxymum MCP] Installed {count} default skill(s)");
                }
                catch (System.Exception ex)
                {
                    McpLogger.Warn($"[Maxymum MCP] Could not install the default skills: {ex.Message}");
                }
            }
        }

        /// <summary>Register one discovered tool if this editor can run it and settings enable it.</summary>
        private static bool RegisterDiscoveredTool(McpServer server, DiscoveredTool d, McpServerSettings settings)
        {
            if (!d.IsAvailable) return false;
            if (!settings.IsToolEnabled(d.Name, d.Group)) return false;

            var handler = UnityToolRegistration.CreateHandler(d.Method);
            var precheck = d.PrecheckMethod != null
                ? UnityToolRegistration.CreateHandler(d.PrecheckMethod)
                : null;
            var schema = JsonSchemaGenerator.GenerateToolSchema(d.Method.GetParameters(), d.Name);
            server.RegisterTool(d.Name, d.Description, schema, handler, d.RequiresApproval, d.AllowAlwaysAllow, precheck, d.Undoable, d.OutputSchema, d.Effect);
            return true;
        }

        private static void BuildServerFromCurrentSettings(bool startIfAutoStart, string restoreSessionsJson = null)
        {
            try { s_server?.Dispose(); } catch (System.Exception ex) { McpLogger.Warn($"[Maxymum MCP] Could not stop the previous MCP server cleanly: {ex.Message}"); }
            s_server = null;

            var settings = McpServerSettings.instance;

            // Without a token, binding every interface would serve script_evaluate to the network.
            var authToken = settings.AllowRemoteAccess ? McpAuthToken.GetOrCreate() : null;
            var allowRemote = settings.AllowRemoteAccess;
            if (allowRemote && string.IsNullOrEmpty(authToken))
            {
                allowRemote = false;
                UnityEngine.Debug.LogError(
                    "[Maxymum MCP] Remote access is enabled but the auth token could not be read or "
                    + "created, so the server is binding to loopback only. Fix the Library/ folder "
                    + "permissions and reload the editor to re-enable remote access.");
            }

            var config = new McpServerConfig
            {
                Port = settings.Port,
                ServerTitle = settings.ServerTitle,
                ServerVersion = PackageVersion,
                LogRequests = LoggingSettings.LogRequests,
                AllowedOrigins = settings.AllowedOrigins,
                AllowRemoteAccess = allowRemote,
                // Null unless remote access is on. With a token, every request must carry it, loopback too.
                AuthToken = authToken,
                PathSegment = ProjectIdResolver.Resolve()
            };

            s_server = new McpServer(config);
            s_server.SessionInitialized += id => SessionInitialized?.Invoke(id);

            int registered = 0;
            foreach (var discovered in s_discovered)
            {
                if (RegisterDiscoveredTool(s_server, discovered, settings)) registered++;
            }
            McpLogger.Log($"[Maxymum MCP] Registered {registered}/{s_discovered.Count} tools ({s_discovered.Select(t => t.Group).Distinct().Count()} groups) — port {config.Port}");

            if (startIfAutoStart)
                s_server.Start(restoreSessionsJson);
            // Always logged, because the console is the only place the server reports its port.
            if (s_server.IsRunning)
                Debug.Log($"[Maxymum MCP] Server listening on port {s_server.BoundPort} with {registered} tools.");

            s_authToken = config.AuthToken;
            PublishServerState();
        }

        /// <summary>Write the endpoint file for the relay and the client configs for the server as it is now.</summary>
        private static void PublishServerState()
        {
            if (s_server == null) return;
            var running = s_server.IsRunning;
            McpEndpointFile.Write(
                running ? Maxymum.Mcp.Relay.RelayEndpoint.StateRunning : Maxymum.Mcp.Relay.RelayEndpoint.StateStopped,
                running ? s_server.BoundPort : 0, s_server.BoundPath, auth: !string.IsNullOrEmpty(s_authToken));
            // A direct entry is dropped when the server is down, since a stale port may belong to another Unity.
            ProjectMcpConfigWriter.Sync(running, s_server.BoundPort, s_server.BoundPath, s_authToken);
            McpRelayBuilder.EnsureBuilt();
        }

        // Move a stored opt out list onto per tool ticks, so the same undoable tools keep running
        // without approval.
        private static void MigrateUndoableExceptions() =>
            McpServerSettings.instance.MigrateUndoableExceptions(s_discovered
                .Where(t => t.RequiresApproval && t.AllowAlwaysAllow && t.Undoable)
                .Select(t => t.Name));

        /// <summary>Register the tools again from the current settings and notify clients.</summary>
        public static void RefreshEnabledTools()
        {
            if (s_server == null) return;

            var settings = McpServerSettings.instance;
            // BeginToolRebuild swaps in the new set at once, so a client never lists a partial set.
            using (s_server.BeginToolRebuild())
            {
                foreach (var discovered in s_discovered)
                {
                    RegisterDiscoveredTool(s_server, discovered, settings);
                }
            }

            _ = s_server.NotifyToolsChangedAsync();
        }

        private static void OnEditorQuitting()
        {
            // Runs from both quitting and ProcessExit. The exchange makes the second call do nothing.
            var server = System.Threading.Interlocked.Exchange(ref s_server, null);
            if (server == null) return;
            // Without the endpoint file the relay answers that Unity is not running.
            McpEndpointFile.Delete();
            // A relay entry stays so a client started later finds the editor. A direct entry goes.
            try { ProjectMcpConfigWriter.Sync(false, 0, null, null); }
            catch { /* The next launch writes the file again. */ }
            try { server.Dispose(); }
            catch (System.Exception ex) { try { Debug.LogWarning($"[Maxymum MCP] Could not stop the MCP server cleanly when quitting: {ex.Message}"); } catch { } }
        }
    }
}
