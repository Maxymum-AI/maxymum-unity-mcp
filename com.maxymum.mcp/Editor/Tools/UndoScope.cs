// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using Maxymum.Mcp.Editor.Unity;
using UnityEditor;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Named undo group that collapses a multi step tool operation into one undo entry.</summary>
    internal readonly struct UndoScope : IDisposable
    {
        public string Name { get; }
        private readonly int _group;

        private UndoScope(string name, int group)
        {
            Name = name;
            _group = group;
        }

        public static UndoScope Begin(string name)
        {
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName(name);
            return new UndoScope(name, Undo.GetCurrentGroup());
        }

        public void Dispose()
        {
            Undo.CollapseUndoOperations(_group);
        }
    }

    /// <summary>Undo group for work that may record nothing, named only on <see cref="Close"/> when something was recorded.</summary>
    /// <remarks>Naming an empty group adds an undo entry, which clears the redo stack. Naming after the collapse still labels the whole group. When <c>Undo.GetRecords</c> cannot be read, <see cref="Recorded"/> answers true so a rollback is not skipped.</remarks>
    internal readonly struct ConditionalUndoGroup
    {
        public int Group { get; }
        // Undo list at Open, newest last. Null when it could not be read.
        private readonly List<string> _before;

        private ConditionalUndoGroup(int group, List<string> before)
        {
            Group = group;
            _before = before;
        }

        public static ConditionalUndoGroup Open()
        {
            Undo.IncrementCurrentGroup();
            return new ConditionalUndoGroup(Undo.GetCurrentGroup(), UndoRecords.Snapshot());
        }

        /// <summary>True when something was recorded since <see cref="Open"/>, or when that cannot be told.</summary>
        /// <remarks>An undo inside the group does not count, because naming the group would then wipe the redo entry that undo made.</remarks>
        public bool Recorded => UndoRecords.RecordedSince(_before, out var known) || !known;

        /// <summary>Collapse and name the group when something was recorded.</summary>
        /// <remarks>Returns whether a <c>PerformUndo</c> rollback would revert this work.</remarks>
        public bool Close(string name)
        {
            if (!Recorded) return false;
            Undo.CollapseUndoOperations(Group);
            Undo.SetCurrentGroupName(name);
            return true;
        }
    }
}
