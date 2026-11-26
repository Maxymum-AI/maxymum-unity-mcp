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
    /// One real play session, where the real setting turns on and goes back. It has a fixture of
    /// its own because the test runner runs <c>[SetUp]</c> again after the domain reload that
    /// entering play mode causes, and <see cref="AgentKeepsPlayModeRunningTests"/> installs its
    /// fakes there.
    /// </summary>
    [TestFixture]
    public sealed class AgentKeepsPlayModeRunningInPlayModeTests
    {
        [UnityTest]
        [Category(TestCategories.EntersPlayMode)]
        public IEnumerator ARealPlaySessionTurnsItOnAndPutsItBack()
        {
            var before = Application.runInBackground;
            Assume.That(before, Is.False, "this project already runs in background; nothing to observe");

            if (!EditorApplication.isPlaying) yield return new EnterPlayMode();
            AgentKeepsPlayModeRunning.NoteToolCall();
            Assert.IsTrue(Application.runInBackground, "a tool call during real play mode did not turn it on");

            yield return new ExitPlayMode();
            Assert.AreEqual(before, Application.runInBackground, "the setting did not come back after play mode");
            Assert.AreEqual(before, PlayerSettings.runInBackground, "the PROJECT setting was left changed");
        }
    }
}
