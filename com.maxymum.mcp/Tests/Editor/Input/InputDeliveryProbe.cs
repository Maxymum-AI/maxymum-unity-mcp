// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.LowLevel;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Reads keyboard, mouse, touch and gamepad state in the player loop's Update phase, where game code reads it, so delivery tests check what the game received.
    /// It is a PlayerLoop system because Unity will not attach a component from an editor assembly.
    /// <see cref="Ticks"/> lets a broken probe fail as a broken probe.
    /// </summary>
    [NoAutoStaticsCleanup]   // installed, reset and removed explicitly by the fixture
    internal static class InputDeliveryProbe
    {
        private struct Marker { }

        public static int Ticks;
        public static int PressedFrames;
        public static int WasPressedFrames;
        public static int WasReleasedFrames;

        // Mouse left button, and the position the game last read.
        public static int MousePressedFrames, MouseWasPressedFrames, MouseWasReleasedFrames;
        public static Vector2 MouseLastPosition;

        // Primary touch press edges, and its position on the first and last touching frame.
        public static int TouchPressedFrames, TouchBeganFrames, TouchEndedFrames;
        public static Vector2? TouchFirstPosition;
        public static Vector2 TouchLastPosition;

        // Gamepad South held, and the processed values a game's Update reads.
        public static int PadSouthPressedFrames;
        public static Vector2 PadLastLeftStick;
        public static float PadLastRightTrigger;

        public static void ResetCounts()
        {
            Ticks = PressedFrames = WasPressedFrames = WasReleasedFrames = 0;
            MousePressedFrames = MouseWasPressedFrames = MouseWasReleasedFrames = 0;
            MouseLastPosition = default;
            TouchPressedFrames = TouchBeganFrames = TouchEndedFrames = 0;
            TouchFirstPosition = null;
            TouchLastPosition = default;
            PadSouthPressedFrames = 0;
            PadLastLeftStick = default;
            PadLastRightTrigger = 0;
        }

        public static string Describe() =>
            $"player-loop Update ran {Ticks}x; Space isPressed in {PressedFrames}, wasPressedThisFrame in "
            + $"{WasPressedFrames}, wasReleasedThisFrame in {WasReleasedFrames}; mouse left isPressed in "
            + $"{MousePressedFrames}, pressed/released edges {MouseWasPressedFrames}/{MouseWasReleasedFrames}, "
            + $"last position {MouseLastPosition}; touch isPressed in {TouchPressedFrames}, began/ended edges "
            + $"{TouchBeganFrames}/{TouchEndedFrames}, first/last position {TouchFirstPosition}/{TouchLastPosition}; "
            + $"gamepad South isPressed in {PadSouthPressedFrames}, last leftStick {PadLastLeftStick}, "
            + $"last rightTrigger {PadLastRightTrigger}; devices mouse={Mouse.current?.name} "
            + $"touch={Touchscreen.current?.name} pad={Gamepad.current?.name}";

        public static void Install()
        {
            Uninstall();
            Edit(list => list.Append(new PlayerLoopSystem { type = typeof(Marker), updateDelegate = Tick }).ToArray());
            ResetCounts();
        }

        public static void Uninstall() => Edit(list => list.Where(s => s.type != typeof(Marker)).ToArray());

        // Internal so PlayVerifyObservationTests can put its own system in the same phase.
        internal static void Edit(Func<PlayerLoopSystem[], PlayerLoopSystem[]> change)
        {
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            var phases = loop.subSystemList;
            var at = Array.FindIndex(phases, s => s.type == typeof(UnityEngine.PlayerLoop.Update));
            if (at < 0) throw new InvalidOperationException("PlayerLoop has no Update phase to probe.");
            phases[at].subSystemList = change(phases[at].subSystemList ?? new PlayerLoopSystem[0]);
            loop.subSystemList = phases;
            PlayerLoop.SetPlayerLoop(loop);
        }

        private static void Tick()
        {
            if (!Application.isPlaying) return;
            Ticks++;

            var key = Keyboard.current?.spaceKey;
            if (key != null)
            {
                if (key.isPressed) PressedFrames++;
                if (key.wasPressedThisFrame) WasPressedFrames++;
                if (key.wasReleasedThisFrame) WasReleasedFrames++;
            }

            var mouse = Mouse.current;
            if (mouse != null)
            {
                if (mouse.leftButton.isPressed) MousePressedFrames++;
                if (mouse.leftButton.wasPressedThisFrame) MouseWasPressedFrames++;
                if (mouse.leftButton.wasReleasedThisFrame) MouseWasReleasedFrames++;
                MouseLastPosition = mouse.position.ReadValue();
            }

            var touch = Touchscreen.current?.primaryTouch;
            if (touch != null)
            {
                if (touch.press.isPressed) TouchPressedFrames++;
                if (touch.press.wasPressedThisFrame) TouchBeganFrames++;
                if (touch.press.wasReleasedThisFrame) TouchEndedFrames++;
                if (touch.press.isPressed || touch.press.wasReleasedThisFrame)
                {
                    var at = touch.position.ReadValue();
                    TouchFirstPosition ??= at;
                    TouchLastPosition = at;
                }
            }

            var pad = Gamepad.current;
            if (pad != null)
            {
                if (pad.buttonSouth.isPressed) PadSouthPressedFrames++;
                PadLastLeftStick = pad.leftStick.ReadValue();
                PadLastRightTrigger = pad.rightTrigger.ReadValue();
            }
        }
    }
}
