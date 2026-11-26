// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp;
using Maxymum.Mcp.Core.Registration;
using Maxymum.Mcp.Core.Server;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Threading;
using Newtonsoft.Json.Linq;
using UnityEditor;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    /// <summary>
    /// Runs a list of tool calls as one Undo entry, with optional rollback on failure.
    /// A transaction rolls back only Undo tracked tools, so it refuses any other tool up front.
    /// </summary>
    [McpToolGroup("Batch")]
    [AutoStaticsCleanup]
    internal static partial class BatchTools
    {
        // Tests swap in an isolated McpServer here and must restore it in teardown.
        internal static Func<McpServer> ServerResolver = () => McpServerBootstrap.Server;

        [McpTool(McpToolNames.BatchExecute,
                 "Run a sequence of tool calls in one Unity Undo group. Each call: {name, arguments} (same shape as tools/call's params). Sequential on the editor main thread. Returns per-call result array. stopOnError=true (default) aborts on first IsError. Cannot call itself. " +
                 "transactional=true rolls back all earlier mutations if any call fails (all-or-nothing); it rejects up front any non-undoable tool (asset/file/build/scene-save) since those can't be reverted — use checkpoint_create/restore for those. " +
                 "Default (transactional=false) groups mutations so the user can undo the whole sequence with one Ctrl+Z, but earlier successes are NOT auto-rolled-back on later failure.",
                 // A standing grant on the batch would cover whatever steps it runs.
                 RequiresApproval = true, AllowAlwaysAllow = false)]
        public static async Task<object> Execute(
            [McpDescription("Array of {name: string, arguments: object}. Each entry invokes one tool.")] JArray calls,
            [McpDescription("Abort on first failing call. Default true. False = run all, response includes every result.")] bool stopOnError = true,
            [McpDescription("Undo group name shown in Edit > Undo. Default 'Batch execute'.")] string undoGroupName = "Batch execute",
            [McpDescription("All-or-nothing. On any failure, revert every mutation done so far via the Undo stack. Rejected up front if any sub-call targets a non-undoable tool. Default false.")] bool transactional = false,
            CancellationToken cancellationToken = default)
        {
            if (calls == null || calls.Count == 0)
                return ToolError.InvalidArgument("calls must be a non-empty array");

            var server = ServerResolver?.Invoke();
            if (server == null)
                return ToolError.Conflict("MCP server is not running; cannot resolve sub-tools.");

            if (transactional)
            {
                var preflight = PreflightTransaction(calls, server);
                if (preflight != null)
                    return preflight;
            }

            var results = new JArray();
            int succeeded = 0;
            int failed = 0;
            bool stopped = false;
            // Index of the step that triggered the rollback, or -1 for none.
            int rolledBackAt = -1;
            string rolledBackName = null;

            // One compile for the whole batch, since a compile per write can reload the domain and kill the call.
            var compileBatch = Maxymum.Mcp.Editor.Unity.BatchResult.Empty;
            await Maxymum.Mcp.Editor.Unity.ToolBatch.BeginAsync();

            // Undo is not thread safe and the awaits below can resume off the main thread, so the group opens and closes there.
            var undoScope = await MainThreadDispatcher.InvokeAsync(() => ConditionalUndoGroup.Open());
            int undoGroup = undoScope.Group;

            try
            {
                for (int i = 0; i < calls.Count; i++)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        stopped = true;
                        break;
                    }

                    var call = calls[i] as JObject;
                    if (call == null)
                    {
                        results.Add(BuildCallError(i, null, "call entry must be an object {name, arguments}", "InvalidArgument"));
                        failed++;
                        if (transactional) { rolledBackAt = i; break; }
                        if (stopOnError) { stopped = true; break; }
                        continue;
                    }

                    var name = call["name"]?.Value<string>();
                    if (string.IsNullOrEmpty(name))
                    {
                        results.Add(BuildCallError(i, null, "each call requires a 'name' field", "InvalidArgument"));
                        failed++;
                        if (transactional) { rolledBackAt = i; break; }
                        if (stopOnError) { stopped = true; break; }
                        continue;
                    }

                    if (IsBatchRunner(name))
                    {
                        results.Add(BuildCallError(i, name, "nested batch_execute is not allowed", "Conflict"));
                        failed++;
                        if (transactional) { rolledBackAt = i; rolledBackName = name; break; }
                        if (stopOnError) { stopped = true; break; }
                        continue;
                    }

                    var tool = server.FindTool(name);
                    if (tool == null)
                    {
                        results.Add(BuildCallError(i, name, UnknownStepMessage, "NotFound", UnknownStepHint(name, StepCandidates(server))));
                        failed++;
                        if (transactional) { rolledBackAt = i; rolledBackName = name; break; }
                        if (stopOnError) { stopped = true; break; }
                        continue;
                    }

                    var arguments = call["arguments"] as JObject ?? new JObject();

                    McpToolResult subResult;
                    try
                    {
                        subResult = await tool.Handler(arguments, cancellationToken);
                    }
                    catch (System.OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        results.Add(BuildCallError(i, name, "batch cancelled by client", "Cancelled"));
                        stopped = true;
                        // A cancelled transaction still rolls back what it changed.
                        if (transactional) { rolledBackAt = i; rolledBackName = name; }
                        break;
                    }
                    catch (System.Exception ex)
                    {
                        var cause = ex.InnerException ?? ex;
                        // The step's message points to the Console, so log the details there.
                        Maxymum.Mcp.Core.McpLogger.Error($"[Maxymum MCP] The tool '{name}' failed in step {i} of a batch. {ex}");
                        results.Add(BuildCallError(i, name, ToolError.UnexpectedMessage(cause), ToolError.UnexpectedKind(cause),
                            ToolError.UnexpectedHint(cause)));
                        failed++;
                        if (transactional) { rolledBackAt = i; rolledBackName = name; break; }
                        if (stopOnError) { stopped = true; break; }
                        continue;
                    }

                    var entry = new JObject
                    {
                        ["index"] = i,
                        ["name"] = name,
                        ["success"] = !subResult.IsError,
                        ["output"] = ExtractOutput(subResult)
                    };
                    if (subResult.IsError)
                    {
                        entry["error"] = ParseErrorBody(subResult);
                        results.Add(entry);
                        failed++;
                        if (transactional) { rolledBackAt = i; rolledBackName = name; break; }
                        if (stopOnError) { stopped = true; break; }
                    }
                    else
                    {
                        results.Add(entry);
                        succeeded++;
                    }
                }
            }
            finally
            {
                // RevertAllDownToGroup also removes the group, so it replaces the collapse.
                if (transactional && rolledBackAt >= 0)
                    await MainThreadDispatcher.InvokeAsync(() => Undo.RevertAllDownToGroup(undoGroup));
                else
                    await MainThreadDispatcher.InvokeAsync(() => { undoScope.Close(undoGroupName); });

                // Always end the scope, or every later script write waits for a compile that never runs.
                // No cancellationToken, since EndAsync awaits a delay first and a cancel would leak the scope.
                try { compileBatch = await Maxymum.Mcp.Editor.Unity.ToolBatch.EndAsync(); }
                catch (System.Exception ex)
                {
                    // A compile failure must not replace the step results.
                    UnityEngine.Debug.LogWarning($"[Maxymum MCP] Compiling the batch's script changes failed: {ex.Message}");
                }
            }

            if (transactional && rolledBackAt >= 0)
            {
                return new
                {
                    transactional = true,
                    rolledBack = true,
                    failedAtIndex = rolledBackAt,
                    failedTool = rolledBackName,
                    message = "Transaction failed; all mutations were rolled back.",
                    totalCalls = calls.Count,
                    executedCalls = results.Count,
                    succeeded,
                    failed,
                    calls = results
                };
            }

            // Add the compile block only when a compile ran or timed out, so the model does not learn to skip it.
            if (compileBatch.RecompiledAtAll || !string.IsNullOrEmpty(compileBatch.Note))
            {
                return new
                {
                    totalCalls = calls.Count,
                    executedCalls = results.Count,
                    succeeded,
                    failed,
                    stopped,
                    stopOnError,
                    transactional,
                    calls = results,
                    compile = new
                    {
                        recompiled = compileBatch.RecompiledAtAll,
                        errorCount = compileBatch.ErrorCount,
                        warningCount = compileBatch.WarningCount,
                        // Full diagnostics spare the client a separate compile check after each batch.
                        diagnostics = string.IsNullOrEmpty(compileBatch.FormattedBlock)
                            ? compileBatch.Note
                            : compileBatch.FormattedBlock,
                    }
                };
            }

            return new
            {
                totalCalls = calls.Count,
                executedCalls = results.Count,
                succeeded,
                failed,
                stopped,
                stopOnError,
                transactional,
                calls = results
            };
        }

        /// <summary>Check every step of a transactional batch before any runs, since rollback covers only Undoable tools.</summary>
        private static McpToolResult PreflightTransaction(JArray calls, McpServer server)
        {
            var nonUndoable = new List<string>();

            for (int i = 0; i < calls.Count; i++)
            {
                if (!(calls[i] is JObject call))
                    return ToolError.InvalidArgument(
                        $"transactional batch: call[{i}] must be an object {{name, arguments}}");

                var name = call["name"]?.Value<string>();
                if (string.IsNullOrEmpty(name))
                    return ToolError.InvalidArgument(
                        $"transactional batch: call[{i}] requires a 'name' field");

                if (IsBatchRunner(name))
                    return ToolError.Conflict(
                        $"Step {i} of the batch is itself a batch, which is not allowed.",
                        hint: $"Put its steps in this {McpToolNames.BatchExecute} call directly.");

                var tool = server.FindTool(name);
                if (tool == null)
                    return ToolError.NotFound("Tool", name,
                        hint: "every sub-call must resolve to a tool before a transaction can start.");

                if (!tool.Undoable)
                    nonUndoable.Add(name);
            }

            if (nonUndoable.Count > 0)
            {
                return ToolError.InvalidArgument(
                    $"transactional batch contains non-undoable tool(s): {string.Join(", ", Dedupe(nonUndoable))}",
                    hint: "transactional batch only supports undoable scene-mutation tools; " +
                          "use a checkpoint (checkpoint_create / checkpoint_restore) for asset/file changes.");
            }

            return null;
        }

        private static IEnumerable<string> Dedupe(List<string> names)
        {
            var seen = new HashSet<string>();
            foreach (var n in names)
                if (seen.Add(n)) yield return n;
        }

        // The tool names go in the hint so the message stays short.
        internal const string UnknownStepMessage = "This step names a tool that does not exist.";

        private static string UnknownStepHint(string name, System.Collections.Generic.IEnumerable<string> candidates) =>
            $"There is no tool '{name}'." + ToolNameSuggester.DidYouMean(name, candidates);

        private static JObject BuildCallError(int index, string name, string message, string kind, string hint = null)
        {
            var entry = new JObject
            {
                ["index"] = index,
                ["success"] = false,
                ["error"] = new JObject
                {
                    ["kind"] = kind,
                    ["message"] = message
                }
            };
            if (hint != null) entry["error"]["hint"] = hint;
            if (!string.IsNullOrEmpty(name)) entry["name"] = name;
            return entry;
        }

        // Join every text block, since later blocks carry warnings. Images cannot travel in the text, so only their count is reported.
        private static JToken ExtractOutput(McpToolResult result)
        {
            if (result?.Content == null || result.Content.Count == 0) return null;
            var parts = new List<string>();
            int images = 0;
            foreach (var block in result.Content)
            {
                if (block == null) continue;
                if (block.Type == "image") { images++; continue; }
                if (!string.IsNullOrEmpty(block.Text)) parts.Add(block.Text);
            }
            if (images > 0)
                parts.Add($"[{images} image(s) not included: a batch result carries text only; call the tool on its own to get the image]");
            if (parts.Count == 0) return null;
            return parts.Count == 1 ? parts[0] : string.Join("\n", parts);
        }

        /// <summary>Parse a step's JSON error body back into an object.</summary>
        private static JToken ParseErrorBody(McpToolResult result)
        {
            if (result?.Content == null || result.Content.Count == 0) return null;
            var text = result.Content[0]?.Text;
            if (string.IsNullOrEmpty(text)) return null;
            try { return JToken.Parse(text); }
            catch { return new JObject { ["message"] = text }; }
        }

        /// <summary>Check whether a step names the batch runner in any spelling, so it is refused as nested.</summary>
        private static bool IsBatchRunner(string name) =>
            ToolNameSuggester.Normalize(name) == McpToolNames.BatchExecute;

        /// <summary>List the tool names a step's suggestion may offer, leaving out the batch runner.</summary>
        private static IEnumerable<string> StepCandidates(McpServer server) =>
            server.Tools
                .Where(t => t.Name != McpToolNames.BatchExecute)
                .Select(t => t.Name);
    }
}
