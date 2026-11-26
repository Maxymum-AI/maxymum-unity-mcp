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
    /// Checks the checkpoint store before a history exists, with no repo, no commits or a dirty tree.
    /// The store's work tree is the project root, so a restore rewrites real files. Every test runs redirected at a temp folder.
    /// </summary>
    [TestFixture]
    [NoAutoStaticsCleanup]
    public partial class GitCheckpointStateTests
    {
        static readonly string[] TrackedDirs = { "Assets", "ProjectSettings", "Packages" };

        string _root;
        IDisposable _scope;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "mcp-checkpoint-state-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            foreach (var d in TrackedDirs)
            {
                Directory.CreateDirectory(Path.Combine(_root, d));
                File.WriteAllText(Path.Combine(_root, d, ".gitkeep"), "");
            }

            _scope = GitCheckpointStore.RedirectForTests(_root);
            if (!GitCheckpointStore.IsGitAvailable)
                Assert.Ignore("git not on PATH — the product disables checkpoints in this state too.");
        }

        [TearDown]
        public void TearDown()
        {
            _scope?.Dispose();
            _scope = null;
            try { if (Directory.Exists(_root)) DeleteTree(_root); } catch { /* temp dir */ }
        }

        // git marks objects read only, and Directory.Delete refuses those.
        static void DeleteTree(string path)
        {
            foreach (var f in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(path, recursive: true);
        }

        string Tracked(string dir, string name) => Path.Combine(_root, dir, name);

        /// <summary>Normalise line endings and the trailing newline, since ReadFileAtRef rejoins lines with platform newlines.</summary>
        static string NormalizeContent(string s) =>
            s?.Replace("\r\n", "\n").TrimEnd('\n');

        // No repo yet

        [Test]
        public void BeforeAnyCheckpoint_ThereIsNoRepoAndNothingClaimsOtherwise()
        {
            Assert.IsFalse(GitCheckpointStore.IsRepoInitialized,
                "a fresh project has no checkpoint repo until something asks for one");
            Assert.IsNull(GitCheckpointStore.ResolveHead(), "no repo means no HEAD to report");
            CollectionAssert.IsEmpty(GitCheckpointStore.ListTags(), "and no checkpoints to list");
        }

        [Test]
        public void EnsureInitialized_CreatesItsOwnRepo_NotOneInTheProject()
        {
            Assert.IsTrue(GitCheckpointStore.EnsureInitialized());
            Assert.IsTrue(GitCheckpointStore.IsRepoInitialized);

            Assert.IsFalse(Directory.Exists(Path.Combine(_root, ".git")),
                "the project root must NOT be turned into a git repo as a side effect of using the "
                + "checkpoint store, which is separate and has its own git dir");
            Assert.IsFalse(Directory.Exists(Path.Combine(_root, "Library", "McpCheckpoints", ".git")),
                "the checkpoint repo is under Library. 'Delete Library and reopen' is standard "
                + "Unity troubleshooting, so a store there is one routine fix away from taking "
                + "every snapshot with it — including the one the user was about to revert to.");
        }

        [Test]
        public void EnsureInitialized_IsIdempotent()
        {
            Assert.IsTrue(GitCheckpointStore.EnsureInitialized());
            Assert.IsTrue(GitCheckpointStore.EnsureInitialized(), "a second call must not fail or re-init");
        }

        // No commits

        [Test]
        public void AnInitializedRepoWithNoCommits_ReportsNoHeadRatherThanThrowing()
        {
            // With no checkpoint, rev-parse HEAD fails, and the store reads that as no HEAD.
            Assert.IsTrue(GitCheckpointStore.EnsureInitialized());

            Assert.IsNull(GitCheckpointStore.ResolveHead(), "no commits means no HEAD");
            CollectionAssert.IsEmpty(GitCheckpointStore.ListTags());
            Assert.IsNull(GitCheckpointStore.ResolveTag("anything"));
        }

        [Test]
        public void RestoringWhenNothingHasBeenCheckpointed_FailsWithoutTouchingFiles()
        {
            Assert.IsTrue(GitCheckpointStore.EnsureInitialized());
            File.WriteAllText(Tracked("Assets", "work.txt"), "the user's unsaved work");

            Assert.IsFalse(GitCheckpointStore.Restore("no-such-checkpoint", out _),
                "an unresolvable ref must not run reset --hard against the project");

            Assert.AreEqual("the user's unsaved work", File.ReadAllText(Tracked("Assets", "work.txt")),
                "a failed restore must leave the working tree exactly as it was");
        }

        [Test]
        public void RestoringATargetThatDoesNotResolve_LeavesTheWorkingTreeAlone()
        {
            // Here a HEAD exists, so only resolving the target first keeps reset --hard from running.
            File.WriteAllText(Tracked("Assets", "work.txt"), "checkpointed");
            Assert.IsNotNull(GitCheckpointStore.CreateCommit("cp"));
            File.WriteAllText(Tracked("Assets", "work.txt"), "the user's unsaved work");

            Assert.IsFalse(GitCheckpointStore.Restore("no-such-checkpoint", out _),
                "an unresolvable ref must not be reported as restored");

            Assert.AreEqual("the user's unsaved work", File.ReadAllText(Tracked("Assets", "work.txt")),
                "a restore whose target does not resolve must not reset the working tree first");
        }

        // The first checkpoint

        [Test]
        public void TheFirstCheckpointCommitsWhatIsAlreadyThere()
        {
            File.WriteAllText(Tracked("Assets", "existing.txt"), "written before any checkpoint");

            var hash = GitCheckpointStore.CreateCommit("first");
            Assert.IsNotNull(hash, "the first checkpoint must succeed on a repo with no commits");
            Assert.AreEqual(hash, GitCheckpointStore.ResolveHead());

            Assert.AreEqual("written before any checkpoint",
                NormalizeContent(GitCheckpointStore.ReadFileAtRef(hash, "Assets/existing.txt")),
                "pre-existing work is captured, not ignored — that is what makes the first revert safe");
        }

        [Test]
        public void ADirtyTreeIsWhatGetsCheckpointed()
        {
            // A checkpoint must capture the user's uncommitted edits, or a restore loses them.
            File.WriteAllText(Tracked("Assets", "a.txt"), "v1");
            var first = GitCheckpointStore.CreateCommit("cp1");
            Assert.IsNotNull(first);

            File.WriteAllText(Tracked("Assets", "a.txt"), "v2 — edited by hand, never committed");
            var second = GitCheckpointStore.CreateCommit("cp2");
            Assert.IsNotNull(second);
            Assert.AreNotEqual(first, second);

            Assert.AreEqual("v2 — edited by hand, never committed",
                NormalizeContent(GitCheckpointStore.ReadFileAtRef(second, "Assets/a.txt")));
        }

        [Test]
        public void TwoCheckpointsWithNoChangeBetweenThemStillBothExist()
        {
            // Without its own commit, a restore by this name lands on the checkpoint before.
            Assert.IsNotNull(GitCheckpointStore.CreateCommit("cp1"));
            var a = GitCheckpointStore.ResolveHead();
            Assert.IsNotNull(GitCheckpointStore.CreateCommit("cp2"));
            var b = GitCheckpointStore.ResolveHead();

            Assert.AreNotEqual(a, b, "an empty checkpoint still needs its own commit to revert to");
        }

        // Checkpoint and restore

        [Test]
        public void TagThenRestore_PutsTheTreeBackAsItWasTagged()
        {
            // Mirrors checkpoint_create followed by checkpoint_restore.
            File.WriteAllText(Tracked("Assets", "scene.txt"), "before the write");
            var hash = GitCheckpointStore.CreateCommit("checkpoint");
            Assert.IsNotNull(hash);
            Assert.IsTrue(GitCheckpointStore.CreateOrReplaceTag("cp_1", hash));
            Assert.AreEqual(hash, GitCheckpointStore.ResolveTag("cp_1"));

            File.WriteAllText(Tracked("Assets", "scene.txt"), "changed by the model");
            File.WriteAllText(Tracked("Assets", "added.txt"), "created by the model");

            Assert.IsTrue(GitCheckpointStore.Restore("cp_1", out _), "restore by TAG, as checkpoint_restore does");

            Assert.AreEqual("before the write", File.ReadAllText(Tracked("Assets", "scene.txt")));
            Assert.IsFalse(File.Exists(Tracked("Assets", "added.txt")),
                "a file the model created after the checkpoint is removed again");
        }

        [Test]
        public void ARepeatedCheckpointNameMovesTheTagRatherThanFailing()
        {
            // The auto checkpoint reuses fixed names, so a tag collision must not fail the call.
            var first = GitCheckpointStore.CreateCommit("cp1");
            Assert.IsTrue(GitCheckpointStore.CreateOrReplaceTag("_session_start", first));

            File.WriteAllText(Tracked("Assets", "later.txt"), "later");
            var second = GitCheckpointStore.CreateCommit("cp2");
            Assert.IsTrue(GitCheckpointStore.CreateOrReplaceTag("_session_start", second),
                "the same name must move, not collide");

            Assert.AreEqual(second, GitCheckpointStore.ResolveTag("_session_start"));
        }

        [Test]
        public void ListTags_ReportsWhatWasCheckpointed()
        {
            var h1 = GitCheckpointStore.CreateCommit("cp1");
            GitCheckpointStore.CreateOrReplaceTag("cp_one", h1);
            File.WriteAllText(Tracked("Assets", "b.txt"), "b");
            var h2 = GitCheckpointStore.CreateCommit("cp2");
            GitCheckpointStore.CreateOrReplaceTag("cp_two", h2);

            var names = GitCheckpointStore.ListTags().Select(t => t.Name).ToList();
            CollectionAssert.Contains(names, "cp_one");
            CollectionAssert.Contains(names, "cp_two");
        }

        [Test]
        public void ReadFileAtRef_ReassemblesLines_AndIsNotByteExact()
        {
            // ReadFileAtRef rejoins lines with Environment.NewLine. It adds a trailing newline, and CRLF on Windows.
            File.WriteAllText(Tracked("Assets", "exact.txt"), "no trailing newline");
            var hash = GitCheckpointStore.CreateCommit("cp");
            Assert.IsNotNull(hash);

            var read = GitCheckpointStore.ReadFileAtRef(hash, "Assets/exact.txt");

            Assert.AreNotEqual("no trailing newline", read,
                "if this ever becomes byte-exact the helper above is obsolete — delete it and say so");
            Assert.AreEqual("no trailing newline", NormalizeContent(read),
                "the CONTENT survives; only the line endings are reassembled");
        }

        [Test]
        public void AProjectThatIsItselfAGitRepoIsLeftAlone()
        {
            // The checkpoint repo is a separate gitdir, so the user's own repo gains no tags or commits.
            var inner = Path.Combine(_root, ".git");
            Directory.CreateDirectory(inner);
            File.WriteAllText(Path.Combine(inner, "MARKER"), "the user's own repo lives here");

            File.WriteAllText(Tracked("Assets", "a.txt"), "a");
            var hash = GitCheckpointStore.CreateCommit("cp");
            Assert.IsNotNull(hash);
            GitCheckpointStore.CreateOrReplaceTag("cp_one", hash);

            Assert.AreEqual("the user's own repo lives here",
                File.ReadAllText(Path.Combine(inner, "MARKER")),
                "the user's own .git must be untouched by checkpointing");
        }
    }
}
