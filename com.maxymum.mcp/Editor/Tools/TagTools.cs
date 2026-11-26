// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using UnityEditorInternal;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Create and remove project tags through InternalEditorUtility.AddTag and RemoveTag.</summary>
    /// <remarks>One class per group lets ToolName.Of derive every tool name.</remarks>
    [McpToolGroup("Tag")]
    [NoAutoStaticsCleanup]
    internal static partial class TagTools
    {
        private static readonly string[] BuiltinTags =
            { "Untagged", "Respawn", "Finish", "EditorOnly", "MainCamera", "Player", "GameController" };

        [McpTool("Create a project tag so it can be assigned with gameobject_set_tag.",
            RequiresApproval = true, Effect = McpToolEffect.MutatesAdditively)]
        public static object Create([McpDescription("Tag name")] string tag)
        {
            if (string.IsNullOrEmpty(tag)) return ToolError.InvalidArgument("tag is empty");
            if (InternalEditorUtility.tags.Contains(tag))
                return ToolError.Conflict($"Tag '{tag}' already exists.");

            InternalEditorUtility.AddTag(tag);
            return new { tag, tags = InternalEditorUtility.tags };
        }

        [McpTool("Remove a project tag (built-in tags can't be removed).", RequiresApproval = true)]
        public static object Remove([McpDescription("Tag name")] string tag)
        {
            if (BuiltinTags.Contains(tag))
                return ToolError.InvalidArgument("tag", tag, hint: "cannot remove a built-in tag.");
            if (!InternalEditorUtility.tags.Contains(tag))
                return ToolError.NotFound("Tag", tag, suggestion: ToolName.Of(typeof(EditorTools), nameof(EditorTools.GetTags)));

            InternalEditorUtility.RemoveTag(tag);
            return $"Removed tag '{tag}'";
        }
    }
}
