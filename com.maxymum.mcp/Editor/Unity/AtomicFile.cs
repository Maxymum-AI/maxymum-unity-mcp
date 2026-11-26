// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Atomic text file writes, so a crash never leaves a file half written.</summary>
    /// <remarks>UTF-8 without a BOM, because other tools parse what is written.</remarks>
    internal static class AtomicFile
    {
        internal static void Write(string path, string text)
        {
            var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, text, encoding);
            if (!File.Exists(path))
            {
                File.Move(tmp, path);
                return;
            }

            try
            {
                File.Replace(tmp, path, null);
                return;
            }
            catch (Exception firstEx)
            {
                // Copying ACLs or attributes fails when another process holds the file or the filesystem cannot carry them.
                try
                {
                    File.Replace(tmp, path, null, ignoreMetadataErrors: true);
                    return;
                }
                catch (Exception secondEx)
                {
                    // Delete then move loses the file on a crash between the steps, so it is the logged last resort.
                    Debug.LogWarning(
                        $"[Maxymum MCP] Could not atomically replace {path} "
                        + $"({firstEx.GetType().Name}: {firstEx.Message}; "
                        + $"retry {secondEx.GetType().Name}: {secondEx.Message}). "
                        + "Falling back to delete-then-rename.");
                    File.Delete(path);
                    File.Move(tmp, path);
                }
            }
        }
    }
}
