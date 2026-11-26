// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// The test run tools refuse to start while a loaded scene is unsaved, because the Test Runner would block on a save dialog.
    /// The check runs on a scene list, since dirtying the real scene inside a running suite hangs it.
    /// </summary>
    [TestFixture]
    public class TestRunPreconditionTests : ToolTestBase
    {
        [Test]
        public void CleanScenes_AreNoObstacle()
        {
            Assert.IsNull(TestTools.UnsavedScenesRefusal(new[]
            {
                ("Main", "Assets/Scenes/Main.unity", false),
                ("Extra", "Assets/Scenes/Extra.unity", false),
            }));
        }

        [Test]
        public void AnUnsavedScene_RefusesTheRun_AndNamesIt()
        {
            var refusal = TestTools.UnsavedScenesRefusal(new[]
            {
                ("Main", "Assets/Scenes/Main.unity", true),
                ("Extra", "Assets/Scenes/Extra.unity", false),
            });

            AssertError(refusal, "Conflict");
            StringAssert.Contains("Assets/Scenes/Main.unity", refusal.Content[0].Text);
            StringAssert.DoesNotContain("Extra.unity", refusal.Content[0].Text);
            StringAssert.Contains("scene_save", refusal.Content[0].Text);
        }

        [Test]
        public void ANeverSavedScene_IsNamedAsSuch()
        {
            var refusal = TestTools.UnsavedScenesRefusal(new[] { ("", "", true) });

            AssertError(refusal, "Conflict");
            StringAssert.Contains("Untitled", refusal.Content[0].Text);
            StringAssert.Contains("never saved", refusal.Content[0].Text);
        }
    }
}
