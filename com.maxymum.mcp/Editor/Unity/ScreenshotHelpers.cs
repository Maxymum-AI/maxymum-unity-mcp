// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Captures the Game view and camera renders as PNG images.</summary>
    internal static class ScreenshotHelpers
    {
        /// <summary>Find an open Game view without creating or focusing one.</summary>
        public static bool TryFindGameView(out UnityEditor.EditorWindow gameView)
        {
            gameView = null;
            var type = typeof(UnityEditor.Editor).Assembly.GetType("UnityEditor.GameView");
            if (type == null) return false;

            var windows = Resources.FindObjectsOfTypeAll(type);
            if (windows == null || windows.Length == 0) return false;
            gameView = windows[0] as UnityEditor.EditorWindow;
            return gameView != null;
        }

        /// <summary>Bring the Game view to the front of its dock area and report whether it is the visible tab. Unity renders nothing into a hidden tab, and an unfocused Game view drops injected Play_* input.</summary>
        public static bool TryMakeGameViewVisible(UnityEditor.EditorWindow gameView)
        {
            if (gameView == null) return false;
            if (IsVisibleTab(gameView)) return true;

            // Focus() also selects the window's tab in its dock area.
            gameView.Focus();
            gameView.Repaint();
            return IsVisibleTab(gameView);
        }

        /// <summary>Check whether the window is the selected tab of its dock area. Reads the internal m_Parent.actualView because hasFocus and docked cannot tell. A failed reflection counts as visible.</summary>
        internal static bool IsVisibleTab(UnityEditor.EditorWindow window)
        {
            if (window == null) return false;
            try
            {
                var parentField = typeof(UnityEditor.EditorWindow).GetField(
                    "m_Parent", System.Reflection.BindingFlags.Instance
                              | System.Reflection.BindingFlags.NonPublic);
                var parent = parentField?.GetValue(window);
                if (parent == null) return true; // Not docked, so assume it is on screen.

                var actualViewProp = parent.GetType().GetProperty(
                    "actualView", System.Reflection.BindingFlags.Instance
                                | System.Reflection.BindingFlags.NonPublic
                                | System.Reflection.BindingFlags.Public);
                var actualView = actualViewProp?.GetValue(parent);
                if (actualView == null) return true;

                return ReferenceEquals(actualView, window);
            }
            catch
            {
                return true;
            }
        }

        /// <summary>Result of one Game view capture.</summary>
        internal readonly struct GameViewCapture
        {
            /// <summary>The captured frame. The caller owns it and destroys it with Object.DestroyImmediate.</summary>
            public readonly Texture2D Texture;
            /// <summary>Why the capture failed, as a sentence for the model.</summary>
            public readonly string Failure;
            /// <summary>Frames a paused editor ran to get the capture. Zero when it was not paused.</summary>
            public readonly int FramesAdvanced;

            public GameViewCapture(Texture2D texture, string failure, int framesAdvanced)
            {
                Texture = texture;
                Failure = failure;
                FramesAdvanced = framesAdvanced;
            }

            public static GameViewCapture Failed(string why) => new GameViewCapture(null, why, 0);
        }

        /// <summary>How long a capture may wait for Unity to write its frame.</summary>
        internal const int CaptureTimeoutMs = 5000;

        /// <summary>Capture the rendered Game view frame in play mode, overlay UI included. Uses the deferred ScreenCapture.CaptureScreenshot, because CaptureScreenshotAsTexture reads a blank target from editor code. The capture completes only on an unpaused frame, so a paused editor runs until it lands.</summary>
        public static async Task<GameViewCapture> CaptureGameViewAsync()
        {
            if (!Application.isPlaying) return GameViewCapture.Failed("Edit mode: the game renders no frame to capture.");
            if (!TryFindGameView(out var gameView)) return GameViewCapture.Failed("No Game view is open.");

            // Give a newly shown Game view one tick to draw.
            if (TryMakeGameViewVisible(gameView))
                await NextEditorUpdateAsync();

            var folder = McpPaths.Temp("Captures", "pending");
            DeleteLeftoverCaptures(folder);
            var file = System.IO.Path.Combine(folder, System.Guid.NewGuid().ToString("N") + ".png");
            McpPaths.EnsureDirFor(file);

            var paused = UnityEditor.EditorApplication.isPaused;
            var startFrame = Time.frameCount;
            var started = System.DateTime.UtcNow;
            ScreenCapture.CaptureScreenshot(file);
            if (paused) UnityEditor.EditorApplication.isPaused = false;
            byte[] png = null;
            int framesAdvanced;
            try
            {
                while ((png = ReadWrittenPng(file)) == null)
                {
                    if (!Application.isPlaying)
                        return GameViewCapture.Failed("Play mode ended before Unity captured a frame.");
                    if ((System.DateTime.UtcNow - started).TotalMilliseconds > CaptureTimeoutMs)
                        return GameViewCapture.Failed(Time.frameCount == startFrame
                            ? $"The game ran no frame in {CaptureTimeoutMs / 1000}s, so Unity had none to capture (an unfocused editor runs none unless Run In Background is on)."
                            : $"Unity did not write the capture within {CaptureTimeoutMs / 1000}s ({Time.frameCount - startFrame} frame(s) ran).");
                    gameView.Repaint();
                    await NextEditorUpdateAsync();
                }
                framesAdvanced = paused ? Time.frameCount - startFrame : 0;
            }
            finally
            {
                if (paused && Application.isPlaying) UnityEditor.EditorApplication.isPaused = true;
            }
            TryDelete(file);

            var tex = new Texture2D(2, 2);
            if (!tex.LoadImage(png))
            {
                Object.DestroyImmediate(tex);
                return GameViewCapture.Failed("Unity wrote a capture that is not a readable PNG.");
            }
            return new GameViewCapture(tex, null, framesAdvanced);
        }

        /// <summary>Read the capture once Unity has written all of it, which a closing IEND chunk shows.</summary>
        internal static byte[] ReadWrittenPng(string file)
        {
            try
            {
                if (!System.IO.File.Exists(file)) return null;
                var bytes = System.IO.File.ReadAllBytes(file);
                var n = bytes.Length;
                return n >= 12 && bytes[n - 8] == 'I' && bytes[n - 7] == 'E' && bytes[n - 6] == 'N' && bytes[n - 5] == 'D' ? bytes : null;
            }
            catch (System.IO.IOException) { return null; }
        }

        /// <summary>Delete stale captures. Unity still writes a timed out capture on a later frame.</summary>
        private static void DeleteLeftoverCaptures(string folder)
        {
            if (!System.IO.Directory.Exists(folder)) return;
            foreach (var old in System.IO.Directory.GetFiles(folder, "*.png"))
                if ((System.DateTime.UtcNow - System.IO.File.GetLastWriteTimeUtc(old)).TotalMinutes >= 1) TryDelete(old);
        }

        private static void TryDelete(string file)
        {
            try { System.IO.File.Delete(file); }
            catch (System.IO.IOException) { /* a leftover in Temp/ is inert, and the next capture retries */ }
            catch (System.UnauthorizedAccessException) { }
        }


        /// <summary>Wait for the next EditorApplication.update tick.</summary>
        public static Task NextEditorUpdateAsync()
        {
            var tcs = new TaskCompletionSource<bool>();
            void Tick()
            {
                UnityEditor.EditorApplication.update -= Tick;
                tcs.TrySetResult(true);
            }
            UnityEditor.EditorApplication.update += Tick;
            return tcs.Task;
        }

        public static byte[] CaptureCamera(Camera camera, int width, int height)
        {
            var tex = CaptureCameraTexture(camera, width, height);
            try
            {
                return tex.EncodeToPNG();
            }
            finally
            {
                Object.DestroyImmediate(tex);
            }
        }

        /// <summary>Render the camera into a new Texture2D that the caller destroys.</summary>
        public static Texture2D CaptureCameraTexture(Camera camera, int width, int height)
        {
            RenderTexture rt = null;
            Texture2D tex = null;
            var prevRT = camera.targetTexture;
            var prevActive = RenderTexture.active;
            var ok = false;

            try
            {
                rt = new RenderTexture(width, height, 24);
                camera.targetTexture = rt;
                camera.Render();
                camera.targetTexture = prevRT;
                prevRT = null;

                RenderTexture.active = rt;
                tex = new Texture2D(width, height, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                tex.Apply();
                RenderTexture.active = prevActive;
                prevActive = null;

                ok = true;
                return tex;
            }
            finally
            {
                if (prevRT != null) camera.targetTexture = prevRT;
                if (prevActive != null) RenderTexture.active = prevActive;
                if (rt != null) Object.DestroyImmediate(rt);
                if (!ok && tex != null) Object.DestroyImmediate(tex);
            }
        }
    }
}
