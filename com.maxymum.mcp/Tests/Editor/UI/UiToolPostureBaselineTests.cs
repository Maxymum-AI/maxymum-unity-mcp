// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Locks the safety posture of every tool in com.maxymum.mcp.Tools.UI, gated on MAXYMUM_HAS_UGUI like that assembly.
    /// A failure prints the current posture to paste in after review.
    /// </summary>
    [TestFixture]
    public class UiToolPostureBaselineTests
    {
        [Test]
        public void TheToolPostureMatchesTheCommittedBaseline()
        {
            ToolPosture.AssertMatches("com.maxymum.mcp.Tools.UI", Baseline, floor: 15);
        }

        // name                               approval  undo scene always
        private const string Baseline = @"
ui_create_button                       APPROVAL  undo:Y scene:Y always:Y
ui_create_canvas                       APPROVAL  undo:Y scene:Y always:Y
ui_create_image                        APPROVAL  undo:Y scene:Y always:Y
ui_create_input_field                  APPROVAL  undo:Y scene:Y always:Y
ui_create_layout_group                 APPROVAL  undo:Y scene:Y always:Y
ui_create_panel                        APPROVAL  undo:Y scene:Y always:Y
ui_create_scroll_view                  APPROVAL  undo:Y scene:Y always:Y
ui_create_text                         APPROVAL  undo:Y scene:Y always:Y
ui_get_canvas_info                     free      undo:N scene:N always:Y
ui_get_screen_rect                     free      undo:N scene:N always:Y
ui_get_selectable                      free      undo:N scene:N always:Y
ui_raycast                             free      undo:N scene:N always:Y
ui_set_color_block                     APPROVAL  undo:Y scene:Y always:Y
ui_set_first_selected                  APPROVAL  undo:Y scene:Y always:Y
ui_set_image_color                     APPROVAL  undo:Y scene:Y always:Y
ui_set_interactable                    APPROVAL  undo:Y scene:Y always:Y
ui_set_navigation                      APPROVAL  undo:Y scene:Y always:Y
ui_set_rect_transform                  APPROVAL  undo:Y scene:Y always:Y
ui_set_text                            APPROVAL  undo:Y scene:Y always:Y
";
    }
}
