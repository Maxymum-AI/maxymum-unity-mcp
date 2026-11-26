// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Per project bearer token for remote access, kept in <c>Library/McpAuthToken</c> and created on first read.</summary>
    /// <remarks>Library stays out of version control, unlike ProjectSettings, and EditorPrefs is shared by every project on the machine.</remarks>
    internal static class McpAuthToken
    {
        static string FilePath => McpPaths.LibraryRoot("McpAuthToken");

        internal static string GetOrCreate()
        {
            try
            {
                var path = FilePath;
                if (File.Exists(path))
                {
                    var existing = File.ReadAllText(path).Trim();
                    if (!string.IsNullOrEmpty(existing)) return existing;
                }
                return Regenerate();
            }
            catch (Exception ex)
            {
                Debug.LogError($"[Maxymum MCP] Could not read or create the MCP access token: {ex.Message}");
                return null;
            }
        }

        /// <summary>Writes a fresh random token to <c>Library/McpAuthToken</c>.</summary>
        static string Regenerate()
        {
            var bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create())
                rng.GetBytes(bytes);

            var builder = new StringBuilder(bytes.Length * 2);
            foreach (var b in bytes) builder.Append(b.ToString("x2"));
            var token = builder.ToString();

            File.WriteAllText(FilePath, token);
            return token;
        }
    }
}
