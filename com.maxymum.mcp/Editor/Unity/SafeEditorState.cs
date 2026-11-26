// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using UnityEditor;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Reads the editor's compile state without throwing. EditorApplication.isCompiling enumerates
    /// an internal list without a lock, so another thread can make it throw. Waiters and reporters need
    /// opposite answers on a failed read, so there are two methods.</summary>
    internal static class SafeEditorState
    {
        /// <summary>Read whether the editor is compiling, answering true when the state cannot be read.</summary>
        /// <param name="read">Stands in for the editor state in tests.</param>
        internal static bool IsCompilingOrUnknown(Func<bool> read = null) => SafeRead(read ?? ReadIsCompiling, onThrow: true);

        /// <summary>Read whether the editor is compiling, answering false when the state cannot be read.</summary>
        /// <param name="read">Stands in for the editor state in tests.</param>
        internal static bool IsCompilingForReport(Func<bool> read = null) => SafeRead(read ?? ReadIsCompiling, onThrow: false);

        private static bool ReadIsCompiling() => EditorApplication.isCompiling;

        internal static bool SafeRead(Func<bool> read, bool onThrow)
        {
            if (read == null) return onThrow;
            try { return read(); }
            catch (InvalidOperationException) { return onThrow; }
        }
    }
}
