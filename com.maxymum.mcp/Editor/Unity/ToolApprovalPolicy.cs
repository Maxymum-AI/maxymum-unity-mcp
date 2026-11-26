// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using Maxymum.Mcp.Editor.Unity.Settings;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Decides whether a tool call that needs approval may run without asking. ResolveAutoApproval fails closed, because a branch that allows by mistake grants write access nobody notices.</summary>
    internal static class ToolApprovalPolicy
    {
        /// <summary>Name prefix of the input injection tools, compared case sensitively.</summary>
        internal const string PlayToolPrefix = "play_";

        /// <summary>Name of the frame step tool. A literal because this assembly cannot see the tool types.</summary>
        internal const string EditorStepToolName = "editor_step";

        /// <summary>Tell whether the tool runs without asking whatever the settings say.</summary>
        internal static bool IsApprovalFree(string toolName)
        {
            if (toolName == null) return false;
            // asset_refresh keeps RequiresApproval for accurate annotations, but a refresh adds nothing.
            if (toolName == McpToolNames.AssetRefresh) return true;
            // play_* never change the project, and a prompt would take focus from the Game view and drop input.
            if (toolName.StartsWith(PlayToolPrefix, StringComparison.Ordinal)) return true;
            // editor_step runs one game frame in play mode, less than the stepped play_* tools run.
            return toolName == EditorStepToolName;
        }

        /// <summary>
        /// Tell whether the approval question may offer to always allow the tool. Unknown tools may,
        /// so the answer only narrows for tools that opt out.
        /// </summary>
        internal static bool CanAlwaysAllowTool(string toolName)
        {
            if (string.IsNullOrEmpty(toolName)) return true;
            var tool = McpServerBootstrap.Server?.FindTool(toolName);
            return tool == null || tool.AllowAlwaysAllow;
        }

        /// <summary>
        /// Tell whether the project always allows the tool and its registration still permits that.
        /// The recheck means an entry written before a tool stopped allowing it cannot skip the question.
        /// </summary>
        internal static bool IsProjectAlwaysAllowed(string toolName)
        {
            if (string.IsNullOrEmpty(toolName)) return false;
            if (!McpServerSettings.instance.IsAlwaysAllowed(toolName)) return false;
            var tool = McpServerBootstrap.Server?.FindTool(toolName);
            if (tool == null) return false;
            return tool.RequiresApproval && tool.AllowAlwaysAllow;
        }

        /// <summary>
        /// Tell whether the tool is undoable and the project always allows undoable tools
        /// (<see cref="McpServerSettings.AlwaysAllowUndoableTools"/>).
        /// </summary>
        internal static bool IsAutoApprovedUndoable(string toolName)
        {
            if (string.IsNullOrEmpty(toolName)) return false;
            if (!McpServerSettings.instance.AlwaysAllowUndoableTools) return false;
            var tool = McpServerBootstrap.Server?.FindTool(toolName);
            if (tool == null) return false;
            return tool.RequiresApproval && tool.AllowAlwaysAllow && tool.Undoable;
        }

        /// <summary>Decide whether a call that needs approval runs without asking.</summary>
        internal static bool ResolveAutoApproval(string toolName, bool projectAlwaysAllowed, bool autoApprovedUndoable)
        {
            if (IsApprovalFree(toolName)) return true;
            if (projectAlwaysAllowed) return true;
            return autoApprovedUndoable;
        }
    }
}
