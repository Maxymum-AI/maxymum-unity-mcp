// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Unity.Settings
{
    /// <summary>Stores the GitHub personal access token under Library.</summary>
    /// <remarks>The token lives in Library because the ProjectSettings asset is committed. Migration blanks the legacy field and saves, and its warning tells the user to revoke a token already committed.</remarks>
    [NoAutoStaticsCleanup]
    internal static partial class GitHubTokenStore
    {
        private static string Dir => McpPaths.Persistent();

        private static string FilePathOnDisk => Path.Combine(Dir, "GitHubAccessToken");

        public static string Read()
        {
            try
            {
                var path = FilePathOnDisk;
                var fileExists = File.Exists(path);
                var resolved = Resolve(
                    fileExists,
                    fileExists ? File.ReadAllText(path) : null,
                    fileExists ? null : McpServerSettings.instance.LegacyGitHubAccessTokenForMigration,
                    out var shouldMigrate);

                if (!shouldMigrate) return resolved;

                Write(resolved);
                McpServerSettings.instance.ScrubLegacyGitHubAccessToken();
                Debug.LogWarning(
                    "[Maxymum MCP] Moved your GitHub token out of ProjectSettings/ (which is committed) "
                    + "and into Library/. If that token was ever committed, revoke it on GitHub and "
                    + "issue a new one — it is still in your repository history.");
                return resolved;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Maxymum MCP] Couldn't read the GitHub token: {ex.Message}");
                return "";
            }
        }

        /// <summary>Pick the token from the file or the legacy setting and flag a migration. An existing file wins even when empty, so a cleared token stays cleared.</summary>
        internal static string Resolve(
            bool fileExists, string fileContent, string legacyAssetValue, out bool shouldMigrate)
        {
            shouldMigrate = false;
            if (fileExists) return (fileContent ?? "").Trim();

            var legacy = (legacyAssetValue ?? "").Trim();
            if (legacy.Length == 0) return "";

            shouldMigrate = true;
            return legacy;
        }

        public static void Write(string value)
        {
            try
            {
                var trimmed = (value ?? "").Trim();
                Directory.CreateDirectory(Dir);
                File.WriteAllText(FilePathOnDisk, trimmed);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[Maxymum MCP] Couldn't save the GitHub token: {ex.Message}");
            }
        }
    }
}
