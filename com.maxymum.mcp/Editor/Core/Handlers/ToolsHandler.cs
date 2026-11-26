// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp.Core.JsonRpc;
using Maxymum.Mcp.Core.Registration;
using Maxymum.Mcp.Core.Serialization;
using Maxymum.Mcp.Core.Server;
using Newtonsoft.Json.Linq;

namespace Maxymum.Mcp.Core.Handlers
{
    internal sealed class ToolsHandler
    {
        private readonly Func<IReadOnlyList<CoreToolRegistration>> _getTools;
        private readonly Func<string, CoreToolRegistration> _findTool;

        public ToolsHandler(Func<IReadOnlyList<CoreToolRegistration>> getTools, Func<string, CoreToolRegistration> findTool)
        {
            _getTools = getTools;
            _findTool = findTool;
        }

        public void Register(JsonRpcRouter router)
        {
            router.RegisterRequest("tools/list", HandleList);
            router.RegisterRequest("tools/call", HandleCall);
            router.RegisterRequest(Maxymum.Mcp.Editor.Unity.TransportCallRecords.OutcomeMethod, HandleOutcome);
        }

        /// <summary>Answer the relay's question about one of the asking session's own calls, without running a tool.</summary>
        private static async Task<JsonRpcResponse> HandleOutcome(JToken id, JObject @params)
        {
            var sessionId = McpContext.SessionId;
            var requestId = @params?["requestId"];
            if (string.IsNullOrEmpty(sessionId) || requestId == null)
                return JsonRpcResponse.Failure(id, JsonRpcError.InvalidParams,
                    "Ask with the session the call was made on, and its id as params.requestId.");
            // The records restore from SessionState, a main thread API.
            var outcome = await Maxymum.Mcp.Editor.Unity.Threading.MainThreadDispatcher.InvokeAsync(
                () => Maxymum.Mcp.Editor.Unity.TransportCallRecords.Outcome(sessionId, requestId));
            return JsonRpcResponse.Success(id, outcome);
        }

        private Task<JsonRpcResponse> HandleList(JToken id, JObject @params)
        {
            var tools = new JArray();

            foreach (var tool in _getTools())
            {
                var entry = new JObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["inputSchema"] = tool.InputSchema
                };

                // Advertising an output schema commits every call to conforming structuredContent.
                if (tool.OutputSchema != null)
                    entry["outputSchema"] = tool.OutputSchema;

                // Always send annotations, or a client prompts on every call.
                entry["annotations"] = new JObject
                {
                    ["readOnlyHint"] = McpToolAnnotations.IsReadOnly(tool.Effect, tool.RequiresApproval),
                    ["destructiveHint"] = McpToolAnnotations.IsDestructive(tool.Effect, tool.RequiresApproval, tool.Undoable),
                };

                tools.Add(entry);
            }

            // Claude Code follows nextCursor for at most 20 pages, which sets ToolsPageSize. The cursor fingerprints the list.
            var fingerprint = ListFingerprint(tools);
            int offset = 0;
            var cursor = @params?["cursor"]?.Value<string>();
            if (cursor != null && !TryReadCursor(cursor, fingerprint, tools.Count, out offset))
                return Task.FromResult(JsonRpcResponse.Failure(id, JsonRpcError.InvalidParams,
                    "The cursor does not match the current tool list (it changed, or the cursor is not one this server gave). List the tools again without a cursor."));

            var page = new JArray(tools.Skip(offset).Take(ToolsPageSize));
            var result = new JObject { ["tools"] = page };
            if (offset + page.Count < tools.Count)
                result["nextCursor"] = MakeCursor(offset + page.Count, fingerprint);
            return Task.FromResult(JsonRpcResponse.Success(id, result));
        }

        internal const int ToolsPageSize = 100;

        static string MakeCursor(int offset, ulong fingerprint) =>
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{offset}:{fingerprint:x16}"));

        static bool TryReadCursor(string cursor, ulong fingerprint, int count, out int offset)
        {
            offset = 0;
            try
            {
                var parts = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(cursor)).Split(':');
                return parts.Length == 2
                       && int.TryParse(parts[0], out offset) && offset > 0 && offset < count
                       && parts[1] == fingerprint.ToString("x16");
            }
            catch (FormatException)
            {
                return false;
            }
        }

        // FNV-1a over the names in order, so the same list gives the same value in every process.
        static ulong ListFingerprint(JArray tools)
        {
            ulong hash = 14695981039346656037UL;
            foreach (var tool in tools)
            {
                foreach (var c in (tool["name"]?.Value<string>() ?? "") + "\n")
                {
                    hash ^= c;
                    hash *= 1099511628211UL;
                }
            }
            return hash;
        }

        private async Task<JsonRpcResponse> HandleCall(JToken id, JObject @params)
        {
            // A call that may change something is recorded, so the relay can ask about it after a reload.
            // A read only call is not, because the relay sends it again.
            var name = @params?["name"]?.Value<string>();
            var tool = string.IsNullOrEmpty(name) ? null : _findTool(name);
            var record = tool != null && !McpToolAnnotations.IsReadOnly(tool.Effect, tool.RequiresApproval)
                ? Maxymum.Mcp.Editor.Unity.TransportCallRecords.Begin(McpContext.SessionId, id, name)
                : null;
            if (record == null) return await HandleCallCore(id, @params);

            JsonRpcResponse response = null;
            try
            {
                response = await HandleCallCore(id, @params);
                return response;
            }
            finally
            {
                if (response != null) Maxymum.Mcp.Editor.Unity.TransportCallRecords.Finish(record, response);
                else Maxymum.Mcp.Editor.Unity.TransportCallRecords.Abandon(record);
            }
        }

        private async Task<JsonRpcResponse> HandleCallCore(JToken id, JObject @params)
        {
            var name = @params?["name"]?.Value<string>();
            if (string.IsNullOrEmpty(name))
            {
                return JsonRpcResponse.Failure(id, JsonRpcError.InvalidParams, "Missing tool name");
            }

            var tool = _findTool(name);
            if (tool == null)
            {
                var visible = (_getTools() ?? Array.Empty<CoreToolRegistration>()).Select(t => t.Name);
                // The MCP spec answers an unknown tool with InvalidParams, since tools/call itself exists.
                return JsonRpcResponse.Failure(id, JsonRpcError.InvalidParams,
                    $"Unknown tool: {name}." + Maxymum.Mcp.Editor.ToolNameSuggester.DidYouMean(name, visible));
            }

            var arguments = @params["arguments"] as JObject ?? new JObject();

            // The progress token is AsyncLocal, so it ends with this request and needs no clearing.
            var progressToken = (@params["_meta"] as JObject)?["progressToken"];
            if (progressToken != null
                && (progressToken.Type == JTokenType.String || progressToken.Type == JTokenType.Integer))
            {
                McpContext.SetProgressToken(progressToken);
            }

            var requestId = id?.ToString();
            var cts = CancellationRegistry.Begin(requestId);

            // A dropped connection cancels the call. Disposing this before End waits out a running callback.
            var connectionClosed = McpContext.ConnectionClosed;
            var onConnectionClosed = connectionClosed.CanBeCanceled
                ? connectionClosed.Register(() =>
                {
                    try { cts.Cancel(); }
                    catch (ObjectDisposedException) { }
                })
                : default;

            try
            {
                if (tool.PrecheckHandler != null)
                {
                    McpToolResult precheckResult = null;
                    try { precheckResult = await tool.PrecheckHandler(arguments, cts.Token); }
                    catch (OperationCanceledException) when (cts.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        // A failing precheck never blocks the tool, which runs its own checks.
                        McpLogger.Warn($"[Maxymum MCP] The early check for '{name}' failed, so the tool runs its own checks: {ex.Message}");
                    }
                    if (precheckResult != null && precheckResult.IsError)
                    {
                        var precheckObj = McpJsonSerializer.SerializeToJObject(precheckResult);
                        return JsonRpcResponse.Success(id, precheckObj);
                    }
                }

                // Ask before taking the reload lock, so a person deciding does not hold off the compile.
                var gated = await Maxymum.Mcp.Editor.Unity.ToolCallGate.CheckAsync(
                    name, arguments, tool.RequiresApproval, cts.Token);
                if (gated != null)
                    return JsonRpcResponse.Success(id, McpJsonSerializer.SerializeToJObject(gated));

                // Hold off a queued reload that would kill this call. The call still runs without the lock.
                var reloadLock = Maxymum.Mcp.Editor.Unity.DomainReloadLock
                    .ShouldLock(name, tool.RequiresApproval)
                    && await Maxymum.Mcp.Editor.Unity.DomainReloadLock.TryAcquireAsync();
                try
                {
                    // A reload before this point leaves the call not run.
                    Maxymum.Mcp.Editor.Unity.TransportCallRecords.NoteHandedOver(
                        Maxymum.Mcp.Editor.Unity.TransportCallRecords.CurrentKey);
                    var toolResult = await tool.Handler(arguments, cts.Token);
                    var resultObj = McpJsonSerializer.SerializeToJObject(toolResult);
                    AttachStructuredContent(tool, toolResult, resultObj);
                    return JsonRpcResponse.Success(id, resultObj);
                }
                finally
                {
                    if (reloadLock) Maxymum.Mcp.Editor.Unity.DomainReloadLock.ReleaseFromAnyThread();
                    // Arm the hint for the next call if this tool queues a reload.
                    Maxymum.Mcp.Editor.Unity.DomainReloadLock.NoteToolCompleted(name);
                }
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                // A closed connection or a server shutdown cancels too, so this result is not recorded as the outcome.
                Maxymum.Mcp.Editor.Unity.TransportCallRecords.Interrupt(Maxymum.Mcp.Editor.Unity.TransportCallRecords.CurrentKey);
                var errorResult = McpToolResult.Error("Tool call cancelled by client", kind: "Cancelled", tool: name);
                var resultObj = McpJsonSerializer.SerializeToJObject(errorResult);
                return JsonRpcResponse.Success(id, resultObj);
            }
            catch (Exception ex)
            {
                McpLogger.Error($"[Maxymum MCP] The tool '{name}' failed. {ex}");
                var cause = ex.InnerException ?? ex;
                var errorResult = Maxymum.Mcp.Editor.ToolError.Unexpected(cause, name);
                var resultObj = McpJsonSerializer.SerializeToJObject(errorResult);
                return JsonRpcResponse.Success(id, resultObj);
            }
            finally
            {
                onConnectionClosed.Dispose();
                CancellationRegistry.End(requestId, cts);
            }
        }

        /// <summary>
        /// Attach the first text block as structuredContent for a tool with an outputSchema, as MCP requires.
        /// Errors and text that is not a JSON object are skipped.
        /// </summary>
        private static void AttachStructuredContent(CoreToolRegistration tool, McpToolResult toolResult, JObject resultObj)
        {
            if (tool?.OutputSchema == null || toolResult == null || resultObj == null) return;
            if (toolResult.IsError) return;

            var text = toolResult.Content != null && toolResult.Content.Count > 0
                ? toolResult.Content[0]?.Text
                : null;
            if (string.IsNullOrWhiteSpace(text)) return;

            try
            {
                var parsed = JToken.Parse(text);
                if (parsed is JObject obj) resultObj["structuredContent"] = obj;
            }
            catch (Newtonsoft.Json.JsonException)
            {
                // Not JSON, so only the text goes out.
            }
        }
    }
}
