// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using Maxymum.Mcp.Tools;
using NUnit.Framework;
using UnityEditor;
using UnityEngine.InputSystem;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Guards the restore of <c>editorInputBehaviorInPlayMode</c>, which the first injection of a play session overwrites.
    /// A reload during play clears every static and the setting is persisted, so the saved value lives in SessionState and the reload and quit hooks restore it too.
    /// EditMode has no Input System devices, so this tests the recovery policy and that the hooks exist.
    /// </summary>
    [TestFixture]
    public class PlayInputBehaviorRestoreTests
    {
        private const string SavedBehaviorKey = "MaxymumMcp.PlayInput.SavedInputBehavior";

        private string _prior;

        [SetUp]
        public void Setup() => _prior = SessionState.GetString(SavedBehaviorKey, string.Empty);

        [TearDown]
        public void Teardown()
        {
            if (string.IsNullOrEmpty(_prior)) SessionState.EraseString(SavedBehaviorKey);
            else SessionState.SetString(SavedBehaviorKey, _prior);
        }

        [Test]
        public void Recover_IsSafeWhenNothingWasSaved()
        {
            // Every hook calls this, so it must not throw when nothing was saved.
            SessionState.EraseString(SavedBehaviorKey);
            Assert.DoesNotThrow(() => PlayInputTools.RecoverOrphanedInputBehavior());
        }

        [Test]
        public void Recover_RestoresTheRecordedValueAndClearsTheKey()
        {
            var settings = InputSystem.settings;
            if (settings == null) Assert.Ignore("No Input System settings in this project.");

            // Record the current value, so the restore runs for real but changes nothing.
            var current = settings.editorInputBehaviorInPlayMode;
            SessionState.SetString(SavedBehaviorKey, ((int)current).ToString());

            PlayInputTools.RecoverOrphanedInputBehavior();

            Assert.AreEqual(current, settings.editorInputBehaviorInPlayMode,
                "recovery must put back the value it recorded");
            Assert.IsEmpty(SessionState.GetString(SavedBehaviorKey, string.Empty),
                "the key must be erased, or the next recovery re-applies a stale value");
        }

        [Test]
        public void RestoreIsHookedToReloadAndQuit_notOnlyToExitingPlayMode()
        {
            // The hooks fire only when a reload or quit interrupts play, so a test can only read the source.
            var path = FindSource();
            Assert.IsNotNull(path, "PlayInputTools.cs not locatable. This guard READS source, so it asserts nothing until it can.");

            var text = File.ReadAllText(path);
            StringAssert.Contains("AssemblyReloadEvents.beforeAssemblyReload += RestoreInputBehavior", text,
                "a recompile during play mode must restore the user's setting, or it is lost for good");
            StringAssert.Contains("EditorApplication.quitting += RestoreInputBehavior", text,
                "quitting from play mode must restore it too");
        }

        [Test]
        public void TheSavedValueIsNotAlsoHeldInAStatic()
        {
            // SessionState is the single record, since a static copy can diverge from it across a reload.
            var path = FindSource();
            Assert.IsNotNull(path, "PlayInputTools.cs not locatable.");

            StringAssert.DoesNotContain("s_savedInputBehavior", File.ReadAllText(path),
                "the saved behaviour lives in SessionState only; a static mirror can diverge from it across a reload");
        }

        private static string FindSource()
        {
            var pkg = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(PlayInputTools).Assembly);
            var roots = new[] { pkg?.resolvedPath, Path.GetFullPath("Packages/com.maxymum.mcp") };

            foreach (var root in roots)
            {
                if (string.IsNullOrEmpty(root)) continue;
                var candidate = Path.Combine(root, "Editor", "Tools", "Input", "PlayInputTools.cs");
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }
    }
}
