// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Locks the approval posture of every Addressables tool against a committed baseline. A failure prints the current posture, so accepting an intended change is a paste and a review.</summary>
    [TestFixture]
    public class AddressablesToolPostureBaselineTests
    {
        [Test]
        public void TheToolPostureMatchesTheCommittedBaseline()
        {
            ToolPosture.AssertMatches("com.maxymum.mcp.Tools.Addressables", Baseline, floor: 12);
        }

        // name                               approval  undo scene always
        private const string Baseline = @"
addressables_add_entry                 APPROVAL  undo:N scene:N always:Y
addressables_build                     APPROVAL  undo:N scene:N always:Y
addressables_build_content_update      APPROVAL  undo:N scene:N always:Y
addressables_clean_build               APPROVAL  undo:N scene:N always:Y
addressables_create_group              APPROVAL  undo:N scene:N always:Y
addressables_create_profile            APPROVAL  undo:N scene:N always:Y
addressables_create_settings           APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
addressables_get_group_schema          free      undo:N scene:N always:Y
addressables_list_entries              free      undo:N scene:N always:Y
addressables_list_groups               free      undo:N scene:N always:Y
addressables_list_profiles             free      undo:N scene:N always:Y
addressables_remove_entry              APPROVAL  undo:N scene:N always:Y
addressables_remove_group              APPROVAL  undo:N scene:N always:Y
addressables_rename_group              APPROVAL  undo:N scene:N always:Y
addressables_set_active_profile        APPROVAL  undo:N scene:N always:Y
addressables_set_address               APPROVAL  undo:N scene:N always:Y
addressables_set_default_group         APPROVAL  undo:N scene:N always:Y
addressables_set_group_schema          APPROVAL  undo:N scene:N always:Y
addressables_set_labels                APPROVAL  undo:N scene:N always:Y
addressables_set_profile_variable      APPROVAL  undo:N scene:N always:Y
";
    }
}
