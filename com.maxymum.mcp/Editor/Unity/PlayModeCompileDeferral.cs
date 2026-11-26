// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using UnityEditor;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>
    /// Decides whether a script compile requested now waits for Play mode to end.
    /// </summary>
    /// <remarks>
    /// With Script Changes While Playing set to Recompile After Finished Playing, Unity holds the compile
    /// until Play mode stops and <c>EditorApplication.isCompiling</c> reads true for the whole wait. A compile
    /// wait would then run to its timeout. The setting has no public API. It is the EditorPrefs int
    /// <see cref="PrefKey"/>, read here with Unity's own default.
    /// </remarks>
    internal static class PlayModeCompileDeferral
    {
        /// <summary>The EditorPrefs key behind "Script Changes While Playing".</summary>
        internal const string PrefKey = "ScriptCompilationDuringPlay";

        /// <summary>Unity's <c>ScriptChangesDuringPlayOptions</c> values, as stored.</summary>
        internal const int RecompileAndContinuePlaying = 0;
        internal const int RecompileAfterFinishedPlaying = 1;
        internal const int StopPlayingAndRecompile = 2;

        /// <summary>What Unity reads when the key was never written.</summary>
        internal const int DefaultSetting = RecompileAndContinuePlaying;

        /// <summary>
        /// Decide whether a compile waits for Play mode to end. Only Recompile After Finished Playing holds the
        /// compile, and only while playing. An unknown value counts as not holding it, which keeps the wait.
        /// </summary>
        internal static bool CompileWaitsForPlayModeToEnd(bool isPlaying, int scriptChangesWhilePlaying)
            => isPlaying && scriptChangesWhilePlaying == RecompileAfterFinishedPlaying;

        /// <summary>Check the editor's current state. Main thread only.</summary>
        internal static bool IsDeferredNow()
            => CompileWaitsForPlayModeToEnd(EditorApplication.isPlaying, EditorPrefs.GetInt(PrefKey, DefaultSetting));

        /// <summary>The note after a script write whose compile Unity holds. It names the call that compiles it now.</summary>
        internal const string WrittenNote =
            "The file is written, but Unity compiles it when Play mode stops: the editor is set to "
          + "recompile after playing (Preferences > General > Script Changes While Playing), so the "
          + "running game still uses the old code. Call editor_stop to stop Play mode and compile it now.";

        /// <summary>The message of the error a compile wait answers with in that state.</summary>
        internal const string WaitMessage =
            "Unity compiles the changed scripts when Play mode stops, so there is no compile to wait for yet.";

        /// <summary>The hint for that error, which gives the reason and the call that starts the compile.</summary>
        internal const string WaitHint =
            "The editor is set to recompile after playing (Preferences > General > Script Changes While "
          + "Playing), and it is in Play mode. Call editor_stop to stop Play mode; the compile starts then, "
          + "and debug_wait_for_compilation can wait for it.";
    }
}
