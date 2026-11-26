// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor.Unity.Settings;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Migrating the opt out list turns the option off and ticks the unlisted tools, so the same tools run unasked. Only the pure rule is tested, since applying it saves project settings.</summary>
    [TestFixture]
    public class UndoableOptionMigrationTests
    {
        [Test]
        public void TheUnlistedUndoableToolsAreTicked_AndExistingTicksStay()
        {
            var ticked = McpServerSettings.MigratedAlwaysAllowed(
                exceptions: new[] { "gameobject_destroy" },
                alwaysAllowed: new[] { "script_create" },
                undoableTools: new[] { "gameobject_destroy", "component_remove", "Transform_Set_Position" });

            CollectionAssert.AreEqual(new[] { "component_remove", "script_create", "Transform_Set_Position" }, ticked);
        }

        [Test]
        public void EveryUndoableToolListed_TicksNone()
        {
            // An opt out list naming every undoable tool, so every one keeps prompting.
            var ticked = McpServerSettings.MigratedAlwaysAllowed(
                exceptions: new[] { "gameobject_destroy", "COMPONENT_REMOVE" },
                alwaysAllowed: new string[0],
                undoableTools: new[] { "gameobject_destroy", "component_remove" });

            CollectionAssert.IsEmpty(ticked);
        }
    }
}
