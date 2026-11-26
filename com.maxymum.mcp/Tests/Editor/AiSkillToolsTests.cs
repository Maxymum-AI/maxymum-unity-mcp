// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class AiSkillToolsTests : ToolTestBase
    {
        [Test]
        public void List_ReturnsExpectedShape()
        {
            var info = ParseJson(AiSkillTools.List());
            Assert.IsNotNull(info["count"]);
            Assert.IsNotNull(info["skills"]);
        }

        [Test]
        public void Read_BadName_ReturnsInvalidArgument()
        {
            // Names must be lowercase ASCII.
            AssertError(AiSkillTools.Read("Has-Caps"), "InvalidArgument");
        }

        [Test]
        public void Read_UnknownSkill_ReturnsNotFound()
        {
            AssertError(AiSkillTools.Read("definitely-not-a-real-skill-xyz"), "NotFound");
        }

        [Test]
        public void Create_BadName_ReturnsInvalidArgument()
        {
            AssertError(
                AiSkillTools.Create("BadName_With_Caps", "desc", "body"),
                "InvalidArgument");
        }

        [Test]
        public void Create_EmptyDescription_ReturnsInvalidArgument()
        {
            AssertError(
                AiSkillTools.Create("good-name", "", "body"),
                "InvalidArgument");
        }

        [Test]
        public void Update_UnknownSkill_ReturnsNotFound()
        {
            AssertError(
                AiSkillTools.Update("definitely-not-a-real-skill-xyz", "desc", "body"),
                "NotFound");
        }

        [Test]
        public void Delete_UnknownSkill_ReturnsNotFound()
        {
            AssertError(
                AiSkillTools.Delete("definitely-not-a-real-skill-xyz"),
                "NotFound");
        }
    }
}
