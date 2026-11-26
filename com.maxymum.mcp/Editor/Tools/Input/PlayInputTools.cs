// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Tools that inject keyboard, mouse, touch and gamepad input into play mode through the Input System.
    /// The legacy Input Manager polls the OS and cannot take injected input.</summary>
    [McpToolGroup("Play")]
    [AutoStaticsCleanup]
    internal static partial class PlayInputTools
    {
        // A queued KeyboardState replaces every key, so each event is rebuilt from the held set.
        // Cleared when play mode exits.
        private static readonly HashSet<Key> s_heldKeys = new HashSet<Key>();

        [InitializeOnLoadMethod]
        private static void Init()
        {
            // Recover first. Nothing else restores the setting a domain that died in play mode changed.
            RecoverOrphanedInputBehavior();

            // Also restore on reload and quit, since a domain reload in play mode skips ExitingPlayMode.
            AssemblyReloadEvents.beforeAssemblyReload += RestoreInputBehavior;
            EditorApplication.quitting += RestoreInputBehavior;
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingPlayMode)
                {
                    s_heldKeys.Clear();
                    RestoreInputBehavior();
                    PlayInputIsolation.Restore();
                }
            };
        }

        // Helpers

        private static McpToolResult RequirePlay()
        {
            if (!EditorApplication.isPlaying)
                return ToolError.WrongMode("Play mode", "Edit mode",
                    hint: "call editor_play to enter play mode first.");
            return null;
        }

        /// <summary>Prior value of the internal InputManager.runPlayerUpdatesInEditMode, or null when untouched.
        /// A stepped frame runs no input update, and a manual InputSystem.Update gives wrong press edges.
        /// With the switch on, queued input waits for the next player frame, which processes it with real
        /// edges. Restored when play mode exits.</summary>
        [NoAutoStaticsCleanup] private static bool? s_priorPlayerUpdates;

        private static bool TryGetPlayerUpdatesSwitch(out object manager, out System.Reflection.PropertyInfo property)
        {
            manager = null;
            property = null;
            try
            {
                manager = typeof(InputSystem).GetField("s_Manager",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)?.GetValue(null);
                property = manager?.GetType().GetProperty("runPlayerUpdatesInEditMode",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                return property != null && property.PropertyType == typeof(bool) && property.CanWrite;
            }
            catch (Exception)
            {
                // The switch is internal. An Input System change disables stepped input, never the tool.
                return false;
            }
        }

        /// <summary>Turn on player input updates for stepped frames.</summary>
        internal static bool EnsurePlayerInputUpdates()
        {
            if (!TryGetPlayerUpdatesSwitch(out var manager, out var property)) return false;
            if (s_priorPlayerUpdates == null) s_priorPlayerUpdates = (bool)property.GetValue(manager);
            property.SetValue(manager, true);
            return true;
        }

        private static void RestorePlayerInputUpdates()
        {
            if (s_priorPlayerUpdates == null) return;
            if (TryGetPlayerUpdatesSwitch(out var manager, out var property))
                property.SetValue(manager, s_priorPlayerUpdates.Value);
            s_priorPlayerUpdates = null;
        }

        internal static McpToolResult SteppedInputUnavailable() => ToolError.Unsupported(
            "this Input System version has no InputManager.runPlayerUpdatesInEditMode, which stepped frames "
            + "need to process injected input. Without it a stepped key/click/touch would be reported as "
            + "sent and never reach the game.",
            hint: "play_press_key / play_release_key / play_move_mouse still work while the game is running unpaused.");

        private static McpToolResult RequireSteppedInput() =>
            RequirePlay() ?? (EnsurePlayerInputUpdates() ? null : SteppedInputUnavailable());

        /// <summary>Tell the caller the game is frozen when stepping left the editor paused.</summary>
        private static string AfterSteppingNextStep() =>
            EditorApplication.isPaused
                ? "The editor is PAUSED now (frames were advanced by stepping), so the game only moves on "
                  + "via editor_step, another stepped play_* input, or editor_pause to resume."
                : null;

        private static Keyboard EnsureKeyboard() { EnsureGameViewInputCapture(); EnsurePlayerInputUpdates(); return PlayInputIsolation.KeyboardDevice(); }
        private static Mouse EnsureMouse() { EnsureGameViewInputCapture(); EnsurePlayerInputUpdates(); return PlayInputIsolation.MouseDevice(); }
        private static Gamepad EnsureGamepad() { EnsureGameViewInputCapture(); EnsurePlayerInputUpdates(); return PlayInputIsolation.GamepadDevice(); }
        private static Touchscreen EnsureTouchscreen() { EnsureGameViewInputCapture(); EnsurePlayerInputUpdates(); return PlayInputIsolation.TouchscreenDevice(); }

        // By default injected input resets when another editor window takes focus, so the first injection of a play session sends all device input to the Game view.
        // The user's value is kept in SessionState only. The setting is saved in the project, and a static would lose the original on a domain reload.
        private const string SavedBehaviorKey = "MaxymumMcp.PlayInput.SavedInputBehavior";

        private static void EnsureGameViewInputCapture()
        {
            // Already applied this play session.
            if (!string.IsNullOrEmpty(SessionState.GetString(SavedBehaviorKey, string.Empty))) return;
            var settings = InputSystem.settings;
            if (settings == null) return;

            // Saved before the change, so a crash in between costs only a redundant restore.
            SessionState.SetString(SavedBehaviorKey, ((int)settings.editorInputBehaviorInPlayMode).ToString());
            settings.editorInputBehaviorInPlayMode =
                InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
        }

        private static void RestoreInputBehavior()
        {
            RecoverOrphanedInputBehavior();
            RestorePlayerInputUpdates();
        }

        /// <summary>Restore the user's <c>editorInputBehaviorInPlayMode</c>, also after a domain reload. Safe to call when nothing was saved.</summary>
        internal static void RecoverOrphanedInputBehavior()
        {
            var raw = SessionState.GetString(SavedBehaviorKey, string.Empty);
            if (string.IsNullOrEmpty(raw)) return;

            if (int.TryParse(raw, out var saved))
            {
                var settings = InputSystem.settings;
                if (settings != null)
                    settings.editorInputBehaviorInPlayMode = (InputSettings.EditorInputBehaviorInPlayMode)saved;
            }
            // Erased after the write, so a throw keeps the value for the next attempt.
            SessionState.EraseString(SavedBehaviorKey);
        }

        // Queued only. The next player frame processes it, which gives game code a real press and release edge.
        private static void FlushKeyboard(Keyboard kb)
        {
            InputSystem.QueueStateEvent(kb, new KeyboardState(s_heldKeys.ToArray()));
        }

        private static string[] HeldKeyNames() => s_heldKeys.Select(k => k.ToString()).ToArray();

        // Keyboard

        [McpTool("Press and hold a keyboard key during Play mode. Stays down until play_release_key / play_tap_key. Key enum names: 'W','Space','LeftShift','Enter'.",
            RequiresApproval = true)]
        public static object PressKey(
            [McpDescription("Key enum name, e.g. 'W','Space','A','LeftShift'. See UnityEngine.InputSystem.Key.")] string key)
        {
            var wrong = RequirePlay();
            if (wrong != null) return wrong;
            if (!Enum.TryParse<Key>(key, true, out var k) || k == Key.None)
                return ToolError.InvalidArgument("key", key, hint: "use a UnityEngine.InputSystem.Key name, e.g. 'Space'.");

            var kb = EnsureKeyboard();
            s_heldKeys.Add(k);
            FlushKeyboard(kb);
            return new { key = k.ToString(), held = HeldKeyNames() };
        }

        [McpTool("Release a held keyboard key during Play mode. Pass '*' or omit to release all held keys.",
            RequiresApproval = true)]
        public static object ReleaseKey(
            [McpDescription("Key enum name to release. '*' or null releases all held keys.")] string key = null)
        {
            var wrong = RequirePlay();
            if (wrong != null) return wrong;

            var kb = EnsureKeyboard();
            if (string.IsNullOrEmpty(key) || key == "*")
            {
                s_heldKeys.Clear();
            }
            else
            {
                if (!Enum.TryParse<Key>(key, true, out var k) || k == Key.None)
                    return ToolError.InvalidArgument("key", key, hint: "use a UnityEngine.InputSystem.Key name, or '*' to release all.");
                s_heldKeys.Remove(k);
            }
            FlushKeyboard(kb);
            return new { released = key ?? "*", held = HeldKeyNames() };
        }

        [McpTool("Tap a key: press, hold N frames, release — one self-contained act. Advances exactly holdFrames+1 frames by stepping, so it works from a paused editor too and LEAVES THE EDITOR PAUSED (editorPaused in the result). The game sees one press edge (wasPressedThisFrame), holdFrames pressed frames, then one release edge.",
            RequiresApproval = true)]
        public static object TapKey(
            [McpDescription("Key enum name, e.g. 'Space'.")] string key,
            [McpDescription("Frames to hold before release.")] [McpRange(1, 600)] int holdFrames = 1)
        {
            var wrong = RequireSteppedInput();
            if (wrong != null) return wrong;
            if (!Enum.TryParse<Key>(key, true, out var k) || k == Key.None)
                return ToolError.InvalidArgument("key", key, hint: "use a UnityEngine.InputSystem.Key name, e.g. 'Space'.");

            var kb = EnsureKeyboard();

            // The tapped key joins the held keys for this event only.
            var pressed = new HashSet<Key>(s_heldKeys) { k };
            InputSystem.QueueStateEvent(kb, new KeyboardState(pressed.ToArray()));
            for (int i = 0; i < holdFrames; i++) EditorApplication.Step();

            InputSystem.QueueStateEvent(kb, new KeyboardState(s_heldKeys.ToArray()));
            EditorApplication.Step();

            return new { key = k.ToString(), holdFrames, held = HeldKeyNames(),
                         editorPaused = EditorApplication.isPaused, nextStep = AfterSteppingNextStep() };
        }

        // Mouse

        [McpTool("Click a mouse button at screen coords during Play mode (press+release). Coords are pixels from the Game view BOTTOM-LEFT (Unity screen-space) — flip Y from a top-left screenshot. Steps frames, so it works from a paused editor and leaves the editor PAUSED.",
            RequiresApproval = true)]
        public static object Click(
            [McpDescription("Screen X in pixels (0 = left).")] float x,
            [McpDescription("Screen Y in pixels (0 = bottom).")] float y,
            [McpDescription("'Left', 'Right', or 'Middle'. Default 'Left'.")] string button = "Left",
            [McpDescription("Frames between press and release.")] [McpRange(1, 120)] int holdFrames = 1)
        {
            var wrong = RequireSteppedInput();
            if (wrong != null) return wrong;
            if (!Enum.TryParse<MouseButton>(button, true, out var mb))
                return ToolError.InvalidArgument("button", button, allowed: new[] { "Left", "Right", "Middle" });

            var mouse = EnsureMouse();
            InjectClick(mouse, new Vector2(x, y), mb, holdFrames);
            return new { x, y, button = mb.ToString(),
                         editorPaused = EditorApplication.isPaused, nextStep = AfterSteppingNextStep() };
        }

        private static void InjectClick(Mouse mouse, Vector2 position, MouseButton button, int holdFrames)
        {
            InputSystem.QueueStateEvent(mouse, new MouseState { position = position }.WithButton(button, true));
            for (int i = 0; i < holdFrames; i++) EditorApplication.Step();

            InputSystem.QueueStateEvent(mouse, new MouseState { position = position }.WithButton(button, false));
            EditorApplication.Step();
        }

#if MAXYMUM_HAS_UGUI
        // play_click_element also needs uGUI to find the element on screen. Without uGUI only this tool is left out.
        [McpTool("Click a UI element by path during Play mode: computes its screen center, moves the pointer there, injects press+release. Result includes what the UI raycast sees topmost at that point — a blocked click is self-diagnosing. Steps frames, so it works from a paused editor and leaves the editor PAUSED.",
            RequiresApproval = true)]
        public static object ClickElement(
            [McpDescription("UI element (must be under a Canvas)")] RectTransform element,
            [McpDescription("'Left', 'Right', or 'Middle'.")] string button = "Left",
            [McpDescription("Frames between press and release.")] [McpRange(1, 120)] int holdFrames = 1)
        {
            var wrong = RequireSteppedInput();
            if (wrong != null) return wrong;
            if (!Enum.TryParse<MouseButton>(button, true, out var mb))
                return ToolError.InvalidArgument("button", button, allowed: new[] { "Left", "Right", "Middle" });

            if (!UiGeometry.TryGetScreenRect(element, out var screenRect, out var canvas, out var eventCamera, out var error))
                return ToolError.InvalidArgument(error, hint: "UI elements must live under a Canvas");

            if (!element.gameObject.activeInHierarchy)
                return ToolError.Conflict($"'{element.gameObject.name}' is inactive — clicking it would do nothing.",
                    hint: "activate it first (gameobject_set_active)");

            var screenSize = UiGeometry.ScreenSizeFor(canvas, eventCamera);
            var center = screenRect.center;
            var onScreen = center.x >= 0 && center.y >= 0 && center.x < screenSize.x && center.y < screenSize.y;
            if (!onScreen)
                return ToolError.Conflict(
                    $"'{element.gameObject.name}' center ({center.x:F0}, {center.y:F0}) is off-screen (screen {screenSize.x:F0}x{screenSize.y:F0}).",
                    hint: "scroll it into view or fix its RectTransform first (ui_get_screen_rect shows the rect)");

            // Raycast before clicking to report which element receives the click.
            var hits = UiGeometry.RaycastAt(center, out _);
            var topmost = hits.Count > 0 ? hits[0].gameObject : null;
            var blocked = topmost != null && topmost != element.gameObject
                && !topmost.transform.IsChildOf(element.transform);

            var mouse = EnsureMouse();

            // Move first, so InputSystemUIInputModule sees the pointer there before the press.
            var previous = mouse.position.ReadValue();
            InputSystem.QueueStateEvent(mouse, new MouseState { position = center, delta = center - previous });
            EditorApplication.Step();

            InjectClick(mouse, center, mb, holdFrames);

            return new
            {
                element = ToolHelpers.GameObjectToPath(element.gameObject),
                screenPoint = new { x = center.x, y = center.y },
                button = mb.ToString(),
                topmostAtPoint = topmost != null ? ToolHelpers.GameObjectToPath(topmost) : null,
                blocked,
                blockedNote = blocked
                    ? "Another element is on top at this point — the click physically happened but that element received it."
                    : null,
                eventSystemPresent = UnityEngine.EventSystems.EventSystem.current != null,
                editorPaused = EditorApplication.isPaused,
                nextStep = AfterSteppingNextStep(),
            };
        }
#endif

        // Touch

        [McpTool("Simulate a touchscreen tap at screen coords during Play mode (begin + end across frames). Coords bottom-left origin. Adds a virtual Touchscreen when none exists. Steps frames, so it works from a paused editor and leaves the editor PAUSED.",
            RequiresApproval = true)]
        public static object TouchTap(
            [McpDescription("Screen X in pixels (0 = left).")] float x,
            [McpDescription("Screen Y in pixels (0 = bottom).")] float y,
            [McpDescription("Frames between begin and end.")] [McpRange(1, 120)] int holdFrames = 1)
        {
            var wrong = RequireSteppedInput();
            if (wrong != null) return wrong;

            var touchscreen = EnsureTouchscreen();
            var position = new Vector2(x, y);

            InputSystem.QueueStateEvent(touchscreen, new TouchState
            { touchId = 1, phase = UnityEngine.InputSystem.TouchPhase.Began, position = position });
            for (int i = 0; i < holdFrames; i++) EditorApplication.Step();

            InputSystem.QueueStateEvent(touchscreen, new TouchState
            { touchId = 1, phase = UnityEngine.InputSystem.TouchPhase.Ended, position = position });
            EditorApplication.Step();

            return new { x, y, holdFrames, touchId = 1,
                         editorPaused = EditorApplication.isPaused, nextStep = AfterSteppingNextStep() };
        }

        [McpTool("Simulate a touchscreen drag during Play mode: begin at start, interpolated moves over N steps (one frame each), end at target. Coords bottom-left origin. Steps frames, so it works from a paused editor and leaves the editor PAUSED.",
            RequiresApproval = true)]
        public static object TouchDrag(
            [McpDescription("Start X.")] float startX,
            [McpDescription("Start Y.")] float startY,
            [McpDescription("End X.")] float endX,
            [McpDescription("End Y.")] float endY,
            [McpDescription("Interpolated move steps (one frame each).")] [McpRange(1, 120)] int moveSteps = 10)
        {
            var wrong = RequireSteppedInput();
            if (wrong != null) return wrong;

            var touchscreen = EnsureTouchscreen();
            var start = new Vector2(startX, startY);
            var end = new Vector2(endX, endY);

            InputSystem.QueueStateEvent(touchscreen, new TouchState
            { touchId = 1, phase = UnityEngine.InputSystem.TouchPhase.Began, position = start });
            EditorApplication.Step();

            for (int i = 1; i <= moveSteps; i++)
            {
                var position = Vector2.Lerp(start, end, (float)i / moveSteps);
                InputSystem.QueueStateEvent(touchscreen, new TouchState
                { touchId = 1, phase = UnityEngine.InputSystem.TouchPhase.Moved, position = position });
                EditorApplication.Step();
            }

            InputSystem.QueueStateEvent(touchscreen, new TouchState
            { touchId = 1, phase = UnityEngine.InputSystem.TouchPhase.Ended, position = end });
            EditorApplication.Step();

            return new { start = new { x = startX, y = startY }, end = new { x = endX, y = endY }, moveSteps, touchId = 1,
                         editorPaused = EditorApplication.isPaused, nextStep = AfterSteppingNextStep() };
        }

        [McpTool("Move the mouse pointer to screen coords during Play mode (no button). Coords are pixels from the Game view BOTTOM-LEFT.",
            RequiresApproval = true)]
        public static object MoveMouse(
            [McpDescription("Screen X in pixels (0 = left).")] float x,
            [McpDescription("Screen Y in pixels (0 = bottom).")] float y)
        {
            var wrong = RequirePlay();
            if (wrong != null) return wrong;

            var mouse = EnsureMouse();
            var target = new Vector2(x, y);
            var prev = mouse.position.ReadValue();
            // MouseState replaces the full state, so this move also releases every button.
            InputSystem.QueueStateEvent(mouse, new MouseState { position = target, delta = target - prev });
            return new { x, y };
        }

        // Gamepad

        [McpTool("Set gamepad stick axes / triggers and optionally hold a button during Play mode. Sticks -1..1, triggers 0..1. Full-state per call.",
            RequiresApproval = true)]
        public static object SetGamepad(
            [McpDescription("Left stick X (-1..1).")]  [McpRange(-1f, 1f)] float leftStickX = 0,
            [McpDescription("Left stick Y (-1..1).")]  [McpRange(-1f, 1f)] float leftStickY = 0,
            [McpDescription("Right stick X (-1..1).")] [McpRange(-1f, 1f)] float rightStickX = 0,
            [McpDescription("Right stick Y (-1..1).")] [McpRange(-1f, 1f)] float rightStickY = 0,
            [McpDescription("Left trigger 0..1.")]     [McpRange(0f, 1f)]  float leftTrigger = 0,
            [McpDescription("Right trigger 0..1.")]    [McpRange(0f, 1f)]  float rightTrigger = 0,
            [McpDescription("Optional GamepadButton to hold: 'South','North','East','West','Start','Select','LeftShoulder','RightShoulder', etc. Empty = none.")] string button = null)
        {
            var wrong = RequirePlay();
            if (wrong != null) return wrong;

            var pad = EnsureGamepad();
            var state = new GamepadState
            {
                leftStick = new Vector2(leftStickX, leftStickY),
                rightStick = new Vector2(rightStickX, rightStickY),
                leftTrigger = leftTrigger,
                rightTrigger = rightTrigger
            };

            string heldButton = null;
            if (!string.IsNullOrEmpty(button))
            {
                if (!Enum.TryParse<GamepadButton>(button, true, out var gb))
                    return ToolError.InvalidArgument("button", button,
                        hint: "use a GamepadButton name, e.g. 'South', 'North', 'LeftShoulder'.");
                state = state.WithButton(gb, true);
                heldButton = gb.ToString();
            }

            InputSystem.QueueStateEvent(pad, state);
            return new
            {
                leftStick = new { x = leftStickX, y = leftStickY },
                rightStick = new { x = rightStickX, y = rightStickY },
                leftTrigger,
                rightTrigger,
                button = heldButton
            };
        }
    }
}
