// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.IO;
using System.Text.RegularExpressions;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Maxymum.Mcp.Editor.Unity.Skills;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Tools for the skills a client writes for itself, kept apart from the skills people write.</summary>
    [McpToolGroup("AiSkills")]
    [NoAutoStaticsCleanup]
    internal static partial class AiSkillTools
    {
        private static readonly Regex s_nameRegex = new Regex(@"^[a-z0-9][a-z0-9\-_]{0,62}$", RegexOptions.Compiled);
        private static readonly Regex s_frontmatterRegex =
            new Regex(@"^---\s*\n(.*?)\n---\s*\n", RegexOptions.Singleline | RegexOptions.Compiled);
        private static readonly Regex s_frontmatterLineRegex =
            new Regex(@"^([\w-]+):\s*(.+)$", RegexOptions.Multiline | RegexOptions.Compiled);

        // Read only tools

        [McpTool("List the skills the AI wrote for itself (its AI-skills directory). The skills installed for the project are mcp_list_skills.")]
        public static object List()
        {
            var root = SkillManager.AiSkillsRoot;
            var arr = new System.Collections.Generic.List<object>();
            if (Directory.Exists(root))
            {
                foreach (var dir in Directory.GetDirectories(root))
                {
                    var skillFile = Path.Combine(dir, "SKILL.md");
                    if (!File.Exists(skillFile)) continue;

                    var (name, description, _) = ParseSkillFile(skillFile, Path.GetFileName(dir));
                    arr.Add(new
                    {
                        name = name,
                        description = description,
                        path = RelativePath(skillFile)
                    });
                }
            }

            return new
            {
                root = RelativePath(root),
                count = arr.Count,
                skills = arr.ToArray()
            };
        }

        [McpTool("Read an AI skill's full contents (frontmatter + body).")]
        public static object Read(
            [McpDescription("Skill folder name under AI-skills dir")] string name)
        {
            var err = ValidateName(name);
            if (err != null) return ToolError.InvalidArgument(err);

            var skillFile = Path.Combine(SkillManager.AiSkillsRoot, name, "SKILL.md");
            if (!File.Exists(skillFile))
                return ToolError.NotFound("AI skill", name, suggestion: ToolName.Of(typeof(AiSkillTools), nameof(AiSkillTools.List)));

            var (parsedName, description, body) = ParseSkillFile(skillFile, name);
            return new
            {
                name = parsedName,
                description = description,
                body = body,
                path = RelativePath(skillFile)
            };
        }

        // Mutating tools

        [McpTool("Create a new AI-maintained skill under the project's AI-skills directory (.claude/ai-skills).", RequiresApproval = true)]
        public static object Create(
            [McpDescription("Folder name. Lowercase, digits, '-' or '_'. Max 63 chars.")] string name,
            [McpDescription("Short, specific description of when this skill should be used")] string description,
            [McpDescription("Skill body in Markdown")] string body)
        {
            var err = ValidateName(name);
            if (err != null) return ToolError.InvalidArgument(err);
            if (string.IsNullOrWhiteSpace(description))
                return ToolError.InvalidArgument("Description is required.");
            if (string.IsNullOrWhiteSpace(body))
                return ToolError.InvalidArgument("Body is required.");

            var dirPath = Path.Combine(SkillManager.AiSkillsRoot, name);
            var filePath = Path.Combine(dirPath, "SKILL.md");
            if (File.Exists(filePath))
                return ToolError.Conflict($"AI skill '{name}' already exists.",
                    hint: $"Use {ToolName.Of(typeof(AiSkillTools), nameof(Update))} to modify it.");

            // Never shadow a skill a person wrote under the same name.
            var userSkillPath = Path.Combine(SkillManager.SkillsRoot, name, "SKILL.md");
            if (File.Exists(userSkillPath))
                return ToolError.Conflict($"A user-authored skill named '{name}' already exists.",
                    hint: "Choose a different name for the AI skill.");

            Directory.CreateDirectory(dirPath);
            WriteSkillFile(filePath, name, description, body);

            return new
            {
                name = name,
                path = RelativePath(filePath),
                message = $"Created AI skill '{name}'"
            };
        }

        [McpTool("Update an existing AI skill's description and/or body. Null leaves a field unchanged.",
                 RequiresApproval = true)]
        public static object Update(
            [McpDescription("Skill name. Must already exist under AI-skills dir.")] string name,
            [McpDescription("New description. Omit to keep existing.")] string description = null,
            [McpDescription("New body in Markdown. Omit to keep existing.")] string body = null)
        {
            var err = ValidateName(name);
            if (err != null) return ToolError.InvalidArgument(err);

            var filePath = Path.Combine(SkillManager.AiSkillsRoot, name, "SKILL.md");
            if (!File.Exists(filePath))
                return ToolError.NotFound("AI skill", name, suggestion: ToolName.Of(typeof(AiSkillTools), nameof(AiSkillTools.List)));

            if (description == null && body == null)
                return ToolError.InvalidArgument("Nothing to update — provide at least a description or body.");

            var (_, existingDescription, existingBody) = ParseSkillFile(filePath, name);
            var newDescription = description ?? existingDescription;
            var newBody = body ?? existingBody;

            WriteSkillFile(filePath, name, newDescription, newBody);

            return new
            {
                name = name,
                path = RelativePath(filePath),
                message = $"Updated AI skill '{name}'"
            };
        }

        [McpTool("Delete an AI skill folder from the project's AI-skills directory — SKILL.md and the "
                 + "whole subtree beneath it, recursively. Removed from disk with no undo.",
                 RequiresApproval = true)]
        public static object Delete(
            [McpDescription("Skill name")] string name)
        {
            var err = ValidateName(name);
            if (err != null) return ToolError.InvalidArgument(err);

            var dirPath = Path.Combine(SkillManager.AiSkillsRoot, name);
            if (!Directory.Exists(dirPath))
                return ToolError.NotFound("AI skill", name, suggestion: ToolName.Of(typeof(AiSkillTools), nameof(AiSkillTools.List)));

            Directory.Delete(dirPath, true);
            return $"Deleted AI skill '{name}'";
        }

        // Helpers

        private static string ValidateName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return "Skill name is required.";
            if (!s_nameRegex.IsMatch(name))
                return "Skill name must be lowercase letters, digits, hyphens or underscores, starting with a letter/digit (max 63 chars).";
            return null;
        }

        private static void WriteSkillFile(string filePath, string name, string description, string body)
        {
            var sanitizedDescription = description.Replace("\r", "").Replace("\n", " ").Trim();
            // Double quote it, since a plain YAML scalar cannot hold ": " and YAML parsing clients reject that.
            var quoted = "\"" + sanitizedDescription.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
            var content = $"---\nname: {name}\ndescription: {quoted}\n---\n\n{body.TrimEnd()}\n";
            File.WriteAllText(filePath, content);
        }

        private static (string name, string description, string body) ParseSkillFile(string filePath, string fallbackName)
        {
            var content = File.ReadAllText(filePath);
            var match = s_frontmatterRegex.Match(content);

            string name = fallbackName;
            string description = "";
            string body = content;

            if (match.Success)
            {
                var frontmatter = match.Groups[1].Value;
                name = ExtractField(frontmatter, "name") ?? fallbackName;
                description = ExtractField(frontmatter, "description") ?? "";
                body = content.Substring(match.Length).TrimStart();
            }

            return (name, description, body);
        }

        private static string ExtractField(string frontmatter, string field)
        {
            foreach (Match m in s_frontmatterLineRegex.Matches(frontmatter))
            {
                if (string.Equals(m.Groups[1].Value, field, StringComparison.OrdinalIgnoreCase))
                    return Unquote(m.Groups[2].Value.Trim());
            }
            return null;
        }

        // Undo the escapes WriteSkillFile writes, or strip single quotes.
        private static string Unquote(string value)
        {
            if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"')
            {
                var inner = value.Substring(1, value.Length - 2);
                var sb = new System.Text.StringBuilder(inner.Length);
                for (int i = 0; i < inner.Length; i++)
                {
                    if (inner[i] == '\\' && i + 1 < inner.Length) { sb.Append(inner[++i]); continue; }
                    sb.Append(inner[i]);
                }
                return sb.ToString();
            }
            if (value.Length >= 2 && value[0] == '\'' && value[value.Length - 1] == '\'')
                return value.Substring(1, value.Length - 2).Replace("''", "'");
            return value;
        }

        private static string RelativePath(string absolutePath)
        {
            try
            {
                return Maxymum.Mcp.Editor.Unity.McpPaths.ProjectRelative(absolutePath);
            }
            catch { }
            return absolutePath;
        }
    }
}
