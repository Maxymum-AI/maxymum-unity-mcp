// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Unity.Skills
{
    [NoAutoStaticsCleanup]
    public static partial class SkillManager
    {
        private static readonly Regex s_frontmatterRegex =
            new Regex(@"^---\s*\n(.*?)\n---\s*\n", RegexOptions.Singleline | RegexOptions.Compiled);
        private static readonly Regex s_frontmatterLineRegex =
            new Regex(@"^([\w-]+):\s*(.+)$", RegexOptions.Multiline | RegexOptions.Compiled);

        /// <summary>Skills folder the user writes, the project's .claude/skills.</summary>
        public static string SkillsRoot => Path.Combine(ProjectRoot, ".claude", "skills");

        /// <summary>Skills folder the AI maintains, the project's .claude/ai-skills. It is kept apart so a client cannot change the user's skills through it.</summary>
        public static string AiSkillsRoot => Path.Combine(ProjectRoot, ".claude", "ai-skills");

        private static string ProjectRoot => Path.GetDirectoryName(Application.dataPath) ?? "";

        public static List<SkillInfo> ScanAll()
        {
            var skills = new List<SkillInfo>();
            var root = SkillsRoot;

            if (!Directory.Exists(root))
                return skills;

            foreach (var dir in Directory.GetDirectories(root))
            {
                var skillFile = Path.Combine(dir, "SKILL.md");
                if (!File.Exists(skillFile))
                    continue;

                var info = ParseSkillFile(skillFile, dir);
                if (info != null)
                    skills.Add(info);
            }

            skills.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.Ordinal));
            return skills;
        }

        /// <summary>Folder of the skills the package ships.</summary>
        public static string PackageSkillsRoot
        {
            get
            {
                var packageInfo = UnityEditor.PackageManager.PackageInfo.FindForAssembly(
                    typeof(SkillManager).Assembly);
                if (packageInfo == null) return null;
                return Path.Combine(packageInfo.resolvedPath, "Skills~");
            }
        }

        /// <summary>
        /// Install the shipped skills that are missing from the project into its
        /// <c>.claude/skills</c>. Existing folders are never overwritten, so a user edit survives.
        /// </summary>
        public static int InstallDefaultSkills()
        {
            var projectRoot = SkillsRoot;
            Directory.CreateDirectory(projectRoot);
            var packageRoot = PackageSkillsRoot;
            if (string.IsNullOrEmpty(packageRoot) || !Directory.Exists(packageRoot))
                return 0;

            int installed = 0;
            foreach (var sourceDir in Directory.GetDirectories(packageRoot))
            {
                var skillName = Path.GetFileName(sourceDir);
                var targetDir = Path.Combine(projectRoot, skillName);

                if (Directory.Exists(targetDir))
                    continue;

                CopyDirectory(sourceDir, targetDir);
                installed++;
            }

            return installed;
        }

        private static void CopyDirectory(string source, string target)
        {
            Directory.CreateDirectory(target);

            foreach (var file in Directory.GetFiles(source))
            {
                var destFile = Path.Combine(target, Path.GetFileName(file));
                File.Copy(file, destFile, false);
            }

            foreach (var dir in Directory.GetDirectories(source))
            {
                var destDir = Path.Combine(target, Path.GetFileName(dir));
                CopyDirectory(dir, destDir);
            }
        }

        private static SkillInfo ParseSkillFile(string filePath, string dirPath)
        {
            try
            {
                var content = File.ReadAllText(filePath);
                var match = s_frontmatterRegex.Match(content);

                string name = Path.GetFileName(dirPath);
                string description = "";
                string body = content;

                if (match.Success)
                {
                    var frontmatter = match.Groups[1].Value;
                    name = ExtractField(frontmatter, "name") ?? name;
                    description = ExtractField(frontmatter, "description") ?? "";
                    body = content.Substring(match.Length).TrimStart();
                }

                return new SkillInfo(name, description, filePath, body);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Maxymum MCP] Could not read the skill at {filePath}: {ex.Message}");
                return null;
            }
        }

        private static string ExtractField(string frontmatter, string field)
        {
            foreach (Match m in s_frontmatterLineRegex.Matches(frontmatter))
            {
                if (string.Equals(m.Groups[1].Value, field, StringComparison.OrdinalIgnoreCase))
                    return m.Groups[2].Value.Trim();
            }
            return null;
        }
    }
}
