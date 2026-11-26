// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using System.Linq;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Settings;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks retention frees disk. gc drops only unreachable objects, so each checkpoint is a root commit reachable only through its own ref.
    /// </summary>
    [TestFixture]
    [NoAutoStaticsCleanup]
    public partial class GitCheckpointRetentionTests
    {
        private string _root;
        private IDisposable _redirect;

        [SetUp]
        public void SetUp()
        {
            if (!GitCheckpointStore.IsGitAvailable)
                Assert.Ignore("git is not installed — this fixture measures what git does.");

            _root = Path.Combine(Path.GetTempPath(), "mcp-ck-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(_root, "Assets"));
            Directory.CreateDirectory(Path.Combine(_root, "ProjectSettings"));
            Directory.CreateDirectory(Path.Combine(_root, "Packages"));
            File.WriteAllText(Path.Combine(_root, "ProjectSettings", "ProjectVersion.txt"), "v\n");

            _redirect = GitCheckpointStore.RedirectForTests(_root);
        }

        [TearDown]
        public void TearDown()
        {
            _redirect?.Dispose();
            // gc leaves commit-graph read only, so the delete throws on Windows. A leaked temp folder is fine.
            try
            {
                if (!Directory.Exists(_root)) return;
                foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(f, FileAttributes.Normal); }
                    catch (Exception) { }
                }
                Directory.Delete(_root, recursive: true);
            }
            catch (Exception) { }
        }

        /// <summary>Rewrite the asset so each checkpoint stores new bytes.</summary>
        private void ChurnAsset(int round)
        {
            var bytes = new byte[256 * 1024];
            new System.Random(round).NextBytes(bytes);
            File.WriteAllBytes(Path.Combine(_root, "Assets", "mesh.asset"), bytes);
        }

        [Test]
        public void EveryCheckpointIsAnIndependentRootCommit()
        {
            ChurnAsset(1);
            var first = GitCheckpointStore.CreateCommit("one");
            ChurnAsset(2);
            var second = GitCheckpointStore.CreateCommit("two");

            Assert.IsNotNull(first);
            Assert.IsNotNull(second);
            Assert.AreNotEqual(first, second);

            // A parent link keeps the older checkpoint reachable after its ref is deleted.
            Assert.IsFalse(GitCheckpointStore.HasParentForTests(second),
                "a checkpoint has a parent, so deleting its ref will not make it collectable "
                + "and retention silently stops reclaiming anything");
        }

        [Test]
        public void AnOlderCheckpointStaysRestorableWhileItIsRetained()
        {
            // A restore may name a raw hash, so a root commit with no ref would be collectable at once.
            ChurnAsset(1);
            var first = GitCheckpointStore.CreateCommit("one");
            for (int i = 2; i <= 4; i++)
            {
                ChurnAsset(i);
                GitCheckpointStore.CreateCommit("round " + i);
            }

            GitCheckpointStore.Prune(keepCount: 10, maxStoreMb: 0, retentionDays: 0);   // nothing to drop yet

            Assert.IsTrue(GitCheckpointStore.CommitExistsForTests(first),
                "an older checkpoint was collected while still inside the retention window, and a "
                + "restore by hash points at commits like this one");
        }

        /// <summary>Old checkpoints must stop resolving, since gc shrinks .git by repacking whether or not anything was dropped.</summary>
        [Test]
        public void PrunedCheckpointsBecomeUnreachable()
        {
            var hashes = new System.Collections.Generic.List<string>();
            for (int i = 1; i <= 12; i++)
            {
                ChurnAsset(i);
                hashes.Add(GitCheckpointStore.CreateCommit("round " + i));
            }
            CollectionAssert.AllItemsAreNotNull(hashes);

            GitCheckpointStore.Prune(keepCount: 3, maxStoreMb: 0, retentionDays: 0);

            var oldest = hashes[0];
            Assert.IsFalse(GitCheckpointStore.CommitExistsForTests(oldest),
                "the oldest checkpoint still resolves after a prune that should have dropped it. "
                + "gc only collects UNREACHABLE objects, so this means something still references "
                + "it — a parent chain, or a ref Prune did not delete.");

            var newest = hashes[hashes.Count - 1];
            Assert.IsTrue(GitCheckpointStore.CommitExistsForTests(newest),
                "the newest checkpoint was collected, which would make the most recent revert "
                + "point at nothing");
        }

        [Test]
        public void ANamedCheckpointSurvivesRetentionHoweverOldItIs()
        {
            ChurnAsset(1);
            var keepMe = GitCheckpointStore.CreateCommit("the one the user named");
            Assert.IsTrue(GitCheckpointStore.CreateOrReplaceTag("milestone", keepMe));

            for (int i = 2; i <= 12; i++)
            {
                ChurnAsset(i);
                GitCheckpointStore.CreateCommit("round " + i);
            }

            GitCheckpointStore.Prune(keepCount: 2, maxStoreMb: 0, retentionDays: 0);

            Assert.IsTrue(GitCheckpointStore.CommitExistsForTests(keepMe),
                "a TAGGED checkpoint was pruned");
            Assert.IsTrue(GitCheckpointStore.ListTags().Any(t => t.Name == "milestone"));
        }

        // Automatic and user named checkpoints. Every checkpoint is tagged, the automatic ones too.

        /// <summary>Commit and tag a checkpoint.</summary>
        private string Checkpoint(int round, string name)
        {
            ChurnAsset(round);
            var hash = GitCheckpointStore.CreateCommit("checkpoint: " + name);
            Assert.IsNotNull(hash, "the harness failed to commit — nothing below this means anything.");
            Assert.IsTrue(GitCheckpointStore.CreateOrReplaceTag(name, hash));
            return hash;
        }

        /// <summary>Retention reads a naming rule, so the two places that make an automatic name must agree with the reader. A mismatch silently keeps the checkpoint forever.</summary>
        [Test]
        public void TheAutomaticNameConventionIsSingleSourced()
        {
            Assert.IsTrue(GitCheckpointStore.IsAutoCheckpointName(McpServerSettings.AutoCheckpointName),
                "the session-start checkpoint no longer reads as automatic, so it will never be "
                + "pruned and will accumulate one per editor session forever.");
            Assert.IsTrue(GitCheckpointStore.IsAutoCheckpointName(GitCheckpointStore.NewAutoExternalName("test-client")),
                "the quiet gap checkpoint does not read as automatic. That is one per pause of "
                + "every client, kept forever, and nothing reports it.");
            Assert.IsFalse(GitCheckpointStore.IsAutoCheckpointName("fps-controller-complete"),
                "a checkpoint the USER named reads as automatic, so retention would delete work "
                + "they deliberately marked. This is the direction that loses data.");
        }

        /// <summary>
        /// Every checkpoint carries a tag, so a tag does not mean the user named it.
        /// </summary>
        [Test]
        public void AnAutomaticCheckpointIsDroppedByCountEvenThoughItIsTagged()
        {
            var hashes = new System.Collections.Generic.List<string>();
            for (int i = 1; i <= 8; i++) hashes.Add(Checkpoint(i, $"_external_client_{i:x8}"));

            GitCheckpointStore.Prune(keepCount: 3, maxStoreMb: 0, retentionDays: 0);

            Assert.IsFalse(GitCheckpointStore.CommitExistsForTests(hashes[0]),
                "an AUTOMATIC checkpoint survived retention because it carried a tag. Every "
                + "checkpoint carries one, so prune would drop nothing.");
            Assert.IsTrue(GitCheckpointStore.CommitExistsForTests(hashes[hashes.Count - 1]),
                "the newest checkpoint was dropped, and it is the one most likely to be restored.");
        }

        /// <summary>The tag still points at the commit, so a dropped checkpoint must lose its tag, or gc keeps it and checkpoint_list still shows it.</summary>
        [Test]
        public void ADroppedCheckpointTakesItsTagWithIt()
        {
            for (int i = 1; i <= 8; i++) Checkpoint(i, $"_external_client_{i:x8}");

            GitCheckpointStore.Prune(keepCount: 3, maxStoreMb: 0, retentionDays: 0);

            var names = GitCheckpointStore.ListTags().Select(t => t.Name).ToList();
            CollectionAssert.DoesNotContain(names, "_external_client_00000001",
                "the commit was dropped but its tag was left behind, so it still resolves, still "
                + "counts against the store, and still appears in checkpoint_list. A prune the "
                + "user cannot see is indistinguishable from one that did not run.");
            Assert.LessOrEqual(names.Count, 3,
                $"expected at most 3 checkpoints after the prune, found {names.Count}.");
        }

        // Age

        /// <summary>
        /// Age is the bound that does the work. A count keeps 50 snapshots whether they span an
        /// hour or five months.
        /// <para/>
        /// now is injected, because backdating with GIT_COMMITTER_DATE would test git's date handling.
        /// </summary>
        [Test]
        public void AnAutomaticCheckpointOlderThanTheWindowIsDropped()
        {
            var hashes = new System.Collections.Generic.List<string>();
            for (int i = 1; i <= 6; i++) hashes.Add(Checkpoint(i, $"_external_client_{i:x8}"));

            // Inside every count and size limit, so only age can drop these.
            GitCheckpointStore.Prune(keepCount: 200, maxStoreMb: 0, retentionDays: 14,
                                     now: DateTimeOffset.UtcNow.AddDays(30));

            Assert.IsFalse(GitCheckpointStore.CommitExistsForTests(hashes[0]),
                "a checkpoint 30 days old survived a 14-day window with no other limit in play, so "
                + "the age pass is not running. That is the bound Unity's own Assistant offers as "
                + "its ONLY one.");
        }

        [Test]
        public void AgeNeverDropsACheckpointTheUserNamed()
        {
            var keepMe = Checkpoint(1, "milestone");
            for (int i = 2; i <= 6; i++) Checkpoint(i, $"_external_client_{i:x8}");

            GitCheckpointStore.Prune(keepCount: 200, maxStoreMb: 0, retentionDays: 14,
                                     now: DateTimeOffset.UtcNow.AddDays(365));

            Assert.IsTrue(GitCheckpointStore.CommitExistsForTests(keepMe),
                "a checkpoint the user named was deleted for being old. Naming one is the user "
                + "saying keep this, and age must not overrule it — that is the direction that "
                + "loses work rather than disk.");
            Assert.IsTrue(GitCheckpointStore.ListTags().Any(t => t.Name == "milestone"));
        }

        /// <summary>
        /// A retention rule that can empty the store would delete the thing the user is about to
        /// revert to. Every entry here is older than the window, so only the floor can save them.
        /// </summary>
        [Test]
        public void AgeNeverEmptiesTheStore()
        {
            for (int i = 1; i <= 6; i++) Checkpoint(i, $"_external_client_{i:x8}");

            GitCheckpointStore.Prune(keepCount: 200, maxStoreMb: 0, retentionDays: 1,
                                     now: DateTimeOffset.UtcNow.AddDays(365));

            Assert.GreaterOrEqual(GitCheckpointStore.ListTags().Count, 2,
                "the age pass emptied the store. The newest checkpoint is the one a restore most "
                + "likely wants, so an age rule that can delete it is worse than no rule.");
        }

        [Test]
        public void AgeZeroDisablesTheWindowRatherThanExpiringEverything()
        {
            var hashes = new System.Collections.Generic.List<string>();
            for (int i = 1; i <= 6; i++) hashes.Add(Checkpoint(i, $"_external_client_{i:x8}"));

            GitCheckpointStore.Prune(keepCount: 200, maxStoreMb: 0, retentionDays: 0,
                                     now: DateTimeOffset.UtcNow.AddDays(365));

            Assert.IsTrue(GitCheckpointStore.CommitExistsForTests(hashes[0]),
                "retentionDays = 0 deleted everything instead of disabling the age limit. Zero is "
                + "how the age limit is turned off, so getting this backwards wipes the "
                + "store of anyone who turns the feature off.");
        }
    }
}
