// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp.Core.Server;
using Newtonsoft.Json.Linq;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>What a gate is asked about one tool call arriving over the transport.</summary>
    internal readonly struct ToolCallGateRequest
    {
        /// <summary>The bare registry name.</summary>
        public readonly string ToolName;
        public readonly JObject Arguments;
        /// <summary>The MCP session the call arrived on (<see cref="McpContext.SessionId"/>).</summary>
        public readonly string SessionId;
        /// <summary>The client's name from its initialize handshake, when it sent one.</summary>
        public readonly string ClientName;

        public ToolCallGateRequest(string toolName, JObject arguments, string sessionId = null, string clientName = null)
        {
            ToolName = toolName;
            Arguments = arguments ?? new JObject();
            SessionId = sessionId;
            ClientName = clientName;
        }
    }

    /// <summary>Approval hook for tool calls that need approval, because Editor/Core cannot see the tools assembly that asks the user. A call runs only when every gate returns null, and a gate that throws blocks it.</summary>
    // The registered gates. Clearing them would let a client's writes run unapproved.
    [NoAutoStaticsCleanup]
    internal static class ToolCallGate
    {
        private static readonly object s_lock = new object();
        private static Func<ToolCallGateRequest, CancellationToken, Task<McpToolResult>>[] s_gates =
            Array.Empty<Func<ToolCallGateRequest, CancellationToken, Task<McpToolResult>>>();

        /// <summary>Register a gate for the life of the domain. The same delegate twice is a no-op.</summary>
        internal static void Add(Func<ToolCallGateRequest, CancellationToken, Task<McpToolResult>> gate)
        {
            if (gate == null) throw new ArgumentNullException(nameof(gate));
            lock (s_lock)
            {
                if (Array.IndexOf(s_gates, gate) >= 0) return;
                var next = new Func<ToolCallGateRequest, CancellationToken, Task<McpToolResult>>[s_gates.Length + 1];
                s_gates.CopyTo(next, 0);
                next[next.Length - 1] = gate;
                s_gates = next;
            }
        }

        /// <summary>Ask every gate about a call that needs approval, and return the result that replaces it.</summary>
        internal static async Task<McpToolResult> CheckAsync(string toolName, JObject arguments, bool requiresApproval, CancellationToken ct)
        {
            if (!requiresApproval) return null;
            var gates = Volatile.Read(ref s_gates);
            var request = new ToolCallGateRequest(toolName, arguments, McpContext.SessionId, McpContext.ClientName);
            foreach (var gate in gates)
            {
                McpToolResult blocked;
                try { blocked = await gate(request, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    UnityEngine.Debug.LogException(ex);
                    return ToolError.Conflict(
                        $"The approval check for '{toolName}' failed in the Unity editor ({ex.GetType().Name}), " +
                        "so the tool did not run.",
                        "Nothing was changed. Try the call again; if it keeps failing, the Unity console has the error.");
                }
                if (blocked != null) return blocked;
            }
            return null;
        }

        /// <summary>Remove every gate until disposed, so a test sees only the gates it adds.</summary>
        internal static IDisposable IsolateForTests()
        {
            Func<ToolCallGateRequest, CancellationToken, Task<McpToolResult>>[] prior;
            lock (s_lock)
            {
                prior = s_gates;
                s_gates = Array.Empty<Func<ToolCallGateRequest, CancellationToken, Task<McpToolResult>>>();
            }
            return new Restore(prior);
        }

        private sealed class Restore : IDisposable
        {
            private Func<ToolCallGateRequest, CancellationToken, Task<McpToolResult>>[] _prior;
            public Restore(Func<ToolCallGateRequest, CancellationToken, Task<McpToolResult>>[] prior) => _prior = prior;
            public void Dispose()
            {
                var prior = Interlocked.Exchange(ref _prior, null);
                if (prior == null) return;
                lock (s_lock) s_gates = prior;
            }
        }
    }
}
