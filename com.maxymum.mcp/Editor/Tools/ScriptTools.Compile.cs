// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    internal static partial class ScriptTools
    {
        // The script write tools all funnel through WriteAndReportAsync. Inside batch_execute
        // the write joins the open ToolBatch, so one compile covers every script change in the
        // batch and its diagnostics go in the batch result. A write called on its own runs a
        // single inline batch and reports its compile diagnostics in its own result.

        [McpTool("Scan script content against this Unity version's [Obsolete] catalog (built by reflecting UnityEngine/UnityEditor/Unity.* assemblies) and report deprecated API usage. Call BEFORE script_create / script_update / script_append / script_create_from_template — write tools reject 'high' confidence hits anyway, but round-tripping a rejected write costs a tool call. Returns { clean, violations: [{ api, line, message, replacement, confidence, isError }] }. 'high'=rejected by writes; 'low'=advisory.")]
        public static object CheckDeprecations(
            [McpDescription("Full script source to scan")] string content)
        {
            var violations = DeprecationCatalog.Scan(content ?? string.Empty);
            return new
            {
                clean = violations.Count == 0,
                unityVersion = Application.unityVersion,
                catalogEntryCount = DeprecationCatalog.EntryCount,
                violations = violations.Select(v => new
                {
                    api = v.Api,
                    line = v.Line,
                    message = v.Message,
                    replacement = v.Replacement,
                    confidence = v.Confidence,
                    isError = v.IsError,
                }).ToArray(),
            };
        }

        /// <summary>Block content with a high confidence deprecated API hit.</summary>
        /// <remarks>Low confidence hits are only reported by script_check_deprecations.</remarks>
        internal static McpToolResult CheckDeprecatedPatterns(string content)
        {
            var v = DeprecationCatalog.FirstBlocking(content);
            if (v == null) return null;

            var hit = v.Value;
            var replacementHint = !string.IsNullOrEmpty(hit.Replacement)
                ? $"Replace with {hit.Replacement}. "
                : (!string.IsNullOrEmpty(hit.Message) ? $"{hit.Message} " : "");
            return ToolError.InvalidArgument(
                $"Script uses deprecated API '{hit.Api}' on line {hit.Line}.",
                hint: replacementHint +
                      "Rejected at the tool layer because it would trigger Unity's UnityUpgradable " +
                      "auto-update popup or a CS0618 warning that the AI would otherwise have to clean " +
                      "up in a follow-up turn. Call script_check_deprecations before writing to catch " +
                      "these (and any 'low'-confidence advisories) without a round-trip.");
        }

        private static async Task<object> WriteAndReportAsync(string fullPath, string content, string successPrefix)
        {
            // Reject deprecated APIs before writing. Once the file is on disk the user gets the UnityUpgradable popup.
            var deprecated = CheckDeprecatedPatterns(content);
            if (deprecated != null) return deprecated;

            // Block structurally broken C# before writing, so it never costs a domain reload to discover.
            var syntax = CheckSyntaxForWrite(content);
            if (syntax != null) return syntax;

            // Mark the batch here, since FileSystemWatcher events can lag the write and skip the compile.
            if (ToolBatch.IsActive)
            {
                File.WriteAllText(fullPath, content);
                ToolBatch.MarkScriptsChanged(fullPath);
                return $"{successPrefix}. [Queued for batch compile. Diagnostics are reported when the enclosing batch_execute finishes.]";
            }

            await ToolBatch.BeginAsync();
            File.WriteAllText(fullPath, content);
            ToolBatch.MarkScriptsChanged(fullPath);
            var batch = await ToolBatch.EndAsync();
            if (batch.RecompiledAtAll)
                return $"{successPrefix}.\n\n{batch.FormattedBlock}";
            if (!string.IsNullOrEmpty(batch.Note))
                return $"{successPrefix}.\n\n{batch.Note}";
            return $"{successPrefix} (no recompilation triggered).";
        }

        [McpTool("Check for current compilation errors. Returns compile errors (not runtime Debug.LogError).")]
        public static object CompileCheck()
        {
            LogEntriesBridge.GetCountsByType(out var errorCount, out var warningCount, out var logCount);

            // Compile messages start with a path such as "Assets\Scripts\Foo.cs(10,5)".
            var compileErrors = new List<string>();
            var compileWarnings = new List<string>();
            using (var session = LogEntriesBridge.BeginRead())
            {
                for (int i = session.Count - 1; i >= 0 && (compileErrors.Count + compileWarnings.Count) < 50; i--)
                {
                    if (!session.TryReadEntry(i, out var message, out var mode)) continue;
                    if (string.IsNullOrEmpty(message)) continue;

                    var isCompileMessage = message.Contains(".cs(") || message.Contains("error CS") || message.Contains("warning CS");
                    if (!isCompileMessage) continue;

                    var logType = LogEntriesBridge.Classify(message, mode);
                    if (logType == "Error")
                        compileErrors.Add(message.Split('\n')[0]); // first line only
                    else if (logType == "Warning")
                        compileWarnings.Add(message.Split('\n')[0]);
                }
            }

            var assemblies = CompilationPipeline.GetAssemblies()
                .Select(asm => new { name = asm.name, sourceFiles = asm.sourceFiles.Length })
                .ToList();

            return new
            {
                isCompiling = Maxymum.Mcp.Editor.Unity.SafeEditorState.IsCompilingForReport(),
                errorCount,
                warningCount,
                logCount,
                compileErrors,
                compileWarnings,
                assemblies
            };
        }

        // Structured compile errors

        /// <summary>Note for a session with no completed compile, since zero recorded errors is not a clean compile.</summary>
        internal const string NoCompileRecordNote =
            "UNKNOWN — no compilation has completed since this editor session started, so there is "
          + "no compile result to report. errorCount/warningCount are 0 because nothing has been "
          + "recorded, NOT because the project is verified clean. To get a real answer compile one "
          + "file with script_compile_check (cheap, no domain reload). asset_refresh also works but "
          + "recompiles the project, and the resulting domain reload will interrupt any tool call "
          + "in flight — and in play mode it reloads the scene from disk.";

        [McpTool("Return structured compile errors + warnings from last compile as [{file, line, column, severity, message}]. More reliable than scraping console_get_logs. severity is 'Error' or 'Warning'. Empty list = clean, BUT only when lastCompilationUtc is present: if lastCompilationUtc/lastCompilationSucceeded are missing then nothing has compiled yet this session and the zero counts prove nothing — read the compileRecord field instead.")]
        public static object GetCompileErrors(
            [McpDescription("Include warnings (default true)")] bool includeWarnings = true)
        {
            return BuildCompileReport(
                UnityEventBridge.HasCompilationRecord,
                UnityEventBridge.LastCompilationSucceeded,
                UnityEventBridge.LastCompilationFinishedUtc,
                UnityEventBridge.LastCompilationMessages,
                includeWarnings,
                Maxymum.Mcp.Editor.Unity.SafeEditorState.IsCompilingForReport());
        }

        /// <summary>Build the compile report from the recorded compile state.</summary>
        /// <remarks>It is pure because an EditMode test cannot reach the state where nothing has compiled.</remarks>
        internal static object BuildCompileReport(
            bool known,
            bool succeeded,
            DateTime finishedUtc,
            IReadOnlyList<UnityEventBridge.CompilerMessageInfo> messages,
            bool includeWarnings,
            bool isCompiling)
        {
            var entries = new List<object>();
            int errorCount = 0, warningCount = 0;

            foreach (var msg in messages ?? (IReadOnlyList<UnityEventBridge.CompilerMessageInfo>)Array.Empty<UnityEventBridge.CompilerMessageInfo>())
            {
                if (msg.IsError) errorCount++;
                else warningCount++;

                if (!msg.IsError && !includeWarnings) continue;

                entries.Add(new
                {
                    file = msg.File,
                    line = msg.Line,
                    column = msg.Column,
                    severity = msg.IsError ? "Error" : "Warning",
                    message = msg.Message
                });
            }

            return new
            {
                errorCount,
                warningCount,
                isCompiling,
                // Null until a compile completes, so a default value never reads as a clean compile.
                lastCompilationSucceeded = known ? (bool?)succeeded : null,
                lastCompilationUtc = known ? finishedUtc.ToString("o") : null,
                compileRecord = known ? null : NoCompileRecordNote,
                entries
            };
        }
    }
}
