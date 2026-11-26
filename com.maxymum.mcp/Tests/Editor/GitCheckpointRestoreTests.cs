// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using System.Linq;
using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Runs the real restore git commands against a throwaway repo in the temp folder.
    /// A restore on the live project would discard the developer's work, and CheckpointTools.Restore refreshes the AssetDatabase, which hangs a test.
    /// Only a missing git is ignored. Everything else asserts.
    /// </summary>
    [TestFixture]
    [NoAutoStaticsCleanup]
    public partial class GitCheckpointRestoreTests
    {
        string _root;
        IDisposable _scope;

        // Mirrors GitCheckpointStore.TrackedPaths. Each one exists, because git fails on a pathspec that matches nothing.
        static readonly string[] TrackedDirs = { "Assets", "ProjectSettings", "Packages" };

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "mcp-checkpoint-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            foreach (var d in TrackedDirs)
            {
                Directory.CreateDirectory(Path.Combine(_root, d));
                // Git does not track empty folders, so a keep file makes each path real.
                File.WriteAllText(Path.Combine(_root, d, ".gitkeep"), "");
            }

            // Redirect before checking git, since RedirectForTests forces detection when Init has not run.
            _scope = GitCheckpointStore.RedirectForTests(_root);

            if (!GitCheckpointStore.IsGitAvailable)
                Assert.Ignore("git not on PATH — the product disables checkpoints in this state too.");

            Assert.IsTrue(GitCheckpointStore.EnsureInitialized(), "temp checkpoint repo should initialize");
        }

        [TearDown]
        public void TearDown()
        {
            // Restore the real paths first, so a failed delete cannot leave the store on a missing folder.
            _scope?.Dispose();
            _scope = null;

            if (_root != null)
            {
                TryDeleteTree(_root);
                _root = null;
            }
        }

        static void TryDeleteTree(string path)
        {
            try
            {
                if (!Directory.Exists(path)) return;
                // Git marks objects read only on Windows, and Directory.Delete refuses those.
                foreach (var f in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
                }
                Directory.Delete(path, recursive: true);
            }
            catch (Exception ex)
            {
                // A leaked temp folder must not fail the test and hide its real result.
                UnityEngine.Debug.LogWarning($"[tests] could not delete temp checkpoint repo: {ex.Message}");
            }
        }

        string Asset(string relative) => Path.Combine(_root, "Assets", relative);

        void Write(string relative, string contents) => File.WriteAllText(Asset(relative), contents);

        /// <summary>Read a restored file without normalising line endings.</summary>
        string ReadAsset(string relative) => File.ReadAllText(Asset(relative));

        string CommitAndTag(string tag)
        {
            var hash = GitCheckpointStore.CreateCommit("checkpoint: " + tag);
            Assert.IsNotNull(hash, "CreateCommit should return a hash");
            Assert.IsTrue(GitCheckpointStore.CreateOrReplaceTag(tag, hash), "tagging should succeed");
            return hash;
        }

        // Restore

        [Test]
        public void Restore_ReturnsAModifiedFileToItsCheckpointContent()
        {
            Write("player.txt", "checkpoint-state\n");
            CommitAndTag("cp1");

            Write("player.txt", "wrecked-by-the-ai\n");
            Assert.AreEqual("wrecked-by-the-ai\n", ReadAsset("player.txt"),
                "precondition: the working tree diverged");

            Assert.IsTrue(GitCheckpointStore.Restore("cp1", out _), "Restore should report success");

            Assert.AreEqual("checkpoint-state\n", ReadAsset("player.txt"),
                "restore must return the file to its checkpoint content — this is the whole point of the feature");
        }

        [Test]
        public void Restore_BringsBackAFileDeletedAfterTheCheckpoint()
        {
            Write("keep.txt", "important\n");
            CommitAndTag("cp1");

            File.Delete(Asset("keep.txt"));
            Assert.IsFalse(File.Exists(Asset("keep.txt")), "precondition: file was deleted");

            Assert.IsTrue(GitCheckpointStore.Restore("cp1", out _));

            Assert.IsTrue(File.Exists(Asset("keep.txt")), "a file deleted after the checkpoint must come back");
            Assert.AreEqual("important\n", ReadAsset("keep.txt"));
        }

        [Test]
        public void Restore_RemovesAFileCreatedAfterTheCheckpoint()
        {
            Write("original.txt", "v1\n");
            CommitAndTag("cp1");

            Write("added-later.txt", "should not survive\n");

            Assert.IsTrue(GitCheckpointStore.Restore("cp1", out _));

            Assert.IsFalse(File.Exists(Asset("added-later.txt")),
                "clean -fdx must remove files created after the checkpoint, or a restore leaves debris behind");
            Assert.IsTrue(File.Exists(Asset("original.txt")), "the checkpointed file must survive");
        }

        // Scope

        [Test]
        public void Restore_LeavesUntrackedTopLevelPathsAlone()
        {
            // clean -fdx with no pathspec wipes the project. The pathspec spares Library, UserSettings and user files.
            var outsidePath = Path.Combine(_root, "Library");
            Directory.CreateDirectory(outsidePath);
            var outsideFile = Path.Combine(outsidePath, "do-not-delete.txt");
            File.WriteAllText(outsideFile, "untracked\n");

            var rootFile = Path.Combine(_root, "loose-root-file.txt");
            File.WriteAllText(rootFile, "also untracked\n");

            Write("a.txt", "v1\n");
            CommitAndTag("cp1");
            Write("a.txt", "v2\n");

            Assert.IsTrue(GitCheckpointStore.Restore("cp1", out _));

            Assert.IsTrue(File.Exists(outsideFile), "restore must not touch Library/");
            Assert.AreEqual("untracked\n", File.ReadAllText(outsideFile));
            Assert.IsTrue(File.Exists(rootFile), "restore must not touch loose files at the project root");
        }

        // History

        [Test]
        public void Restore_CanGoBackToAnEarlierCheckpointNotJustTheLatest()
        {
            Write("level.txt", "one\n");
            CommitAndTag("cp1");

            Write("level.txt", "two\n");
            CommitAndTag("cp2");

            Write("level.txt", "three-uncommitted\n");

            Assert.IsTrue(GitCheckpointStore.Restore("cp1", out _), "restoring the older checkpoint should succeed");
            Assert.AreEqual("one\n", ReadAsset("level.txt"),
                "restoring cp1 must land on cp1's content, not cp2's and not the working tree's");

            Assert.IsTrue(GitCheckpointStore.Restore("cp2", out _), "and forward again");
            Assert.AreEqual("two\n", ReadAsset("level.txt"));
        }

        [Test]
        public void Restore_AcceptsABareCommitHash()
        {
            // A restore may name a commit by hash rather than by tag, so the hash path must not rot.
            Write("scene.txt", "at-hash\n");
            var hash = GitCheckpointStore.CreateCommit("no tag for this one");
            Assert.IsNotNull(hash);

            Write("scene.txt", "changed\n");

            Assert.IsTrue(GitCheckpointStore.Restore(hash, out _), "Restore should accept a raw commit hash");
            Assert.AreEqual("at-hash\n", ReadAsset("scene.txt"));
        }

        // Preview

        [Test]
        public void DiffWorkingTree_ReportsTheChangeAndChangesNothing()
        {
            Write("a.txt", "v1\n");
            CommitAndTag("cp1");
            Write("a.txt", "v2\n");

            var diff = GitCheckpointStore.DiffWorkingTree("cp1", nameOnly: true);
            Assert.IsTrue(diff.Ok, "diff should succeed: " + diff.Error);

            var mentionsFile = false;
            foreach (var e in diff.Entries)
                if (e.Path != null && e.Path.Contains("a.txt")) mentionsFile = true;
            Assert.IsTrue(mentionsFile, "the modified file should appear in the diff");

            Assert.AreEqual("v2\n", ReadAsset("a.txt"),
                "computing a preview must never touch the working tree");
        }

        // checkpoint_diff lists new files. git diff against a ref compares with the index, which lacks files created since the last checkpoint.

        private static string StatusOf(GitCheckpointStore.DiffResult diff, string fileName)
        {
            foreach (var e in diff.Entries)
                if (e.Path != null && e.Path.EndsWith(fileName, StringComparison.Ordinal)) return e.Status;
            return null;
        }

        [Test]
        public void DiffWorkingTree_ListsAFileCreatedAfterTheCheckpointAsAdded()
        {
            Write("kept.txt", "v1\n");
            Write("edited.txt", "v1\n");
            Write("removed.txt", "v1\n");
            CommitAndTag("cp1");

            Write("edited.txt", "v2\n");
            File.Delete(Asset("removed.txt"));
            Write("added.txt", "brand new\n");

            var diff = GitCheckpointStore.DiffWorkingTree("cp1", nameOnly: true);
            Assert.IsTrue(diff.Ok, "diff should succeed: " + diff.Error);

            Assert.AreEqual("A", StatusOf(diff, "added.txt"),
                "a file created after the checkpoint is missing from the diff");
            Assert.AreEqual("M", StatusOf(diff, "edited.txt"), "the edit stopped showing");
            Assert.AreEqual("D", StatusOf(diff, "removed.txt"), "the deletion stopped showing");
            Assert.IsNull(StatusOf(diff, "kept.txt"), "an untouched file is reported as changed");
        }

        [Test]
        public void DiffWorkingTree_TheFullDiffCarriesTheNewFilesContent()
        {
            CommitAndTag("cp1");
            Write("added.txt", "brand new line\n");

            var diff = GitCheckpointStore.DiffWorkingTree("cp1", nameOnly: false);
            Assert.IsTrue(diff.Ok, "diff should succeed: " + diff.Error);
            StringAssert.Contains("brand new line", diff.RawDiff ?? "",
                "the unified diff omits the added file's content");
        }

        /// <summary>
        /// The diff stages into a temporary index. The store's real index must be byte-identical
        /// afterwards: restore runs reset --hard against it, so a preview that changed it would
        /// change what the next restore does.
        /// </summary>
        [Test]
        public void DiffWorkingTree_LeavesTheStoresIndexExactlyAsItWas()
        {
            Write("kept.txt", "v1\n");
            CommitAndTag("cp1");
            Write("added.txt", "new\n");

            var index = Directory.GetFiles(_root, "index", SearchOption.AllDirectories)
                .FirstOrDefault(f => Path.GetFileName(Path.GetDirectoryName(f)) != "objects");
            Assume.That(index, Is.Not.Null, "could not find the store's index file to compare");
            var before = File.ReadAllBytes(index);

            GitCheckpointStore.DiffWorkingTree("cp1", nameOnly: false);

            CollectionAssert.AreEqual(before, File.ReadAllBytes(index),
                "the diff wrote to the store's real index — restore would now act on a different state");
            Assert.IsEmpty(Directory.GetFiles(Path.GetDirectoryName(index), "index.checkpoint-diff-*"),
                "the temporary index was left behind");
        }

        // The redirect

        [Test]
        public void RedirectForTests_RestoresTheRealPathsOnDispose()
        {
            // A leaked redirect makes every later test run against a deleted folder.
            var insideTemp = GitCheckpointStore.RepoRootForTests;
            StringAssert.Contains("mcp-checkpoint-tests-", insideTemp, "precondition: redirected");

            _scope.Dispose();
            _scope = null;

            StringAssert.DoesNotContain("mcp-checkpoint-tests-", GitCheckpointStore.RepoRootForTests,
                "disposing the scope must put the real project paths back");
        }

        /// <summary>
        /// ListTags reads every tag in one log --no-walk, keyed by the echoed hash. --no-walk orders by commit date and drops repeated hashes, so reading by position would mismatch.
        /// </summary>
        [Test]
        public void ListTags_ReportsEveryTagsOwnMessageAndDate()
        {
            Write("a.txt", "one\n");
            var first = CommitAndTag("cp_first");
            Write("a.txt", "two\n");
            var second = CommitAndTag("cp_second");
            // A second tag on the same commit, since git collapses a repeated hash in one log call.
            Assert.IsTrue(GitCheckpointStore.CreateOrReplaceTag("cp_alias", second));

            var tags = GitCheckpointStore.ListTags().ToDictionary(t => t.Name, t => t);

            CollectionAssert.IsSupersetOf(tags.Keys, new[] { "cp_first", "cp_second", "cp_alias" });
            Assert.AreEqual("checkpoint: cp_first", tags["cp_first"].Message);
            Assert.AreEqual("checkpoint: cp_second", tags["cp_second"].Message);
            Assert.AreEqual("checkpoint: cp_second", tags["cp_alias"].Message,
                "a tag sharing another tag's commit must still get that commit's message");
            Assert.AreEqual(first, tags["cp_first"].CommitHash);
            Assert.AreEqual(second, tags["cp_second"].CommitHash);
            foreach (var name in new[] { "cp_first", "cp_second", "cp_alias" })
            {
                Assert.Greater(tags[name].UnixSeconds, 0,
                    name + " has no commit date — the batched %ct was not parsed back onto it");
            }
        }

        [Test]
        public void RedirectForTests_DisposeIsIdempotent()
        {
            var temp = GitCheckpointStore.RepoRootForTests;
            _scope.Dispose();
            var afterFirst = GitCheckpointStore.RepoRootForTests;

            _scope.Dispose(); // TearDown disposes it again.
            Assert.AreEqual(afterFirst, GitCheckpointStore.RepoRootForTests,
                "a second dispose must not write the temp paths back over the real ones");
            Assert.AreNotEqual(temp, GitCheckpointStore.RepoRootForTests);

            _scope = null;
        }

        [Test]
        public void Restore_KeepsTheStateItDiscardsAsACheckpoint()
        {
            Write("player.txt", "checkpoint-state\n");
            CommitAndTag("cp1");
            Write("player.txt", "work-since-the-checkpoint\n");

            Assert.IsTrue(GitCheckpointStore.Restore("cp1", out _));
            Assert.AreEqual("checkpoint-state\n", ReadAsset("player.txt"));

            // The discarded state is a checkpoint of its own, so the restore can be undone.
            var before = GitCheckpointStore.ListTags().Select(t => t.Name)
                .FirstOrDefault(n => n.StartsWith("before-restore", StringComparison.Ordinal));
            Assert.IsNotNull(before, "nothing kept the work the restore discarded");
            Assert.IsTrue(GitCheckpointStore.Restore(before, out _));
            Assert.AreEqual("work-since-the-checkpoint\n", ReadAsset("player.txt"));
        }
    }
}
