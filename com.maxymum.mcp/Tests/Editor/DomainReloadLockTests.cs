// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks the lock that defers the reload asset_refresh queues, so the next call in the batch survives it.
    /// The lock also gates compiling, so holding it around a tool that waits on a person, a compile, tests or play mode stalls the editor. An unbalanced lock stops reloads for good.
    /// </summary>
    [TestFixture]
    public class DomainReloadLockTests
    {
        [SetUp]
        public void Setup() => DomainReloadLock.ResetForTests();

        [TearDown]
        public void Teardown() => DomainReloadLock.ResetForTests();

        /// <summary>
        /// Assert every prefix still matches a registered tool, since a stale prefix fails silently.
        /// A stale debug_wait_for prefix would let the lock hold across the compile those tools wait for.
        /// </summary>
        private static void AssertEveryPrefixStillMatchesATool(string[] prefixes, string label)
        {
            var tools = new MethodRegistry().ScanAll();
            var names = tools.Select(t => t.Name).Where(n => !string.IsNullOrEmpty(n)).ToList();
            Assert.Greater(names.Count, 100, "Tool discovery returned almost nothing — this would pass vacuously.");

            var dead = prefixes
                .Where(p => !names.Any(n => n.StartsWith(p, System.StringComparison.OrdinalIgnoreCase)))
                .ToList();

            CollectionAssert.IsEmpty(dead,
                $"{label} contains prefixes that match no tool — the rule they express silently "
                + "stopped applying. Re-spell them against MethodRegistry, or delete them if the "
                + "tool is gone: " + string.Join(", ", dead));
        }

        [Test]
        public void ReloadCausingPrefixes_AllStillMatchARealTool()
            => AssertEveryPrefixStillMatchesATool(DomainReloadLock.ReloadCausingPrefixes, nameof(DomainReloadLock.ReloadCausingPrefixes));

        [Test]
        public void UnboundedPrefixes_AllStillMatchARealTool()
            => AssertEveryPrefixStillMatchesATool(DomainReloadLock.UnboundedPrefixes, nameof(DomainReloadLock.UnboundedPrefixes));

        // Tools the lock may span

        [Test]
        public void ReloadCausingTools_AreRecognised()
        {
            // These arm the hint for the next call, so locking during them defeats it.
            Assert.IsTrue(DomainReloadLock.IsReloadCausing("asset_refresh"));
            Assert.IsTrue(DomainReloadLock.IsReloadCausing("script_create"));
            Assert.IsTrue(DomainReloadLock.IsReloadCausing("editor_play"));
            Assert.IsTrue(DomainReloadLock.IsReloadCausing("debug_wait_for_compilation"));
            Assert.IsFalse(DomainReloadLock.IsReloadCausing("scene_get_hierarchy"));
        }

        [Test]
        public void UnboundedTools_AreNeverLockable()
        {
            // Each of these can outlast a compile the user is waiting for.
            foreach (var name in new[]
            {
                "debug_wait_for_compilation", "debug_wait_for_seconds", "test_run_all",
                "test_run_by_name", "build_player", "play_watch_values",
            })
                Assert.IsFalse(DomainReloadLock.IsBounded(name), name + " must not be lockable");
        }

        [Test]
        public void BoundedReadOnlyTools_AreLockable()
        {
            Assert.IsTrue(DomainReloadLock.IsBounded("scene_get_hierarchy"));
            Assert.IsTrue(DomainReloadLock.IsBounded("gameobject_find"));
        }

        // ShouldLock

        [Test]
        public void ShouldLock_OnlyWhenAReloadIsLikely()
        {
            // With no pending reload there is no lock and no main thread hop.
            Assert.IsFalse(DomainReloadLock.ShouldLock("scene_get_hierarchy", false, reloadLikely: false));
            Assert.IsTrue(DomainReloadLock.ShouldLock("scene_get_hierarchy", false, reloadLikely: true));
        }

        [Test]
        public void ShouldLock_NeverForWriteTools()
        {
            // Deferring a reload around a write could reorder it against the compile the write triggers.
            Assert.IsFalse(DomainReloadLock.ShouldLock("GameObject_AddComponent", true, reloadLikely: true));
        }

        [Test]
        public void ShouldLock_NeverForAnUnboundedTool()
        {
            // A test run can take minutes, and a lock would hold off compiling all that time.
            Assert.IsFalse(DomainReloadLock.ShouldLock("test_run_all", false, reloadLikely: true));
        }

        // The hint

        [Test]
        public void NoteToolCompleted_ArmsTheHintOnlyForReloadCausers()
        {
            DomainReloadLock.NoteToolCompleted("scene_get_hierarchy");
            Assert.IsFalse(DomainReloadLock.ReloadLikely);

            DomainReloadLock.NoteToolCompleted("asset_refresh");
            Assert.IsTrue(DomainReloadLock.ReloadLikely, "a refresh must protect the calls after it");
        }

        // Balance

        [Test]
        public void AcquireRelease_IsBalanced()
        {
            Assert.AreEqual(0, DomainReloadLock.Depth);
            DomainReloadLock.Acquire();
            Assert.AreEqual(1, DomainReloadLock.Depth);
            DomainReloadLock.Acquire();
            Assert.AreEqual(2, DomainReloadLock.Depth);
            DomainReloadLock.Release();
            DomainReloadLock.Release();
            Assert.AreEqual(0, DomainReloadLock.Depth);
        }

        [Test]
        public void SurplusRelease_CannotDriveTheCountNegative()
        {
            // Unity logs on an unmatched UnlockReloadAssemblies, and a negative count stops the next Acquire locking.
            DomainReloadLock.Release();
            DomainReloadLock.Release();
            Assert.AreEqual(0, DomainReloadLock.Depth);

            DomainReloadLock.Acquire();
            Assert.AreEqual(1, DomainReloadLock.Depth);
            DomainReloadLock.Release();
            Assert.AreEqual(0, DomainReloadLock.Depth);
        }

        [Test]
        public void ResetForTests_ReleasesEverythingHeld()
        {
            DomainReloadLock.Acquire();
            DomainReloadLock.Acquire();
            DomainReloadLock.ResetForTests();
            Assert.AreEqual(0, DomainReloadLock.Depth, "a leaked lock would stop the editor reloading");
        }

        // A reload the editor wants must win. Each short read only call defers the reload again, so a total budget caps the deferral.

        [Test]
        public void FreshWindow_HasDeferralBudget()
        {
            Assert.IsTrue(DomainReloadLock.HasDeferralBudget());
        }

        [Test]
        public void OnceTheBudgetIsSpent_NoFurtherCallDefersTheReload()
        {
            DomainReloadLock.MarkReloadLikelyForTests(true);
            Assert.IsTrue(DomainReloadLock.ShouldLock("scene_get_hierarchy", false),
                "precondition: a pending reload is deferrable at first");

            DomainReloadLock.MarkDeferringSinceForTests(
                DomainReloadLock.MaxCumulativeDeferralSeconds + 1);

            Assert.IsFalse(DomainReloadLock.HasDeferralBudget());
            Assert.IsFalse(DomainReloadLock.ShouldLock("scene_get_hierarchy", false),
                "the reload has been held off long enough — it must be allowed through");
        }

        [Test]
        public void WithinTheBudget_CallsStillDefer()
        {
            DomainReloadLock.MarkReloadLikelyForTests(true);
            DomainReloadLock.MarkDeferringSinceForTests(
                DomainReloadLock.MaxCumulativeDeferralSeconds / 2);

            Assert.IsTrue(DomainReloadLock.HasDeferralBudget());
            Assert.IsTrue(DomainReloadLock.ShouldLock("scene_get_hierarchy", false));
        }

        [Test]
        public void Acquiring_StartsTheBudgetClock()
        {
            Assert.IsTrue(DomainReloadLock.HasDeferralBudget());
            DomainReloadLock.Acquire();
            try
            {
                // Started, but nothing spent yet.
                Assert.IsTrue(DomainReloadLock.HasDeferralBudget());
            }
            finally { DomainReloadLock.Release(); }
        }

        [Test]
        public void TheBudgetRefreshesOnceTheReloadActuallyHappens()
        {
            DomainReloadLock.MarkReloadLikelyForTests(true);
            DomainReloadLock.MarkDeferringSinceForTests(
                DomainReloadLock.MaxCumulativeDeferralSeconds + 1);
            Assert.IsFalse(DomainReloadLock.HasDeferralBudget());

            DomainReloadLock.SimulateReloadForTests();

            Assert.IsTrue(DomainReloadLock.HasDeferralBudget(), "a new pending reload gets a fresh budget");
            Assert.AreEqual(0, DomainReloadLock.Depth, "and nothing is left holding it");
            Assert.IsFalse(DomainReloadLock.ReloadLikely, "the hint clears with the reload");
        }
    }
}
