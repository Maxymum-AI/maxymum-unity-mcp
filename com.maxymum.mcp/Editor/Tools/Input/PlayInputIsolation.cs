// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Core;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine.InputSystem;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Holds the real input devices off the Input System while play mode input is injected.
    /// Injection uses synthetic devices, so a user touching the mouse cannot overwrite injected input.
    /// A disabled device only stops feeding the Input System, so the editor stays usable.
    /// Disabled ids go to SessionState before disabling and are recovered on every domain load,
    /// so a crash or reload cannot leave a device disabled.</summary>
    [AutoStaticsCleanup]
    internal static partial class PlayInputIsolation
    {
        /// <summary>SessionState key for the ids of the real devices this class disabled.</summary>
        private const string DisabledKey = "MaxymumMcp.PlayInput.DisabledDeviceIds";

        private const string SyntheticPrefix = "McpSynthetic";

        private static Mouse s_mouse;
        private static Keyboard s_keyboard;
        private static Gamepad s_gamepad;
        private static Touchscreen s_touchscreen;

        internal static bool IsEngaged { get; private set; }

        /// <summary>Skips device work in EditMode tests, which have no running Input System or real devices.</summary>
        internal static bool SuppressForTests;

        [InitializeOnLoadMethod]
        private static void Install()
        {
            // Recover first. Nothing else enables devices that a dead domain disabled.
            RecoverOrphanedDisables();

            AssemblyReloadEvents.beforeAssemblyReload += Restore;
            EditorApplication.quitting += Restore;
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingPlayMode) Restore();
            };
        }

        /// <summary>Hold off the real devices on the first injection of a play session. Does nothing outside play mode.</summary>
        internal static void Engage()
        {
            if (IsEngaged || SuppressForTests || !EditorApplication.isPlaying) return;

            var realIds = InputSystem.devices
                .Where(d => d.enabled && !IsOurs(d))
                .Where(d => d is Mouse || d is Keyboard || d is Gamepad || d is Touchscreen)
                .Select(d => d.deviceId)
                .ToList();

            // Saved before the first disable, so a crash in between costs only a harmless enable.
            if (realIds.Count > 0)
                SessionState.SetString(DisabledKey, string.Join(",", realIds));

            foreach (var id in realIds)
            {
                var device = InputSystem.GetDeviceById(id);
                if (device != null) InputSystem.DisableDevice(device);
            }

            IsEngaged = true;
            McpLogger.Log(
                $"[Maxymum MCP] Play input isolation ON: {realIds.Count} real device(s) held off the Input " +
                "System so simulated input is deterministic. Your editor is unaffected, and they " +
                "are re-enabled when play mode exits.");
        }

        internal static void Restore()
        {
            RecoverOrphanedDisables();

            RemoveIfPresent(ref s_mouse);
            RemoveIfPresent(ref s_keyboard);
            RemoveIfPresent(ref s_gamepad);
            RemoveIfPresent(ref s_touchscreen);

            if (IsEngaged) McpLogger.Log("[Maxymum MCP] Play input isolation OFF: real devices re-enabled.");
            IsEngaged = false;
        }

        /// <summary>Enable again every device a previous Engage disabled, also after a domain reload. The key is cleared after the loop, so a throw keeps the ids for the next attempt.</summary>
        private static void RecoverOrphanedDisables()
        {
            var raw = SessionState.GetString(DisabledKey, string.Empty);
            if (string.IsNullOrEmpty(raw)) return;

            foreach (var part in raw.Split(','))
            {
                if (!int.TryParse(part, out var id)) continue;
                var device = InputSystem.GetDeviceById(id);
                // A device unplugged across the reload is null and needs nothing.
                if (device != null && !device.enabled) InputSystem.EnableDevice(device);
            }

            SessionState.EraseString(DisabledKey);
        }

        private static bool IsOurs(InputDevice device) =>
            device != null && device.name != null && device.name.StartsWith(SyntheticPrefix);

        private static void RemoveIfPresent<T>(ref T device) where T : InputDevice
        {
            if (device == null) return;
            var d = device;
            device = null;
            if (d.added) InputSystem.RemoveDevice(d);
        }

        // Devices every play tool injects into

        internal static Mouse MouseDevice()
        {
            Engage();
            if (!IsEngaged) return Mouse.current ?? InputSystem.AddDevice<Mouse>();
            return s_mouse ??= AddSynthetic<Mouse>("Mouse");
        }

        internal static Keyboard KeyboardDevice()
        {
            Engage();
            if (!IsEngaged) return Keyboard.current ?? InputSystem.AddDevice<Keyboard>();
            return s_keyboard ??= AddSynthetic<Keyboard>("Keyboard");
        }

        internal static Gamepad GamepadDevice()
        {
            Engage();
            if (!IsEngaged) return Gamepad.current ?? InputSystem.AddDevice<Gamepad>();
            return s_gamepad ??= AddSynthetic<Gamepad>("Gamepad");
        }

        internal static Touchscreen TouchscreenDevice()
        {
            Engage();
            if (!IsEngaged) return Touchscreen.current ?? InputSystem.AddDevice<Touchscreen>();
            return s_touchscreen ??= AddSynthetic<Touchscreen>("Touchscreen");
        }

        /// <summary>Add a synthetic device whose layout extends the standard one and runs in the background.
        /// While the editor is unfocused the Input System disables every device that cannot run in the
        /// background, which wipes injected input. The layout flag keeps only these devices running and
        /// changes no project setting.</summary>
        internal static T AddSynthetic<T>(string kind) where T : InputDevice
        {
            var layout = SyntheticPrefix + kind + "Layout";
            InputSystem.RegisterLayout(
                "{ \"name\": \"" + layout + "\", \"extend\": \"" + kind + "\", \"runInBackground\": \"enabled\" }");
            return (T)InputSystem.AddDevice(layout, SyntheticPrefix + kind);
        }
    }
}
