// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor.Tests;
using NUnit.Framework;
using UnityEditor;

/// <summary>Prunes the shared scratch root once, when the assembly's run ends. It sits in no namespace because a node inside Maxymum.Mcp.Editor.Tests would make the full suite filter match nothing.</summary>
[SetUpFixture]
public class ScratchFolderSetUp
{
    [OneTimeTearDown]
    public void PruneTheScratchRoot() => ToolTestBase.PruneScratchRoot();
}

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class ScratchFolderTests : ToolTestBase
    {
        // The shared root lives for the whole run. On Windows, re-creating a path deleted moments
        // before fails while another program still holds the old file open, and Unity logs
        // "Cannot open file 'Assets/__McpToolTestScratch__.meta' for write".
        [Test]
        public void DeletingTheLastFixtureFolder_KeepsTheSharedRoot()
        {
            EnsureScratchFolder(nameof(ScratchFolderTests));
            DeleteScratchFolder(nameof(ScratchFolderTests));

            Assert.IsTrue(AssetDatabase.IsValidFolder(ScratchRoot),
                "the shared scratch root was deleted mid-run, so the next fixture has to make it again");
        }

        // A fixture path is never reused, for the same reason. Every call gets a folder of its own,
        // and deleting takes the one this fixture was given.
        [Test]
        public void EachScratchFolderIsANewPath_AndDeletingRemovesIt()
        {
            var first = EnsureScratchFolder(nameof(ScratchFolderTests));
            var second = EnsureScratchFolder(nameof(ScratchFolderTests));
            try
            {
                Assert.AreNotEqual(first, second, "a scratch path was reused within the session");
                Assert.IsTrue(AssetDatabase.IsValidFolder(second));
                Assert.IsFalse(AssetDatabase.IsValidFolder(first), "the previous folder was left behind");
            }
            finally
            {
                DeleteScratchFolder(nameof(ScratchFolderTests));
            }
            Assert.IsFalse(AssetDatabase.IsValidFolder(second), "deleting did not remove the fixture's folder");
        }
    }
}
