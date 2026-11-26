// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Checks the GitTools argument validation that runs before git, since git and repo state vary by machine.</summary>
    [TestFixture]
    public class GitToolsTests : ToolTestBase
    {
        [Test]
        public async System.Threading.Tasks.Task BlameLine_EmptyPath_ReturnsInvalidArgument()
        {
            var result = await GitTools.BlameLine("", 1);
            AssertError(result, "InvalidArgument");
        }

        [Test]
        public async System.Threading.Tasks.Task BlameLine_NullPath_ReturnsInvalidArgument()
        {
            var result = await GitTools.BlameLine(null, 1);
            AssertError(result, "InvalidArgument");
        }

        [Test]
        public async System.Threading.Tasks.Task BlameLine_LineZero_ReturnsInvalidArgument()
        {
            var result = await GitTools.BlameLine("README.md", 0);
            AssertError(result, "InvalidArgument");
        }

        [Test]
        public async System.Threading.Tasks.Task BlameLine_NegativeLine_ReturnsInvalidArgument()
        {
            var result = await GitTools.BlameLine("README.md", -5);
            AssertError(result, "InvalidArgument");
        }

        // ListRefs needs git and a project under git, so the test is ignored when the tool answers an error.

        [Test]
        public async System.Threading.Tasks.Task ListRefs_ReturnsCurrentBranchAmongBranches()
        {
            if (!GitCheckpointStore.IsGitAvailable)
                Assert.Ignore("git not on PATH — skipping git_list_refs test.");

            var result = await GitTools.ListRefs();
            var r = Normalize(result);
            if (r.IsError)
                Assert.Ignore("project is not a git repository — skipping git_list_refs test.");

            var body = JObject.Parse(r.Content[0].Text);

            Assert.IsInstanceOf<JArray>(body["branches"], "branches should be an array");
            Assert.IsInstanceOf<JArray>(body["tags"], "tags should be an array");

            var currentBranch = body["currentBranch"]?.Value<string>();
            // A detached HEAD reports no current branch.
            if (currentBranch != null)
            {
                Assert.IsNotEmpty(currentBranch, "currentBranch should be non-empty when present");
                var branches = (JArray)body["branches"];
                var names = branches.Values<string>();
                CollectionAssert.Contains(System.Linq.Enumerable.ToList(names), currentBranch,
                    "branches should contain the current branch. body: " + r.Content[0].Text);
            }
        }

        [Test]
        public async System.Threading.Tasks.Task ListRefs_IncludeRemotes_AddsRemotesField()
        {
            if (!GitCheckpointStore.IsGitAvailable)
                Assert.Ignore("git not on PATH — skipping git_list_refs test.");

            var result = await GitTools.ListRefs(includeRemotes: true);
            var r = Normalize(result);
            if (r.IsError)
                Assert.Ignore("project is not a git repository — skipping git_list_refs test.");

            var body = JObject.Parse(r.Content[0].Text);
            Assert.IsInstanceOf<JArray>(body["remotes"], "remotes should be present when includeRemotes=true");
        }
    }
}
