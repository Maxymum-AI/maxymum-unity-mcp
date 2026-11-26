// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using Maxymum.Mcp.Core;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Forwards Unity editor events to MCP log notifications and to static events that tools wait on.</summary>
    [InitializeOnLoad]
    [NoAutoStaticsCleanup]
    internal static partial class UnityEventBridge
    {
        // Static events
        public static event Action<bool, List<CompilerMessageInfo>> CompilationFinished;
        public static event Action<string, string, LogType> LogMessageReceived;
        public static event Action<PlayModeStateChange> PlayModeChanged;

        // The last compile's result, mirrored into SessionState because a compile ends in a domain reload that clears statics. Without it, a caller asking right after the reload reads a clean compile.
        public static IReadOnlyList<CompilerMessageInfo> LastCompilationMessages { get; private set; } = Array.Empty<CompilerMessageInfo>();
        public static DateTime LastCompilationFinishedUtc { get; private set; }
        public static bool LastCompilationSucceeded { get; private set; } = true;

        /// <summary>True once a compile has finished in this editor session. While false, report the compile state as unknown, because an empty message list looks clean.</summary>
        public static bool HasCompilationRecord => LastCompilationFinishedUtc != default;

        const string SessionKeyFinishedUtc = "MaxymumMcp_LastCompileFinishedUtc";
        const string SessionKeySucceeded = "MaxymumMcp_LastCompileSucceeded";
        const string SessionKeyMessages = "MaxymumMcp_LastCompileMessages";

        // Drops a repeated error inside the dedupe window.
        static readonly Dictionary<string, DateTime> s_recentErrors = new Dictionary<string, DateTime>();
        static readonly TimeSpan ErrorDedupeWindow = TimeSpan.FromSeconds(5);

        // Accumulate compiler messages across assembly compilations
        static readonly List<CompilerMessageInfo> s_compilerErrors = new List<CompilerMessageInfo>();
        static readonly List<CompilerMessageInfo> s_compilerWarnings = new List<CompilerMessageInfo>();

        // A compile that built only sandbox assemblies under Temp, such as a script_evaluate snippet, leaves the project's record alone.
        static bool s_builtProjectAssembly;
        static bool s_builtSandboxAssembly;

        internal static bool IsSandboxAssembly(string assemblyPath)
        {
            if (string.IsNullOrEmpty(assemblyPath)) return false;
            try { return McpPaths.IsUnderTemp(System.IO.Path.GetFullPath(System.IO.Path.Combine(McpPaths.ProjectRoot, assemblyPath))); }
            catch (Exception) { return false; }
        }

        static UnityEventBridge()
        {
            RestoreCompilationRecord();
            Application.logMessageReceived += OnLogMessage;
            CompilationPipeline.assemblyCompilationFinished += OnAssemblyCompilationFinished;
            CompilationPipeline.compilationFinished += OnCompilationFinished;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
        }

        // Log errors

        static void OnLogMessage(string condition, string stackTrace, LogType type)
        {
            SafeEvent.Raise(LogMessageReceived, condition, stackTrace, type, "UnityEventBridge.LogMessageReceived");

            if (type != LogType.Error && type != LogType.Exception && type != LogType.Assert)
                return;

            var now = DateTime.UtcNow;
            if (s_recentErrors.TryGetValue(condition, out var lastTime) && (now - lastTime) < ErrorDedupeWindow)
                return;
            s_recentErrors[condition] = now;

            if (s_recentErrors.Count > 200)
                PruneRecentErrors(now);

            McpNotify.LogAsync("error", $"[Unity {type}] {condition}", "UnityEventBridge");
        }

        static void PruneRecentErrors(DateTime now)
        {
            var stale = new List<string>();
            foreach (var kv in s_recentErrors)
            {
                if ((now - kv.Value) > ErrorDedupeWindow)
                    stale.Add(kv.Key);
            }
            foreach (var key in stale)
                s_recentErrors.Remove(key);
        }

        // Compilation

        internal static void OnAssemblyCompilationFinished(string assemblyPath, CompilerMessage[] messages)
        {
            if (IsSandboxAssembly(assemblyPath)) { s_builtSandboxAssembly = true; return; }
            s_builtProjectAssembly = true;
            foreach (var msg in messages)
            {
                var info = new CompilerMessageInfo
                {
                    Message = msg.message,
                    File = msg.file,
                    Line = msg.line,
                    Column = msg.column,
                    IsError = msg.type == CompilerMessageType.Error
                };

                if (msg.type == CompilerMessageType.Error)
                    s_compilerErrors.Add(info);
                else if (msg.type == CompilerMessageType.Warning)
                    s_compilerWarnings.Add(info);
            }
        }

        internal static void OnCompilationFinished(object context)
        {
            bool sandboxOnly = s_builtSandboxAssembly && !s_builtProjectAssembly;
            s_builtSandboxAssembly = s_builtProjectAssembly = false;
            if (sandboxOnly) return;

            var success = s_compilerErrors.Count == 0;
            var allMessages = new List<CompilerMessageInfo>(s_compilerErrors);
            allMessages.AddRange(s_compilerWarnings);

            if (!success)
                McpNotify.LogAsync("error", $"Compilation failed with {s_compilerErrors.Count} error(s)", "UnityEventBridge");
            else
                McpNotify.LogAsync("info", "Compilation succeeded", "UnityEventBridge");

            LastCompilationMessages = allMessages.AsReadOnly();
            LastCompilationSucceeded = success;
            LastCompilationFinishedUtc = DateTime.UtcNow;
            // Save it past the domain reload this compile triggers.
            SaveCompilationRecord();

            // SafeEvent keeps a throwing waiter from skipping the Clear() calls below.
            SafeEvent.Raise(CompilationFinished, success, allMessages, "UnityEventBridge.CompilationFinished");

            s_compilerErrors.Clear();
            s_compilerWarnings.Clear();
        }

        /// <summary>Sets (and persists) the compile record, so a test can plant one and put the real one back.</summary>
        internal static void SetCompilationRecordForTests(bool succeeded, IReadOnlyList<CompilerMessageInfo> messages, DateTime finishedUtc)
        {
            LastCompilationSucceeded = succeeded;
            LastCompilationMessages = messages;
            LastCompilationFinishedUtc = finishedUtc;
            SaveCompilationRecord();
        }

        /// <summary>Save the compile record to SessionState. It never throws, because it runs inside Unity's compilation callback.</summary>
        static void SaveCompilationRecord()
        {
            try
            {
                SessionState.SetString(SessionKeyFinishedUtc, LastCompilationFinishedUtc.ToString("o", System.Globalization.CultureInfo.InvariantCulture));
                SessionState.SetBool(SessionKeySucceeded, LastCompilationSucceeded);
                SessionState.SetString(SessionKeyMessages, Newtonsoft.Json.JsonConvert.SerializeObject(LastCompilationMessages));
            }
            catch (Exception ex)
            {
                McpLogger.Warn($"[Maxymum MCP] Could not persist the compilation record: {ex.Message}");
            }
        }

        /// <summary>Restore the compile record saved before the domain reload. A missing or bad record leaves HasCompilationRecord false.</summary>
        static void RestoreCompilationRecord()
        {
            try
            {
                var stamp = SessionState.GetString(SessionKeyFinishedUtc, null);
                if (string.IsNullOrEmpty(stamp)) return;
                if (!DateTime.TryParse(stamp, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.RoundtripKind, out var finished))
                    return;

                var json = SessionState.GetString(SessionKeyMessages, null);
                if (!string.IsNullOrEmpty(json))
                {
                    var restored = Newtonsoft.Json.JsonConvert.DeserializeObject<List<CompilerMessageInfo>>(json);
                    if (restored != null) LastCompilationMessages = restored.AsReadOnly();
                }

                // Set last, because HasCompilationRecord reads it and the messages must be in place first.
                LastCompilationSucceeded = SessionState.GetBool(SessionKeySucceeded, true);
                LastCompilationFinishedUtc = finished;
            }
            catch (Exception ex)
            {
                McpLogger.Warn($"[Maxymum MCP] Could not restore the compilation record: {ex.Message}");
            }
        }

        static void OnPlayModeChanged(PlayModeStateChange state)
        {
            SafeEvent.Raise(PlayModeChanged, state, "UnityEventBridge.PlayModeChanged");

            McpNotify.LogAsync("info", $"Play mode: {state}", "UnityEventBridge");
        }

        public struct CompilerMessageInfo
        {
            public string Message;
            public string File;
            public int Line;
            public int Column;
            public bool IsError;
        }
    }
}
