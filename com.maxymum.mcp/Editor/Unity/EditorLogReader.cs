// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Read the tail of Unity's Editor.log, which holds output the Console never shows.</summary>
    internal static class EditorLogReader
    {
        /// <summary>Get the current editor log path.</summary>
        /// <remarks><c>Application.consoleLogPath</c> honours <c>-logFile</c>. The platform defaults cover an empty answer.</remarks>
        internal static string GetEditorLogPath()
        {
            var path = Application.consoleLogPath;
            if (!string.IsNullOrEmpty(path)) return path;

#if UNITY_EDITOR_WIN
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Unity", "Editor", "Editor.log");
#elif UNITY_EDITOR_OSX
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Personal),
                "Library", "Logs", "Unity", "Editor.log");
#else
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Personal),
                ".config", "unity3d", "Editor.log");
#endif
        }

        /// <summary>Read the last <paramref name="lines"/> lines of <paramref name="path"/>, at most <paramref name="byteCap"/> bytes from the end.</summary>
        /// <remarks>Opens with <c>FileShare.ReadWrite</c> because Unity holds the log open.</remarks>
        internal static string Tail(string path, int lines, long byteCap = 1024 * 1024)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var readBytes = (int)Math.Min(byteCap, stream.Length);
            stream.Seek(-readBytes, SeekOrigin.End);
            var buffer = new byte[readBytes];
            var read = 0;
            while (read < readBytes)
            {
                var n = stream.Read(buffer, read, readBytes - read);
                if (n <= 0) break;
                read += n;
            }

            var text = Encoding.UTF8.GetString(buffer, 0, read);
            // Trim the trailing newline, or it counts as an empty last line.
            text = text.TrimEnd('\n', '\r');
            var allLines = text.Split('\n');
            // When the byte cap cut into a line, drop that partial first line.
            var first = stream.Length > readBytes ? 1 : 0;
            var start = Math.Max(first, allLines.Length - lines);

            var result = new List<string>(allLines.Length - start);
            for (var i = start; i < allLines.Length; i++)
                result.Add(allLines[i].TrimEnd('\r'));
            return string.Join("\n", result);
        }
    }
}
