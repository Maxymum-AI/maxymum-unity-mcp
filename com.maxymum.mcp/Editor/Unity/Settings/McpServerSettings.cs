// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Unity.Settings
{
    [FilePath("ProjectSettings/McpServerSettings.asset", FilePathAttribute.Location.ProjectFolder)]
    internal sealed class McpServerSettings : ScriptableSingleton<McpServerSettings>
    {
        [SerializeField] private int _port = 3100;
        [SerializeField] private bool _autoStart = true;
        [SerializeField] private string _serverName = Maxymum.Mcp.Core.Types.McpServerConfig.DefaultTitle;
        [SerializeField] private string[] _allowedOrigins = new string[0];
        [SerializeField] private bool _allowRemoteAccess;
        // When set, the client configs point at the HTTP endpoint and skip the relay.
        [SerializeField] private bool _clientsConnectDirectly;
        // Zero turns off approval for client writes and any other value turns it on. An int because
        // a stored project may hold one of three levels.
        [SerializeField] private int _externalApprovalLevel = 1;
        // Seconds of quiet from one client after which its next approved write takes a checkpoint
        // first. MCP has no prompt boundary, so a gap stands in for one.
        [SerializeField] private int _externalCheckpointGapSeconds = 120;
        [SerializeField] private bool _defaultSkillsInstalled;

        /// <summary>Verify scripts at the end of a batch with dotnet build, which avoids a domain reload. Falls back to Unity's compile when the .NET SDK is missing.</summary>
        [SerializeField] private bool _useDotnetCompile = true;

        /// <summary>Project id used when productGUID is unavailable. Committed so the whole team resolves the same id.</summary>
        [SerializeField] private string _fallbackProjectId = "";

        /// <summary>Allowed tool groups. An empty list enables every group.</summary>
        [SerializeField] private string[] _enabledGroups = new string[0];

        /// <summary>Tools left unregistered even when their group is enabled.</summary>
        [SerializeField] private string[] _disabledTools = new string[0];

        /// <summary>Tools whose approval question is skipped. It applies only to tools that require approval and allow always allow.</summary>
        [SerializeField] private string[] _alwaysAllowedTools = new string[0];

        /// <summary>Run every tool that one Ctrl+Z reverts without asking. When off, only tools in _alwaysAllowedTools skip the question.</summary>
        [SerializeField] private bool _alwaysAllowUndoableTools = true;

        /// <summary>Legacy list of undoable tools that still ask. MigrateUndoableExceptions ticks every undoable tool it does not name, turns the option off and empties it.</summary>
        [SerializeField] private string[] _undoableApprovalExceptions = new string[0];

        /// <summary>Take a checkpoint named AutoCheckpointName when each MCP session starts.</summary>
        [SerializeField] private bool _autoCheckpointOnSessionStart = true;

        /// <summary>How many recent automatic checkpoints to keep in the checkpoint store before pruning.
        /// Tagged checkpoints (named ones) are never pruned.</summary>
        [SerializeField] private int _checkpointRetention = 50;
        // Megabytes. The default stops repeated reimports from filling tens of gigabytes. Zero disables the cap.
        [SerializeField] private int _checkpointMaxStoreMb = 4096;

        /// <summary>Automatic checkpoints older than this many days are dropped. 0 = no age limit.</summary>
        [SerializeField] private int _checkpointRetentionDays = 14;

        // Search endpoints
        // Endpoint URLs live in this asset so a project can change one that moves without a code change.

        public const string DefaultAssetStorePackagePageUrl = "https://assetstore.unity.com/packages/slug/";

        [SerializeField] private string _assetStorePackagePageUrl = DefaultAssetStorePackagePageUrl;
        [SerializeField] private string _githubAccessToken = "";

        [SerializeField] private List<FreeAssetSource> _freeAssetSources;
        [SerializeField] private bool _freeAssetSourcesInitialized;

        /// <summary>Group that stays enabled whatever _enabledGroups holds. It holds the meta tools.</summary>
        public const string AlwaysOnGroup = "mcp";

        /// <summary>Name of the checkpoint taken at session start, overwritten each time.</summary>
        public const string AutoCheckpointName = "_session_start";

        public int Port => _port;

        public bool AutoStart => _autoStart;

        /// <summary>Point the client configs at the HTTP endpoint instead of the relay.</summary>
        public bool ClientsConnectDirectly => _clientsConnectDirectly;

        public string ServerTitle => _serverName;

        public string[] AllowedOrigins => _allowedOrigins;

        public bool AllowRemoteAccess => _allowRemoteAccess;

        public bool DefaultSkillsInstalled
        {
            get => _defaultSkillsInstalled;
            set { _defaultSkillsInstalled = value; Save(true); }
        }

        public bool UseDotnetCompile => _useDotnetCompile;

        /// <summary>The stored fallback id. Reading it never generates one.</summary>
        public string StoredFallbackProjectId => _fallbackProjectId ?? "";

        /// <summary>Read the fallback project id, generating and saving one on first use.</summary>
        public string GetOrCreateFallbackProjectId()
        {
            if (string.IsNullOrWhiteSpace(_fallbackProjectId))
            {
                _fallbackProjectId = System.Guid.NewGuid().ToString("N");
                Save(true);
            }
            return _fallbackProjectId;
        }

        public string[] EnabledGroups
        {
            get => _enabledGroups ?? new string[0];
            set { _enabledGroups = value ?? new string[0]; Save(true); }
        }

        public string[] AlwaysAllowedTools
        {
            get => _alwaysAllowedTools ?? new string[0];
            set { _alwaysAllowedTools = value ?? new string[0]; Save(true); }
        }

        public bool AlwaysAllowUndoableTools => _alwaysAllowUndoableTools;

        /// <summary>Move a stored opt out list onto per tool ticks so the same tools keep running without asking. Call it on the main thread after tool discovery.</summary>
        public void MigrateUndoableExceptions(IEnumerable<string> undoableTools)
        {
            if (_undoableApprovalExceptions == null || _undoableApprovalExceptions.Length == 0) return;
            _alwaysAllowedTools = MigratedAlwaysAllowed(_undoableApprovalExceptions, AlwaysAllowedTools, undoableTools);
            _alwaysAllowUndoableTools = false;
            _undoableApprovalExceptions = new string[0];
            Save(true);
        }

        /// <summary>Merge the existing ticks with every undoable tool the opt out list did not name.</summary>
        internal static string[] MigratedAlwaysAllowed(IEnumerable<string> exceptions,
            IEnumerable<string> alwaysAllowed, IEnumerable<string> undoableTools)
        {
            var excepted = new HashSet<string>(exceptions, System.StringComparer.OrdinalIgnoreCase);
            var allowed = new HashSet<string>(alwaysAllowed, System.StringComparer.OrdinalIgnoreCase);
            foreach (var tool in undoableTools)
                if (!excepted.Contains(tool)) allowed.Add(tool);
            return allowed.OrderBy(x => x, System.StringComparer.OrdinalIgnoreCase).ToArray();
        }

        /// <summary>Whether a client's write that is not always allowed waits for the user's approval.</summary>
        public bool AskExternalClients => _externalApprovalLevel != 0;

        public int ExternalCheckpointGapSeconds => _externalCheckpointGapSeconds < 1 ? 1 : _externalCheckpointGapSeconds;

        public bool AutoCheckpointOnSessionStart => _autoCheckpointOnSessionStart;

        public int CheckpointRetention => _checkpointRetention < 1 ? 50 : _checkpointRetention;

        /// <summary>Disk budget for the checkpoint store, in megabytes. Zero disables it. One checkpoint after a geometry reimport can cost a hundred megabytes, so a count alone bounds nothing.</summary>
        public int CheckpointMaxStoreMb => _checkpointMaxStoreMb < 0 ? 4096 : _checkpointMaxStoreMb;

        /// <summary>Days an automatic checkpoint is kept. Named checkpoints never expire by age, and zero disables the limit. Age is the main bound, with count and size as backstops.</summary>
        public int CheckpointRetentionDays => _checkpointRetentionDays < 0 ? 14 : _checkpointRetentionDays;

        public string AssetStorePackagePageUrl =>
            string.IsNullOrWhiteSpace(_assetStorePackagePageUrl) ? DefaultAssetStorePackagePageUrl : _assetStorePackagePageUrl;

        /// <summary>Optional GitHub personal access token, which raises the API rate limit. GitHubTokenStore keeps it in Library because this asset is committed.</summary>
        public string GitHubAccessToken => GitHubTokenStore.Read();

        /// <summary>Legacy serialized token, read only to migrate it to Library.</summary>
        internal string LegacyGitHubAccessTokenForMigration => _githubAccessToken ?? "";

        /// <summary>Blank the committed token after migration so it leaves version control.</summary>
        internal void ScrubLegacyGitHubAccessToken()
        {
            if (string.IsNullOrEmpty(_githubAccessToken)) return;
            _githubAccessToken = "";
            Save(true);
        }

        /// <summary>
        /// User editable sources searched by freeasset_search. Seeded with the defaults on first
        /// access. A list the user cleared stays empty.
        /// </summary>
        public List<FreeAssetSource> FreeAssetSources
        {
            get
            {
                if (!_freeAssetSourcesInitialized)
                {
                    _freeAssetSources = BuildDefaultFreeAssetSources();
                    _freeAssetSourcesInitialized = true;
                    Save(true);
                }
                return _freeAssetSources ?? (_freeAssetSources = new List<FreeAssetSource>());
            }
        }

        private static List<FreeAssetSource> BuildDefaultFreeAssetSources() => new List<FreeAssetSource>
        {
            new FreeAssetSource
            {
                name = "GitHub",
                kind = FreeAssetSourceKind.GitHub,
                // No '+unity' suffix, because that AND filter empties many queries. The AI can add it.
                searchUrl = "https://api.github.com/search/repositories?q={query}&sort=stars&per_page=10",
            },
            new FreeAssetSource
            {
                name = "Sketchfab (CC-licensed, view-only)",
                kind = FreeAssetSourceKind.Sketchfab,
                searchUrl = "https://api.sketchfab.com/v3/search?type=models&downloadable=true&q={query}",
            },
            new FreeAssetSource
            {
                name = "Unity Asset Store",
                kind = FreeAssetSourceKind.Browser,
                searchUrl = "https://assetstore.unity.com/?q={query}",
            },
            new FreeAssetSource
            {
                name = "Kenney",
                kind = FreeAssetSourceKind.Browser,
                searchUrl = "https://kenney.nl/assets?search={query}",
            },
            new FreeAssetSource
            {
                name = "Quaternius",
                kind = FreeAssetSourceKind.Browser,
                searchUrl = "https://quaternius.com/index.html?search={query}",
            },
            new FreeAssetSource
            {
                name = "OpenGameArt",
                kind = FreeAssetSourceKind.Browser,
                searchUrl = "https://opengameart.org/art-search-advanced?keys={query}",
            },
            new FreeAssetSource
            {
                name = "itch.io game assets",
                kind = FreeAssetSourceKind.Browser,
                searchUrl = "https://itch.io/game-assets?q={query}",
            },
        };

        /// <summary>Check whether a group's tools are registered. An empty allow list enables every group, and AlwaysOnGroup stays on so a client can re-enable the rest.</summary>
        public bool IsGroupEnabled(string group)
        {
            if (string.Equals(group, AlwaysOnGroup, System.StringComparison.OrdinalIgnoreCase))
                return true;
            var list = _enabledGroups;
            if (list == null || list.Length == 0) return true;
            for (int i = 0; i < list.Length; i++)
            {
                if (string.Equals(list[i], group, System.StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>Check whether a tool is registered. Tools in AlwaysOnGroup cannot be disabled one by one.</summary>
        public bool IsToolEnabled(string toolName, string group)
        {
            if (!IsGroupEnabled(group)) return false;
            if (string.Equals(group, AlwaysOnGroup, System.StringComparison.OrdinalIgnoreCase))
                return true;
            var disabled = _disabledTools;
            if (disabled == null || disabled.Length == 0) return true;
            for (int i = 0; i < disabled.Length; i++)
            {
                if (string.Equals(disabled[i], toolName, System.StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            return true;
        }

        /// <summary>Check whether the project always allows a tool. The caller still checks RequiresApproval and AllowAlwaysAllow.</summary>
        public bool IsAlwaysAllowed(string toolName)
        {
            if (string.IsNullOrEmpty(toolName)) return false;
            var list = _alwaysAllowedTools;
            if (list == null || list.Length == 0) return false;
            for (int i = 0; i < list.Length; i++)
            {
                if (string.Equals(list[i], toolName, System.StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>Add the tool to the project's always allow list.</summary>
        public void AddAlwaysAllowed(string toolName)
        {
            if (string.IsNullOrEmpty(toolName) || IsAlwaysAllowed(toolName)) return;
            AlwaysAllowedTools = AlwaysAllowedTools.Concat(new[] { toolName }).ToArray();
        }
    }

}
