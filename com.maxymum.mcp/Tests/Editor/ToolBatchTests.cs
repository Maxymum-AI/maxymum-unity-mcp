// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class ToolBatchTests
    {
        [SetUp]
        public void SetUp() => ToolBatch.ClearChangedScriptPathsForTest();

        [TearDown]
        public void TearDown() => ToolBatch.ClearChangedScriptPathsForTest();

        // The verify build adds the recorded paths to its csproj. Without them it misses new files and reports a false clean.
        [Test]
        public void MarkScriptsChanged_WithCsPath_RecordsIt()
        {
            ToolBatch.MarkScriptsChanged(@"C:\proj\Assets\Scripts\Player.cs");

            CollectionAssert.Contains(
                ToolBatch.ChangedScriptPathsSnapshotForTest(),
                @"C:\proj\Assets\Scripts\Player.cs");
        }

        [Test]
        public void MarkScriptsChanged_NonCsPath_NotRecorded()
        {
            // Unity regenerates its projects for an .asmdef change itself.
            ToolBatch.MarkScriptsChanged(@"C:\proj\Assets\Game.asmdef");

            Assert.IsEmpty(ToolBatch.ChangedScriptPathsSnapshotForTest());
        }

        [Test]
        public void MarkScriptsChanged_NoPath_RecordsNothing()
        {
            ToolBatch.MarkScriptsChanged();

            Assert.IsEmpty(ToolBatch.ChangedScriptPathsSnapshotForTest());
        }
    }
}
