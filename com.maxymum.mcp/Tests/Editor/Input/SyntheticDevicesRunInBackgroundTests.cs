// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Maxymum.Mcp.Tools;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// With the game running in the background (<c>AgentKeepsPlayModeRunning</c>), the Input System
    /// disables every device that cannot run in the background when the application loses focus. A
    /// plain virtual device cannot, so its injected input would vanish. The focus loss is made deterministic here through the Input System's own handler.
    /// </summary>
    [TestFixture]
    [Category(TestCategories.EntersPlayMode)]
    public class SyntheticDevicesRunInBackgroundTests
    {
        /// <summary>Read the flag that focus loss sets. <c>device.enabled</c> reads true for such a device during an editor update, where this test runs.</summary>
        private static bool DisabledWhileInBackground(InputDevice device) =>
            (bool)typeof(InputDevice).GetProperty("disabledWhileInBackground", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(device);

        [UnityTest]
        public IEnumerator ASyntheticDeviceSurvivesTheInputSystemLosingFocus()
        {
            if (!EditorApplication.isPlaying) yield return new EnterPlayMode();

            var runInBackground = Application.runInBackground;
            var settings = InputSystem.settings;
            var behavior = settings.editorInputBehaviorInPlayMode;
            var changeFocus = FindFocusHandler();

            var devices = new List<InputDevice>();
            try
            {
                Application.runInBackground = true;   // as in a play session an agent drives
                settings.editorInputBehaviorInPlayMode =  // what the Play_* tools set on first injection
                    InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;

                var plain = InputSystem.AddDevice<Gamepad>("__background_test_plain");
                devices.Add(plain);
                var synthetic = PlayInputIsolation.AddSynthetic<Gamepad>("Gamepad");
                devices.Add(synthetic);

                changeFocus(false, devices);

                Assert.IsTrue(DisabledWhileInBackground(plain),
                    "a plain virtual gamepad survived the focus loss, so this test no longer reproduces the "
                    + "mechanism and its other assertion proves nothing");
                Assert.IsFalse(DisabledWhileInBackground(synthetic),
                    "the synthetic gamepad was disabled when the editor lost focus — injected input is wiped "
                    + "while an agent drives from a terminal");
            }
            finally
            {
                changeFocus(true, devices);
                foreach (var device in devices) InputSystem.RemoveDevice(device);
                settings.editorInputBehaviorInPlayMode = behavior;
                Application.runInBackground = runInBackground;
            }

            yield return new ExitPlayMode();
        }

        /// <summary>
        /// Tells the Input System that the application lost or regained focus. From Unity 6000.5 on,
        /// focus arrives as an event whose handler hands each device to a method of its own, so there
        /// the given devices go to that method. Older versions take focus through one handler.
        /// </summary>
        private static Action<bool, IReadOnlyList<InputDevice>> FindFocusHandler()
        {
            const BindingFlags nonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;
            var manager = typeof(InputSystem).GetField("s_Manager", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null);
            var managerType = manager?.GetType();

            var focusChanged = managerType?.GetMethod("OnFocusChanged", nonPublicInstance);
            if (focusChanged != null)
                return (hasFocus, _) => focusChanged.Invoke(manager, new object[] { hasFocus });

            var focusGained = managerType?.GetMethod("UpdateDeviceStateOnFocusGained", nonPublicInstance);
            var focusLost = managerType?.GetMethod("UpdateDeviceStateOnFocusLost", nonPublicInstance);
            Assert.IsTrue(focusGained != null && focusLost != null,
                "the Input System's focus handler moved — this test can no longer simulate a focus loss");

            // The event handler passes true here for a game that runs in the background, as this one does.
            return (hasFocus, devices) =>
            {
                var deviceHandler = hasFocus ? focusGained : focusLost;
                foreach (var device in devices) deviceHandler.Invoke(manager, new object[] { device, true });
            };
        }
    }
}
