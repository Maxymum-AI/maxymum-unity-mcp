// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Threading.Tasks;
using Maxymum.Mcp.Core;
using Maxymum.Mcp.Editor.Unity.Threading;
using UnityEditor;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Defer a pending domain reload across a short tool call, so a reload queued by an earlier tool cannot kill it.</summary>
    /// <remarks>The lock also holds back compiles, so it is taken only for calls with bounded run time, and a watchdog releases it after <see cref="MaxHoldSeconds"/>.</remarks>
    [InitializeOnLoad]
    [NoAutoStaticsCleanup]
    internal static partial class DomainReloadLock
    {
        /// <summary>Longest the lock may be held, whatever the caller does.</summary>
        internal const double MaxHoldSeconds = 5.0;

        /// <summary>How long after a reload causing tool later calls stay protected. It only has to outlast the tick or two before Unity reloads.</summary>
        internal const double ReloadLikelyWindowSeconds = 60.0;

        /// <summary>Total time one pending reload may be deferred across all calls. Past it, locking stops until the reload happens.</summary>
        internal const double MaxCumulativeDeferralSeconds = 2.0;

        private static int s_depth;
        // UtcNow, because the hint is used on the MCP request thread, where Unity clock APIs are unsafe.
        private static DateTime s_heldSinceUtc;
        private static DateTime s_reloadLikelyUntilUtc;
        // When the pending reload was first deferred. Without it, a stream of short calls would defer the reload for ever.
        private static DateTime s_deferringSinceUtc = DateTime.MinValue;

        static DomainReloadLock()
        {
            AssemblyReloadEvents.beforeAssemblyReload += OnReloadStarting;
            EditorApplication.quitting += ForceRelease;
            EditorApplication.update += Watchdog;
        }

        private static void OnReloadStarting()
        {
            s_reloadLikelyUntilUtc = DateTime.MinValue;
            s_deferringSinceUtc = DateTime.MinValue;
            ForceRelease();
        }

        // Eligibility

        /// <summary>Prefixes of tools that cause or await a reload. Locking during one would hold back the compile it waits for.</summary>
        /// <remarks>Each prefix must still match a registered tool. A stale one stops that tool from starting the reload window, and can make it lockable.</remarks>
        internal static readonly string[] ReloadCausingPrefixes =
        {
            "asset_refresh", "script_", "editor_play", "editor_pause", "editor_stop",
            "editor_step", "debug_wait_for", "test_run", "package_", "editorsettings_",
            "projectsettings_", "playersettings_", "build_",
        };

        internal static bool IsReloadCausing(string toolName)
        {
            if (string.IsNullOrEmpty(toolName)) return false;
            return StartsWithAny(toolName, ReloadCausingPrefixes);
        }

        /// <summary>Prefixes of calls that can outlast a compile.</summary>
        internal static readonly string[] UnboundedPrefixes =
        {
            "debug_wait", "play_watch", "test_", "build_", "search_install",
        };

        /// <summary>True when a call cannot wait on anything slower than itself, so it may hold the lock.</summary>
        internal static bool IsBounded(string toolName)
        {
            if (string.IsNullOrEmpty(toolName)) return false;
            if (IsReloadCausing(toolName)) return false;
            return !StartsWithAny(toolName, UnboundedPrefixes);
        }

        /// <summary>True when this call should defer a likely reload.</summary>
        /// <remarks>Only calls that change nothing qualify, so a deferral cannot reorder a project change.</remarks>
        internal static bool ShouldLock(string toolName, bool requiresApproval, bool reloadLikely)
            => reloadLikely && !requiresApproval && IsBounded(toolName) && HasDeferralBudget();

        /// <summary>False once this pending reload has used its whole deferral budget.</summary>
        internal static bool HasDeferralBudget()
        {
            if (s_deferringSinceUtc == DateTime.MinValue) return true;
            return (DateTime.UtcNow - s_deferringSinceUtc).TotalSeconds <= MaxCumulativeDeferralSeconds;
        }

        internal static bool ShouldLock(string toolName, bool requiresApproval)
            => ShouldLock(toolName, requiresApproval, ReloadLikely);

        // Reload hint

        internal static bool ReloadLikely => DateTime.UtcNow < s_reloadLikelyUntilUtc;

        /// <summary>Start the reload window when a reload causing tool completes.</summary>
        internal static void NoteToolCompleted(string toolName)
        {
            if (IsReloadCausing(toolName))
                s_reloadLikelyUntilUtc = DateTime.UtcNow.AddSeconds(ReloadLikelyWindowSeconds);
        }

        internal static void ResetForTests()
        {
            ForceRelease();
            s_reloadLikelyUntilUtc = DateTime.MinValue;
            s_deferringSinceUtc = DateTime.MinValue;
        }

        internal static void MarkReloadLikelyForTests(bool likely)
            => s_reloadLikelyUntilUtc = likely
                ? DateTime.UtcNow.AddSeconds(ReloadLikelyWindowSeconds)
                : DateTime.MinValue;

        /// <summary>Pretend the pending reload was first deferred <paramref name="secondsAgo"/> seconds ago.</summary>
        internal static void MarkDeferringSinceForTests(double secondsAgo)
            => s_deferringSinceUtc = DateTime.UtcNow.AddSeconds(-secondsAgo);

        /// <summary>Simulate the deferred reload starting.</summary>
        internal static void SimulateReloadForTests() => OnReloadStarting();

        internal static int Depth => s_depth;

        // Acquire and release, main thread only

        internal static void Acquire()
        {
            if (s_depth++ == 0)
            {
                EditorApplication.LockReloadAssemblies();
                s_heldSinceUtc = DateTime.UtcNow;
                if (s_deferringSinceUtc == DateTime.MinValue) s_deferringSinceUtc = s_heldSinceUtc;
            }
        }

        internal static void Release()
        {
            if (s_depth <= 0) return;
            if (--s_depth == 0) EditorApplication.UnlockReloadAssemblies();
        }

        private static void ForceRelease()
        {
            while (s_depth > 0) Release();
        }

        private static void Watchdog()
        {
            if (s_depth <= 0) return;
            if ((DateTime.UtcNow - s_heldSinceUtc).TotalSeconds <= MaxHoldSeconds) return;
            McpLogger.Warn("[Maxymum MCP] Domain-reload lock held longer than " + MaxHoldSeconds +
                           "s — releasing it so the editor can reload/compile.");
            ForceRelease();
        }

        // Transport helpers, callable from any thread

        /// <summary>Take the lock from another thread, giving up after a short wait for the main thread.</summary>
        /// <remarks>False is always safe, and the call then runs unlocked. A modal dialog must not stall an MCP request.</remarks>
        internal static async Task<bool> TryAcquireAsync()
        {
            const int mainThreadAnswerTimeoutMs = 500;
            try
            {
                var hop = MainThreadDispatcher.InvokeAsync(Acquire);
                var winner = await Task.WhenAny(hop, Task.Delay(mainThreadAnswerTimeoutMs)).ConfigureAwait(false);
                // A late hop can raise the count with no release. The watchdog clears it.
                return winner == hop && hop.IsCompletedSuccessfully;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Release a lock taken by <see cref="TryAcquireAsync"/> without waiting. The watchdog covers a hop that never lands.</summary>
        internal static void ReleaseFromAnyThread()
        {
            try { _ = MainThreadDispatcher.InvokeAsync(Release); }
            catch (Exception) { /* the editor is going away, and the next domain starts at zero */ }
        }

        private static bool StartsWithAny(string name, params string[] prefixes)
        {
            foreach (var p in prefixes)
                if (name.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }
}
