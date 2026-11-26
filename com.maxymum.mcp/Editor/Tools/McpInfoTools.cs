// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Core.Server;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Maxymum.Mcp.Editor.Unity.Skills;
using Newtonsoft.Json.Linq;

namespace Maxymum.Mcp.Tools
{
    [McpToolGroup("Mcp")]
    internal static class McpInfoTools
    {
        [McpTool("mcp_get_stats", "Get count of registered MCP tools and installed skills.")]
        public static object GetStats()
        {
            var toolCount = McpServerBootstrap.ToolCount;
            var skills = SkillManager.ScanAll();

            return new
            {
                toolCount = toolCount,
                skillCount = skills.Count
            };
        }

        [McpTool("mcp_list_skills", "List the skills installed for this project, with names and descriptions. The skills the AI wrote for itself are aiskills_list.")]
        public static object ListSkills()
        {
            var skills = SkillManager.ScanAll();
            return skills.Select(skill => new
            {
                name = skill.Name,
                description = skill.Description,
                path = skill.FilePath
            }).ToArray();
        }
        [McpTool("mcp_read_skill", "Read an installed skill's full instructions (frontmatter + body) by name.")]
        public static object ReadSkill(
            [McpDescription("Skill name from the installed-skills list.")] string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return ToolError.InvalidArgument("name is required.");

            var skill = SkillManager.ScanAll()
                .FirstOrDefault(s => string.Equals(s.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
            if (skill == null)
                return ToolError.NotFound("skill", name, suggestion: ToolName.Of(typeof(McpInfoTools), nameof(McpInfoTools.ListSkills)));

            return new
            {
                name = skill.Name,
                description = skill.Description,
                body = skill.Body,
                path = skill.FilePath
            };
        }

        [McpTool("mcp_get_client_info", "Return MCP client connection info: name, version, session ID.")]
        public static object GetClientInfo()
        {
            return new
            {
                sessionId = McpContext.SessionId,
                clientName = McpContext.ClientName,
                clientVersion = McpContext.ClientVersion
            };
        }

        [McpTool("mcp_list_groups", "List all tool groups with tool counts and enabled state. Use mcp_set_toolset to change active groups.")]
        public static object ListGroups()
        {
            var groups = McpServerBootstrap.AllGroups;
            var counts = McpServerBootstrap.GroupCounts;
            var alwaysOn = McpServerBootstrap.AlwaysOnGroup;

            var arr = groups.Select(group =>
            {
                counts.TryGetValue(group, out var count);
                return new
                {
                    name = group,
                    toolCount = count,
                    enabled = McpServerBootstrap.IsGroupEnabled(group),
                    alwaysOn = string.Equals(group, alwaysOn, StringComparison.OrdinalIgnoreCase)
                };
            }).ToArray();

            return new
            {
                groups = arr,
                allEnabled = McpServerBootstrap.GetEnabledGroups().Length == 0
            };
        }

        [McpTool("mcp_set_toolset",
            "Switch enabled tool groups. Empty array = enable all. The 'mcp' group is always enabled. Fires tools/list_changed so client refreshes. This is the PROJECT's setting (ProjectSettings/McpServerSettings.asset, usually committed): it changes the tool list of every connected client and of the team, until set again — e.g. keep only 'console', 'debug', 'profiler' while debugging performance, then pass [] to restore.",
            RequiresApproval = true)]
        public static object SetToolset(
            [McpDescription("Group names to enable (mcp_list_groups lists them). Empty = enable all. An unknown name is refused.")] string[] groups)
        {
            var all = McpServerBootstrap.AllGroups;
            // Unknown names are refused. Dropping them could leave an empty list, which enables every group.
            var unknown = (groups ?? new string[0])
                .Where(g => !string.IsNullOrEmpty(g))
                .Where(g => !all.Any(known => string.Equals(known, g, StringComparison.OrdinalIgnoreCase)))
                .ToArray();
            if (unknown.Length > 0)
                return ToolError.InvalidArgument("groups", string.Join(", ", unknown), allowed: all,
                    hint: "nothing was changed.");
            var valid = (groups ?? new string[0])
                .Where(g => !string.IsNullOrEmpty(g))
                .Where(g => all.Any(known => string.Equals(known, g, StringComparison.OrdinalIgnoreCase)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            McpServerBootstrap.SetEnabledGroups(valid);

            return new
            {
                enabledGroups = valid,
                activeToolCount = McpServerBootstrap.ToolCount,
                allEnabled = valid.Length == 0
            };
        }
    }
}
