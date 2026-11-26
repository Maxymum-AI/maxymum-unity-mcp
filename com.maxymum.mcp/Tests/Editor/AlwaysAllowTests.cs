// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Pins the rules that let a call that needs approval run without asking. A grant must skip the question and no grant must ask. The approval free names are ordinal spellings, so they are pinned against the live registry.</summary>
    [TestFixture]
    public class AlwaysAllowTests
    {
        private const string ScriptCreate = "script_create";

        private static bool Gate(string tool = ScriptCreate, bool projectGrant = false, bool undoable = false)
            => ToolApprovalPolicy.ResolveAutoApproval(tool, projectGrant, undoable);

        [Test]
        public void WithNoGrantOfAnyKind_ScriptCreateStillAsks()
        {
            Assert.IsFalse(Gate(), "script_create is a write and must ask unless something granted it");
        }

        [Test]
        public void EveryInputFalseMeansAsk_ForEveryToolName()
        {
            // Fail closed. Only asset_refresh, play_* and editor_step run without a grant.
            foreach (var tool in new[]
                     { ScriptCreate, "script_update", "asset_delete", "gameobject_destroy",
                       "Component_SetProperties", "batch_execute", "" })
            {
                Assert.IsFalse(Gate(tool), tool + " must ask when nothing granted it");
            }
        }

        [Test]
        public void TheGrantSourcesSkipTheQuestion()
        {
            Assert.IsTrue(Gate(projectGrant: true), "project always allow");
            Assert.IsTrue(Gate(undoable: true), "always allow undoable tools");
        }

        [Test]
        public void TheApprovalFreeNamesNeedNoGrant()
        {
            // Use the constant, because a stale literal matches nothing.
            Assert.IsTrue(Gate(McpToolNames.AssetRefresh));
            Assert.IsTrue(Gate("play_press_key"));
            Assert.IsTrue(Gate("play_click"));
            Assert.IsTrue(ToolApprovalPolicy.IsApprovalFree(McpToolNames.AssetRefresh));
        }

        [Test]
        public void EditorStep_NeedsNoGrant_ButEnteringPausingAndStoppingStillAsk()
        {
            // An exact name, not an editor_ prefix, so entering, pausing and stopping play still ask.
            Assert.AreEqual("editor_step", ToolApprovalPolicy.EditorStepToolName);
            Assert.IsTrue(Gate("editor_step"));
            Assert.IsFalse(Gate("editor_play"));
            Assert.IsFalse(Gate("editor_pause"));
            Assert.IsFalse(Gate("editor_stop"));
        }

        [Test]
        public void AWrongCasedNameDoesNotRunUnasked()
        {
            // If the published name changes case, update the gate. Do not loosen the comparison.
            Assert.AreEqual("asset_refresh", McpToolNames.AssetRefresh, "the published spelling");
            Assert.IsFalse(Gate("Asset_Refresh"));
            Assert.IsFalse(Gate("ASSET_REFRESH"));
        }

        [Test]
        public void ThePlayPrefixStillMatchesRealTools()
        {
            // A stale prefix fails silently, so check it against the registry.
            var tools = new MethodRegistry().ScanAll();
            var matched = tools.Select(t => t.Name)
                .Where(n => !string.IsNullOrEmpty(n)
                            && n.StartsWith(ToolApprovalPolicy.PlayToolPrefix, StringComparison.Ordinal))
                .ToList();

            Assert.Greater(tools.Count, 100, "Tool discovery returned almost nothing, so this would pass vacuously.");
            CollectionAssert.IsNotEmpty(matched,
                $"No tool starts with '{ToolApprovalPolicy.PlayToolPrefix}', so the input injection "
                + "exemption applies to nothing. Spell it again against MethodRegistry.");
        }

        [Test]
        public void ThePlayPrefixIsCaseSensitiveAndAnchored()
        {
            // The first assert stops a match that asks for everything from passing.
            Assert.IsTrue(Gate("play_press_key"), "precondition, the real prefix");
            Assert.IsFalse(Gate("Play_PressKey"));
            Assert.IsFalse(Gate("replay_delete"));
            Assert.IsFalse(Gate("asset_play_something"));
        }

        [Test]
        public void ANullToolNameDoesNotThrowAndDoesNotRunUnasked()
        {
            Assert.IsFalse(Gate(null));
            Assert.IsFalse(ToolApprovalPolicy.IsApprovalFree(null));
            Assert.IsFalse(ToolApprovalPolicy.IsProjectAlwaysAllowed(null));
            Assert.IsFalse(ToolApprovalPolicy.IsAutoApprovedUndoable(null));
        }

        [Test]
        public void AToolThatForbidsAlwaysAllow_IsNeverOfferedIt()
        {
            // One answer must not arm arbitrary execution for the whole project.
            var tool = McpServerBootstrap.Server?.FindTool("script_evaluate");
            Assert.IsNotNull(tool, "script_evaluate is not registered. Anchor this test on "
                + "another AllowAlwaysAllow = false tool, or it asserts nothing");
            Assert.IsFalse(tool.AllowAlwaysAllow);
            Assert.IsTrue(tool.RequiresApproval);
            Assert.IsFalse(ToolApprovalPolicy.CanAlwaysAllowTool("script_evaluate"));
        }

        [Test]
        public void AnOrdinaryOrUnknownTool_MayBeOfferedAlwaysAllow()
        {
            // The control case. The offer must still appear for ordinary tools.
            Assert.IsTrue(ToolApprovalPolicy.CanAlwaysAllowTool(ScriptCreate));
            Assert.IsTrue(ToolApprovalPolicy.CanAlwaysAllowTool("no_such_tool_xyz"));
            Assert.IsTrue(ToolApprovalPolicy.CanAlwaysAllowTool(null));
        }
    }
}
