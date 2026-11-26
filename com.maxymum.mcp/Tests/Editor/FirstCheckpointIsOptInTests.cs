// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using System.Threading.Tasks;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Tools;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks a project's first checkpoint is never taken automatically. It hashes every asset and takes minutes on a large project.
    /// The tests use the real store on a scratch project, since a fake would only confirm the test's assumptions.
    /// </summary>
    [TestFixture]
    [NoAutoStaticsCleanup]
    public partial class FirstCheckpointIsOptInTests
    {
        private string _root;
        private IDisposable _redirect;

        [SetUp]
        public void SetUp()
        {
            if (!GitCheckpointStore.IsGitAvailable)
                Assert.Ignore("git is not installed — this fixture measures what git reports.");

            _root = Path.Combine(Path.GetTempPath(), "mcp-first-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(_root, "Assets"));
            Directory.CreateDirectory(Path.Combine(_root, "ProjectSettings"));
            Directory.CreateDirectory(Path.Combine(_root, "Packages"));
            File.WriteAllText(Path.Combine(_root, "Assets", "a.asset"), "a\n");

            _redirect = GitCheckpointStore.RedirectForTests(_root);
        }

        [TearDown]
        public void TearDown()
        {
            _redirect?.Dispose();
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

        [Test]
        public void AProjectWithNoCheckpointsSkipsTheAutomaticOne()
        {
            Assert.IsFalse(GitCheckpointStore.HasAnyCheckpoint(),
                "the scratch project already has a checkpoint, so this proves nothing");

            Assert.IsTrue(CheckpointTools.ShouldSkipFirstAutoCheckpoint(),
                "the first checkpoint would be taken automatically — minutes of hashing on a real "
                + "project, for a snapshot nobody asked for");
        }

        [Test]
        public void OnceOneExistsAutomaticCheckpointsTakeOver()
        {
            Assert.IsNotNull(GitCheckpointStore.CreateCommit("the one the user asked for"),
                "could not create the initial checkpoint in the scratch project");

            Assert.IsTrue(GitCheckpointStore.HasAnyCheckpoint());
            Assert.IsFalse(CheckpointTools.ShouldSkipFirstAutoCheckpoint(),
                "automatic checkpointing stayed disabled after the user created one, which would "
                + "silently turn the feature off for good rather than deferring its first cost");
        }

        /// <summary>
        /// A store written by an older version has commits on a branch and no per-checkpoint refs. It
        /// must not read as empty, or an established project would suddenly stop auto-checkpointing
        /// and be told to create its first one.
        /// </summary>
        [Test]
        public void ALegacyStoreDoesNotReadAsEmpty()
        {
            Assert.IsNotNull(GitCheckpointStore.CreateCommit("first"));

            // Drop each checkpoint's ref and leave only HEAD, the shape an older store has.
            foreach (var r in GitCheckpointStore.CheckpointRefsForTests())
                GitCheckpointStore.DeleteRefForTests(r);

            Assert.IsTrue(GitCheckpointStore.HasAnyCheckpoint(),
                "a legacy store read as having no checkpoints, so an established project would be "
                + "told to create its first one and lose automatic checkpointing until it did");
        }

        /// <summary>The cost moves to a moment the user picks, so an explicit checkpoint still works.</summary>
        [Test]
        public async Task AnExplicitCheckpointStillWorksOnAFreshProject()
        {
            Assert.IsFalse(GitCheckpointStore.HasAnyCheckpoint());

            var result = await CheckpointTools.Create("first_by_hand");

            Assert.IsFalse(result is McpToolResult err && err.IsError,
                "creating the first checkpoint explicitly failed: "
                + (result as McpToolResult)?.Content[0].Text);
            Assert.IsTrue(GitCheckpointStore.HasAnyCheckpoint());
        }
    }
}
