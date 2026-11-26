// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Unity.Settings
{
    /// <summary>
    /// Stores the logging switches in <c>ProjectSettings/MaxymumMcpSettings.asset</c>.
    /// </summary>
    /// <remarks>Not in EditorPrefs, which every project on a machine shares.</remarks>
    [FilePath("ProjectSettings/MaxymumMcpSettings.asset", FilePathAttribute.Location.ProjectFolder)]
    internal sealed class McpSettingsStore : ScriptableSingleton<McpSettingsStore>
    {
        [SerializeField] private bool _loggingVerbose;
        [SerializeField] private bool _loggingLogRequests;

        public static McpSettingsStore Get() => instance;

        public bool LoggingVerbose => _loggingVerbose;
        public bool LoggingLogRequests => _loggingLogRequests;
    }
}
