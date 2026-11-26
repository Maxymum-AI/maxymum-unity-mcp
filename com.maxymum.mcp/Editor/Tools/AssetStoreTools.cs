// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Maxymum.Mcp.Editor.Unity.Settings;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;

namespace Maxymum.Mcp.Tools
{
    [McpToolGroup("AssetStore")]
    internal static class AssetStoreTools
    {
        private static string PackagePageUrl => McpServerSettings.instance.AssetStorePackagePageUrl;
        private const string DefaultAssetStoreSearchUrl = "https://assetstore.unity.com/?q={query}";

        [McpTool("Search Unity Asset Store. No public search API — returns a browser URL to open. After user picks an asset, call assetstore_open with its numeric ID. For GitHub/Sketchfab/Kenney/OpenGameArt/itch.io, use search_search.")]
        public static object Search(
            [McpDescription("Query, e.g. 'knight model', 'low poly tree'.")] string query)
        {
            if (string.IsNullOrWhiteSpace(query))
                return ToolError.InvalidArgument("query is required.");

            var encoded = UnityWebRequest.EscapeURL(query);
            var sources = McpServerSettings.instance.FreeAssetSources;
            var configured = sources?
                .Where(s => s != null && s.enabled && !string.IsNullOrWhiteSpace(s.searchUrl)
                            && s.searchUrl.IndexOf("assetstore.unity.com", StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();

            if (configured != null && configured.Count > 0)
            {
                var sourceList = configured.Select(src => new
                {
                    name = src.name,
                    browserUrl = src.searchUrl.Replace("{query}", encoded),
                }).ToList();
                return new
                {
                    query,
                    sources = sourceList,
                    nextStep = "Open browserUrl in a browser. After the user picks an asset, call assetstore_open with its numeric ID.",
                };
            }

            return new
            {
                query,
                browserUrl = DefaultAssetStoreSearchUrl.Replace("{query}", encoded),
                note = "No enabled entry in _freeAssetSources of ProjectSettings/McpServerSettings.asset points at the Asset Store, so this uses the default URL. Changes to that file apply when the editor reloads.",
                nextStep = "Open browserUrl in a browser. After the user picks an asset, call assetstore_open with its numeric ID.",
            };
        }

        [McpTool("Open an Asset Store entry for 'Add to My Assets' + 'Download'. Tries Package Manager first, falls back to browser. After search picks a candidate. The user then adds, downloads and imports it there; assetstore_import takes a .unitypackage file's full path.",
                 RequiresApproval = true)]
        public static object Open(
            [McpDescription("Numeric Asset Store package ID (after /packages/slug/ in URL).")] string assetId)
        {
            if (string.IsNullOrWhiteSpace(assetId))
                return ToolError.InvalidArgument("assetId is required.");

            var url = PackagePageUrl + assetId;
            var openedInEditor = TryOpenInPackageManager(assetId);
            if (!openedInEditor)
                Application.OpenURL(url);

            return new
            {
                assetId,
                url,
                openedIn = openedInEditor ? "PackageManager" : "Browser",
                nextStep = "Ask the user to click 'Add to My Assets' (if not already owned), 'Download', then 'Import' in Package Manager.",
            };
        }

        // Import

        [McpTool("Start importing a .unitypackage and return AT ONCE with an importId — the call never waits for the import, so a long import cannot time it out. Poll assetstore_import_status with the importId for the outcome. Takes the package's full file path; ask the user for it when you do not have it (Package Manager > My Assets shows where a download went). One import at a time: starting a second while one runs is refused.", RequiresApproval = true)]
        public static object Import(
            [McpDescription("Full path to a .unitypackage file.")] string path,
            [McpDescription("False skips Unity's import-items dialog. It does NOT guarantee a silent import: Unity 6.7+ still asks for confirmation on a package with a missing signature — Asset Store downloads included — and that dialog blocks the whole editor until a human dismisses it; tell the user to look at the editor.")] bool interactive = true)
        {
            if (string.IsNullOrWhiteSpace(path))
                return ToolError.InvalidArgument("The package's file path is required.");
            if (!Path.IsPathRooted(path))
                return ToolError.InvalidArgument($"'{path}' is not a full file path.",
                    hint: "Pass the .unitypackage's full path, e.g. C:/Users/<name>/Downloads/Pack.unitypackage. "
                        + "Ask the user where the file is when you do not know.");

            if (!File.Exists(path))
                return ToolError.FileNotFound(path);
            if (!path.EndsWith(".unitypackage", StringComparison.OrdinalIgnoreCase))
                return ToolError.InvalidArgument($"Not a .unitypackage file: '{path}'");

            var refused = PackageImportJobs.TryStart(path, interactive, out var started);
            return (object)refused ?? started;
        }

        [McpTool("Outcome of a package import started by assetstore_import or search_install. status: starting | running (poll again in a few seconds) | imported | failed | cancelled — those three are final — or no-callback: Unity reported nothing and the editor went idle, so the import either finished or was cancelled (some Unity versions drop the cancel event) — check the Project window; it still changes if Unity reports late. 'package' is the name Unity reported, 'requested' what was asked for, 'nameMismatch' says when they differ. Ids last for the editor session.")]
        public static object ImportStatus(
            [McpDescription("importId returned by assetstore_import / search_install. Omit for the most recent import.")] string importId = null)
        {
            var job = PackageImportJobs.Read(importId);
            if (job != null) return job;

            if (string.IsNullOrWhiteSpace(importId))
            {
                return new JObject
                {
                    ["status"] = "none",
                    ["note"] = "No package import has been started in this editor session.",
                };
            }
            return ToolError.NotFound("Package import", importId,
                hint: "Import ids last for the editor session, so a restarted editor has forgotten "
                    + "them — check the Project window for the assets. Omit importId for the most "
                    + "recent import.");
        }

        // Helpers

        private static bool TryOpenInPackageManager(string assetId)
        {
            try
            {
                UnityEditor.PackageManager.UI.Window.Open($"com.unity.assetstore.{assetId}");
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
