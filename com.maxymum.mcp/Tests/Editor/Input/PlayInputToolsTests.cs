// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using Maxymum.Mcp.Tools;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    // Injection needs play mode, so these EditMode tests check that every tool returns WrongMode before it touches the Input System.
    [TestFixture]
    public class PlayInputToolsTests : ToolTestBase
    {
        [SetUp]
        public override void SetUp()
        {
            base.SetUp();
            if (EditorApplication.isPlaying)
                Assert.Ignore("PlayInputTools EditMode tests assert the Play-mode gate; skipped while playing.");
        }

        [Test] public void PressKey_InEditMode_ReturnsWrongMode()
            => AssertError(PlayInputTools.PressKey("Space"), "WrongMode");

        [Test] public void ReleaseKey_InEditMode_ReturnsWrongMode()
            => AssertError(PlayInputTools.ReleaseKey("Space"), "WrongMode");

        [Test] public void TapKey_InEditMode_ReturnsWrongMode()
            => AssertError(PlayInputTools.TapKey("Space"), "WrongMode");

        [Test] public void Click_InEditMode_ReturnsWrongMode()
            => AssertError(PlayInputTools.Click(10f, 10f), "WrongMode");

        [Test] public void MoveMouse_InEditMode_ReturnsWrongMode()
            => AssertError(PlayInputTools.MoveMouse(10f, 10f), "WrongMode");

        [Test] public void SetGamepad_InEditMode_ReturnsWrongMode()
            => AssertError(PlayInputTools.SetGamepad(leftStickX: 1f), "WrongMode");

        [Test]
        public void ClickElement_InEditMode_ReturnsWrongMode()
        {
            // The play mode gate fires before any geometry lookup, so a bare RectTransform is enough.
            var go = Spawn("clickTarget", _root.transform);
            var rect = go.AddComponent<RectTransform>();
            AssertError(PlayInputTools.ClickElement(rect), "WrongMode");
        }

        [Test] public void TouchTap_InEditMode_ReturnsWrongMode()
            => AssertError(PlayInputTools.TouchTap(10f, 10f), "WrongMode");

        [Test] public void TouchDrag_InEditMode_ReturnsWrongMode()
            => AssertError(PlayInputTools.TouchDrag(0f, 0f, 10f, 10f), "WrongMode");

        // Input reaches game code
        // A stepped frame runs no input update of its own, and a manual InputSystem.Update() takes its type from the editor pause state. SteppedInputDeliveryTests checks delivery in play mode.

        /// <summary>Queued events reach the next player frame, which is the only way wasPressedThisFrame and wasReleasedThisFrame see one edge.</summary>
        [Test]
        public void NoInjectionToolRunsTheInputUpdateItself()
        {
            var root = SceneOnlyToolTests.FindToolsRoot();
            Assert.IsNotNull(root, "package sources not locatable — a skip here would read as a pass");
            var path = System.IO.Path.Combine(root, "Input", "PlayInputTools.cs");
            var code = string.Join("\n", TestSourceCache.Text(path).Split('\n')
                .Where(l => !l.TrimStart().StartsWith("//")));

            StringAssert.DoesNotContain("InputSystem.Update(", code,
                "an injection tool runs InputSystem.Update() again. That update's type follows the editor's "
                + "pause state (Editor when paused, so a paused tap never reaches the game) and it runs "
                + "between frames, so games see a press edge in every held frame and no release edge.");
        }

        [Test]
        public void WithoutThePlayerUpdatesSwitchSteppedInputIsRefusedNotFaked()
        {
            var r = PlayInputTools.SteppedInputUnavailable();
            AssertError(r, "Unsupported");
            StringAssert.Contains("runPlayerUpdatesInEditMode", r.Content[0].Text,
                "the refusal does not name what is missing, so nobody can tell why stepped input stopped");
        }

        /// <summary>Every [McpTool] that calls EditorApplication.Step() or InjectClick goes through RequireSteppedInput(). Without it a stepped frame processes no input.</summary>
        [Test]
        public void EverySteppedInputToolTurnsOnPlayerInputUpdates()
        {
            var root = SceneOnlyToolTests.FindToolsRoot();
            Assert.IsNotNull(root, "package sources not locatable — a skip here would read as a pass");
            var path = System.IO.Path.Combine(root, "Input", "PlayInputTools.cs");
            Assert.IsTrue(System.IO.File.Exists(path), "PlayInputTools.cs is not where this guard looks: " + path);
            var src = TestSourceCache.Text(path);

            // One segment per [McpTool(, each holding a tool body and any helper after it.
            var starts = new System.Collections.Generic.List<int>();
            for (var at = src.IndexOf("[McpTool(", System.StringComparison.Ordinal); at >= 0;
                 at = src.IndexOf("[McpTool(", at + 1, System.StringComparison.Ordinal))
                starts.Add(at);
            Assert.Greater(starts.Count, 8, "found almost no tools — this would pass vacuously");

            var stepped = 0;
            var unguarded = new System.Collections.Generic.List<string>();
            for (var i = 0; i < starts.Count; i++)
            {
                var end = i + 1 < starts.Count ? starts[i + 1] : src.Length;
                var segment = src.Substring(starts[i], end - starts[i]);
                var sig = System.Text.RegularExpressions.Regex.Match(segment, @"public static object (\w+)\(");
                if (!sig.Success) continue;

                var body = segment.Substring(sig.Index);
                var injectsBySteps = body.Contains("EditorApplication.Step()") || body.Contains("InjectClick(");
                if (!injectsBySteps) continue;
                stepped++;
                if (!body.Contains("RequireSteppedInput()")) unguarded.Add(sig.Groups[1].Value);
            }

            Assert.GreaterOrEqual(stepped, 5, "fewer stepped tools than tap/click/click-element/touch-tap/touch-drag — the scan is broken");
            CollectionAssert.IsEmpty(unguarded,
                "these tools advance frames without turning on player input updates, so the stepped "
                + "frames process none of their input and the game never sees it: "
                + string.Join(", ", unguarded));
        }
    }
}
