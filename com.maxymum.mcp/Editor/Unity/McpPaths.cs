// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Decides where every file this package writes goes.</summary>
    /// <remarks>Unity wipes Temp on restart and keeps Library, so rebuildable data goes in <see cref="Temp"/> and credentials go in <see cref="Persistent"/>. A domain reload clears neither, so Temp holds state that must survive a reload but not a restart.</remarks>
    internal static class McpPaths
    {
        private const string FolderName = "MaxymumMcp";

        /// <summary>The consuming project's root — the folder that contains Assets/.</summary>
        internal static string ProjectRoot => Path.GetDirectoryName(Application.dataPath) ?? ".";

        /// <summary>Build a path under <c>Temp/MaxymumMcp</c>, which Unity wipes on restart and never imports.</summary>
        internal static string Temp(params string[] parts) => Under("Temp", parts);

        /// <summary>Build a path under <c>Library/MaxymumMcp</c> for state that must outlive a restart and cannot be rebuilt.</summary>
        internal static string Persistent(params string[] parts) => Under("Library", parts);

        /// <summary>Build a path directly under Library. Only the remote access token lives here.</summary>
        /// <remarks>Moving the token would mint a new one and lock out every configured client. New state goes in <see cref="Persistent"/>.</remarks>
        internal static string LibraryRoot(string name) => Path.Combine(ProjectRoot, "Library", name);

        private static string Under(string root, string[] parts)
        {
            var path = Path.Combine(ProjectRoot, root, FolderName);
            foreach (var p in parts)
                if (!string.IsNullOrEmpty(p)) path = Path.Combine(path, p);
            return path;
        }

        /// <summary>Get the project relative, forward slashed form of an absolute path, for display.</summary>
        internal static string ProjectRelative(string absolutePath)
        {
            if (string.IsNullOrEmpty(absolutePath)) return absolutePath;
            return RelativeTo(absolutePath, ProjectRoot)
                   ?? Path.GetFullPath(absolutePath).Replace('\\', '/');
        }

        /// <summary>Creates the directory for a file path and returns the path unchanged.</summary>
        internal static string EnsureDirFor(string filePath)
        {
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            return filePath;
        }

        /// <summary>True when <paramref name="absolutePath"/> resolves strictly inside <see cref="Temp"/>, so '..' cannot escape it.</summary>
        internal static bool IsUnderTemp(string absolutePath) => IsStrictlyUnder(absolutePath, Temp());

        /// <summary>True when <paramref name="absolutePath"/> is a descendant of <paramref name="root"/>, not <paramref name="root"/> itself.</summary>
        /// <remarks>Use it to check a file target, where the folder itself is no valid file. <see cref="IsUnder"/> counts the folder as inside.</remarks>
        internal static bool IsStrictlyUnder(string absolutePath, string root)
        {
            if (string.IsNullOrEmpty(absolutePath) || string.IsNullOrEmpty(root)) return false;
            try
            {
                return Normalize(absolutePath).StartsWith(
                    Normalize(root) + Path.DirectorySeparatorChar,
                    System.StringComparison.OrdinalIgnoreCase);
            }
            catch (System.Exception)
            {
                return false;
            }
        }

        /// <summary>True when <paramref name="absolutePath"/> is <paramref name="root"/> or inside it.</summary>
        /// <remarks>Both paths are resolved first, so '..' cannot escape. A plain StartsWith would accept a sibling such as <c>C:/Project2</c> for <c>C:/Proj</c>, and appending a separator alone would reject root itself.</remarks>
        internal static bool IsUnder(string absolutePath, string root)
        {
            if (string.IsNullOrEmpty(absolutePath) || string.IsNullOrEmpty(root)) return false;
            try
            {
                var r = Normalize(root);
                var full = Normalize(absolutePath);
                return full.Equals(r, System.StringComparison.OrdinalIgnoreCase)
                    || full.StartsWith(r + Path.DirectorySeparatorChar, System.StringComparison.OrdinalIgnoreCase);
            }
            catch (System.Exception)
            {
                // An unresolvable path is inside nothing. Failing closed keeps callers that gate a write safe.
                return false;
            }
        }

        /// <summary>Express <paramref name="absolutePath"/> relative to <paramref name="root"/> with forward slashes, empty when they match.</summary>
        /// <remarks>Null when outside <paramref name="root"/>, because callers each want a different fallback.</remarks>
        internal static string RelativeTo(string absolutePath, string root)
        {
            if (!IsUnder(absolutePath, root)) return null;
            var r = Normalize(root);
            var full = Normalize(absolutePath);
            if (full.Length == r.Length) return "";
            return full.Substring(r.Length + 1).Replace('\\', '/');
        }

        /// <summary>True when an asset path is <paramref name="folder"/> or inside it, without touching the disk.</summary>
        /// <remarks>Case is ignored, as the AssetDatabase ignores it, and a match ends at a segment boundary.</remarks>
        internal static bool IsUnderAssetFolder(string assetPath, string folder)
        {
            if (string.IsNullOrEmpty(assetPath) || string.IsNullOrEmpty(folder)) return false;
            var f = folder.TrimEnd('/');
            if (assetPath.Length == f.Length) return assetPath.Equals(f, System.StringComparison.OrdinalIgnoreCase);
            return assetPath.Length > f.Length && assetPath[f.Length] == '/'
                && assetPath.StartsWith(f, System.StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Resolved, with any trailing separator removed so the two sides compare evenly.</summary>
        static string Normalize(string path) =>
            Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
