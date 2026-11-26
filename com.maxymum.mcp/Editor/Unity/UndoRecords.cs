// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Reflection;
using UnityEditor;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Reads Unity's undo and redo record lists through the internal Undo.GetRecords.</summary>
    // One reflected method, the same in every domain. Nothing here is state.
    [global::Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
    internal static class UndoRecords
    {
        static readonly MethodInfo s_getRecords = typeof(Undo).GetMethod(
            "GetRecords",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
            null,
            new[] { typeof(List<string>), typeof(List<string>) },
            null);

        /// <summary>Read the undo and redo lists, newest last.</summary>
        internal static bool TryRead(out List<string> undoRecords, out List<string> redoRecords)
        {
            undoRecords = null;
            redoRecords = null;
            if (s_getRecords == null) return false;
            var u = new List<string>();
            var r = new List<string>();
            try { s_getRecords.Invoke(null, new object[] { u, r }); }
            catch (System.Exception) { return false; }
            undoRecords = u;
            redoRecords = r;
            return true;
        }

        /// <summary>Take the undo list to compare against later.</summary>
        internal static List<string> Snapshot() => TryRead(out var undo, out _) ? undo : null;

        /// <summary>Check whether anything was recorded since before was taken. An undo only shortens the list, so it does not count. Flushes pending RecordObject snapshots first, which Unity holds until the frame ends.</summary>
        internal static bool RecordedSince(List<string> before, out bool known)
        {
            Undo.FlushUndoRecordObjects();
            known = false;
            if (before == null || !TryRead(out var now, out _)) return false;
            known = true;
            return !IsPrefixOf(now, before);
        }

        /// <summary>Check whether later holds a recording that earlier did not.</summary>
        internal static bool Extends(List<string> later, List<string> earlier) => !IsPrefixOf(later, earlier);

        // GetRecords gives names only, so N undos followed by N recordings with the same names read as nothing recorded. The redo list cannot settle it, because a group revert shrinks the undo list without adding redo entries.
        static bool IsPrefixOf(List<string> now, List<string> before)
        {
            if (now.Count > before.Count) return false;
            for (var i = 0; i < now.Count; i++)
                if (now[i] != before[i]) return false;
            return true;
        }
    }
}
