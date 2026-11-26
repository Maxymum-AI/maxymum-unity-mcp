// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>
    /// Describes the compile that ended a batch, as counts and the text a tool returns.
    /// </summary>
    internal sealed class BatchResult
    {
        public bool RecompiledAtAll { get; private set; }
        public int ErrorCount { get; private set; }
        /// <summary>Count of warnings other than deprecation warnings.</summary>
        public int WarningCount { get; private set; }
        /// <summary>The diagnostics as text, errors, deprecations and other warnings included.</summary>
        public string FormattedBlock { get; private set; }

        /// <summary>
        /// Says what the client must do when the batch produced no compile result, because the
        /// compile did not start or timed out. Empty when there was nothing to compile.
        /// </summary>
        public string Note { get; private set; }

        public static BatchResult Empty => new BatchResult
        {
            RecompiledAtAll = false,
            FormattedBlock = "",
        };

        /// <summary>Build the result for a compile Unity did not start in time.</summary>
        public static BatchResult StartTimedOut(int startTimeoutSeconds)
        {
            return new BatchResult
            {
                RecompiledAtAll = false,
                FormattedBlock = "",
                Note =
                    $"After the previous tool calls, a script recompile was requested but Unity did not start one " +
                    $"within {startTimeoutSeconds}s. The files are written to disk but have NOT been compiled or validated. " +
                    "This typically means the Unity editor is unfocused (auto-refresh gated on focus) or the project's auto-refresh " +
                    "setting is off. Do NOT assume the scripts compile — call `script_compile_check` (or `debug_wait_for_compilation`) " +
                    "next, once the user brings Unity back into focus.",
            };
        }

        /// <summary>Build the result for a compile Unity holds until Play mode stops.</summary>
        public static BatchResult DeferredUntilPlayModeEnds()
        {
            return new BatchResult
            {
                RecompiledAtAll = false,
                FormattedBlock = "",
                Note = PlayModeCompileDeferral.WrittenNote,
            };
        }

        /// <summary>Build the result for a compile that started but did not finish in time.</summary>
        public static BatchResult FinishTimedOut(int finishTimeoutSeconds)
        {
            return new BatchResult
            {
                RecompiledAtAll = false,
                FormattedBlock = "",
                Note =
                    $"After the previous tool calls, Unity started compiling but did not finish within {finishTimeoutSeconds}s. " +
                    "Either the project is very large or compile is stuck. Call `script_compile_check` or " +
                    "`debug_wait_for_compilation` next to verify before continuing.",
            };
        }

        public static BatchResult FromMessages(IReadOnlyList<UnityEventBridge.CompilerMessageInfo> messages)
        {
            var result = new BatchResult
            {
                RecompiledAtAll = true,
            };

            if (messages == null || messages.Count == 0)
            {
                result.FormattedBlock = "Compile clean (0 errors, 0 warnings).";
                return result;
            }

            foreach (var m in messages)
            {
                if (m.IsError) result.ErrorCount++;
                else if (!DiagnosticsFormatter.IsDeprecationWarning(m.Message)) result.WarningCount++;
            }

            result.FormattedBlock = DiagnosticsFormatter.Format(messages);
            return result;
        }

        /// <summary>Build the result from a dotnet build, with a note to call asset_refresh before using the new types through Unity APIs.</summary>
        public static BatchResult FromDotnet(DotnetBuilder.BuildResult build)
        {
            // Convert so both compile backends share one DiagnosticsFormatter output.
            var messages = new List<UnityEventBridge.CompilerMessageInfo>(build.Errors.Count + build.Warnings.Count);
            foreach (var d in build.Errors)
                messages.Add(new UnityEventBridge.CompilerMessageInfo
                {
                    File = d.File,
                    Line = d.Line,
                    Column = d.Column,
                    Message = $"error {d.Code}: {d.Message}",
                    IsError = true,
                });
            foreach (var d in build.Warnings)
                messages.Add(new UnityEventBridge.CompilerMessageInfo
                {
                    File = d.File,
                    Line = d.Line,
                    Column = d.Column,
                    Message = $"warning {d.Code}: {d.Message}",
                    IsError = false,
                });

            var result = FromMessages(messages);

            // Output locks follow a successful compile, so they are not reported as compile errors.
            if (build.OutputFileLocks.Count > 0)
            {
                var first = build.OutputFileLocks[0];
                var firstLine = ($"{first.Code}: {first.Message}").Split('\n')[0];
                if (firstLine.Length > 200) firstLine = firstLine.Substring(0, 197) + "...";
                var lockBlock =
                    $"[BUILD OUTPUT LOCKED ({build.OutputFileLocks.Count}) — NOT a problem in your code]\n" +
                    "  The source compiled; the build could not write its output because another process " +
                    "holds the file (an IDE build, antivirus, a second build). Transient: retry the write " +
                    "or call script_compile_check if you need a fresh result. Do not edit the script for this.\n" +
                    "  " + firstLine;
                // Append, since "Compile clean" stays true when only the output was locked.
                result.FormattedBlock = result.FormattedBlock + "\n\n" + lockBlock;
            }

            // Note is only for a batch with no compile result, so this goes in FormattedBlock.
            const string deferredImportNote =
                "Verified via `dotnet build` — Unity has NOT re-imported these scripts yet. " +
                "If a follow-up tool needs to use the new types via Unity APIs " +
                "(AddComponent<T>, FindObjectsByType<T>, etc.), call `asset_refresh` first.";
            if (string.IsNullOrEmpty(result.FormattedBlock))
                result.FormattedBlock = deferredImportNote;
            else
                result.FormattedBlock = result.FormattedBlock + "\n\n" + deferredImportNote;
            return result;
        }

        /// <summary>Build the result for a dotnet build that timed out.</summary>
        public static BatchResult DotnetTimedOut(int timeoutSeconds)
        {
            return new BatchResult
            {
                RecompiledAtAll = false,
                FormattedBlock = "",
                Note =
                    $"After the previous tool calls, `dotnet build` did not finish within {timeoutSeconds}s. " +
                    "The script files are written to disk but compile state was not verified. Call " +
                    "`script_compile_check` or `debug_wait_for_compilation` next to verify before continuing.",
            };
        }
    }
}
