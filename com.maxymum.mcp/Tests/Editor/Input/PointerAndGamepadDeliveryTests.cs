// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections;
using Maxymum.Mcp.Tools;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Checks injected mouse, touch and gamepad input reach game code in a real play session. It creates no scene objects, so the scene is never dirtied.</summary>
    [TestFixture]
    [Category(TestCategories.EntersPlayMode)]
    public class PointerAndGamepadDeliveryTests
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
            if (EditorApplication.isPlaying) PlayInputTools.SetGamepad();
            if (EditorApplication.isPlaying) yield return new ExitPlayMode();
        }

        private static IEnumerator EditorTicks(int n)
        {
            for (var i = 0; i < n; i++) yield return null;
        }

        /// <summary>Step n game frames like editor_step. play_move_mouse and play_set_gamepad do not step, and an unfocused editor without runInBackground runs no frames.</summary>
        private static IEnumerator GameFrames(int n)
        {
            for (var i = 0; i < n; i++) { EditorApplication.Step(); yield return null; }
        }

        private static void AssertOk(object result)
        {
            var r = ToolTestBase.Normalize(result);
            Assert.IsFalse(r.IsError, r.Content[0].Text);
            Assert.Greater(InputDeliveryProbe.Ticks, 0,
                "the probe never ran, so this measured nothing — the harness is broken, not the tool. "
                + InputDeliveryProbe.Describe());
        }

        private static void AssertAt(Vector2 expected, Vector2 actual, string what) =>
            Assert.Less(Vector2.Distance(expected, actual), 0.5f,
                $"{what}: expected {expected}, the game read {actual}. " + InputDeliveryProbe.Describe());

        // Mouse

        [UnityTest]
        public IEnumerator AClickReachesUpdateHeldForHoldFramesAtItsPosition()
        {
            var result = PlayInputTools.Click(100, 80, "Left", holdFrames: 2);
            yield return EditorTicks(3);

            AssertOk(result);
            Assert.AreEqual(2, InputDeliveryProbe.MousePressedFrames,
                "the game did not see the button held for exactly holdFrames. " + InputDeliveryProbe.Describe());
            Assert.AreEqual(1, InputDeliveryProbe.MouseWasPressedFrames, InputDeliveryProbe.Describe());
            Assert.AreEqual(1, InputDeliveryProbe.MouseWasReleasedFrames, InputDeliveryProbe.Describe());
            AssertAt(new Vector2(100, 80), InputDeliveryProbe.MouseLastPosition, "click position");
        }

        [UnityTest]
        public IEnumerator AClickFromAPausedEditorReachesUpdate()
        {
            EditorApplication.isPaused = true;
            yield return EditorTicks(2);
            InputDeliveryProbe.ResetCounts();

            var result = PlayInputTools.Click(40, 30);
            yield return EditorTicks(3);

            AssertOk(result);
            Assert.AreEqual(1, InputDeliveryProbe.MouseWasPressedFrames,
                "a click from a paused editor did not reach the game. " + InputDeliveryProbe.Describe());
            Assert.AreEqual(1, InputDeliveryProbe.MouseWasReleasedFrames, InputDeliveryProbe.Describe());
        }

        [UnityTest]
        public IEnumerator AMouseMoveIsReadByTheGame()
        {
            var result = PlayInputTools.MoveMouse(200, 150);
            yield return GameFrames(2);

            AssertOk(result);
            AssertAt(new Vector2(200, 150), InputDeliveryProbe.MouseLastPosition, "mouse move");
            Assert.AreEqual(0, InputDeliveryProbe.MousePressedFrames, "a plain move pressed a button");
        }

        // Touch

        [UnityTest]
        public IEnumerator ATouchTapReachesUpdateHeldForHoldFramesAtItsPosition()
        {
            var result = PlayInputTools.TouchTap(120, 90, holdFrames: 2);
            yield return EditorTicks(3);

            AssertOk(result);
            Assert.AreEqual(1, InputDeliveryProbe.TouchBeganFrames,
                "the game never saw the touch begin. " + InputDeliveryProbe.Describe());
            Assert.AreEqual(1, InputDeliveryProbe.TouchEndedFrames,
                "the game never saw the touch end. " + InputDeliveryProbe.Describe());
            Assert.AreEqual(2, InputDeliveryProbe.TouchPressedFrames,
                "the game did not see the touch held for exactly holdFrames. " + InputDeliveryProbe.Describe());
            AssertAt(new Vector2(120, 90), InputDeliveryProbe.TouchLastPosition, "tap position");
        }

        [UnityTest]
        public IEnumerator ATouchDragMovesFromStartToEnd()
        {
            var result = PlayInputTools.TouchDrag(10, 10, 110, 60, moveSteps: 5);
            yield return EditorTicks(3);

            AssertOk(result);
            Assert.AreEqual(1, InputDeliveryProbe.TouchBeganFrames, InputDeliveryProbe.Describe());
            Assert.AreEqual(1, InputDeliveryProbe.TouchEndedFrames, InputDeliveryProbe.Describe());
            Assert.IsTrue(InputDeliveryProbe.TouchFirstPosition.HasValue, InputDeliveryProbe.Describe());
            AssertAt(new Vector2(10, 10), InputDeliveryProbe.TouchFirstPosition.Value, "drag start");
            AssertAt(new Vector2(110, 60), InputDeliveryProbe.TouchLastPosition, "drag end");
        }

        // Gamepad

        [UnityTest]
        public IEnumerator GamepadStateIsReadByTheGameAndClears()
        {
            var result = PlayInputTools.SetGamepad(leftStickX: 1f, rightTrigger: 1f, button: "South");
            yield return GameFrames(2);

            AssertOk(result);
            Assert.Greater(InputDeliveryProbe.PadSouthPressedFrames, 0,
                "the game never saw South held. " + InputDeliveryProbe.Describe());
            Assert.Greater(InputDeliveryProbe.PadLastLeftStick.x, 0.9f,
                "the game did not read the left stick. " + InputDeliveryProbe.Describe());
            Assert.Greater(InputDeliveryProbe.PadLastRightTrigger, 0.9f,
                "the game did not read the right trigger. " + InputDeliveryProbe.Describe());

            PlayInputTools.SetGamepad();
            yield return GameFrames(1);
            InputDeliveryProbe.ResetCounts();
            yield return GameFrames(2);
            Assert.AreEqual(0, InputDeliveryProbe.PadSouthPressedFrames, "South stayed held after a neutral state");
            Assert.Less(Mathf.Abs(InputDeliveryProbe.PadLastLeftStick.x), 0.01f, InputDeliveryProbe.Describe());
        }
    }
}
