// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Thrown inside an evaluated snippet when its run is stopped.</summary>
    /// <remarks>Public for the same reason as <see cref="EvalGuard"/>.</remarks>
    public sealed class EvalCancelledException : Exception
    {
        public EvalCancelledException(string message) : base(message) { }
    }

    /// <summary>The stop check injected into every loop of an evaluated snippet.</summary>
    /// <remarks>
    /// The snippet runs on the main thread where nothing can preempt it, so an accidental endless loop hangs the editor.
    /// Public, since the snippet compiles into an assembly with a fresh GUID name that InternalsVisibleTo cannot name.
    /// Tick reads one volatile bool, so an idle loop runs as written.
    /// </remarks>
    [AutoStaticsCleanup]
    public static partial class EvalGuard
    {
        private static volatile bool s_stop;
        private static string s_reason;

        /// <summary>Unwind the run once Stop was called.</summary>
        /// <remarks>Always true otherwise, so the rewritten condition keeps its meaning.</remarks>
        public static bool Tick()
        {
            if (s_stop) throw new EvalCancelledException(s_reason ?? "The evaluation was stopped.");
            return true;
        }

        /// <summary>Clear any previous stop before a run.</summary>
        internal static void Arm()
        {
            s_reason = null;
            s_stop = false;
        }

        /// <summary>Ask the running snippet to unwind.</summary>
        /// <remarks>Touches no Unity API, since the watchdog calls it from a pool thread while the main thread is blocked.</remarks>
        internal static void Stop(string reason)
        {
            // Write the reason first, so a reader that sees the flag also sees the reason.
            s_reason = reason;
            s_stop = true;
        }

        internal static void Disarm()
        {
            s_stop = false;
            s_reason = null;
        }
    }
}
