// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

namespace Maxymum.Mcp.Core.Handlers
{
    /// <summary>The instructions a client receives on initialize, kept short because a client holds them for the whole session.</summary>
    internal static class ServerInstructions
    {
        internal const string Text =
            "This server drives a running Unity editor.\n" +
            "- A GameObject is named by its hierarchy path: \"Parent/Child\", no leading '/'. Siblings that share a name " +
            "are told apart by their 0-based ordinal, \"Enemy[1]\"; a '/', '[' or '\\' inside a name is escaped with '\\'. " +
            "gameobject_find and scene_get_hierarchy give exact paths.\n" +
            "- The GameObject a tool acts on is its gameObjectPath parameter; an asset is named by its path from the project " +
            "folder (\"Assets/…\" or \"Packages/…\"), in a parameter called path.\n" +
            "- Changes to scene objects made in play mode are discarded when play mode stops; asset and script changes are " +
            "kept. editor_get_play_mode_state says which mode the editor is in.\n" +
            "- Lists that can grow are paged: pass offset and limit, and read totalCount and truncated.\n" +
            "- A failed call says in message what went wrong and in hint what to do next. A call that fails undoes its own " +
            "changes where Unity's Undo recorded them, and says so.\n" +
            "- After writing C# scripts, call build_dotnet (when listed) to see compiler errors, then asset_refresh so Unity " +
            "compiles them. Save open scenes (scene_save) before running tests.\n" +
            "- The project's skills (step-by-step guides for common work) are listed as prompts, and by mcp_list_skills.";
    }
}
