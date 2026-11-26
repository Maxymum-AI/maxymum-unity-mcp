// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

// Embedding into competing engines, tools, MCP servers/clients, or services is prohibited.
// See LICENSE.md for full terms. Converts to MIT three years after each release.

using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Pins the approval, undo, scene and always allow posture of every tool in com.maxymum.mcp.Tools.Input. A failure prints the current posture, ready to paste once the change is chosen.
    /// The derived sweep in AnnotationHonestyTests cannot see a flag switched off, so this baseline exists too.
    /// </summary>
    [TestFixture]
    public class InputToolPostureBaselineTests
    {
        [Test]
        public void TheToolPostureMatchesTheCommittedBaseline()
        {
            ToolPosture.AssertMatches("com.maxymum.mcp.Tools.Input", Baseline, floor: 7);
        }

        // name                               approval  undo scene always
        private const string Baseline = @"
play_click                             APPROVAL  undo:N scene:N always:Y
play_click_element                     APPROVAL  undo:N scene:N always:Y
play_move_mouse                        APPROVAL  undo:N scene:N always:Y
play_press_key                         APPROVAL  undo:N scene:N always:Y
play_release_key                       APPROVAL  undo:N scene:N always:Y
play_set_gamepad                       APPROVAL  undo:N scene:N always:Y
play_tap_key                           APPROVAL  undo:N scene:N always:Y
play_touch_drag                        APPROVAL  undo:N scene:N always:Y
play_touch_tap                         APPROVAL  undo:N scene:N always:Y
";
    }
}
