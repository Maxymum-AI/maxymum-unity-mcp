// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using System.Linq;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

namespace Maxymum.Mcp.Editor.Tests
{
    // The happy path opens and saves the active scene, which would disturb the user's editor, so these tests cover validation, listing and NotFound.
    [TestFixture]
    public class CheckpointToolsTests : ToolTestBase
    {
        [Test]
        public async System.Threading.Tasks.Task Create_EmptyName_ReturnsInvalidArgument()
        {
            AssertError(await CheckpointTools.Create(""), "InvalidArgument");
        }

        [Test]
        public async System.Threading.Tasks.Task Create_WhitespaceName_ReturnsInvalidArgument()
        {
            AssertError(await CheckpointTools.Create("   "), "InvalidArgument");
        }

        [Test]
        public async System.Threading.Tasks.Task Create_NameWithSlash_ReturnsInvalidArgument()
        {
            AssertError(await CheckpointTools.Create("foo/bar"), "InvalidArgument");
        }

        [Test]
        public async System.Threading.Tasks.Task Create_NameWithSpace_ReturnsInvalidArgument()
        {
            AssertError(await CheckpointTools.Create("with space"), "InvalidArgument");
        }

        [Test]
        public async System.Threading.Tasks.Task Create_NameTooLong_ReturnsInvalidArgument()
        {
            AssertError(await CheckpointTools.Create(new string('a', 65)), "InvalidArgument");
        }

        /// <summary>
        /// The checkpoint before an external client's approved write is named after the client, and a
        /// name this validation refuses is a checkpoint not taken, with the write going ahead anyway.
        /// The client chooses its name, and one that sends none is named by its User-Agent, so nothing
        /// bounds the length but the name builder.
        /// </summary>
        [Test]
        public void ExternalClientCheckpointNames_PassNameValidation()
        {
            foreach (var client in new[]
                     {
                         "claude-code",
                         "an-mcp-client-whose-name-is-39-chars-xx",
                         "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36",
                     })
            {
                var name = GitCheckpointStore.NewAutoExternalName(client);
                Assert.IsNull(CheckpointTools.ValidateName(name),
                    $"'{name}' ({name.Length} chars, for client '{client}') is refused, so no checkpoint is "
                    + "taken before that client's write");
                StringAssert.StartsWith("_external_", name);
                StringAssert.IsMatch("_[0-9a-f]{15,}$", name,
                    $"for client '{client}', the time that keeps two such names apart was cut off");
            }
        }

        [Test]
        public void List_ReportsCheckpointsAndStoreSize()
        {
            // Checkpoint sizes vary widely, so the list reports disk cost, not only a count.
            var payload = ParseJson(CheckpointTools.List());
            Assert.IsNotNull(payload["checkpoints"], "the checkpoint list itself must still be there");
            Assert.IsNotNull(payload["storeSizeBytes"], "the store's disk cost must be reported");
            Assert.IsNotNull(payload["storeSize"], "a human-readable size rides along for the client to show");
            Assert.IsNotNull(payload["totalCount"], "totalCount is missing");
            Assert.IsNotNull(payload["truncated"]);
        }

        // Paging

        private static GitCheckpointStore.TagRecord Tag(string name, long unix) =>
            new GitCheckpointStore.TagRecord { Name = name, UnixSeconds = unix, CommitHash = name + "-hash" };

        [Test]
        public void CheckpointPages_AreNewestFirstAndStable()
        {
            var tags = new[] { Tag("old", 100), Tag("newest", 300), Tag("mid-b", 200), Tag("mid-a", 200) };

            var all = CheckpointTools.PageCheckpoints(tags, null, 0, 10, out var total);
            Assert.AreEqual(4, total);
            CollectionAssert.AreEqual(new[] { "newest", "mid-a", "mid-b", "old" }, all.Select(t => t.Name).ToArray(),
                "not newest-first, or equal timestamps are not ordered stably");

            var page2 = CheckpointTools.PageCheckpoints(tags, null, 2, 2, out _);
            CollectionAssert.AreEqual(new[] { "mid-b", "old" }, page2.Select(t => t.Name).ToArray());
        }

        [Test]
        public void CheckpointPages_FilterBeforePaging()
        {
            var tags = new[] { Tag("auto-1", 1), Tag("before-refactor", 2), Tag("auto-2", 3) };
            var page = CheckpointTools.PageCheckpoints(tags, "AUTO", 0, 1, out var total);
            Assert.AreEqual(2, total, "the filter must apply before the page, so totalCount counts matches");
            Assert.AreEqual("auto-2", page.Single().Name);
        }

        [Test]
        public void Delete_MissingCheckpoint_ReturnsNotFound()
        {
            AssertError(CheckpointTools.Delete("__no_such_checkpoint__"), "NotFound");
        }

        [Test]
        public void Restore_MissingCheckpoint_ReturnsNotFound()
        {
            AssertError(CheckpointTools.Restore("__no_such_checkpoint__"), "NotFound");
        }

        // Diff and dry run. These use the real checkpoint repo and skip when git is missing. Teardown deletes their tag and sentinel asset.

        const string Fixture = "CheckpointToolsTests";
        const string SentinelName = "__mcp_checkpoint_diff_sentinel__";
        string _checkpointName;
        string _sentinelAssetPath;

        static void RequireGit()
        {
            if (!GitCheckpointStore.IsGitAvailable)
                Assert.Ignore("git not on PATH — skipping checkpoint repo test.");
        }

        [TearDown]
        public override void TearDown()
        {
            if (_checkpointName != null && GitCheckpointStore.IsRepoInitialized)
                GitCheckpointStore.DeleteTag(_checkpointName);
            _checkpointName = null;

            if (!string.IsNullOrEmpty(_sentinelAssetPath) && File.Exists(_sentinelAssetPath))
                AssetDatabase.DeleteAsset(_sentinelAssetPath);
            _sentinelAssetPath = null;

            DeleteScratchFolder(Fixture);
            base.TearDown();
        }

        string CreateSentinelAsset(string contents)
        {
            var folder = EnsureScratchFolder(Fixture);
            var assetPath = folder + "/" + SentinelName + ".txt";
            var diskPath = Path.Combine(Directory.GetCurrentDirectory(), assetPath);
            File.WriteAllText(diskPath, contents);
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            return assetPath;
        }

        [Test]
        public void Diff_NoCheckpointArgWithCheckpointsAbsent_IsGracefulOrShowsChanges()
        {
            RequireGit();

            var result = CheckpointTools.Diff();
            var r = Normalize(result);

            // A project with no checkpoints answers Conflict. One with checkpoints answers changedFiles.
            if (r.IsError)
            {
                var body = JObject.Parse(r.Content[0].Text);
                Assert.AreEqual("Conflict", body["kind"]?.Value<string>(),
                    "no-checkpoint diff should degrade to Conflict, body: " + r.Content[0].Text);
            }
            else
            {
                var body = ParseJson(result);
                Assert.IsInstanceOf<JArray>(body["changedFiles"], "changedFiles should be an array");
            }
        }

        [Test]
        public async System.Threading.Tasks.Task Diff_AfterModifyingTrackedFile_ShowsTheChange()
        {
            RequireGit();

            _sentinelAssetPath = CreateSentinelAsset("original\n");

            _checkpointName = "__mcp_test_diff_cp__";
            var created = await CheckpointTools.Create(_checkpointName);
            // Create saves scenes, and the test skips if that fails on this machine.
            var createdNorm = Normalize(created);
            if (createdNorm.IsError)
                Assert.Ignore("checkpoint create failed (repo unavailable in this environment): "
                    + createdNorm.Content[0].Text);

            var diskPath = Path.Combine(Directory.GetCurrentDirectory(), _sentinelAssetPath);
            File.WriteAllText(diskPath, "modified\n");

            var body = ParseJson(CheckpointTools.Diff(_checkpointName, nameOnly: true));
            var changed = (JArray)body["changedFiles"];
            Assert.IsNotNull(changed);

            var found = false;
            foreach (var entry in changed)
            {
                var path = entry["path"]?.Value<string>();
                if (path != null && path.Contains(SentinelName))
                {
                    found = true;
                    var status = entry["status"]?.Value<string>();
                    Assert.AreEqual("M", status, "sentinel should report as Modified");
                }
            }
            Assert.IsTrue(found, "diff should list the modified sentinel file. body: " + body);
        }

        [Test]
        public async System.Threading.Tasks.Task Restore_DryRun_PreviewsWithoutMutatingWorkingTree()
        {
            RequireGit();

            _sentinelAssetPath = CreateSentinelAsset("checkpoint-state\n");

            _checkpointName = "__mcp_test_dryrun_cp__";
            var created = await CheckpointTools.Create(_checkpointName);
            var createdNorm = Normalize(created);
            if (createdNorm.IsError)
                Assert.Ignore("checkpoint create failed (repo unavailable in this environment): "
                    + createdNorm.Content[0].Text);

            // A real restore would discard this change, and a dry run must not.
            var diskPath = Path.Combine(Directory.GetCurrentDirectory(), _sentinelAssetPath);
            File.WriteAllText(diskPath, "working-tree-state\n");

            var body = ParseJson(CheckpointTools.Restore(_checkpointName, dryRun: true));

            Assert.IsTrue(body["dryRun"]?.Value<bool>() ?? false, "dryRun flag should be true");
            Assert.IsInstanceOf<JArray>(body["wouldChange"], "preview should list wouldChange entries");
            Assert.IsNotNull(body["note"]?.Value<string>(), "preview should carry an explanatory note");

            Assert.IsTrue(File.Exists(diskPath), "sentinel file must still exist after a dry run");
            Assert.AreEqual("working-tree-state\n", File.ReadAllText(diskPath),
                "dry run must NOT reset the working tree — file content should be untouched");
        }

        // Replacing a checkpoint by name

        [Test]
        public async System.Threading.Tasks.Task Create_SecondTimeWithTheSameName_SaysItReplacedOne()
        {
            RequireGit();
            _checkpointName = "__mcp_test_replace_cp__";
            var first = Normalize(await CheckpointTools.Create(_checkpointName));
            if (first.IsError) Assert.Ignore("checkpoint create failed (repo unavailable in this environment): " + first.Content[0].Text);

            var second = ParseJson(await CheckpointTools.Create(_checkpointName));

            Assert.IsTrue(second["replacedExisting"]?.Value<bool>() == true, "the earlier checkpoint was replaced without a word: " + second);
        }
    }
}
