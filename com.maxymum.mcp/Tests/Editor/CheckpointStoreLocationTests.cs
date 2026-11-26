// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks the checkpoint store lives outside the project and an old store moves there intact.
    /// Users delete Library to fix Unity, often right after something broke, so the store stays out of Library.
    /// Plain folders stand in for git, since the migration is correct through the order of its moves.
    /// </summary>
    [TestFixture]
    public class CheckpointStoreLocationTests
    {
        private string _tmp;

        [SetUp]
        public void SetUp()
        {
            _tmp = Path.Combine(Path.GetTempPath(), "mcp-store-loc-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tmp);
        }

        [TearDown]
        public void TearDown()
        {
            try { if (Directory.Exists(_tmp)) Directory.Delete(_tmp, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private string MakeStore(string root, string marker)
        {
            Directory.CreateDirectory(Path.Combine(root, ".git", "refs", "checkpoints"));
            File.WriteAllText(Path.Combine(root, ".git", "HEAD"), "ref: refs/heads/main\n");
            File.WriteAllText(Path.Combine(root, ".git", "refs", "checkpoints", "marker"), marker);
            return root;
        }

        // Where it goes

        [Test]
        public void TheStoreIsNotInsideTheProject()
        {
            var root = GitCheckpointStore.ExternalRepoRoot("some-project-id");

            StringAssert.DoesNotContain("McpCheckpoints" + Path.DirectorySeparatorChar + "Library", root);
            var project = Path.GetFullPath(".");
            Assert.IsFalse(Path.GetFullPath(root).StartsWith(project, StringComparison.OrdinalIgnoreCase),
                "the checkpoint store resolved to a path inside the project. The whole point is that "
                + "deleting Library — or the project folder — does not destroy the user's snapshots.");
        }

        /// <summary>
        /// Keyed by project id, because a path key orphans every checkpoint when the folder moves.
        /// </summary>
        [Test]
        public void TwoProjectsGetTwoStores()
        {
            var a = GitCheckpointStore.ExternalRepoRoot("project-a");
            var b = GitCheckpointStore.ExternalRepoRoot("project-b");

            Assert.AreNotEqual(a, b,
                "two projects resolved to the same checkpoint store, so each would restore the "
                + "other's files over its own working tree. Restore runs reset --hard + clean -fdx.");
            StringAssert.EndsWith("project-a", a);
        }

        [Test]
        public void AMissingProjectIdStillResolvesSomewhere()
        {
            var root = GitCheckpointStore.ExternalRepoRoot(null);
            Assert.IsFalse(string.IsNullOrWhiteSpace(root),
                "an unresolvable project id must not produce an empty path — that would put the "
                + "store at the application-data root and mix it with everything else there.");
            Assert.IsFalse(root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal));
        }

        // Migration

        [Test]
        public void AnExistingStoreIsMovedOutOfLibrary()
        {
            var legacy = MakeStore(Path.Combine(_tmp, "Library", "McpCheckpoints"), "keep-me");
            var target = Path.Combine(_tmp, "external", "proj");

            Assert.IsTrue(GitCheckpointStore.MigrateLegacyStore(legacy, target));

            Assert.AreEqual("keep-me",
                File.ReadAllText(Path.Combine(target, ".git", "refs", "checkpoints", "marker")),
                "the migrated store does not contain what the old one did — a checkpoint history "
                + "was lost in the move.");
            Assert.IsFalse(Directory.Exists(legacy),
                "the old store was left behind, so it keeps consuming disk and the next 'delete "
                + "Library' silently looks like it worked.");
        }

        [Test]
        public void NothingToMigrateIsNotAFailure()
        {
            Assert.IsTrue(
                GitCheckpointStore.MigrateLegacyStore(Path.Combine(_tmp, "nope"), Path.Combine(_tmp, "new")),
                "a fresh install has no legacy store, and reporting that as a failed migration "
                + "would send every new user to the old location forever.");
        }

        /// <summary>
        /// An existing store at the destination wins and the legacy one is left alone. Overwriting
        /// would destroy the live history with a stale copy.
        /// </summary>
        [Test]
        public void AnExistingExternalStoreIsNeverOverwritten()
        {
            var legacy = MakeStore(Path.Combine(_tmp, "Library", "McpCheckpoints"), "stale");
            var target = MakeStore(Path.Combine(_tmp, "external", "proj"), "live");

            Assert.IsTrue(GitCheckpointStore.MigrateLegacyStore(legacy, target));

            Assert.AreEqual("live",
                File.ReadAllText(Path.Combine(target, ".git", "refs", "checkpoints", "marker")),
                "the live store was overwritten by the legacy one. That replaces the user's current "
                + "checkpoints with whatever was left behind before the move.");
        }

        /// <summary>
        /// A staging directory from an interrupted migration must not be mistaken for a store, and
        /// must not block the retry.
        /// </summary>
        [Test]
        public void ALeftoverStagingDirectoryDoesNotBlockTheMigration()
        {
            var legacy = MakeStore(Path.Combine(_tmp, "Library", "McpCheckpoints"), "keep-me");
            var target = Path.Combine(_tmp, "external", "proj");
            Directory.CreateDirectory(target + ".migrating");
            File.WriteAllText(Path.Combine(target + ".migrating", "half-copied"), "junk");

            Assert.IsTrue(GitCheckpointStore.MigrateLegacyStore(legacy, target));
            Assert.AreEqual("keep-me",
                File.ReadAllText(Path.Combine(target, ".git", "refs", "checkpoints", "marker")));
        }

        // Adopting a store under an older project id. The Cloud UPID arrives late, so a project can get a new id in a later session.

        private string Marker(string root) =>
            File.ReadAllText(Path.Combine(root, ".git", "refs", "checkpoints", "marker"));

        [Test]
        public void AStoreLeftUnderAnOldProjectIdIsAdoptedWithItsHistory()
        {
            var current = Path.Combine(_tmp, "store", "productguid");
            var old = MakeStore(Path.Combine(_tmp, "store", "cloud-upid"), "old-history");

            var picked = GitCheckpointStore.ResolveStoreRoot(
                current, new[] { old }, Path.Combine(_tmp, "Library", "McpCheckpoints"));

            Assert.AreEqual(current, picked,
                "the store was not adopted under the stable id, so it would be re-stranded the "
                + "moment the old id stopped resolving at all.");
            Assert.AreEqual("old-history", Marker(current),
                "the adopted store does not contain the old one's history — which is the entire "
                + "point of adopting it rather than starting fresh.");
        }

        [Test]
        public void AnExistingCurrentStoreWins()
        {
            var current = MakeStore(Path.Combine(_tmp, "store", "productguid"), "live");
            var old = MakeStore(Path.Combine(_tmp, "store", "cloud-upid"), "stale");

            var picked = GitCheckpointStore.ResolveStoreRoot(
                current, new[] { old }, Path.Combine(_tmp, "Library", "McpCheckpoints"));

            Assert.AreEqual(current, picked);
            Assert.AreEqual("live", Marker(current),
                "an older store overwrote the live one. That replaces the user's current checkpoints "
                + "with whatever was stranded before the id changed.");
        }

        /// <summary>
        /// The in-project location under Library is still reachable, and it is the last candidate.
        /// An external store under an old id is newer than anything left in Library/.
        /// </summary>
        [Test]
        public void TheInProjectStoreIsStillFoundWhenNothingElseExists()
        {
            var current = Path.Combine(_tmp, "store", "productguid");
            var inProject = MakeStore(Path.Combine(_tmp, "Library", "McpCheckpoints"), "from-library");

            var picked = GitCheckpointStore.ResolveStoreRoot(current, new string[0], inProject);

            Assert.AreEqual(current, picked);
            Assert.AreEqual("from-library", Marker(current));
        }

        [Test]
        public void AFreshProjectGetsTheCurrentRootAndNobodyElsesHistory()
        {
            var current = Path.Combine(_tmp, "store", "productguid");

            var picked = GitCheckpointStore.ResolveStoreRoot(
                current,
                new[] { Path.Combine(_tmp, "store", "never-existed") },
                Path.Combine(_tmp, "Library", "McpCheckpoints"));

            Assert.AreEqual(current, picked);
            Assert.IsFalse(Directory.Exists(Path.Combine(current, ".git")),
                "a project with no history was handed a store. Adoption must find nothing when "
                + "there is nothing of ITS OWN to find.");
        }

        /// <summary>
        /// Adoption takes only enumerated candidates. Every project on the machine shares the store root, and adopting another project's history lets Restore wipe real work.
        /// </summary>
        [Test]
        public void AnUnrelatedProjectsStoreIsNeverAdopted()
        {
            var current = Path.Combine(_tmp, "store", "productguid");
            MakeStore(Path.Combine(_tmp, "store", "someone-elses-project"), "not-mine");

            var picked = GitCheckpointStore.ResolveStoreRoot(
                current, new string[0], Path.Combine(_tmp, "Library", "McpCheckpoints"));

            Assert.AreEqual(current, picked);
            Assert.IsFalse(Directory.Exists(Path.Combine(current, ".git")),
                "a store belonging to a DIFFERENT project was adopted. It sits in the same root, so "
                + "only asking for candidates BY NAME keeps them apart — any scan of that folder "
                + "eventually hands one project another's history.");
            Assert.AreEqual("not-mine", Marker(Path.Combine(_tmp, "store", "someone-elses-project")),
                "and the other project's store must be left exactly where it was.");
        }
    }
}
