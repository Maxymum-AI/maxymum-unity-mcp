// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

// Embedding into competing engines, tools, MCP servers/clients, or services is prohibited.
// See LICENSE.md for full terms. Converts to MIT three years after each release.

using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Locks the safety posture of every tool in com.maxymum.mcp.Tools.Sprite2D, gated on MAXYMUM_HAS_2DSPRITE like that assembly.
    /// A failure prints the current posture to paste in after review.
    /// </summary>
    [TestFixture]
    public class Sprite2DToolPostureBaselineTests
    {
        [Test]
        public void TheToolPostureMatchesTheCommittedBaseline()
        {
            ToolPosture.AssertMatches("com.maxymum.mcp.Tools.Sprite2D", Baseline, floor: 4);
        }

        // name                               approval  undo scene always
        private const string Baseline = @"
sprite_get_slices                      free      undo:N scene:N always:Y
sprite_slice_grid                      APPROVAL  undo:N scene:N always:Y
sprite_slice_rects                     APPROVAL  undo:N scene:N always:Y
spriteatlas_create                     APPROVAL  undo:N scene:N always:Y
spriteatlas_list                       free      undo:N scene:N always:Y
";
    }
}
