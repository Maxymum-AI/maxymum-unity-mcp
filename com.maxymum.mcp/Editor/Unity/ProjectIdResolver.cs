// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Reflection;
using Maxymum.Mcp.Editor.Unity.Settings;
using UnityEditor;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Resolves a stable project id for the MCP URL path and the checkpoint store folder.
    /// The Unity Cloud id is left out. It loads after [InitializeOnLoad] and changes on link or
    /// unlink, which would orphan the checkpoint store.</summary>
    internal static class ProjectIdResolver
    {
        /// <summary>Resolve the project id, safe as a URL path segment and a folder name.</summary>
        public static string Resolve()
        {
            var productGuid = TryReadProductGuid();
            if (!string.IsNullOrWhiteSpace(productGuid))
                return Sanitize(productGuid);

            return Sanitize(McpServerSettings.instance.GetOrCreateFallbackProjectId());
        }

        /// <summary>List the ids this project may have had under an older scheme, newest first.</summary>
        internal static string[] HistoricalIds()
        {
            var ids = new System.Collections.Generic.List<string>();

            // CloudProjectSettings is empty at startup, so also read the id in ProjectSettings.asset.
            var cloud = TryReadCloudProjectId();
            if (!string.IsNullOrWhiteSpace(cloud)) ids.Add(Sanitize(cloud));

            var onDisk = TryReadCloudProjectIdFromDisk();
            if (!string.IsNullOrWhiteSpace(onDisk) && !ids.Contains(Sanitize(onDisk)))
                ids.Add(Sanitize(onDisk));

            // GetOrCreate would mint a GUID and write it to committed settings, so only read.
            var stored = McpServerSettings.instance.StoredFallbackProjectId;
            if (!string.IsNullOrWhiteSpace(stored)) ids.Add(Sanitize(stored));

            return ids.ToArray();
        }

        /// <summary>Read the cloud project id serialized in ProjectSettings.asset, which is readable
        /// before UnityConnect starts.</summary>
        private static string TryReadCloudProjectIdFromDisk()
        {
            try
            {
                var root = System.IO.Path.GetDirectoryName(UnityEngine.Application.dataPath);
                if (string.IsNullOrEmpty(root)) return null;
                var asset = System.IO.Path.Combine(root, "ProjectSettings", "ProjectSettings.asset");
                if (!System.IO.File.Exists(asset)) return null;

                foreach (var line in System.IO.File.ReadLines(asset))
                {
                    var t = line.Trim();
                    if (!t.StartsWith("cloudProjectId:", StringComparison.Ordinal)) continue;
                    return t.Substring("cloudProjectId:".Length).Trim();
                }
            }
            catch
            {
                // Failing here only loses an old checkpoint store, so never fail init for it.
            }
            return null;
        }

        private static string TryReadCloudProjectId()
        {
            try
            {
                var cps = FindType("UnityEditor.CloudProjectSettings")
                          ?? FindType("UnityEditor.Connect.CloudProjectSettings");
                if (cps == null) return null;
                var prop = cps.GetProperty("projectId", BindingFlags.Public | BindingFlags.Static);
                if (prop != null) return prop.GetValue(null) as string;
                var field = cps.GetField("projectId", BindingFlags.Public | BindingFlags.Static);
                return field?.GetValue(null) as string;
            }
            catch
            {
                return null;
            }
        }

        private static string TryReadProductGuid()
        {
            try
            {
#pragma warning disable CS0618 // productGUID is stable across all supported Unity versions; deprecation warnings (if any in future) shouldn't break the fallback.
                var g = PlayerSettings.productGUID;
#pragma warning restore CS0618
                if (g == Guid.Empty) return null;
                return g.ToString("N");
            }
            catch
            {
                return null;
            }
        }

        private static Type FindType(string fullName)
        {
            foreach (var asm in LoadedAssemblies.All())
            {
                try
                {
                    var t = asm.GetType(fullName, throwOnError: false);
                    if (t != null) return t;
                }
                catch { }
            }
            return null;
        }

        private static string Sanitize(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            var buf = new System.Text.StringBuilder(raw.Length);
            foreach (var c in raw)
            {
                bool safe = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')
                            || (c >= '0' && c <= '9') || c == '-' || c == '_';
                buf.Append(safe ? c : '_');
            }
            return buf.ToString();
        }
    }
}
