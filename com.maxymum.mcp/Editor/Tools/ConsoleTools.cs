// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Linq;
using System.Collections.Generic;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    [McpToolGroup("Console")]
    internal static class ConsoleTools
    {
        // Tools

        [McpTool("Get console log entries: message, stack trace, source file/line, and originating object path where Unity recorded them. Paged: totalCount/truncated say whether more match; search narrows by text first.")]
        public static object GetLogs(
            [McpDescription("Entries to return")] [McpRange(1, 1000)] int limit = 50,
            [McpDescription("Matching entries to skip, for paging")] [McpRange(0, int.MaxValue)] int offset = 0,
            [McpDescription("'All', 'Log', 'Warning', or 'Error'")] string logType = "All",
            [McpDescription("Newest-first when true")] bool newest = false,
            [McpDescription("Case-insensitive text the message or stack trace must contain")] string search = null)
        {
            if (!LogEntriesBridge.CanReadEntries)
                return ToolError.UnsupportedVersion("Unity", "Console log access not available in this Unity version");

            // Refuse an unknown type, since matching nothing reads as an empty console.
            var types = new[] { "All", "Log", "Warning", "Error" };
            var known = types.FirstOrDefault(t => string.Equals(t, logType, StringComparison.OrdinalIgnoreCase));
            if (known == null)
                return ToolError.InvalidArgument("logType", logType, allowed: types);
            logType = known;

            var entries = new System.Collections.Generic.List<object>();
            int totalCount;
            string filterNote = null;
            using (var session = LogEntriesBridge.BeginRead())
            {
                totalCount = session.Count;

                // A filtered read totals only its type, from the Console's own counts. Classify must agree with those counts.
                if (logType != "All")
                {
                    LogEntriesBridge.GetCountsByType(out var errorCount, out var warningCount, out var logCount);
                    totalCount = logType == "Error" ? errorCount : logType == "Warning" ? warningCount : logCount;
                }

                // Report what the Console window's filters hide, since a Log toggle left off drops every Debug.Log.
                if (!session.IsUnfiltered)
                {
                    LogEntriesBridge.GetCountsByType(out var e, out var w, out var l);
                    var hidden = e + w + l - totalCount;
                    if (hidden > 0)
                        filterNote = $"The Console window's filters (Log/Warning/Error toggles, Collapse or search text) hide {hidden} entries, and they could not be lifted on this Unity version. Counts by type: {e} errors, {w} warnings, {l} logs (console_get_error_count).";
                }

                int skipped = 0;
                int start = newest ? session.Count - 1 : 0;
                int end = newest ? -1 : session.Count;
                int step = newest ? -1 : 1;

                // With a search the whole console is read, since the Console has no count for it.
                bool searching = !string.IsNullOrEmpty(search);
                if (searching) totalCount = 0;
                for (int i = start; i != end && (searching || entries.Count < limit); i += step)
                {
                    if (!session.TryReadEntry(i, out LogEntriesBridge.LogEntryData data)) continue;

                    string entryType = LogEntriesBridge.Classify(data.Message, data.Mode);

                    if (logType != "All" && !entryType.Equals(logType, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (searching)
                    {
                        if ((data.Message ?? "").IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        totalCount++;
                        if (entries.Count >= limit) continue;
                    }

                    if (skipped < offset)
                    {
                        skipped++;
                        continue;
                    }

                    entries.Add(BuildEntry(i, entryType, data));
                }
            }

            var truncated = offset + entries.Count < totalCount;
            if (filterNote != null)
                return new { entries, totalCount, returned = entries.Count, offset, truncated, note = filterNote };
            return new
            {
                entries,
                totalCount,
                returned = entries.Count,
                offset,
                truncated
            };
        }

        /// <summary>Split the raw console text into message and stack trace, adding source and object where Unity recorded them.</summary>
        private static JObject BuildEntry(int index, string entryType, LogEntriesBridge.LogEntryData data)
        {
            var entry = new JObject
            {
                ["index"] = index,
                ["type"] = entryType
            };

            var raw = data.Message ?? "";
            var newline = raw.IndexOf('\n');
            if (newline >= 0)
            {
                entry["message"] = raw.Substring(0, newline).TrimEnd('\r');
                var stack = raw.Substring(newline + 1).Trim();
                if (stack.Length > 0) entry["stackTrace"] = stack;
            }
            else
            {
                entry["message"] = raw;
            }

            if (!string.IsNullOrEmpty(data.File))
            {
                entry["file"] = data.File;
                entry["line"] = data.Line;
                if (data.Column > 0) entry["column"] = data.Column;
            }

#if UNITY_6000_5_OR_NEWER
            if (data.HasEntityId)
            {
                entry["entityID"] = data.EntityIdRaw;
                var objectPath = ObjectToPath(UnityEditor.EditorUtility.EntityIdToObject(
                    UnityEngine.EntityId.FromULong(data.EntityIdRaw)));
                if (objectPath != null) entry["objectPath"] = objectPath;
            }
#else
            if (data.InstanceId != 0)
            {
                entry["instanceID"] = data.InstanceId;
#pragma warning disable 618
                var obj = UnityEditor.EditorUtility.InstanceIDToObject(data.InstanceId);
#pragma warning restore 618
                var objectPath = ObjectToPath(obj);
                if (objectPath != null) entry["objectPath"] = objectPath;
            }
#endif

            return entry;
        }

        private static string ObjectToPath(UnityEngine.Object obj)
        {
            if (obj == null) return null;
            if (obj is Component component) return ToolHelpers.GameObjectToPath(component.gameObject);
            if (obj is GameObject gameObject) return ToolHelpers.GameObjectToPath(gameObject);
            var assetPath = UnityEditor.AssetDatabase.GetAssetPath(obj);
            return string.IsNullOrEmpty(assetPath) ? null : assetPath;
        }

        [McpTool("editor_log_tail", "Read the tail of Unity's Editor.log — the full process log incl. native errors, shader-compiler output, and build detail that never reaches the Console.",
            Group = "Console")]
        public static object TailEditorLog(
            [McpDescription("Lines from the end")] [McpRange(1, 2000)] int lines = 200,
            [McpDescription("Only lines containing this substring (case-insensitive), applied within the tailed window")] string filter = null)
        {
            var path = EditorLogReader.GetEditorLogPath();
            var text = EditorLogReader.Tail(path, lines);
            if (text == null)
                return ToolError.FileNotFound(path ?? "Editor.log");

            if (!string.IsNullOrEmpty(filter))
            {
                var filtered = new System.Collections.Generic.List<string>();
                foreach (var line in text.Split('\n'))
                    if (line.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                        filtered.Add(line);
                text = string.Join("\n", filtered);
            }

            var fileSizeBytes = new System.IO.FileInfo(path).Length;
            var returnedLines = text.Length == 0 ? 0 : text.Split('\n').Length;
            return new { path, fileSizeBytes, returnedLines, text };
        }

        [McpTool("Toggle the Console's Error Pause: when enabled, play mode pauses on the first error so the failing state can be inspected.", RequiresApproval = true)]
        public static object SetErrorPause(
            [McpDescription("Pause play mode on error")] bool enabled)
        {
            var consoleWindowType = typeof(UnityEditor.Editor).Assembly.GetType("UnityEditor.ConsoleWindow");
            var setMethod = consoleWindowType?.GetMethod("SetConsoleErrorPause",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public |
                System.Reflection.BindingFlags.NonPublic);
            if (setMethod == null)
                return ToolError.UnsupportedVersion("Unity", "Error Pause toggle not available in this Unity version");

            setMethod.Invoke(null, new object[] { enabled });
            return $"Error pause {(enabled ? "enabled" : "disabled")}";
        }

        // Effect marks this destructive so clients never see readOnlyHint. No approval, since clearing the console needs nobody's consent.
        [McpTool("Clear the Unity console.", Effect = McpToolEffect.Mutates)]
        public static string Clear()
        {
            if (!LogEntriesBridge.TryClear())
                Debug.ClearDeveloperConsole();

            return "Console cleared";
        }

        [McpTool("Get counts of errors, warnings, and logs.")]
        public static object GetErrorCount()
        {
            LogEntriesBridge.GetCountsByType(out var errors, out var warnings, out var logs);

            return new
            {
                errors,
                warnings,
                logs,
                total = errors + warnings + logs
            };
        }

        // No approval, since one added log line damages nothing. The misuse guidance lives in the description.
        [McpTool("Write an internal debug line to the Unity Editor Console. DO NOT use for reports/summaries — put findings in your answer to the user. Use only to seed logs for console_get_logs / debug_wait_for_log_match, or to debug runtime behavior.")]
        public static string Log(
            [McpDescription("Debug message. Not shown to user.")] string message,
            [McpDescription("'Log', 'Warning', or 'Error'")] string logType = "Log")
        {
            switch (logType.ToLower())
            {
                case "warning":
                    Debug.LogWarning(message);
                    break;
                case "error":
                    Debug.LogError(message);
                    break;
                default:
                    Debug.Log(message);
                    break;
            }
            return $"Logged {logType}: {message}";
        }

        // Convenience for other tools

        /// <summary>Read up to maxCount error messages, newest first.</summary>
        internal static System.Collections.Generic.List<string> GetRecentErrors(int maxCount)
        {
            var recentErrors = new System.Collections.Generic.List<string>();
            if (!LogEntriesBridge.CanReadEntries) return recentErrors;

            using var session = LogEntriesBridge.BeginRead();
            for (int i = session.Count - 1; i >= 0 && recentErrors.Count < maxCount; i--)
            {
                if (!session.TryReadEntry(i, out var message, out var mode)) continue;
                if (LogEntriesBridge.Classify(message, mode) != "Error") continue;
                recentErrors.Add(message);
            }
            return recentErrors;
        }
    }
}
