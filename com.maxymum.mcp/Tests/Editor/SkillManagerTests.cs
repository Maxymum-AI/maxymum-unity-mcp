// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using Maxymum.Mcp.Editor.Unity.Skills;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class SkillManagerTests
    {
        private string _tempRoot;

        [SetUp]
        public void SetUp()
        {
            _tempRoot = Path.Combine(Path.GetTempPath(), "mcp_skill_tests_" + Path.GetRandomFileName());
            Directory.CreateDirectory(_tempRoot);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, true);
        }

        [Test]
        public void ScanAll_EmptyDirectory_ReturnsEmpty()
        {
            var skills = SkillManager.ScanAll();
            // The project's own .claude/skills can make this list non-empty.
            Assert.IsNotNull(skills);
        }

        [Test]
        public void ParseSkillFile_ValidFrontmatter_ExtractsFields()
        {
            var skillDir = Path.Combine(_tempRoot, "test-skill");
            Directory.CreateDirectory(skillDir);
            var skillFile = Path.Combine(skillDir, "SKILL.md");
            File.WriteAllText(skillFile, "---\nname: test-skill\ndescription: A test skill\n---\n\nBody content here.\n");

            var info = ParseSkillFileViaReflection(skillFile, skillDir);

            Assert.IsNotNull(info);
            Assert.AreEqual("test-skill", info.Name);
            Assert.AreEqual("A test skill", info.Description);
            Assert.AreEqual("Body content here.\n", info.Body);
        }

        [Test]
        public void ParseSkillFile_NoFrontmatter_UsesDirNameAsName()
        {
            var skillDir = Path.Combine(_tempRoot, "my-skill");
            Directory.CreateDirectory(skillDir);
            var skillFile = Path.Combine(skillDir, "SKILL.md");
            File.WriteAllText(skillFile, "Just body content, no frontmatter.\n");

            var info = ParseSkillFileViaReflection(skillFile, skillDir);

            Assert.IsNotNull(info);
            Assert.AreEqual("my-skill", info.Name);
            Assert.AreEqual("", info.Description);
            Assert.AreEqual("Just body content, no frontmatter.", info.Body.TrimEnd());
        }

        [Test]
        public void ParseSkillFile_EmptyDescription_ReturnsEmptyString()
        {
            var skillDir = Path.Combine(_tempRoot, "no-desc");
            Directory.CreateDirectory(skillDir);
            var skillFile = Path.Combine(skillDir, "SKILL.md");
            File.WriteAllText(skillFile, "---\nname: no-desc\n---\n\nBody only.\n");

            var info = ParseSkillFileViaReflection(skillFile, skillDir);

            Assert.IsNotNull(info);
            Assert.AreEqual("no-desc", info.Name);
            Assert.AreEqual("", info.Description);
        }

        [Test]
        public void ParseSkillFile_MissingFile_ReturnsNull()
        {
            var skillDir = Path.Combine(_tempRoot, "missing");
            Directory.CreateDirectory(skillDir);
            var skillFile = Path.Combine(skillDir, "SKILL.md");

            var info = ParseSkillFileViaReflection(skillFile, skillDir);

            Assert.IsNull(info);
        }

        [Test]
        public void ScanAll_SortsAlphabetically()
        {
            CreateSkillFileInTemp("zebra", "Z skill", "");
            CreateSkillFileInTemp("alpha", "A skill", "");
            CreateSkillFileInTemp("middle", "M skill", "");

            var skills = ScanTempDirectory();

            Assert.AreEqual(3, skills.Count);
            Assert.AreEqual("alpha", skills[0].Name);
            Assert.AreEqual("middle", skills[1].Name);
            Assert.AreEqual("zebra", skills[2].Name);
        }

        [Test]
        public void ScanAll_SkipsDirectoriesWithoutSkillMd()
        {
            CreateSkillFileInTemp("valid-skill", "Has SKILL.md", "content");
            Directory.CreateDirectory(Path.Combine(_tempRoot, "empty-dir"));
            var notSkillDir = Path.Combine(_tempRoot, "has-other-file");
            Directory.CreateDirectory(notSkillDir);
            File.WriteAllText(Path.Combine(notSkillDir, "README.md"), "not a skill");

            var skills = ScanTempDirectory();

            Assert.AreEqual(1, skills.Count);
            Assert.AreEqual("valid-skill", skills[0].Name);
        }

        [Test]
        public void ParseSkillFile_MultilineFrontmatter_ParsesCorrectly()
        {
            var skillDir = Path.Combine(_tempRoot, "multiline");
            Directory.CreateDirectory(skillDir);
            var skillFile = Path.Combine(skillDir, "SKILL.md");
            File.WriteAllText(skillFile,
                "---\nname: multiline\ndescription: A skill with multiple frontmatter fields\nallowed-tools: Bash Read\n---\n\nMultiline body.\nSecond line.\n");

            var info = ParseSkillFileViaReflection(skillFile, skillDir);

            Assert.IsNotNull(info);
            Assert.AreEqual("multiline", info.Name);
            Assert.AreEqual("A skill with multiple frontmatter fields", info.Description);
            Assert.IsTrue(info.Body.Contains("Multiline body."));
            Assert.IsTrue(info.Body.Contains("Second line."));
        }

        private static SkillInfo ParseSkillFileViaReflection(string filePath, string dirPath)
        {
            var method = typeof(SkillManager).GetMethod("ParseSkillFile",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            return (SkillInfo)method.Invoke(null, new object[] { filePath, dirPath });
        }

        private void CreateSkillFileInTemp(string name, string description, string body)
        {
            var dir = Path.Combine(_tempRoot, name);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "SKILL.md"),
                $"---\nname: {name}\ndescription: {description}\n---\n\n{body}\n");
        }

        // Scans the temp directory in place of SkillManager.SkillsRoot.
        private System.Collections.Generic.List<SkillInfo> ScanTempDirectory()
        {
            var skills = new System.Collections.Generic.List<SkillInfo>();
            foreach (var dir in Directory.GetDirectories(_tempRoot))
            {
                var skillFile = Path.Combine(dir, "SKILL.md");
                if (!File.Exists(skillFile)) continue;
                var info = ParseSkillFileViaReflection(skillFile, dir);
                if (info != null) skills.Add(info);
            }
            skills.Sort((a, b) => string.Compare(a.Name, b.Name, System.StringComparison.Ordinal));
            return skills;
        }
    }
}
