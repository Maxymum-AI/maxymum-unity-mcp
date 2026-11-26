// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Threading.Tasks;
using Maxymum.Mcp.Core.Handlers;
using Maxymum.Mcp.Core.Serialization;
using Maxymum.Mcp.Core.Server;
using Newtonsoft.Json.Linq;

namespace Maxymum.Mcp.Core.JsonRpc
{
    internal readonly struct ProcessResult
    {
        public readonly string ResponseJson;
        public readonly bool IsNotification;
        /// <summary>Session ID created by an `initialize` message within this request, if any.</summary>
        public readonly string NewSessionId;

        public ProcessResult(string responseJson, string newSessionId = null)
        {
            ResponseJson = responseJson;
            IsNotification = false;
            NewSessionId = newSessionId;
        }

        private ProcessResult(bool isNotification, string newSessionId)
        {
            ResponseJson = null;
            IsNotification = isNotification;
            NewSessionId = newSessionId;
        }

        public static ProcessResult Accepted => new ProcessResult(true, null);
        public static ProcessResult AcceptedWithSession(string sessionId) => new ProcessResult(true, sessionId);

        public ProcessResult WithSessionId(string sessionId)
        {
            if (sessionId == null) return this;
            return IsNotification
                ? new ProcessResult(true, sessionId)
                : new ProcessResult(ResponseJson, sessionId);
        }
    }

    internal sealed class JsonRpcProcessor
    {
        private readonly JsonRpcRouter _router;
        private readonly bool _logRequests;

        public JsonRpcProcessor(JsonRpcRouter router, bool logRequests = false)
        {
            _router = router;
            _logRequests = logRequests;
        }

        public async Task<ProcessResult> ProcessAsync(string body)
        {
            JToken parsed;
            try
            {
                parsed = JToken.Parse(body);
            }
            catch (Exception)
            {
                var error = JsonRpcResponse.Failure(null, JsonRpcError.ParseError, "Parse error");
                return new ProcessResult(McpJsonSerializer.Serialize(error));
            }

            if (parsed is JArray batch)
            {
                return await ProcessBatchAsync(batch);
            }

            if (parsed is JObject single)
            {
                return await ProcessSingleAsync(single);
            }

            var invalidReq = JsonRpcResponse.Failure(null, JsonRpcError.InvalidRequest, "Invalid request");
            return new ProcessResult(McpJsonSerializer.Serialize(invalidReq));
        }

        private async Task<ProcessResult> ProcessBatchAsync(JArray batch)
        {
            if (batch.Count == 0)
            {
                var error = JsonRpcResponse.Failure(null, JsonRpcError.InvalidRequest, "Empty batch");
                return new ProcessResult(McpJsonSerializer.Serialize(error));
            }

            var responses = new JArray();
            string newSessionId = null;
            foreach (var item in batch)
            {
                if (item is JObject obj)
                {
                    var result = await ProcessSingleAsync(obj);
                    if (result.NewSessionId != null)
                        newSessionId = result.NewSessionId;
                    if (!result.IsNotification && result.ResponseJson != null)
                    {
                        responses.Add(JToken.Parse(result.ResponseJson));
                    }
                }
            }

            if (responses.Count == 0)
                return newSessionId != null ? ProcessResult.AcceptedWithSession(newSessionId) : ProcessResult.Accepted;

            return new ProcessResult(responses.ToString(Newtonsoft.Json.Formatting.None), newSessionId);
        }

        private async Task<ProcessResult> ProcessSingleAsync(JObject message)
        {
            var id = message["id"];
            var method = message["method"]?.Value<string>();

            // No method means a client response, such as an elicitation answer.
            if (method == null)
            {
                if (id != null)
                {
                    // An answer resolves only a request asked on the session that posted it.
                    ClientResponseRouter.HandleResponse(id, message, Maxymum.Mcp.Core.Server.McpContext.SessionId);
                }
                return ProcessResult.Accepted;
            }

            var @params = (message["params"] as JObject) ?? new JObject();

            if (_logRequests)
            {
                McpLogger.Log($"[Maxymum MCP] {(id != null ? "Request" : "Notification")}: {method}");
            }

            if (id == null)
            {
                if (_router.TryGetNotificationHandler(method, out var notifHandler))
                {
                    try
                    {
                        await notifHandler(@params);
                    }
                    catch (Exception ex)
                    {
                        McpLogger.Warn($"[Maxymum MCP] Handling a client's '{method}' notification failed: {ex.Message}");
                    }
                }
                return ProcessResult.Accepted;
            }

            // A Begin/End scope gives each batched initialize its own AsyncLocal request id.
            var reqId = InitializeHandler.BeginRequest();
            ProcessResult result;
            if (_router.TryGetRequestHandler(method, out var handler))
            {
                try
                {
                    var response = await handler(id, @params);
                    result = new ProcessResult(McpJsonSerializer.Serialize(response));
                }
                catch (Exception ex)
                {
                    McpLogger.Error($"[Maxymum MCP] Handling a client's '{method}' request failed. {ex}");
                    var error = JsonRpcResponse.Failure(id, JsonRpcError.InternalError, ex.Message);
                    result = new ProcessResult(McpJsonSerializer.Serialize(error));
                }
            }
            else
            {
                var notFound = JsonRpcResponse.Failure(id, JsonRpcError.MethodNotFound, $"Method not found: {method}");
                result = new ProcessResult(McpJsonSerializer.Serialize(notFound));
            }

            var sessionId = InitializeHandler.EndRequest(reqId);
            return result.WithSessionId(sessionId);
        }
    }
}
