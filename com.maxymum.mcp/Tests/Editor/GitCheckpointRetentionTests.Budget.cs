// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    // The size budget.
    //
    // Prune runs `reflog expire` and `prune --expire=now`, which free loose objects only, because a
    // full gc repack takes minutes on a large store. A store over budget in loose objects is brought
    // under it. One over budget in packs keeps its checkpoints, because no number of drops can
    // shrink a pack and each would be a checkpoint lost for nothing.
    public partial class GitCheckpointRetentionTests
    {
        [Test]
        public void ALooseStoreOverItsBudgetIsBroughtUnderIt()
        {
            var hashes = new List<string>();
            for (int i = 1; i <= 12; i++) hashes.Add(Checkpoint(i, $"_external_client_{i:x8}"));
            const int budgetMb = 1;
            Assert.Greater(GitCheckpointStore.StoreSizeBytes(), budgetMb * 1024L * 1024,
                "the store starts under budget, so this proves nothing");

            GitCheckpointStore.Prune(keepCount: 200, maxStoreMb: budgetMb, retentionDays: 0);

            Assert.LessOrEqual(GitCheckpointStore.StoreSizeBytes(), budgetMb * 1024L * 1024,
                "retention left the store over its budget: dropping checkpoints no longer frees what only "
                + "they referenced, so prune is not reclaiming anything");
            Assert.IsTrue(GitCheckpointStore.CommitExistsForTests(hashes[hashes.Count - 1]),
                "the newest checkpoint was dropped, and it is the one most likely to be restored");
            Assert.IsFalse(GitCheckpointStore.CommitExistsForTests(hashes[0]),
                "the oldest checkpoint survived a budget it could only be under by dropping it");
        }

        [Test]
        public void AStoreOverItsBudgetInPacksKeepsItsCheckpoints()
        {
            var hashes = new List<string>();
            for (int i = 1; i <= 8; i++) hashes.Add(Checkpoint(i, $"_external_client_{i:x8}"));
            GitCheckpointStore.PackForTests();   // objects in packs, as gc leaves them

            GitCheckpointStore.Prune(keepCount: 200, maxStoreMb: 1, retentionDays: 0);

            foreach (var hash in hashes)
                Assert.IsTrue(GitCheckpointStore.CommitExistsForTests(hash),
                    "a checkpoint was dropped to meet a budget that the packs alone exceed. Prune cannot "
                    + "shrink a pack, so the size pass would have deleted checkpoints down to the floor and "
                    + "freed nothing.");
        }
    }
}
