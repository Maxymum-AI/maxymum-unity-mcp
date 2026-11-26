// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Tools;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks the checkpoint store runs one git process at a time through <see cref="GitCheckpointStore.Hold"/>, and what a caller that cannot wait hears.
    /// Two git processes in one index fail on index.lock, and a client reconnecting every few seconds starts a checkpoint each time.
    /// </summary>
    [TestFixture]
    [NoAutoStaticsCleanup]
    public class GitCheckpointGateTests
    {
        private string _root;
        private IDisposable _redirect;

        [SetUp]
        public void SetUp()
        {
            if (!GitCheckpointStore.IsGitAvailable)
                Assert.Ignore("git is not installed — this fixture measures what git does.");

            _root = Path.Combine(Path.GetTempPath(), "mcp-gate-" + Guid.NewGuid().ToString("N"));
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

        /// <summary>Checkpoints started together on pool threads, as back to back session checkpoints are, must each return a commit.</summary>
        [Test]
        public void CheckpointsStartedTogetherAllSucceed()
        {
            for (int i = 0; i < 300; i++)
                File.WriteAllText(Path.Combine(_root, "Assets", $"f{i}.asset"), $"value {i}\n");

            var go = new ManualResetEventSlim();
            var checkpoints = Enumerable.Range(0, 6)
                .Select(n => Task.Run(() =>
                {
                    go.Wait();
                    return GitCheckpointStore.CreateCommit("together " + n);
                }))
                .ToArray();
            go.Set();

            Assert.IsTrue(Task.WaitAll(checkpoints, TimeSpan.FromSeconds(120)), "the checkpoints never finished");
            var failed = checkpoints.Count(t => t.Result == null);
            Assert.AreEqual(0, failed,
                $"{failed} of {checkpoints.Length} checkpoints started together failed. They ran their git at the "
                + "same time and met in the index: the store is no longer running one git process at a time.");
        }

        [Test]
        public void TheThreadHoldingTheStoreCanStillUseIt()
        {
            Assert.IsNotNull(GitCheckpointStore.CreateCommit("one"));

            var run = Task.Run(() =>
            {
                using (GitCheckpointStore.Hold("test"))
                using (GitCheckpointStore.Hold("test, nested"))
                    return GitCheckpointStore.CheckpointRefsForTests().Length;
            });

            Assert.IsTrue(run.Wait(TimeSpan.FromSeconds(30)),
                "git inside a held store never returned: the gate is not reentrant, and every operation that "
                + "calls another (Prune listing tags, CreateCommit initialising the repo) would deadlock");
            Assert.AreEqual(1, run.Result);
        }

        [Test]
        public void NoOtherThreadHasTheStoreWhileItIsHeld()
        {
            static bool TryFromAnotherThread() => Task.Run(() =>
            {
                var got = GitCheckpointStore.TryHold(0, "other", out var h);
                h?.Dispose();
                return got;
            }).Result;

            using (GitCheckpointStore.Hold("test"))
                Assert.IsFalse(TryFromAnotherThread(), "two threads held the store at once");

            Assert.IsTrue(TryFromAnotherThread(), "releasing the store did not release it");
        }

        /// <summary>The editor freezes while the main thread waits, so a tool there waits one ordinary checkpoint at most, then hears the store is busy and what holds it.</summary>
        [Test]
        public void AMainThreadToolIsToldBusyAndChangesNothing()
        {
            var hash = GitCheckpointStore.CreateCommit("one");
            Assert.IsNotNull(hash);
            Assert.IsTrue(GitCheckpointStore.CreateOrReplaceTag("keep", hash));

            var savedWait = GitCheckpointStore.MainThreadWaitMs;
            var holding = new ManualResetEventSlim();
            var release = new ManualResetEventSlim();
            var holder = Task.Run(() =>
            {
                using (GitCheckpointStore.Hold("writing a checkpoint (test)"))
                {
                    holding.Set();
                    release.Wait(TimeSpan.FromSeconds(30));
                }
            });

            try
            {
                Assert.IsTrue(holding.Wait(TimeSpan.FromSeconds(10)), "the holder never took the store");
                GitCheckpointStore.MainThreadWaitMs = 300;

                var clock = Stopwatch.StartNew();
                var result = CheckpointTools.Delete("keep") as McpToolResult;
                clock.Stop();

                Assert.IsNotNull(result, "expected the busy error, got a success");
                Assert.IsTrue(result.IsError);
                StringAssert.Contains("busy", result.Content[0].Text);
                StringAssert.Contains("writing a checkpoint (test)", result.Content[0].Text,
                    "a busy answer should say what the store is doing, or the caller cannot judge whether to wait");
                Assert.Less(clock.Elapsed.TotalSeconds, 5, "the main thread waited far past its bound");
            }
            finally
            {
                GitCheckpointStore.MainThreadWaitMs = savedWait;
                release.Set();
                holder.Wait(TimeSpan.FromSeconds(10));
            }

            Assert.IsNotNull(GitCheckpointStore.ResolveTag("keep"),
                "the tool said the store was busy and then deleted the checkpoint anyway");
        }

        /// <summary>
        /// A killed git unlocks nothing. Without the cleanup, the next checkpoint fails on the lock
        /// for a minute (TryClearStaleLock's threshold), and a ref lock never clears.
        /// </summary>
        [Test]
        public void LocksAKilledGitLeftAreClearedAndLaterOnesAreNot()
        {
            Assert.IsNotNull(GitCheckpointStore.CreateCommit("one"));
            var gitDir = Path.Combine(GitCheckpointStore.RepoRootForTests, ".git");
            var index = Path.Combine(gitDir, "index.lock");
            var tag = Path.Combine(gitDir, "refs", "tags", "_session_start.lock");
            var later = Path.Combine(gitDir, "HEAD.lock");
            Directory.CreateDirectory(Path.GetDirectoryName(tag));

            var killedAt = DateTime.UtcNow;
            foreach (var f in new[] { index, tag }) { File.WriteAllText(f, ""); File.SetLastWriteTimeUtc(f, killedAt.AddSeconds(-1)); }
            File.WriteAllText(later, "");
            File.SetLastWriteTimeUtc(later, killedAt.AddSeconds(5));

            try
            {
                GitCheckpointStore.ClearLocksLeftBy(killedAt);

                Assert.IsFalse(File.Exists(index), "the index lock a killed git left is still there");
                Assert.IsFalse(File.Exists(tag), "a ref lock a killed git left is still there");
                Assert.IsTrue(File.Exists(later),
                    "a lock written AFTER the kill was deleted, and that one belongs to something still running");
            }
            finally
            {
                if (File.Exists(later)) File.Delete(later);
            }

            Assert.IsNotNull(GitCheckpointStore.CreateCommit("two"), "the next checkpoint still failed after the cleanup");
        }
    }
}
