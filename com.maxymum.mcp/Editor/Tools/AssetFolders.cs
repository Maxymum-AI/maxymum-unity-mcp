// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Linq;
using Maxymum.Mcp;
using UnityEditor;

namespace Maxymum.Mcp.Tools
{
    /// <summary>
    /// Creates the missing folders above an asset path, because Unity fails on a missing folder with no hint.
    /// Call it from the tool body, never a Precheck, because a precheck runs before approval.
    /// </summary>
    internal static class AssetFolders
    {
        /// <summary>Create each missing folder above an asset path through the AssetDatabase, so each gets its .meta at once.</summary>
        internal static McpToolResult EnsureParentFolder(string assetPath)
        {
            if (string.IsNullOrWhiteSpace(assetPath)) return null;
            var normalized = assetPath.Replace('\\', '/');
            var slash = normalized.LastIndexOf('/');
            if (slash <= 0) return null;

            var folder = normalized.Substring(0, slash);
            if (AssetDatabase.IsValidFolder(folder)) return null;

            var parts = folder.Split('/');
            if (parts[0] != "Assets")
                return ToolError.InvalidArgument(
                    $"The folder for '{assetPath}' does not exist, and only folders under Assets/ are created on demand.",
                    hint: "Use a path under Assets/, or create that folder first.");
            if (parts.Any(p => p.Length == 0 || p == "." || p == ".." || p.Trim() != p))
                return ToolError.InvalidArgument(
                    $"'{assetPath}' has an empty, '.', '..' or space-padded folder name.",
                    hint: "Pass a plain path like 'Assets/Art/Materials/Red.mat'.");

            var current = "Assets";
            for (var i = 1; i < parts.Length; i++)
            {
                var next = current + "/" + parts[i];
                // IsValidFolder ignores case, so a case variant of an existing folder is reused.
                if (!AssetDatabase.IsValidFolder(next))
                {
                    var guid = AssetDatabase.CreateFolder(current, parts[i]);
                    if (string.IsNullOrEmpty(guid) || !AssetDatabase.IsValidFolder(next))
                        return ToolError.Conflict($"Could not create folder '{next}' for '{assetPath}'.",
                            hint: "Check the folder name is valid on this OS and that the parent is writable.");
                }
                current = next;
            }
            return null;
        }
    }
}
