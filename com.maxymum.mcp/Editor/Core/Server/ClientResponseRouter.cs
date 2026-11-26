// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Core.Server
{
    // Pending server to client requests by id. Clearing it strands every request in flight.
    [NoAutoStaticsCleanup]
    internal static partial class ClientResponseRouter
    {
        private const string ServerRequestIdPrefix = "srv-";

        private static int s_nextId;
        // New on every reload and ClearAll. Sessions outlive a reload, so a restarted counter would reuse ids and a stale answer could approve the wrong question.
        private static string s_epoch = NewEpoch();
        private static readonly ConcurrentDictionary<string, (TaskCompletionSource<JObject> Tcs, CancellationTokenSource Cts, string SessionId)> s_pending =
            new ConcurrentDictionary<string, (TaskCompletionSource<JObject>, CancellationTokenSource, string)>();

        private static string NewEpoch() => Guid.NewGuid().ToString("N").Substring(0, 12);

        /// <summary>Register a request awaiting the client's answer. With a session id, only that session's answer resolves it.</summary>
        public static (string requestId, Task<JObject> response) CreatePending(TimeSpan timeout, string sessionId = null)
        {
            var id = $"{ServerRequestIdPrefix}{s_epoch}-{Interlocked.Increment(ref s_nextId)}";
            var tcs = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            var cts = new CancellationTokenSource(timeout);

            s_pending[id] = (tcs, cts, sessionId);

            cts.Token.Register(() =>
            {
                if (s_pending.TryRemove(id, out var removed))
                {
                    removed.Tcs.TrySetException(new TimeoutException(
                        $"Client did not respond to server request '{id}' within {timeout.TotalSeconds}s"));
                    removed.Cts.Dispose();
                }
            }, useSynchronizationContext: false);

            return (id, tcs.Task);
        }

        /// <summary>Resolve the pending request with this answer, unless the request was asked on another session.</summary>
        public static void HandleResponse(JToken id, JObject message, string sessionId = null)
        {
            var idStr = id.Value<string>();
            if (idStr == null || !s_pending.TryGetValue(idStr, out var entry)) return;
            if (entry.SessionId != null && !string.Equals(entry.SessionId, sessionId, StringComparison.Ordinal))
            {
                McpLogger.Warn($"[Maxymum MCP] Dropped an answer to '{idStr}' from a session it was not asked on.");
                return;
            }
            if (s_pending.TryRemove(idStr, out entry))
            {
                entry.Cts.Dispose();
                entry.Tcs.TrySetResult(message);
            }
        }

        /// <summary>End a pending request as though the client cancelled it.</summary>
        public static bool Withdraw(string requestId)
        {
            if (requestId == null || !s_pending.TryRemove(requestId, out var entry)) return false;
            entry.Cts.Dispose();
            entry.Tcs.TrySetResult(new JObject { ["result"] = new JObject { ["action"] = "cancel" } });
            return true;
        }

        /// <summary>Fail every pending request before a domain reload.</summary>
        public static void ClearAll()
        {
            foreach (var key in s_pending.Keys)
            {
                if (s_pending.TryRemove(key, out var entry))
                {
                    try { entry.Tcs.TrySetException(new ObjectDisposedException("McpServer", "Domain reloaded before client responded")); } catch { }
                    try { entry.Cts.Dispose(); } catch { }
                }
            }
            s_nextId = 0;
            s_epoch = NewEpoch();
        }
    }
}
