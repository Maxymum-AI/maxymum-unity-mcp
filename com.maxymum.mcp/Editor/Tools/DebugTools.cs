// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity;

using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    [McpToolGroup("Debug")]
    internal static class DebugTools
    {
        [McpTool("Wait until Unity compilation finishes and return results. Call after editing scripts.")]
        public static async Task<object> WaitForCompilation(
            [McpDescription("Timeout seconds. Default 120.")] [McpRange(1, 1800)] int timeoutSeconds = 120,
            CancellationToken cancellationToken = default)
        {
            // With nothing compiling, report the last compile. The console count also holds runtime exceptions.
            if (!Maxymum.Mcp.Editor.Unity.SafeEditorState.IsCompilingOrUnknown())
                return LastCompileResult("No compilation in progress; this is the last compile's result. Right after a script write Unity may not have noticed the change yet: call it again in a moment, or use script_compile_check.");

            // Unity holds this compile until Play mode stops, so answer now instead of at the timeout.
            if (Maxymum.Mcp.Editor.Unity.PlayModeCompileDeferral.IsDeferredNow())
                return DeferredCompileError();

            var tcs = new TaskCompletionSource<object>();
            var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

            Action<bool, System.Collections.Generic.List<UnityEventBridge.CompilerMessageInfo>> handler = null;
            handler = (success, messages) =>
            {
                UnityEventBridge.CompilationFinished -= handler;
                cts.Dispose();

                var errors = new List<object>();
                var warnings = new List<object>();
                foreach (var msg in messages)
                {
                    var entry = new
                    {
                        message = msg.Message,
                        file = msg.File,
                        line = msg.Line,
                        column = msg.Column
                    };
                    if (msg.IsError) errors.Add(entry);
                    else warnings.Add(entry);
                }

                tcs.TrySetResult(new
                {
                    success,
                    errorCount = errors.Count,
                    warningCount = warnings.Count,
                    errors,
                    warnings
                });
            };

            cts.Token.Register(() =>
            {
                UnityEventBridge.CompilationFinished -= handler;
                if (cancellationToken.IsCancellationRequested)
                {
                    tcs.TrySetResult(McpToolResult.Error("Cancelled while waiting for compilation", kind: "Cancelled"));
                    return;
                }
                var isStillCompiling = Maxymum.Mcp.Editor.Unity.SafeEditorState.IsCompilingOrUnknown();
                // The event was missed, so report the recorded compile, never a blank success.
                if (!isStillCompiling)
                    tcs.TrySetResult(LastCompileResult("Compilation appears to have finished but its event was missed; this is the last recorded compile. Use script_compile_check to verify."));
                else
                    tcs.TrySetResult(McpToolResult.Error(
                        $"Unity was still compiling after {timeoutSeconds}s.",
                        hint: $"A compile error can keep it from finishing: check {ToolName.Of(typeof(ScriptTools), nameof(ScriptTools.GetCompileErrors))} " +
                              $"and {ToolName.Of(typeof(ConsoleTools), nameof(ConsoleTools.GetLogs))}, or wait again with a longer timeoutSeconds.",
                        kind: "Timeout"));
            });

            UnityEventBridge.CompilationFinished += handler;
            return await tcs.Task;
        }

        /// <summary>Build the error for a compile Unity holds until Play mode stops.</summary>
        internal static McpToolResult DeferredCompileError()
            => McpToolResult.Error(
                Maxymum.Mcp.Editor.Unity.PlayModeCompileDeferral.WaitMessage,
                hint: Maxymum.Mcp.Editor.Unity.PlayModeCompileDeferral.WaitHint,
                kind: "WrongMode");

        // With no compile recorded this session, success is null, meaning unknown.
        private static object LastCompileResult(string note)
        {
            if (!Maxymum.Mcp.Editor.Unity.UnityEventBridge.HasCompilationRecord)
                return new
                {
                    success = (bool?)null,
                    errorCount = (int?)null,
                    warningCount = (int?)null,
                    errors = new List<object>(),
                    warnings = new List<object>(),
                    note = "No compile has been recorded in this editor session, so the outcome is unknown. Use script_compile_check."
                };
            var messages = Maxymum.Mcp.Editor.Unity.UnityEventBridge.LastCompilationMessages;
            var errors = messages.Where(m => m.IsError).Select(m => (object)new { message = m.Message, file = m.File, line = m.Line, column = m.Column }).ToList();
            var warnings = messages.Where(m => !m.IsError).Select(m => (object)new { message = m.Message, file = m.File, line = m.Line, column = m.Column }).ToList();
            return new
            {
                success = (bool?)Maxymum.Mcp.Editor.Unity.UnityEventBridge.LastCompilationSucceeded,
                errorCount = (int?)errors.Count,
                warningCount = (int?)warnings.Count,
                errors,
                warnings,
                finishedUtc = Maxymum.Mcp.Editor.Unity.UnityEventBridge.LastCompilationFinishedUtc.ToString("o"),
                note
            };
        }

        [McpTool("Wait for a console log matching a regex pattern. Useful after entering play mode.")]
        public static Task<object> WaitForLogMatch(
            [McpDescription("Regex pattern")] string pattern,
            [McpDescription("'All', 'Error', 'Warning', or 'Log'. Default 'All'.")] string logType = "All",
            [McpDescription("Timeout seconds. Default 60.")] [McpRange(1, 600)] int timeoutSeconds = 60,
            CancellationToken cancellationToken = default)
        {
            var tcs = new TaskCompletionSource<object>();
            var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            Regex regex;

            try
            {
                regex = new Regex(pattern, RegexOptions.Compiled);
            }
            catch (Exception ex)
            {
                tcs.SetResult(ToolError.InvalidArgument($"Invalid regex pattern: {ex.Message}"));
                return tcs.Task;
            }

            var matches = new List<object>();

            Action<string, string, LogType> handler = null;
            handler = (message, stackTrace, type) =>
            {
                var typeStr = LogTypeToString(type);
                if (logType != "All" && !typeStr.Equals(logType, StringComparison.OrdinalIgnoreCase))
                    return;

                if (!regex.IsMatch(message))
                    return;

                matches.Add(new
                {
                    message,
                    stackTrace,
                    logType = typeStr
                });

                UnityEventBridge.LogMessageReceived -= handler;
                cts.Dispose();

                tcs.TrySetResult(new
                {
                    matched = true,
                    matchCount = matches.Count,
                    entries = matches
                });
            };

            cts.Token.Register(() =>
            {
                UnityEventBridge.LogMessageReceived -= handler;
                if (cancellationToken.IsCancellationRequested)
                {
                    tcs.TrySetResult(McpToolResult.Error("Cancelled while waiting for log match", kind: "Cancelled"));
                    return;
                }
                tcs.TrySetResult(new
                {
                    matched = false,
                    matchCount = matches.Count,
                    entries = matches,
                    note = $"No log matching '{pattern}' appeared within {timeoutSeconds}s"
                });
            });

            UnityEventBridge.LogMessageReceived += handler;
            return tcs.Task;
        }

        [McpTool("Wait for Unity play mode to reach a target state.")]
        public static async Task<object> WaitForPlayMode(
            [McpDescription("'EnteredPlayMode', 'EnteredEditMode', 'ExitingPlayMode', 'ExitingEditMode'")] string targetState,
            [McpDescription("Timeout seconds. Default 30.")] [McpRange(1, 600)] int timeoutSeconds = 30,
            CancellationToken cancellationToken = default)
        {
            if (!Enum.TryParse<PlayModeStateChange>(targetState, ignoreCase: true, out var target)
                || !Enum.IsDefined(typeof(PlayModeStateChange), target))
            {
                return ToolError.InvalidArgument("targetState", targetState,
                    allowed: new[] { "EnteredPlayMode", "EnteredEditMode", "ExitingPlayMode", "ExitingEditMode" });
            }

            // Return at once when already in the target state, or the wait would time out.
            var settled = !EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isPlaying;
            if (settled && ((target == PlayModeStateChange.EnteredEditMode && !EditorApplication.isPlaying)
                            || (target == PlayModeStateChange.EnteredPlayMode && EditorApplication.isPlaying && EditorApplication.isPlayingOrWillChangePlaymode)))
            {
                return new
                {
                    state = target.ToString(),
                    isPlaying = EditorApplication.isPlaying,
                    isPaused = EditorApplication.isPaused,
                    note = "Already in that state; nothing to wait for."
                };
            }

            var tcs = new TaskCompletionSource<object>();
            var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

            Action<PlayModeStateChange> handler = null;
            handler = (state) =>
            {
                if (state != target) return;

                UnityEventBridge.PlayModeChanged -= handler;
                cts.Dispose();

                tcs.TrySetResult(new
                {
                    state = state.ToString(),
                    isPlaying = EditorApplication.isPlaying,
                    isPaused = EditorApplication.isPaused
                });
            };

            cts.Token.Register(() =>
            {
                UnityEventBridge.PlayModeChanged -= handler;
                if (cancellationToken.IsCancellationRequested)
                    tcs.TrySetResult(McpToolResult.Error($"Cancelled while waiting for {targetState}", kind: "Cancelled"));
                else
                    tcs.TrySetResult(McpToolResult.Error($"Play mode did not reach {targetState} in time.",
                        hint: "Something may be blocking the transition (a modal dialog, a compile error, a script hanging in Awake). Check the Console, then wait again with a longer timeoutSeconds.",
                        kind: "Timeout"));
            });

            UnityEventBridge.PlayModeChanged += handler;
            return await tcs.Task;
        }

        [McpTool("Wait for a duration. Useful to let the game settle after entering play mode before checking logs.")]
        public static async Task<object> WaitForSeconds(
            [McpDescription("Seconds to wait. Max 60.")] [McpRange(0.1f, 60f)] float seconds = 5,
            CancellationToken cancellationToken = default)
        {
            seconds = Mathf.Clamp(seconds, 0.1f, 60f);
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds), cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return McpToolResult.Error($"Cancelled while waiting {seconds:F1}s", kind: "Cancelled");
            }
            return $"Waited {seconds:F1} seconds";
        }

        [McpTool("Capture a debug snapshot: error counts, recent error logs, compile status, play state.")]
        public static object Snapshot(
            [McpDescription("Recent error logs to include. Default 10.")] [McpRange(0, 100)] int recentErrorCount = 10)
        {
            LogEntriesBridge.GetCountsByType(out int errors, out int warnings, out int logs);

            return new
            {
                isCompiling = Maxymum.Mcp.Editor.Unity.SafeEditorState.IsCompilingForReport(),
                isPlaying = EditorApplication.isPlaying,
                isPaused = EditorApplication.isPaused,
                errorCount = errors,
                warningCount = warnings,
                logCount = logs,
                // NullValueHandling.Ignore drops this when errors == 0
                recentErrors = errors > 0 ? ConsoleTools.GetRecentErrors(recentErrorCount) : null
            };
        }

        static string LogTypeToString(LogType type)
        {
            switch (type)
            {
                case LogType.Error:
                case LogType.Assert:
                case LogType.Exception:
                    return "Error";
                case LogType.Warning:
                    return "Warning";
                default:
                    return "Log";
            }
        }
    }
}
