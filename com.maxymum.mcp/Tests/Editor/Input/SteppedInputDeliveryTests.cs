// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections;
using Maxymum.Mcp.Tools;
using NUnit.Framework;
using UnityEditor;
using UnityEngine.TestTools;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks injected keyboard input reaches game code. Edit mode tests see only the play mode gate, not delivery or edge counts.
    /// This enters play mode and reads <see cref="InputDeliveryProbe"/>. It creates no scene objects, so no save scene dialog can block the run.
    /// </summary>
    [TestFixture]
    [Category(TestCategories.EntersPlayMode)]
    public class SteppedInputDeliveryTests
    {
        [UnitySetUp]
        public IEnumerator EnterPlayModeWithAProbe()
        {
            if (!EditorApplication.isPlaying) yield return new EnterPlayMode();
            EditorApplication.isPaused = false;
            InputDeliveryProbe.Install();
            yield return null;
            InputDeliveryProbe.ResetCounts();
        }

        [UnityTearDown]
        public IEnumerator LeavePlayMode()
        {
            InputDeliveryProbe.Uninstall();
            if (EditorApplication.isPlaying) PlayInputTools.ReleaseKey("*");
            if (EditorApplication.isPlaying) yield return new ExitPlayMode();
        }

        private static IEnumerator EditorTicks(int n)
        {
            for (var i = 0; i < n; i++) yield return null;
        }

        /// <summary>Assert the probe ran, so a broken probe does not read as a delivery bug.</summary>
        private static void AssertTheProbeRan() =>
            Assert.Greater(InputDeliveryProbe.Ticks, 0,
                "the probe never ran, so this test measured nothing about input delivery — the harness is "
                + "broken, not the tool. " + InputDeliveryProbe.Describe());

        [UnityTest]
        public IEnumerator ATapFromARunningEditorReachesUpdate()
        {
            var result = ToolTestBase.Normalize(PlayInputTools.TapKey("Space", holdFrames: 2));
            yield return EditorTicks(3);

            Assert.IsFalse(result.IsError, result.Content[0].Text);
            AssertTheProbeRan();
            Assert.AreEqual(2, InputDeliveryProbe.PressedFrames,
                "the game did not see the key held for exactly holdFrames. " + InputDeliveryProbe.Describe());
            StringAssert.Contains("editorPaused", result.Content[0].Text,
                "the result does not say the tap left the editor paused");
        }

        [UnityTest]
        public IEnumerator ATapFromAPausedEditorReachesUpdate()
        {
            EditorApplication.isPaused = true;
            yield return EditorTicks(2);
            InputDeliveryProbe.ResetCounts();

            var result = ToolTestBase.Normalize(PlayInputTools.TapKey("Space", holdFrames: 2));
            yield return EditorTicks(3);

            Assert.IsFalse(result.IsError, result.Content[0].Text);
            AssertTheProbeRan();
            Assert.AreEqual(2, InputDeliveryProbe.PressedFrames,
                "a tap from a paused editor did not reach the game. " + InputDeliveryProbe.Describe());
        }

        /// <summary>Each tap pauses the editor, and the next tap still arrives with no resume in between.</summary>
        [UnityTest]
        public IEnumerator ConsecutiveTapsAllArrive()
        {
            for (var tap = 1; tap <= 3; tap++)
            {
                InputDeliveryProbe.ResetCounts();
                var r = ToolTestBase.Normalize(PlayInputTools.TapKey("Space"));
                yield return EditorTicks(2);

                Assert.IsFalse(r.IsError, r.Content[0].Text);
                AssertTheProbeRan();
                Assert.AreEqual(1, InputDeliveryProbe.WasPressedFrames,
                    $"tap {tap} of 3 did not reach the game. " + InputDeliveryProbe.Describe());
            }
        }

        /// <summary>Game code reads a jump or a fire on <c>wasPressedThisFrame</c> and <c>wasReleasedThisFrame</c> more often than <c>isPressed</c>.</summary>
        [UnityTest]
        public IEnumerator ATapRaisesPressAndReleaseEdgesExactlyOnce()
        {
            var result = ToolTestBase.Normalize(PlayInputTools.TapKey("Space", holdFrames: 3));
            yield return EditorTicks(3);

            Assert.IsFalse(result.IsError, result.Content[0].Text);
            AssertTheProbeRan();
            Assert.AreEqual(1, InputDeliveryProbe.WasPressedFrames,
                "wasPressedThisFrame — how most games read a jump — did not fire exactly once. "
                + InputDeliveryProbe.Describe());
            Assert.AreEqual(1, InputDeliveryProbe.WasReleasedFrames,
                "wasReleasedThisFrame did not fire exactly once. " + InputDeliveryProbe.Describe());
            Assert.AreEqual(3, InputDeliveryProbe.PressedFrames, InputDeliveryProbe.Describe());
        }

        /// <summary>
        /// A key held by <c>play_press_key</c> is queued, so the next frame processes it, even across
        /// editor ticks and <c>editor_step</c>.
        /// </summary>
        [UnityTest]
        public IEnumerator AKeyHeldByPressKeyIsSeenOnTheNextStepAndReleasesCleanly()
        {
            EditorApplication.isPaused = true;
            yield return EditorTicks(2);
            InputDeliveryProbe.ResetCounts();

            var pressed = ToolTestBase.Normalize(PlayInputTools.PressKey("Space"));
            yield return EditorTicks(2);                  // the caller's next call is a later tick
            EditorApplication.Step();                     // what editor_step does
            EditorApplication.Step();
            yield return EditorTicks(2);

            Assert.IsFalse(pressed.IsError, pressed.Content[0].Text);
            AssertTheProbeRan();
            Assert.AreEqual(2, InputDeliveryProbe.PressedFrames,
                "play_press_key reported the key as held and the game did not see it on the next steps. "
                + InputDeliveryProbe.Describe());
            Assert.AreEqual(1, InputDeliveryProbe.WasPressedFrames, InputDeliveryProbe.Describe());

            PlayInputTools.ReleaseKey("Space");
            yield return EditorTicks(2);
            EditorApplication.Step();
            yield return EditorTicks(2);

            Assert.AreEqual(1, InputDeliveryProbe.WasReleasedFrames,
                "releasing the held key raised no release edge. " + InputDeliveryProbe.Describe());
        }
    }
}
