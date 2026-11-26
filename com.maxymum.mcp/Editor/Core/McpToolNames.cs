// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

namespace Maxymum.Mcp
{
    /// <summary>
    /// Names of tools that Editor code must recognise, kept here because Editor cannot reference the
    /// Tools assembly. A tool named from here also skips automatic name derivation.
    /// </summary>
    public static class McpToolNames
    {
        /// <summary>The approval gate judges this tool's steps one by one, so it matches the name exactly.</summary>
        public const string BatchExecute = "batch_execute";

        /// <summary>The approval policy runs this tool without asking, though it requires approval so its annotations stay accurate.</summary>
        public const string AssetRefresh = "asset_refresh";

        // Tools that ToolError hints name, kept here because ToolError cannot reference the Tools assembly.
        public const string GameObjectFind = "gameobject_find";
        public const string SceneGetHierarchy = "scene_get_hierarchy";
        public const string ComponentAdd = "component_add";
        public const string ConsoleGetLogs = "console_get_logs";
        public const string AssetFind = "asset_find";
        public const string EditorGetUndoHistory = "editor_get_undo_history";
    }
}
