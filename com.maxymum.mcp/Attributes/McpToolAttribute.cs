// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;

namespace Maxymum.Mcp
{
    /// <summary>What a tool does to state. Whether it needs approval is a separate setting.</summary>
    public enum McpToolEffect
    {
        /// <summary>Treat a tool that needs approval as mutating and any other tool as read only.</summary>
        FromApproval = 0,
        /// <summary>Declares that the tool does not modify state, whatever its approval policy.</summary>
        ReadOnly = 1,
        /// <summary>
        /// The tool modifies state and may remove or overwrite something.
        /// Set it on an auto approved tool that mutates, or on a destructive tool that Undo reverts,
        /// because inferring from approval or Undoable gets both wrong.
        /// </summary>
        Mutates = 2,
        /// <summary>
        /// The tool modifies state but only adds, and removes or overwrites nothing that exists.
        /// This is MCP's destructiveHint false. It is independent of Undoable, since script_create is
        /// additive but not undoable and gameobject_destroy is the reverse.
        /// </summary>
        MutatesAdditively = 3,
    }
    /// <summary>
    /// Editor capabilities a tool needs. A tool whose needs the editor cannot meet is left out of
    /// tools/list, so a headless or CI editor never advertises a tool that would fail. Checked once
    /// per domain reload. Gate a tool tied to the host OS with #if UNITY_EDITOR_WIN and its siblings
    /// instead, because discovery only sees compiled methods.
    /// </summary>
    [Flags]
    public enum McpToolRequirements
    {
        /// <summary>Runs in any editor, including a headless one.</summary>
        None = 0,
        /// <summary>Needs a graphics device. Set it on tools that render, which -nographics leaves out.</summary>
        GraphicsDevice = 1,
        /// <summary>Needs an interactive editor. Set it on tools that use live editor windows, which -batchmode leaves out.</summary>
        InteractiveEditor = 2,
        /// <summary>
        /// Needs the TMPro types, from com.unity.textmeshpro or com.unity.ugui 2.x.
        /// Installing either reloads the domain, which rechecks this. TMP Essential Resources are assets
        /// that arrive without a reload, so tools check those at call time.
        /// </summary>
        TextMeshPro = 4,
    }

    /// <summary>
    /// Marks a static method as an MCP tool the model can call.
    /// The description is sent on every API call. Start with an imperative verb, drop articles and
    /// preamble, keep concrete examples, and stay under 80 characters where possible and 160 always.
    /// Longer guidance belongs in a skill.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
    public sealed class McpToolAttribute : Attribute
    {
        public string Name { get; }
        public string Description { get; }

        /// <summary>Editor capabilities this tool needs. The tool is left out of tools/list when the editor lacks them.</summary>
        public McpToolRequirements Requires { get; set; } = McpToolRequirements.None;

        /// <summary>
        /// When true, the user is asked before this tool runs. Set it on every tool that changes files,
        /// scenes, project settings, addressables or builds.
        /// </summary>
        public bool RequiresApproval { get; set; }

        /// <summary>
        /// Whether this tool modifies state, which clients read as readOnlyHint.
        /// Set it only where it differs from RequiresApproval, such as an auto approved tool that mutates.
        /// </summary>
        public McpToolEffect Effect { get; set; } = McpToolEffect.FromApproval;

        /// <summary>
        /// When false, the approval question never offers to always allow this tool. Use it for tools too
        /// broad to trust once for good, such as script_evaluate. Only meaningful when RequiresApproval is true.
        /// </summary>
        public bool AllowAlwaysAllow { get; set; } = true;

        /// <summary>
        /// One Unity Undo reverts the tool's whole effect. Undoable tools run without asking while the always
        /// allow undoable tools setting is on. Only meaningful when RequiresApproval and AllowAlwaysAllow are true.
        /// </summary>
        public bool Undoable { get; set; }

        /// <summary>
        /// The tool's effect lives only in the loaded scene, so stopping play mode discards it. A call made
        /// while playing gets a playModeWarning. Leave it off for anything saved to disk, such as a material
        /// edit, even when Undo reverts it.
        /// </summary>
        public bool SceneOnly { get; set; }

        /// <summary>
        /// Settings group that turns this tool on or off with its siblings. Null takes the class's McpToolGroup,
        /// else the tool name's prefix before the first underscore. The mcp group is always on, so use it for
        /// tools that manage the server.
        /// </summary>
        public string Group { get; set; }

        /// <summary>
        /// Name of a static method on this class, with the same parameters, that checks a call before the
        /// approval prompt. It must change nothing. An error result stops the call and anything else lets it
        /// run. Use nameof so the compiler checks the link.
        /// </summary>
        public string Precheck { get; set; }

        /// <summary>
        /// Name of a static parameterless method on this class that returns the tool's output schema. MCP then
        /// requires structuredContent matching it, so the tool must return a structured payload. Use nameof so
        /// the compiler checks the link.
        /// </summary>
        public string OutputSchema { get; set; }

        public McpToolAttribute(string description)
        {
            Name = null;
            Description = description;
        }

        public McpToolAttribute(string name, string description)
        {
            Name = name;
            Description = description;
        }
    }
}
