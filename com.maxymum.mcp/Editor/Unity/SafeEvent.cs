// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

// Embedding into competing engines, tools, MCP servers/clients, or services is prohibited.
// See LICENSE.md for full terms. Converts to MIT three years after each release.

using System;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Raises a multicast event so one throwing subscriber cannot skip the others.</summary>
    /// <remarks>Invoking a multicast delegate stops at the first handler that throws. Here every handler
    /// runs and each throw is logged, never rethrown, so the raiser can finish its own work.</remarks>
    internal static class SafeEvent
    {
        public static void Raise<T>(Action<T> handlers, T arg, string context)
        {
            if (handlers == null) return;
            foreach (var d in handlers.GetInvocationList())
                Run(() => ((Action<T>)d)(arg), context);
        }

        public static void Raise<T1, T2>(Action<T1, T2> handlers, T1 a1, T2 a2, string context)
        {
            if (handlers == null) return;
            foreach (var d in handlers.GetInvocationList())
                Run(() => ((Action<T1, T2>)d)(a1, a2), context);
        }

        public static void Raise<T1, T2, T3>(Action<T1, T2, T3> handlers, T1 a1, T2 a2, T3 a3, string context)
        {
            if (handlers == null) return;
            foreach (var d in handlers.GetInvocationList())
                Run(() => ((Action<T1, T2, T3>)d)(a1, a2, a3), context);
        }

        private static void Run(Action invoke, string context)
        {
            try { invoke(); }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogError($"[Maxymum MCP] Something listening for {context} failed. {ex}");
            }
        }
    }
}
