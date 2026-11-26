// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Reflection bridge to the internal <c>UnityEditor.LogEntries</c> and <c>LogEntry</c> types.</summary>
    /// <remarks>Field names differ across Unity versions, so each lookup tries a fallback chain.</remarks>
    [NoAutoStaticsCleanup]
    internal static partial class LogEntriesBridge
    {
        static readonly Type s_logEntriesType;
        static readonly Type s_logEntryType;
        static readonly MethodInfo s_clearMethod;
        static readonly MethodInfo s_getCountMethod;
        static readonly MethodInfo s_getCountsByTypeMethod;
        static readonly MethodInfo s_startGettingEntriesMethod;
        static readonly MethodInfo s_getEntryInternalMethod;
        static readonly MethodInfo s_endGettingEntriesMethod;
        static readonly FieldInfo s_messageField;
        static readonly FieldInfo s_modeField;
        static readonly FieldInfo s_fileField;
        static readonly FieldInfo s_lineField;
        static readonly FieldInfo s_columnField;
        // The owning object id, an int instanceID before 6000.5 and an EntityId from 6000.5. A field scan backs up the names, so a rename still binds.
        static readonly FieldInfo s_idField;
        // The Console WINDOW's view state, which LogEntries' entry list is filtered by: the
        // Log/Warning/Error toggles and Collapse live in consoleFlags, the search box in the
        // filtering text. See BeginRead for why a read has to lift them.
        static readonly PropertyInfo s_consoleFlagsProperty;
        static readonly MethodInfo s_getFilteringTextMethod;
        static readonly MethodInfo s_setFilteringTextMethod;

        static LogEntriesBridge()
        {
            var editorAssembly = typeof(UnityEditor.Editor).Assembly;
            s_logEntriesType = editorAssembly.GetType("UnityEditor.LogEntries");
            s_logEntryType = editorAssembly.GetType("UnityEditor.LogEntry");

            if (s_logEntriesType != null)
            {
                const BindingFlags staticPublic = BindingFlags.Static | BindingFlags.Public;
                s_clearMethod = s_logEntriesType.GetMethod("Clear", staticPublic);
                s_getCountMethod = s_logEntriesType.GetMethod("GetCount", staticPublic);
                s_getCountsByTypeMethod = s_logEntriesType.GetMethod("GetCountsByType", staticPublic);
                s_startGettingEntriesMethod = s_logEntriesType.GetMethod("StartGettingEntries", staticPublic);
                s_getEntryInternalMethod = s_logEntriesType.GetMethod("GetEntryInternal", staticPublic);
                s_endGettingEntriesMethod = s_logEntriesType.GetMethod("EndGettingEntries", staticPublic);
                s_consoleFlagsProperty = s_logEntriesType.GetProperty("consoleFlags", staticPublic);
                s_getFilteringTextMethod = s_logEntriesType.GetMethod("GetFilteringText", staticPublic);
                s_setFilteringTextMethod = s_logEntriesType.GetMethod("SetFilteringText", staticPublic);
            }

            if (s_logEntryType != null)
            {
                // Newer Unity names the field condition or message, older Unity m_Message.
                s_messageField = s_logEntryType.GetField("condition")
                    ?? s_logEntryType.GetField("message")
                    ?? s_logEntryType.GetField("m_Message");
                s_modeField = s_logEntryType.GetField("mode") ?? s_logEntryType.GetField("m_Mode");
                s_fileField = s_logEntryType.GetField("file") ?? s_logEntryType.GetField("m_File");
                s_lineField = s_logEntryType.GetField("line") ?? s_logEntryType.GetField("m_Line");
                s_columnField = s_logEntryType.GetField("column") ?? s_logEntryType.GetField("m_Column");
                s_idField = FindIdField(s_logEntryType);
            }
        }

        // instanceID (≤6.4) / entityID (6000.5+), with the m_-prefixed backing variants; falls back
        // to scanning for any int/EntityId field whose name looks like an id so an unforeseen rename
        // still binds.
        static FieldInfo FindIdField(Type t)
        {
            var byName = t.GetField("instanceID") ?? t.GetField("m_InstanceID")
                ?? t.GetField("entityID") ?? t.GetField("entityId")
                ?? t.GetField("m_EntityID") ?? t.GetField("m_EntityId");
            if (byName != null) return byName;

            foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                var lower = f.Name.ToLowerInvariant();
                if (f.FieldType.Name == "EntityId" || lower.Contains("instanceid") || lower.Contains("entityid"))
                    return f;
            }
            return null;
        }

        /// <summary>True if the LogEntries surface is bound and minimum operations are callable.</summary>
        public static bool IsAvailable => s_logEntriesType != null && s_logEntryType != null;

        /// <summary>True if a read session can be opened and entries decoded.</summary>
        public static bool CanReadEntries =>
            s_logEntriesType != null && s_logEntryType != null
            && s_startGettingEntriesMethod != null && s_endGettingEntriesMethod != null
            && s_getEntryInternalMethod != null && s_messageField != null;

        /// <summary>True if file/line/column and the owning-object id field are bound for
        /// source-location reads.</summary>
        public static bool HasSourceInfo =>
            s_fileField != null && s_lineField != null && s_columnField != null && s_idField != null;

        /// <summary>A decoded console entry. Source fields are set only when <see cref="HasSourceInfo"/> is true.</summary>
        /// <remarks>From 6000.5 the id arrives in <see cref="EntityIdRaw"/> with <see cref="HasEntityId"/> set, and before that in <see cref="InstanceId"/>.</remarks>
        public struct LogEntryData
        {
            public string Message;
            public int Mode;
            public string File;
            public int Line;
            public int Column;
            public int InstanceId;
            public ulong EntityIdRaw;
            public bool HasEntityId;
        }

        /// <summary>Total entries currently in the console.</summary>
        public static int GetTotalCount()
        {
            if (s_getCountMethod == null) return 0;
            return (int)s_getCountMethod.Invoke(null, null);
        }

        /// <summary>Count every console entry by type, whatever the Console window shows.</summary>
        /// <remarks><c>GetCountsByType</c> counts collapsed rows, so Collapse is turned off for the call and then restored. The level toggles and search text do not affect counts.</remarks>
        public static void GetCountsByType(out int errors, out int warnings, out int logs)
        {
            errors = 0; warnings = 0; logs = 0;
            if (s_getCountsByTypeMethod == null) return;
            var args = new object[] { 0, 0, 0 };

            var flags = s_consoleFlagsProperty != null ? (int)s_consoleFlagsProperty.GetValue(null) : 0;
            var collapsed = (flags & ConsoleFlagCollapse) != 0;
            if (collapsed) s_consoleFlagsProperty.SetValue(null, flags & ~ConsoleFlagCollapse);
            try { s_getCountsByTypeMethod.Invoke(null, args); }
            finally { if (collapsed) s_consoleFlagsProperty.SetValue(null, flags); }

            errors = (int)args[0];
            warnings = (int)args[1];
            logs = (int)args[2];
        }

        /// <summary>Clear the console. False when Unity's clear method is not bound.</summary>
        public static bool TryClear()
        {
            if (s_clearMethod == null) return false;
            s_clearMethod.Invoke(null, null);
            return true;
        }

        /// <summary>RAII wrapper around <c>StartGettingEntries</c>/<c>EndGettingEntries</c>; also
        /// puts back the Console window view state <see cref="BeginRead"/> lifted.</summary>
        public readonly struct ReadSession : IDisposable
        {
            readonly object _entry;
            readonly bool _active;
            readonly ConsoleViewOverride _view;
            public int Count { get; }

            /// <summary>False when the Console filters could not be lifted, so <see cref="Count"/> may miss hidden entries. Callers must say so.</summary>
            public bool IsUnfiltered => _view.IsUnfiltered;

            internal ReadSession(int count, object entry, bool active, ConsoleViewOverride view)
            {
                Count = count;
                _entry = entry;
                _active = active;
                _view = view;
            }

            public bool TryReadEntry(int index, out string message, out int mode)
            {
                if (!TryReadEntry(index, out LogEntryData data))
                {
                    message = null;
                    mode = 0;
                    return false;
                }
                message = data.Message;
                mode = data.Mode;
                return true;
            }

            public bool TryReadEntry(int index, out LogEntryData data)
            {
                data = default;
                if (!_active || _entry == null || s_getEntryInternalMethod == null) return false;
                if (index < 0 || index >= Count) return false;

                s_getEntryInternalMethod.Invoke(null, new object[] { index, _entry });
                data.Message = s_messageField?.GetValue(_entry)?.ToString() ?? "";
                data.Mode = s_modeField != null ? Convert.ToInt32(s_modeField.GetValue(_entry)) : 0;
                if (s_fileField != null) data.File = s_fileField.GetValue(_entry)?.ToString();
                if (s_lineField != null) data.Line = Convert.ToInt32(s_lineField.GetValue(_entry));
                if (s_columnField != null) data.Column = Convert.ToInt32(s_columnField.GetValue(_entry));
                if (s_idField != null)
                {
                    var idValue = s_idField.GetValue(_entry);
#if UNITY_6000_5_OR_NEWER
                    // From 6000.5 the field is an EntityId. Read it through ToULong, since its int conversions are deprecated.
                    if (idValue is UnityEngine.EntityId eid) { data.EntityIdRaw = UnityEngine.EntityId.ToULong(eid); data.HasEntityId = true; }
                    else if (idValue != null) data.InstanceId = Convert.ToInt32(idValue);
#else
                    if (idValue != null) data.InstanceId = Convert.ToInt32(idValue);
#endif
                }
                return true;
            }

            public void Dispose()
            {
                try { if (_active) s_endGettingEntriesMethod?.Invoke(null, null); }
                finally { _view.Restore(); }
            }
        }

        /// <summary>Open a read session over every console entry, whatever the Console window shows. Dispose it with <c>using</c>.</summary>
        /// <remarks><c>StartGettingEntries</c> returns the window's filtered list, so the read turns on every level, turns off Collapse and clears the search, then restores them. The list is built when the session starts, so the override goes on before <c>StartGettingEntries</c> and comes off after <c>EndGettingEntries</c>.</remarks>
        public static ReadSession BeginRead()
        {
            if (!CanReadEntries) return default;
            var view = ConsoleViewOverride.Lift();
            var started = false;
            try
            {
                s_startGettingEntriesMethod.Invoke(null, null);
                started = true;
                var entry = Activator.CreateInstance(s_logEntryType);
                var count = GetTotalCount();
                return new ReadSession(count, entry, active: true, view);
            }
            catch
            {
                try { if (started) s_endGettingEntriesMethod.Invoke(null, null); }
                finally { view.Restore(); }
                throw;
            }
        }

        // ConsoleWindow.ConsoleFlags, read by reflection off 6000.7.0a4's UnityEditor.CoreModule.
        internal const int ConsoleFlagCollapse = 1 << 0;
        internal const int ConsoleFlagLogLevelLog = 1 << 7;
        internal const int ConsoleFlagLogLevelWarning = 1 << 8;
        internal const int ConsoleFlagLogLevelError = 1 << 9;

        /// <summary>The flags a read runs under: every severity shown, nothing collapsed, and
        /// every other bit (timestamps, error pause, clear-on-play) as the person left it.</summary>
        internal static int UnfilteredConsoleFlags(int flags) =>
            (flags | ConsoleFlagLogLevelLog | ConsoleFlagLogLevelWarning | ConsoleFlagLogLevelError)
            & ~ConsoleFlagCollapse;

        /// <summary>The Console window's view state as found, and the write that lifts it.
        /// <see cref="Restore"/> writes back only what <see cref="Lift"/> actually changed.</summary>
        internal readonly struct ConsoleViewOverride
        {
            readonly int _originalFlags;
            readonly bool _flagsChanged;
            readonly string _originalText;
            readonly bool _textChanged;

            /// <summary>True when none of the window's filters remained in force.</summary>
            public bool IsUnfiltered { get; }

            ConsoleViewOverride(int originalFlags, bool flagsChanged, string originalText, bool textChanged, bool unfiltered)
            {
                _originalFlags = originalFlags;
                _flagsChanged = flagsChanged;
                _originalText = originalText;
                _textChanged = textChanged;
                IsUnfiltered = unfiltered;
            }

            public static ConsoleViewOverride Lift()
            {
                int flags = 0;
                bool flagsChanged = false, flagsLifted = false;
                if (s_consoleFlagsProperty != null)
                {
                    flags = (int)s_consoleFlagsProperty.GetValue(null);
                    var unfiltered = UnfilteredConsoleFlags(flags);
                    if (unfiltered != flags)
                    {
                        s_consoleFlagsProperty.SetValue(null, unfiltered);
                        flagsChanged = true;
                    }
                    flagsLifted = true;
                }

                string text = null;
                bool textChanged = false, textLifted = false;
                try
                {
                    if (s_getFilteringTextMethod != null)
                    {
                        text = s_getFilteringTextMethod.Invoke(null, null) as string;
                        if (string.IsNullOrEmpty(text)) textLifted = true;
                        else if (s_setFilteringTextMethod != null)
                        {
                            s_setFilteringTextMethod.Invoke(null, new object[] { "" });
                            textChanged = textLifted = true;
                        }
                    }
                }
                catch
                {
                    if (flagsChanged) s_consoleFlagsProperty.SetValue(null, flags);
                    throw;
                }

                return new ConsoleViewOverride(flags, flagsChanged, text, textChanged, flagsLifted && textLifted);
            }

            public void Restore()
            {
                // Attempt each write even if the other throws, so the person's Console toggles always come back.
                try { if (_textChanged) s_setFilteringTextMethod?.Invoke(null, new object[] { _originalText }); }
                finally { if (_flagsChanged) s_consoleFlagsProperty?.SetValue(null, _originalFlags); }
            }
        }

        /// <summary>Classify an entry's severity as the Console counts it, from mode bits first and message text as a fallback.</summary>
        public static string Classify(string message, int mode)
        {
            if (IsErrorMode(mode)) return "Error";
            if (IsWarningMode(mode)) return "Warning";
            if (IsLogMode(mode)) return "Log";

            if (!string.IsNullOrEmpty(message))
            {
                // Compiler lines such as "Assets\Foo.cs(10,5): error CS1002"
                if (message.Contains("error CS") || message.Contains(": error "))
                    return "Error";
                if (message.Contains("warning CS") || message.Contains(": warning "))
                    return "Warning";

                if (message.StartsWith("NullReferenceException") ||
                    message.StartsWith("ArgumentException") ||
                    message.StartsWith("InvalidOperationException") ||
                    message.StartsWith("IndexOutOfRangeException") ||
                    message.StartsWith("MissingReferenceException") ||
                    message.Contains("Exception:"))
                    return "Error";
            }
            return "Log";
        }

        // ConsoleWindow.Mode bits, as UnityEditor.CoreModule defines them. These masks match GetCountsByType's counts. Bits 2, 7, 9 and 14 are not errors, since Debug.Log and Debug.LogWarning carry some of them, and bits 8 and 10 are not warnings. Bit 22 is left out because LogMessageFlags reuses it, and the Console counts such an entry as a warning.
        const int ErrorMask =
            (1 << 0)     // Error
            | (1 << 1)   // Assert
            | (1 << 4)   // Fatal
            | (1 << 6)   // AssetImportError
            | (1 << 8)   // ScriptingError
            | (1 << 11)  // ScriptCompileError
            | (1 << 17)  // ScriptingException
            | (1 << 20)  // GraphCompileError
            | (1 << 21); // ScriptingAssertion

        const int WarningMask =
            (1 << 7)     // AssetImportWarning
            | (1 << 9)   // ScriptingWarning
            | (1 << 12); // ScriptCompileWarning

        const int LogMask =
            (1 << 2)     // Log
            | (1 << 10); // ScriptingLog

        public static bool IsErrorMode(int mode) => (mode & ErrorMask) != 0;
        public static bool IsWarningMode(int mode) => (mode & WarningMask) != 0;
        static bool IsLogMode(int mode) => (mode & LogMask) != 0;
    }
}
