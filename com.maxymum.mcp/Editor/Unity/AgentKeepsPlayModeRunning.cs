// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using UnityEditor;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Keep play mode running while the editor is unfocused, when an agent drives it.</summary>
    /// <remarks>An unfocused editor with <c>runInBackground</c> off runs no play mode frames, and a terminal session is always unfocused. Unity drops the <c>runInBackground</c> change when play mode ends, and the original value is restored on exit anyway. An agent drives play mode when a tool call runs during this play session or within <see cref="AgentActiveWindow"/> before Play.</remarks>
    // AutoStaticsCleanup resets statics on entering play mode, which is when this state is read.
    [InitializeOnLoad]
    [NoAutoStaticsCleanup]
    internal static class AgentKeepsPlayModeRunning
    {
        internal static readonly TimeSpan AgentActiveWindow = TimeSpan.FromSeconds(30);

        // Stored in SessionState because domain reload on play would lose the tool call that pressed Play.
        private const string LastToolCallKey = "MaxymumMcp.LastToolCallUtcTicks";

        // Tests replace these.
        internal static Func<bool> IsPlaying = () => EditorApplication.isPlaying;
        internal static Func<bool> GetRunInBackground = () => Application.runInBackground;
        internal static Action<bool> SetRunInBackground = v => Application.runInBackground = v;
        internal static Func<DateTime> UtcNow = () => DateTime.UtcNow;
        internal static Func<long> ReadLastToolCall = () =>
            long.TryParse(SessionState.GetString(LastToolCallKey, ""), out var t) ? t : 0;
        internal static Action<long> WriteLastToolCall = t => SessionState.SetString(LastToolCallKey, t.ToString());
        internal static Action<string> Log = m => Debug.Log(m);

        private static bool? s_original;   // Null when not engaged this play session.

        internal static bool IsEngaged => s_original != null;

        static AgentKeepsPlayModeRunning()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        /// <summary>Record a tool call. Runs on the main thread before every tool body.</summary>
        internal static void NoteToolCall()
        {
            WriteLastToolCall(UtcNow().Ticks);
            if (IsPlaying()) Engage();
        }

        private static void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.EnteredPlayMode) OnEnteredPlayMode();
            else if (change == PlayModeStateChange.ExitingPlayMode) Restore();
        }

        internal static void OnEnteredPlayMode()
        {
            var last = ReadLastToolCall();
            if (last > 0 && UtcNow() - new DateTime(last, DateTimeKind.Utc) < AgentActiveWindow) Engage();
        }

        internal static void Engage()
        {
            if (s_original != null) return;
            var original = GetRunInBackground();
            s_original = original;
            if (original) return;

            SetRunInBackground(true);
            Log("[Maxymum MCP] An agent is driving play mode, so the game keeps running while the editor is not focused "
                + "(Application.runInBackground is on for this play session only; it goes back when play mode ends).");
        }

        internal static void Restore()
        {
            if (s_original == null) return;
            var original = s_original.Value;
            s_original = null;
            if (GetRunInBackground() != original) SetRunInBackground(original);
        }

        internal static void ResetForTests() => s_original = null;
    }
}
