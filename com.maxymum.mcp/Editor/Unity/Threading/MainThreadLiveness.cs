// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Threading;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Unity.Threading
{
    /// <summary>Tracks how long the Unity main thread has been unresponsive, readable from any thread. A modal dialog stops EditorApplication.update, so every queued tool call waits in silence. This reports that symptom so a timeout can tell the user to check the editor.</summary>
    // After a domain reload a stale timestamp reads as stalled only until the next tick.
    [NoAutoStaticsCleanup]
    internal static partial class MainThreadLiveness
    {
        /// <summary>UTC ticks of the last main thread tick. One writer, so Volatile is enough.</summary>
        private static long s_lastTickUtcTicks = DateTime.UtcNow.Ticks;

        /// <summary>Record that the main thread ticked.</summary>
        internal static void NoteTick() => Volatile.Write(ref s_lastTickUtcTicks, DateTime.UtcNow.Ticks);

        /// <summary>How long since the main thread last ticked.</summary>
        internal static TimeSpan SinceLastTick
        {
            get
            {
                var ticks = Volatile.Read(ref s_lastTickUtcTicks);
                var delta = DateTime.UtcNow.Ticks - ticks;
                return delta <= 0 ? TimeSpan.Zero : TimeSpan.FromTicks(delta);
            }
        }

        /// <summary>Gap after which the main thread counts as stalled. A compile or domain reload pauses ticks for seconds, so the bar is high.</summary>
        internal static readonly TimeSpan StallThreshold = TimeSpan.FromSeconds(10);

        /// <summary>Describe a stalled main thread, for a timeout or cancellation message to append.</summary>
        internal static string DescribeIfStalled()
        {
            var since = SinceLastTick;
            if (since < StallThreshold) return null;
            return $"The Unity editor's main thread has not responded for {(int)since.TotalSeconds}s. "
                 + "It is most likely showing a modal dialog that is waiting for you — a menu item run "
                 + "by editor_execute_menu can open one, and Unity raises one for an unsigned "
                 + ".unitypackage even on a non-interactive import. Check the editor window: nothing "
                 + "else can run until it is dismissed.";
        }
    }
}
