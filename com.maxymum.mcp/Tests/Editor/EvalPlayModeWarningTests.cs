// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// What <c>script_evaluate</c> tells the model about play mode. Evaluating does not reload the
    /// domain or the scene, because <c>AssemblyBuilder</c> writes to <c>Temp/</c>, outside
    /// <c>Assets/</c>, so Unity's importer never sees it. A <c>script_create</c> or an
    /// <c>asset_refresh</c> does reset a playing scene.
    /// </summary>
    [TestFixture]
    public class EvalPlayModeWarningTests
    {
        [Test]
        public void InEditModeThereIsNoWarning()
        {
            // A warning on every eval is a warning nobody reads.
            Assert.IsNull(EvalTools.PlayModeWarning(isPlaying: false));
        }

        [Test]
        public void TheWarningSaysEvaluatingDoesNotReloadTheScene()
        {
            var w = EvalTools.PlayModeWarning(isPlaying: true);

            Assert.IsNotNull(w);
            StringAssert.Contains("PLAY MODE", w);
            StringAssert.Contains("does NOT", w);
            StringAssert.Contains("Temp/", w, "name the reason, not just the conclusion — the " +
                "snippet compiles outside Assets/, which is why no import and no reload follow");
        }

        [Test]
        public void TheWarningNamesWhatActuallyResetsAPlayingScene()
        {
            // Without this a model has no explanation for a hierarchy that goes empty.
            var w = EvalTools.PlayModeWarning(true);

            StringAssert.Contains("script compile", w);
            StringAssert.Contains("asset_refresh", w);
        }

        [Test]
        public void TheWarningSaysPlayModeChangesAreDiscardedWhenPlayStops()
        {
            var w = EvalTools.PlayModeWarning(true);

            StringAssert.Contains("STOPS", w);
            StringAssert.Contains("asset and script writes", w);
        }

        [Test]
        public void NoModelFacingStringSaysEvaluatingReloadsTheScene()
        {
            // Reads the live strings, the warning and the description a client receives.
            var w = EvalTools.PlayModeWarning(true);
            StringAssert.DoesNotContain("reloads the scene from disk", w);
            StringAssert.DoesNotContain("discarding everything created since Play started", w);

            var tool = Maxymum.Mcp.Editor.Unity.McpServerBootstrap.Server?.FindTool("script_evaluate");
            if (tool == null) Assert.Ignore("MCP server not running in this editor session.");

            StringAssert.DoesNotContain("IN PLAY MODE THIS RELOADS THE SCENE", tool.Description);
            StringAssert.Contains("SAFE IN PLAY MODE", tool.Description,
                "the description is what lets a model avoid a trap before calling; the result-side " +
                "warning only ever arrives afterwards");
        }

        [Test]
        public void ItIsAWarningNotARefusal()
        {
            // Evaluating against live play mode state is normal, so this must never become an error.
            Assert.IsInstanceOf<string>(EvalTools.PlayModeWarning(true));
        }
    }
}
