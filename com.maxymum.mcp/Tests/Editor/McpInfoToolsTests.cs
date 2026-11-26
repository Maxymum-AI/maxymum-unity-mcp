// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Core.Server;
using Maxymum.Mcp.Editor.Unity.Skills;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class McpInfoToolsTests : ToolTestBase
    {
        [Test]
        public void GetStats_HasToolAndSkillCounts()
        {
            var info = ParseJson(McpInfoTools.GetStats());
            Assert.GreaterOrEqual(info["toolCount"].Value<int>(), 0);
            Assert.GreaterOrEqual(info["skillCount"].Value<int>(), 0);
        }

        [Test]
        public void ListSkills_ReturnsArray()
        {
            ParseJsonArray(McpInfoTools.ListSkills());
        }

        [Test]
        public void GetClientInfo_HasExpectedKeys()
        {
            // Outside a live session the fields are null and omitted, so the test sets its own.
            McpContext.SetSessionId("info-session");
            McpContext.SetClientInfo("claude-code", "2.1");
            try
            {
                var info = ParseJson(McpInfoTools.GetClientInfo());
                Assert.AreEqual("info-session", info["sessionId"]?.Value<string>());
                Assert.AreEqual("claude-code", info["clientName"]?.Value<string>());
                Assert.AreEqual("2.1", info["clientVersion"]?.Value<string>());
            }
            finally
            {
                McpContext.SetSessionId(null);
                McpContext.SetClientInfo(null, null);
            }
        }

        [Test]
        public void ListGroups_HasGroupsArray()
        {
            var info = ParseJson(McpInfoTools.ListGroups());
            Assert.IsNotNull(info["groups"]);
            Assert.IsNotNull(info["allEnabled"]);
        }

        [Test]
        public void SetToolset_EmptyArray_EnablesAll()
        {
            var info = ParseJson(McpInfoTools.SetToolset(new string[0]));
            Assert.IsTrue(info["allEnabled"].Value<bool>());
        }

        // mcp_read_skill

        [Test]
        public void ReadSkill_EmptyName_ReturnsInvalidArgument()
        {
            AssertError(McpInfoTools.ReadSkill("   "), "InvalidArgument");
        }

        [Test]
        public void ReadSkill_UnknownName_ReturnsNotFound()
        {
            AssertError(McpInfoTools.ReadSkill("definitely-not-an-installed-skill"), "NotFound");
        }

        // Runs against the skills the host project has installed. A bare project has none, so the test is ignored there.
        [Test]
        public void ReadSkill_InstalledSkill_ReturnsNameDescriptionBodyPath()
        {
            var skills = SkillManager.ScanAll();
            if (skills.Count == 0)
                Assert.Ignore("No skills installed in this project.");

            var result = ParseJson(McpInfoTools.ReadSkill(skills[0].Name));
            Assert.AreEqual(skills[0].Name, result["name"]?.Value<string>());
            Assert.IsNotNull(result["body"]);
            Assert.IsNotNull(result["path"]);
        }

        [Test]
        public void ReadSkill_NameMatchIsCaseInsensitive()
        {
            var skills = SkillManager.ScanAll();
            if (skills.Count == 0)
                Assert.Ignore("No skills installed in this project.");

            var result = ParseJson(McpInfoTools.ReadSkill(skills[0].Name.ToUpperInvariant()));
            Assert.AreEqual(skills[0].Name, result["name"]?.Value<string>());
        }
    }
}
