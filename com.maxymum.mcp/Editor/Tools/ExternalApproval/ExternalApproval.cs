// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp.Core.Server;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Settings;
using Maxymum.Mcp.Editor.Unity.Threading;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;
using SessionState = UnityEditor.SessionState;

namespace Maxymum.Mcp.Tools
{
    /// <summary>
    /// Ask the user through MCP elicitation before an MCP client's write runs. Only an accept with allow set lets it run.
    /// A client hanging up withdraws the question. Set _externalApprovalLevel to 0 in ProjectSettings/McpServerSettings.asset to turn it off.
    /// </summary>
    [InitializeOnLoad]
    // Call times per session live in SessionState, and the cache rebuilds from it on demand.
    [NoAutoStaticsCleanup]
    internal static class ExternalApproval
    {
        static ExternalApproval() => ToolCallGate.Add(GateAsync);

        const int KeepAliveSeconds = 15;
        static readonly TimeSpan AnswerTimeout = TimeSpan.FromMinutes(10);

        internal const string AllowField = "allow";
        internal const string AlwaysAllowField = "alwaysAllowInProject";
        internal const string ConfirmField = "confirm";

        // Last approved write per MCP session, for the quiet gap checkpoint. SessionState keeps it
        // across the reload of every script compile, which would otherwise trigger a spare checkpoint.
        const string LastCallKey = "MaxymumMcp.ExternalApproval.LastWriteUtc";
        static Dictionary<string, DateTime> s_lastCallUtc;

        static async Task<McpToolResult> GateAsync(ToolCallGateRequest call, CancellationToken ct)
        {
            // Batch steps bypass this gate, so judge each step, never the batch_execute call itself.
            var steps = await MainThreadDispatcher.InvokeAsync(() =>
                McpServerSettings.instance.AskExternalClients ? StepsToJudge(call, RequiresApprovalOf) : null);
            if (steps == null) return null;
            var batch = call.ToolName == McpToolNames.BatchExecute ? call.ToolName : null;
            foreach (var step in steps)
            {
                var refusal = await AskAsync(step, batch, ct);
                if (refusal != null) return refusal;
            }
            return await AllowAsync(call);
        }

        /// <summary>Ask about one call, and return the refusal when it may not run.</summary>
        static async Task<McpToolResult> AskAsync(ToolCallGateRequest call, string batch, CancellationToken ct)
        {
            var (verdict, canAlwaysAllow) = await MainThreadDispatcher.InvokeAsync(() =>
            {
                var session = McpServerBootstrap.Server?.GetSession(call.SessionId);
                return (Decide(call.ToolName,
                        ToolApprovalPolicy.IsProjectAlwaysAllowed(call.ToolName),
                        ToolApprovalPolicy.IsAutoApprovedUndoable(call.ToolName),
                        session?.ClientDeclaredElicitation == true),
                    ToolApprovalPolicy.CanAlwaysAllowTool(call.ToolName));
            });
            if (verdict == Verdict.Allow) return null;
            if (verdict == Verdict.CannotAsk) return CannotAsk(call.ToolName, batch);

            var question = BuildQuestion(call, canAlwaysAllow);
            McpElicitationResult answer;
            using (var stopKeepAlive = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var keepAlive = KeepAliveAsync(call, stopKeepAlive.Token);
                try
                {
                    answer = await McpElicitation.RequestAsync(call.SessionId, question.Message, question.Schema,
                        AnswerTimeout, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    return NotApproved(call.ToolName, batch, $"the question could not be asked ({ex.Message})");
                }
                finally
                {
                    stopKeepAlive.Cancel();
                    try { await keepAlive; } catch (OperationCanceledException) { }
                }
            }
            ct.ThrowIfCancellationRequested();

            var decision = ReadAnswer(answer, canAlwaysAllow, question.TypedWord);
            if (decision.AlwaysAllow)
                await MainThreadDispatcher.InvokeAsync(() => McpServerSettings.instance.AddAlwaysAllowed(call.ToolName));
            if (decision.Allow) return null;
            return answer?.IsDeclined == true
                ? Declined(call.ToolName, batch)
                : NotApproved(call.ToolName, batch, decision.Reason);
        }

        /// <summary>Send progress while the question is open, when the client asked for progress.</summary>
        static async Task KeepAliveAsync(ToolCallGateRequest call, CancellationToken stop)
        {
            var progressToken = McpContext.ProgressToken;
            if (progressToken == null) return;
            var started = DateTime.UtcNow;
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(KeepAliveSeconds), stop);
                await McpNotify.ProgressAsync(call.SessionId, progressToken, (DateTime.UtcNow - started).TotalSeconds,
                    null, $"Waiting for approval: {call.ToolName}");
            }
        }

        /// <summary>Tell whether the registered tool needs approval. Runs on the main thread.</summary>
        static bool? RequiresApprovalOf(string toolName) => McpServerBootstrap.Server?.FindTool(toolName)?.RequiresApproval;

        /// <summary>
        /// List the calls to ask about, which are the call itself or each step of a batch_execute
        /// that needs approval. A step naming no tool this server has is asked about, which fails
        /// closed. A step with no name is skipped, and the batch reports it. A batch_execute named
        /// as a step is one step, because the batch refuses it as nested and none of its steps run.
        /// </summary>
        internal static List<ToolCallGateRequest> StepsToJudge(ToolCallGateRequest call, Func<string, bool?> requiresApproval)
        {
            if (call.ToolName != McpToolNames.BatchExecute)
                return new List<ToolCallGateRequest> { call };
            var steps = new List<ToolCallGateRequest>();
            // Read calls as the binder binds them, so a JSON string of calls cannot skip approval.
            var calls = UnityToolRegistration.BatchCalls(call.Arguments);
            if (calls == null) return steps; // the batch refuses a missing list itself
            foreach (var entry in calls.OfType<JObject>())
            {
                var name = entry["name"]?.Value<string>();
                if (string.IsNullOrEmpty(name) || requiresApproval(name) == false) continue;
                steps.Add(new ToolCallGateRequest(name, entry["arguments"] as JObject ?? new JObject(),
                    call.SessionId, call.ClientName));
            }
            return steps;
        }

        internal enum Verdict { Allow, Ask, CannotAsk }

        /// <summary>Decide whether a call runs unasked, is asked about, or cannot be asked.</summary>
        internal static Verdict Decide(string toolName, bool projectAlwaysAllowed, bool autoApprovedUndoable,
            bool clientCanAsk)
        {
            if (ToolApprovalPolicy.ResolveAutoApproval(toolName, projectAlwaysAllowed, autoApprovedUndoable))
                return Verdict.Allow;
            return clientCanAsk ? Verdict.Ask : Verdict.CannotAsk;
        }

        internal readonly struct Question
        {
            public readonly string Message;
            public readonly JObject Schema;
            /// <summary>The word the user must type to allow the call, when one is needed.</summary>
            public readonly string TypedWord;

            public Question(string message, JObject schema, string typedWord)
            {
                Message = message;
                Schema = schema;
                TypedWord = typedWord;
            }
        }

        /// <summary>
        /// Build the question for one call. The schema holds only <c>type</c>, <c>properties</c> and
        /// <c>required</c>, and each field only <c>type</c>, <c>title</c>, <c>description</c> and
        /// <c>default</c>, because some clients reject any other key and cancel without a prompt.
        /// </summary>
        internal static Question BuildQuestion(ToolCallGateRequest call, bool canAlwaysAllow)
        {
            var client = string.IsNullOrEmpty(call.ClientName) ? "an MCP client" : call.ClientName;
            var message = new StringBuilder()
                .Append(Maxymum.Mcp.Core.Types.McpServerConfig.DefaultTitle)
                .Append(": requested by ").Append(client).Append(", allow ").Append(call.ToolName);
            var arguments = DescribeArguments(call.Arguments);
            if (arguments.Length > 0) message.Append(" with ").Append(arguments);
            message.Append(" in the Unity project?");

            var path = call.Arguments?["path"]?.Type == JTokenType.String ? call.Arguments["path"].Value<string>() : null;
            var warning = DestructiveConfirmation.WholeProjectWarning(call.ToolName, path);
            if (warning != null) message.Append(' ').Append(warning);
            var typedWord = DestructiveConfirmation.RequiresTypedConfirmation(call.ToolName, call.Arguments)
                ? DestructiveConfirmation.TypedConfirmationWord
                : null;

            var properties = new JObject
            {
                [AllowField] = new JObject
                {
                    ["type"] = "boolean",
                    ["title"] = $"Allow {call.ToolName}",
                    ["default"] = false,
                },
            };
            var required = new JArray(AllowField);
            if (canAlwaysAllow)
            {
                properties[AlwaysAllowField] = new JObject
                {
                    ["type"] = "boolean",
                    ["title"] = $"Always allow {call.ToolName} in this project",
                    ["description"] = "Adds the tool to the project's always-allow list, shared with everyone who uses this project.",
                    ["default"] = false,
                };
            }
            if (typedWord != null)
            {
                properties[ConfirmField] = new JObject
                {
                    ["type"] = "string",
                    ["title"] = $"Type {typedWord} to confirm",
                    ["description"] = "This call deletes the whole Assets folder.",
                };
                required.Add(ConfirmField);
            }
            var schema = new JObject
            {
                ["type"] = "object",
                ["properties"] = properties,
                ["required"] = required,
            };
            return new Question(message.ToString(), schema, typedWord);
        }

        /// <summary>Write the arguments as <c>key=value</c> pairs, each value cut to a readable length.</summary>
        internal static string DescribeArguments(JObject arguments)
        {
            if (arguments == null || !arguments.HasValues) return "";
            const int valueLimit = 120;
            const int totalLimit = 600;
            var parts = new List<string>();
            foreach (var property in arguments.Properties())
            {
                var value = property.Value.Type == JTokenType.String
                    ? property.Value.Value<string>()
                    : property.Value.ToString(Newtonsoft.Json.Formatting.None);
                if (value.Length > valueLimit) value = value.Substring(0, valueLimit) + "…";
                parts.Add($"{property.Name}={value}");
            }
            var text = string.Join(", ", parts);
            return text.Length > totalLimit ? text.Substring(0, totalLimit) + "…" : text;
        }

        internal readonly struct Decision
        {
            public readonly bool Allow;
            public readonly bool AlwaysAllow;
            /// <summary>Why the call may not run, when it may not.</summary>
            public readonly string Reason;

            public Decision(bool allow, bool alwaysAllow, string reason)
            {
                Allow = allow;
                AlwaysAllow = alwaysAllow;
                Reason = reason;
            }
        }

        /// <summary>
        /// Read an answer. Only an accept with <c>allow</c> true, plus the typed word when one is
        /// asked for, allows the call. Some clients answer accept with no content when they approve
        /// everything unseen.
        /// </summary>
        internal static Decision ReadAnswer(McpElicitationResult answer, bool canAlwaysAllow, string typedWord)
        {
            if (answer == null) return new Decision(false, false, "the client gave no answer");
            if (answer.IsDeclined) return new Decision(false, false, "the user declined it");
            if (answer.IsCancelled) return new Decision(false, false, "the question was dismissed");
            if (!answer.IsAccepted) return new Decision(false, false, "the client could not show the question");
            if (answer.Content?[AllowField]?.Type != JTokenType.Boolean || answer.Content[AllowField].Value<bool>() != true)
                return new Decision(false, false, "the answer did not allow it");
            if (typedWord != null
                && !string.Equals(answer.Content[ConfirmField]?.Value<string>()?.Trim(), typedWord, StringComparison.Ordinal))
                return new Decision(false, false, $"the answer did not type {typedWord}");
            var alwaysAllow = canAlwaysAllow
                && answer.Content[AlwaysAllowField]?.Type == JTokenType.Boolean
                && answer.Content[AlwaysAllowField].Value<bool>();
            return new Decision(true, alwaysAllow, null);
        }

        static string Subject(string toolName, string batch) => batch == null
            ? $"'{toolName}'"
            : $"Step '{toolName}' of {batch}";

        static string Outcome(string batch) => batch == null ? "did not run" : "means the batch did not run";

        static McpToolResult Declined(string toolName, string batch)
            => McpToolResult.Error(
                $"The user declined {Subject(toolName, batch)}, so it {Outcome(batch)}. Nothing was changed. " +
                "Do not retry it unchanged; ask the user what they want instead.",
                kind: "PermissionDenied");

        internal static McpToolResult NotApproved(string toolName, string batch, string reason)
            => McpToolResult.Error(
                $"{Subject(toolName, batch)} needs the user's approval and was not approved: {reason}. " +
                $"It {Outcome(batch)} and nothing was changed.",
                kind: "PermissionDenied");

        internal static McpToolResult CannotAsk(string toolName, string batch)
            => McpToolResult.Error(
                $"{Subject(toolName, batch)} needs the user's approval, and this client cannot show the approval " +
                $"question (it does not support MCP elicitation). It {Outcome(batch)} and nothing was changed. " +
                "Use a client that supports elicitation, or turn approval off by setting " +
                "_externalApprovalLevel: 0 in ProjectSettings/McpServerSettings.asset and reloading the editor.",
                kind: "PermissionDenied");

        /// <summary>Let the tool run, after a checkpoint when the client has been quiet a while.</summary>
        static async Task<McpToolResult> AllowAsync(ToolCallGateRequest call)
        {
            var job = await MainThreadDispatcher.InvokeAsync(() => CheckpointIfQuiet(call));
            if (job != null) await AwaitCheckpointAsync(job, call.ToolName);
            return null;
        }

        /// <summary>Wait for the quiet gap checkpoint taken before <paramref name="toolName"/> runs.
        /// One that was not taken is reported in the console, and the tool runs anyway.</summary>
        internal static async Task AwaitCheckpointAsync(Task<object> job, string toolName)
        {
            try
            {
                if ((await job) is McpToolResult err && err.IsError)
                    Debug.LogWarning($"[Maxymum MCP] Could not take a snapshot before {toolName}: {err.Content[0].Text}");
            }
            catch (Exception ex) { Debug.LogWarning($"[Maxymum MCP] Could not take a snapshot before {toolName}: {ex.Message}"); }
        }

        /// <summary>Start the checkpoint when one is due. Runs on the main thread.</summary>
        static Task<object> CheckpointIfQuiet(ToolCallGateRequest call)
        {
            var now = DateTime.UtcNow;
            var key = call.SessionId ?? "";
            s_lastCallUtc ??= ParseLastCalls(SessionState.GetString(LastCallKey, ""));
            var quiet = !s_lastCallUtc.TryGetValue(key, out var last)
                        || (now - last).TotalSeconds >= McpServerSettings.instance.ExternalCheckpointGapSeconds;
            s_lastCallUtc[key] = now;
            // A day old entry is quiet under any gap, and dropping it keeps one entry per live session.
            foreach (var stale in s_lastCallUtc.Where(kv => (now - kv.Value).TotalDays > 1).Select(kv => kv.Key).ToList())
                s_lastCallUtc.Remove(stale);
            SessionState.SetString(LastCallKey, FormatLastCalls(s_lastCallUtc));
            if (!quiet) return null;
            if (!McpServerBootstrap.AutoCheckpointEnabled || !GitCheckpointStore.IsGitAvailable) return null;
            if (CheckpointTools.ShouldSkipFirstAutoCheckpoint()) return null;
            return CheckpointTools.Create(GitCheckpointStore.NewAutoExternalName(call.ClientName));
        }

        // Stored as session=ticks pairs joined by semicolons. A session id is a hex GUID, so
        // neither separator can occur in one.
        internal static string FormatLastCalls(Dictionary<string, DateTime> lastCalls) =>
            string.Join(";", lastCalls.Select(kv => kv.Key + "=" + kv.Value.Ticks));

        internal static Dictionary<string, DateTime> ParseLastCalls(string stored)
        {
            var result = new Dictionary<string, DateTime>();
            foreach (var entry in (stored ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = entry.LastIndexOf('=');
                if (eq < 0 || !long.TryParse(entry.Substring(eq + 1), out var ticks)) continue;
                result[entry.Substring(0, eq)] = new DateTime(ticks, DateTimeKind.Utc);
            }
            return result;
        }

        internal static void ResetForTests() => s_lastCallUtc = null;
    }
}
