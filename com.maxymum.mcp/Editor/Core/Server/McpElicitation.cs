// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp.Core;
using Maxymum.Mcp.Core.Server;
using Newtonsoft.Json.Linq;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp
{
    [NoAutoStaticsCleanup]
    public static partial class McpElicitation
    {
        private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(120);

        internal static McpServer Server { get; set; }

        public static Task<McpElicitationResult> RequestAsync(string message, JObject requestedSchema, TimeSpan? timeout = null)
        {
            var sessionId = McpContext.SessionId;
            if (string.IsNullOrEmpty(sessionId))
                throw new InvalidOperationException("McpElicitation.RequestAsync must be called from within a tool method (no session context).");

            return RequestAsync(sessionId, message, requestedSchema, timeout);
        }

        /// <summary>
        /// Ask the client a question and wait for the answer. The question travels on the response
        /// stream of the request in progress when there is one for this session, else on the
        /// session's event stream.
        /// </summary>
        /// <param name="withdraw">Cancelling it withdraws the question. The client is sent
        /// <c>notifications/cancelled</c> for the request and the result is "cancel".</param>
        public static async Task<McpElicitationResult> RequestAsync(string sessionId, string message, JObject requestedSchema,
            TimeSpan? timeout = null, CancellationToken withdraw = default)
        {
            var server = Server;
            if (server == null)
                throw new InvalidOperationException("MCP server is not running.");

            var session = server.GetSession(sessionId);
            if (session == null)
                throw new InvalidOperationException($"Session '{sessionId}' not found.");

            if (!session.ClientDeclaredElicitation)
                McpLogger.Warn("[Maxymum MCP] The client did not declare the elicitation capability, so it may not show the question.");

            var send = ChannelFor(session);

            var actualTimeout = timeout ?? DefaultTimeout;
            var (requestId, responseTask) = ClientResponseRouter.CreatePending(actualTimeout, sessionId);

            var request = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = requestId,
                ["method"] = "elicitation/create",
                ["params"] = new JObject
                {
                    ["message"] = message,
                    ["requestedSchema"] = requestedSchema
                }
            };

            var json = request.ToString(Newtonsoft.Json.Formatting.None);

            try
            {
                await send(json);
            }
            catch (Exception ex)
            {
                ClientResponseRouter.Withdraw(requestId);
                throw new InvalidOperationException($"Failed to send elicitation request to client: {ex.Message}", ex);
            }

            McpLogger.Log($"[Maxymum MCP] Elicitation request '{requestId}' sent to session '{sessionId}': {message}");

            JObject responseMessage;
            using (withdraw.Register(() =>
                   {
                       if (!ClientResponseRouter.Withdraw(requestId)) return;
                       var cancelled = new JObject
                       {
                           ["jsonrpc"] = "2.0",
                           ["method"] = "notifications/cancelled",
                           ["params"] = new JObject { ["requestId"] = requestId, ["reason"] = "Withdrawn" }
                       };
                       _ = send(cancelled.ToString(Newtonsoft.Json.Formatting.None));
                   }))
            {
                responseMessage = await responseTask;
            }

            var result = responseMessage["result"] as JObject;
            var error = responseMessage["error"] as JObject;

            if (error != null)
            {
                McpLogger.Warn($"[Maxymum MCP] The client could not show a question ({requestId}): {error}");
                return new McpElicitationResult
                {
                    Action = "error",
                    Content = error
                };
            }

            if (result == null)
            {
                return new McpElicitationResult { Action = "error" };
            }

            var elicitationResult = new McpElicitationResult
            {
                Action = result["action"]?.Value<string>() ?? "error",
                Content = result["content"] as JObject
            };

            McpLogger.Log($"[Maxymum MCP] Elicitation '{requestId}' completed: action={elicitationResult.Action}");

            return elicitationResult;
        }
    }

    public static partial class McpElicitation
    {
        /// <summary>Choose how a message reaches the session, preferring the request's own response stream.</summary>
        internal static Func<string, Task> ChannelFor(SessionState session)
        {
            var requestStream = McpContext.RequestStream;
            if (requestStream != null && string.Equals(requestStream.SessionId, session.Id, StringComparison.Ordinal))
            {
                var eventStream = session.GetOpenConnections().FirstOrDefault();
                return json =>
                {
                    if (requestStream.TryEnqueue(json)) return Task.CompletedTask;
                    if (eventStream == null)
                        throw new InvalidOperationException($"Session '{session.Id}' has no open event stream.");
                    return eventStream.WriteEventAsync(json);
                };
            }
            var connection = session.GetOpenConnections().FirstOrDefault();
            if (connection == null)
                throw new InvalidOperationException($"Session '{session.Id}' has no open event stream.");
            return async json =>
            {
                try { await connection.WriteEventAsync(json); }
                catch { connection.IsOpen = false; throw; }
            };
        }
    }

    public sealed class McpElicitationResult
    {
        public string Action { get; set; }
        public JObject Content { get; set; }

        public bool IsAccepted => Action == "accept";
        public bool IsDeclined => Action == "decline";
        public bool IsCancelled => Action == "cancel";
    }
}
