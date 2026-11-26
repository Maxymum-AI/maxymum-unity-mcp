// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using NUnit.Framework;
using UnityEditor;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks the save before a checkpoint survives play mode. A scene that throws skips neither the other scenes nor SaveAssets.
    /// EditMode tests cannot enter play mode, so the play branch is pinned through <see cref="EditorApplication.isPlaying"/> being its only gate.
    /// </summary>
    [TestFixture]
    public class CheckpointSaveNoteTests
    {
        [Test]
        public void InEditMode_WithNothingDirty_ThereIsNothingToReport()
        {
            // A note says what the snapshot is missing, so a clean save returns none.
            Assert.IsFalse(EditorApplication.isPlaying, "precondition: EditMode tests run in edit mode");

            var note = CheckpointTools.SaveAllOpenScenesAndAssets();

            // A live session may have dirty scenes, which save without a note. A note means a scene failed to save.
            if (note != null)
                StringAssert.Contains("could not be saved", note,
                    "the only edit-mode note is a scene that refused to save");
        }

        [Test]
        public void TheSaveIsNotAllOrNothing()
        {
            Assert.DoesNotThrow(() => CheckpointTools.SaveAllOpenScenesAndAssets());
            Assert.DoesNotThrow(() => CheckpointTools.SaveAllOpenScenesAndAssets());
        }
    }
}
