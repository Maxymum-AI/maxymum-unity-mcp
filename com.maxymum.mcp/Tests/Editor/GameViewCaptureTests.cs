// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections;
using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// The Game-view capture must show what the game rendered.
    /// <c>ScreenCapture.CaptureScreenshotAsTexture</c> from an editor tick returns a blank texture or
    /// fails, so the capture uses the deferred <c>ScreenCapture.CaptureScreenshot(file)</c>. While
    /// paused it completes only on an unpaused frame, so a paused editor runs until the frame lands
    /// and is then paused again.
    /// </summary>
    [TestFixture]
    [Category(TestCategories.EntersPlayMode)]
    public class GameViewCaptureTests
    {
        private bool _runInBackground;
        private GameObject _camera;

        [UnitySetUp]
        public IEnumerator EnterPlayModeWithAMagentaCamera()
        {
            if (!ScreenshotHelpers.TryFindGameView(out _)) Assert.Ignore("No Game view is open (batch mode): nothing to capture.");
            if (!EditorApplication.isPlaying) yield return new EnterPlayMode();
            EditorApplication.isPaused = false;
            // An unfocused editor runs no play mode frames without this. Unity resets the value when play ends.
            _runInBackground = Application.runInBackground;
            Application.runInBackground = true;
            _camera = new GameObject("GameViewCaptureTests camera");
            var cam = _camera.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.magenta;
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator LeavePlayMode()
        {
            if (_camera != null) Object.Destroy(_camera);
            if (EditorApplication.isPlaying)
            {
                Application.runInBackground = _runInBackground;
                EditorApplication.isPaused = false;
                yield return new ExitPlayMode();
            }
        }

        private static float MagentaShare(Texture2D tex)
        {
            int magenta = 0, total = 0;
            for (var y = 0; y < tex.height; y += 8)
                for (var x = 0; x < tex.width; x += 8)
                {
                    total++;
                    var c = tex.GetPixel(x, y);
                    if (c.r > 0.9f && c.g < 0.1f && c.b > 0.9f) magenta++;
                }
            return total == 0 ? 0 : (float)magenta / total;
        }

        private static IEnumerator Capture(System.Action<ScreenshotHelpers.GameViewCapture> done)
        {
            var task = ScreenshotHelpers.CaptureGameViewAsync();
            for (var i = 0; i < 600 && !task.IsCompleted; i++) yield return null;
            Assert.IsTrue(task.IsCompleted, "the capture never finished");
            done(task.Result);
        }

        [UnityTest]
        public IEnumerator ARunningGame_IsCapturedAsItRendered()
        {
            var capture = default(ScreenshotHelpers.GameViewCapture);
            yield return Capture(c => capture = c);
            var tex = capture.Texture;
            Assert.IsNotNull(tex, "no capture: " + capture.Failure);
            try
            {
                Assert.Greater(MagentaShare(tex), 0.9f, $"the {tex.width}x{tex.height} capture is not the frame the game rendered");
                Assert.AreEqual(0, capture.FramesAdvanced, "a running game was said to have been advanced");
            }
            finally { Object.DestroyImmediate(tex); }
        }

        [UnityTest]
        public IEnumerator APausedGame_IsCapturedAndStaysPaused()
        {
            EditorApplication.isPaused = true;
            yield return null;
            var capture = default(ScreenshotHelpers.GameViewCapture);
            yield return Capture(c => capture = c);
            var tex = capture.Texture;
            Assert.IsNotNull(tex, "no capture: " + capture.Failure);
            try
            {
                Assert.Greater(MagentaShare(tex), 0.9f, $"the {tex.width}x{tex.height} capture is not the frame the game rendered");
                Assert.IsTrue(EditorApplication.isPaused, "the capture left the game running");
                Assert.Greater(capture.FramesAdvanced, 0, "the frames the game ran for the capture were not reported");
            }
            finally { Object.DestroyImmediate(tex); }
        }
    }
}
