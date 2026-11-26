// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Undo a failed call's own changes, only when every undo record since <see cref="Open"/> is provably the call's.</summary>
    /// <remarks>Undo records carry no owner. A revert needs records only during the body and none after, an unmoved current group, no other call started, and unchanged play mode and open scenes. A person's edit made while an async tool waited must never be reverted. Changes Undo does not record are each tool's to avoid.</remarks>
    // s_callsStarted must survive a statics reset, or a cleared count could match an older call.
    [global::Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
    internal sealed class CallRollback
    {
        /// <summary>How a failed call's changes were handled.</summary>
        /// <remarks>KeptMixed means the body recorded and so did someone after it. KeptDisturbed means only the body recorded, but the editor was used, another call ran, or play mode or the open scenes changed. KeptUnknown means only records after the body exist.</remarks>
        internal enum Outcome { Nothing, Undone, KeptMixed, KeptDisturbed, KeptUnknown, KeptPlayModeChanging }

        const string Check = "Check with " + McpToolNames.EditorGetUndoHistory + " or " + McpToolNames.SceneGetHierarchy
                             + " before retrying.";

        internal const string UndoneNote =
            "Nothing was changed: what this call had changed before it failed was undone.";
        internal const string KeptMixedNote =
            "This call changed something before it started waiting, and its changes were left as they are: other "
            + "changes were recorded while it waited, possibly by the user or another call, and undoing would remove "
            + "those too. " + Check;
        internal const string KeptDisturbedNote =
            "This call changed something before it started waiting, and its changes were left as they are: the "
            + "editor was used, another call ran, or play mode or the open scenes changed while it waited, so they "
            + "could no longer be undone safely. " + Check;
        internal const string KeptPlayModeChangingNote =
            "This call changed something before it failed, and its changes were left as they are: play mode is "
            + "starting or stopping, so they could not be undone safely. " + Check;
        internal const string KeptUnknownNote =
            "None of this call's changes were undone: anything it changed while it waited is mixed with other "
            + "changes made meanwhile, possibly by the user or another call. " + Check;

        /// <summary>What <see cref="Decide"/> needs to know, gathered on the main thread.</summary>
        internal struct Facts
        {
            public bool Known;               // both undo lists could be read
            public bool RecordedInBody;      // between Open and the end of the body
            public bool RecordedAfterBody;   // since the end of the body
            public bool GroupMoved;          // Undo's current group changed since the end of the body
            public bool OtherCallStarted;    // another binder call began after this one
            public bool WorldChanged;        // play mode or the open scenes changed since the end of the body
            public bool ReadOnly;            // the tool does not modify state
            public bool Waited;              // the outcome is decided after the body returned, not in it
        }

        /// <summary>Decide the rollback outcome from the facts.</summary>
        internal static Outcome Decide(Facts f)
        {
            // A read only call has no undo group, so reverting would take the previous call's work.
            if (f.ReadOnly || !f.Known || (!f.RecordedInBody && !f.RecordedAfterBody)) return Outcome.Nothing;
            if (f.RecordedInBody && !f.RecordedAfterBody && !f.GroupMoved && !f.OtherCallStarted && !f.WorldChanged)
                return Outcome.Undone;
            if (!f.RecordedInBody) return Outcome.KeptUnknown;
            // Decided in the body, nothing could interleave, so only a play mode change blocks the revert.
            if (!f.Waited) return Outcome.KeptPlayModeChanging;
            return f.RecordedAfterBody ? Outcome.KeptMixed : Outcome.KeptDisturbed;
        }

        static int s_callsStarted;

        readonly int _group;
        readonly int _call;
        readonly bool _readOnly;
        readonly List<string> _atOpen;
        List<string> _atBodyEnd;
        int _groupAtBodyEnd;
        bool _playingAtBodyEnd;
        string _scenesAtBodyEnd;
        bool _bodyEnded;

        CallRollback(int group, int call, bool readOnly, List<string> atOpen)
        {
            _group = group;
            _call = call;
            _readOnly = readOnly;
            _atOpen = atOpen;
        }

        /// <summary>Open the call's own Undo group on the main thread before the tool body.</summary>
        /// <remarks>Pending <c>RecordObject</c> snapshots are flushed first, so a person's edit in the same frame lands in their own group. A read only call opens no group and is not counted, or every client poll would block an async call's rollback.</remarks>
        internal static CallRollback Open(bool readOnly)
        {
            Undo.FlushUndoRecordObjects();
            if (readOnly)
                return new CallRollback(Undo.GetCurrentGroup(), s_callsStarted, true, UndoRecords.Snapshot());
            Undo.IncrementCurrentGroup();
            return new CallRollback(Undo.GetCurrentGroup(), ++s_callsStarted, false, UndoRecords.Snapshot());
        }

        /// <summary>Snapshot undo state as the body returns, at an async tool's first await or its end.</summary>
        internal void MarkBodyEnd()
        {
            Undo.FlushUndoRecordObjects();
            _atBodyEnd = UndoRecords.Snapshot();
            _groupAtBodyEnd = Undo.GetCurrentGroup();
            _playingAtBodyEnd = EditorApplication.isPlayingOrWillChangePlaymode;
            _scenesAtBodyEnd = OpenScenes();
            _bodyEnded = true;
        }

        /// <summary>Main thread. Reverts the call's group when <see cref="Decide"/> allows it.</summary>
        internal Outcome RollBack()
        {
            var waited = _bodyEnded;
            if (!_bodyEnded) MarkBodyEnd();   // decided in the body (a throw, a sync failure, a task already failed)
            Undo.FlushUndoRecordObjects();
            var now = UndoRecords.Snapshot();
            var facts = new Facts
            {
                Known = _atOpen != null && _atBodyEnd != null && now != null,
                RecordedInBody = _atOpen != null && _atBodyEnd != null && UndoRecords.Extends(_atBodyEnd, _atOpen),
                RecordedAfterBody = _atBodyEnd != null && now != null && UndoRecords.Extends(now, _atBodyEnd),
                GroupMoved = Undo.GetCurrentGroup() != _groupAtBodyEnd,
                OtherCallStarted = s_callsStarted != _call,
                WorldChanged = EditorApplication.isPlayingOrWillChangePlaymode != _playingAtBodyEnd
                               || EditorApplication.isPlayingOrWillChangePlaymode != EditorApplication.isPlaying
                               || OpenScenes() != _scenesAtBodyEnd,
                ReadOnly = _readOnly,
                Waited = waited,
            };
            var outcome = Decide(facts);
            if (outcome == Outcome.Undone) Undo.RevertAllDownToGroup(_group);
            return outcome;
        }

        static string OpenScenes()
        {
            var parts = new string[EditorSceneManager.sceneCount];
            for (var i = 0; i < parts.Length; i++)
            {
                var scene = EditorSceneManager.GetSceneAt(i);
                parts[i] = scene.path + "#" + scene.handle;
            }
            return string.Join("|", parts);
        }

        static string NoteFor(Outcome outcome)
        {
            switch (outcome)
            {
                case Outcome.Undone: return UndoneNote;
                case Outcome.KeptMixed: return KeptMixedNote;
                case Outcome.KeptDisturbed: return KeptDisturbedNote;
                case Outcome.KeptPlayModeChanging: return KeptPlayModeChangingNote;
                case Outcome.KeptUnknown: return KeptUnknownNote;
                default: return null;
            }
        }

        /// <summary>Append the outcome note to the error's hint.</summary>
        /// <remarks>A hint that already says nothing changed gets no KeptUnknown note, because the tool knows it changed nothing.</remarks>
        internal static McpToolResult WithNote(McpToolResult error, Outcome outcome)
        {
            var note = NoteFor(outcome);
            var block = error?.Content != null && error.Content.Count > 0 ? error.Content[0] : null;
            if (note == null || string.IsNullOrEmpty(block?.Text)) return error;
            try
            {
                var body = JObject.Parse(block.Text);
                var hint = body["hint"]?.Value<string>();
                if (outcome == Outcome.KeptUnknown && hint != null && hint.IndexOf("Nothing was changed", StringComparison.Ordinal) >= 0)
                    return error;
                body["hint"] = string.IsNullOrEmpty(hint) ? note : hint + " " + note;
                block.Text = body.ToString(Newtonsoft.Json.Formatting.None);
            }
            catch (Newtonsoft.Json.JsonException)
            {
                // Not the error shape, so leave the result as it is.
            }
            return error;
        }

        const string DataKey = "MaxymumMcp.Rollback";

        /// <summary>Attach the outcome note to the exception and each inner exception.</summary>
        internal static void Mark(Exception ex, Outcome outcome)
        {
            var note = NoteFor(outcome);
            if (note == null) return;
            for (var e = ex; e != null; e = e.InnerException)
            {
                try { e.Data[DataKey] = note; }
                catch (Exception) { /* a read only Data dictionary takes no note */ }
            }
        }

        internal static string NoteOn(Exception ex) => ex?.Data[DataKey] as string;
    }
}
