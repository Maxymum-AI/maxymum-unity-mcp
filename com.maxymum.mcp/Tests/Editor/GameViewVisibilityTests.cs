// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Tools;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks the Game view capture brings the view forward first, since Unity renders only the selected tab of a dock area.
    /// It must also wait for the end of a frame, which <see cref="GameViewCaptureTests"/> covers.
    /// </summary>
    [TestFixture]
    public class GameViewVisibilityTests
    {
        [Test]
        public void ANullWindowIsNeitherVisibleNorMakeable()
        {
            Assert.IsFalse(ScreenshotHelpers.IsVisibleTab(null));
            Assert.IsFalse(ScreenshotHelpers.TryMakeGameViewVisible(null),
                "no window means no capture — never report success for one");
        }

        [Test]
        public void AnUndockedWindowIsTreatedAsVisible()
        {
            // Reflection cannot read a window with no dock parent. A stale frame beats refusing to capture.
            var w = ScriptableObject.CreateInstance<EditorWindow>();
            try
            {
                Assert.IsTrue(ScreenshotHelpers.IsVisibleTab(w));
            }
            finally
            {
                Object.DestroyImmediate(w);
            }
        }

        [Test]
        public void FocusingTheGameViewMakesItTheVisibleTab()
        {
            // Restores the focused tab so the test leaves the user's layout alone.
            if (!ScreenshotHelpers.TryFindGameView(out var gameView))
                Assert.Ignore("No Game view open in this editor layout.");

            var previouslyFocused = EditorWindow.focusedWindow;
            try
            {
                Assert.IsTrue(ScreenshotHelpers.TryMakeGameViewVisible(gameView),
                    "after Focus() the Game view must be its dock area's selected tab");
                Assert.IsTrue(ScreenshotHelpers.IsVisibleTab(gameView));

                // An already visible view returns true without refocusing, so a filmstrip does not steal focus every frame.
                Assert.IsTrue(ScreenshotHelpers.TryMakeGameViewVisible(gameView));
            }
            finally
            {
                if (previouslyFocused != null) previouslyFocused.Focus();
            }
        }
    }
}
