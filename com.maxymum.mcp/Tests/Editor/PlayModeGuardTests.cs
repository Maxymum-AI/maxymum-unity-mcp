// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Guards two editor states a tool cannot handle. In play mode the EditorSceneManager scene calls throw an exception that recommends an API the model cannot call.
    /// EditorApplication.isCompiling reads Unity's assembly builder list without a lock, so it can throw "Collection was modified" with our frame on top.
    /// Both guards take the editor state as a parameter, since a test cannot enter play mode or provoke that race.
    /// </summary>
    [TestFixture]
    public class PlayModeGuardTests
    {
        // Play mode guard

        [Test]
        public void InEditMode_TheGuardAllowsTheToolToProceed()
        {
            Assert.IsNull(ToolError.RequireEditMode(isPlaying: false, "Creating a scene"));
        }

        [Test]
        public void InPlayMode_TheGuardReturnsAStructuredWrongModeError()
        {
            var err = ToolError.RequireEditMode(isPlaying: true, "Creating a scene");

            Assert.IsNotNull(err);
            Assert.IsTrue(err.IsError);
            var body = JObject.Parse(err.Content[0].Text);
            Assert.AreEqual("WrongMode", body["kind"]?.Value<string>(),
                "the model must be able to branch on the kind, not parse Unity's prose");
            StringAssert.Contains("edit mode", body["message"]?.Value<string>());
            StringAssert.Contains("play mode", body["message"]?.Value<string>());
        }

        [Test]
        public void TheHintNamesTheToolAndTheWayOut()
        {
            var hint = JObject.Parse(
                ToolError.RequireEditMode(true, "Creating a scene").Content[0].Text)["hint"]?.Value<string>();

            StringAssert.Contains("Creating a scene", hint, "say which operation was refused");
            StringAssert.Contains("editor_stop", hint, "and the tool that fixes it");
        }

        [Test]
        public void TheHintWarnsThatPlayModeSceneWorkIsDiscarded()
        {
            // A model that retries scene work in play mode builds state that vanishes when play stops.
            var hint = JObject.Parse(
                ToolError.RequireEditMode(true, "Saving a scene").Content[0].Text)["hint"]?.Value<string>();

            StringAssert.Contains("discarded when play", hint);
            StringAssert.Contains("asset and script writes do", hint,
                "and say what DOES persist, or the model over-corrects and refuses useful work");
        }

        [Test]
        public void EveryEditModeOnlySceneToolIsGuarded()
        {
            // Read from source, since a test cannot enter play mode.
            var src = System.IO.File.ReadAllText(SceneToolsPath());
            var guards = System.Text.RegularExpressions.Regex.Matches(src, @"RequireEditMode\(").Count;
            Assert.AreEqual(4, guards,
                "Create / Open / Save / Unload each need the guard — they all call "
                + "EditorSceneManager APIs that throw in play mode");
        }

        // Unreadable compile state guard

        [Test]
        public void AThrowingReadIsSwallowedInBothDirections()
        {
            Assert.IsTrue(SafeEditorState.SafeRead(() => throw new System.InvalidOperationException(), onThrow: true));
            Assert.IsFalse(SafeEditorState.SafeRead(() => throw new System.InvalidOperationException(), onThrow: false));
        }

        [Test]
        public void ANonThrowingReadIsPassedThroughUnchanged()
        {
            Assert.IsTrue(SafeEditorState.SafeRead(() => true, onThrow: false));
            Assert.IsFalse(SafeEditorState.SafeRead(() => false, onThrow: true));
        }

        [Test]
        public void OnlyTheUnityRaceIsSwallowed_OtherFailuresStillSurface()
        {
            // Catching everything would hide a genuine bug in a read that happens to sit here.
            Assert.Throws<System.NullReferenceException>(
                () => SafeEditorState.SafeRead(() => throw new System.NullReferenceException(), onThrow: true));
        }

        [Test]
        public void TheTwoDefaultsAreOppositeOnPurpose()
        {
            // A waiter reads an unreadable state as compiling and a report reads it as not compiling.
            // The read is passed in because the live editor may be compiling.
            bool Unreadable() => throw new System.InvalidOperationException("Collection was modified");
            Assert.IsTrue(SafeEditorState.IsCompilingOrUnknown(Unreadable), "a waiter must keep waiting on an unreadable state");
            Assert.IsFalse(SafeEditorState.IsCompilingForReport(Unreadable), "a status report must not invent a compile");
            foreach (var compiling in new[] { true, false })
            {
                Assert.AreEqual(compiling, SafeEditorState.IsCompilingOrUnknown(() => compiling), "a readable state is passed through");
                Assert.AreEqual(compiling, SafeEditorState.IsCompilingForReport(() => compiling), "a readable state is passed through");
            }

            Assert.IsTrue(SafeEditorState.SafeRead(null, onThrow: true), "a null read is a failed read");
            Assert.IsFalse(SafeEditorState.SafeRead(null, onThrow: false));
        }

        [Test]
        public void NoUnguardedCompileStateReadsRemain()
        {
            // Read from source, so a new unguarded read fails here and not in a console stack trace.
            foreach (var file in new[]
                     {
                         "Editor/Unity/ToolBatch.cs", "Editor/Tools/DebugTools.cs",
                         "Editor/Tools/EditorTools.cs", "Editor/Tools/ScriptTools.cs",
                     })
            {
                // Scan code lines only, since prose about isCompiling belongs in these files.
                foreach (var raw in System.IO.File.ReadAllLines(System.IO.Path.Combine(PackageRoot(), file)))
                {
                    var line = raw.TrimStart();
                    if (line.StartsWith("//") || line.StartsWith("*") || line.StartsWith("/*")) continue;
                    StringAssert.DoesNotContain("EditorApplication.isCompiling", line,
                        file + " must read compile state through SafeEditorState");
                }
            }
        }

        // Find the package through PackageInfo, falling back to the Packages path.
        private static string PackageRoot()
        {
            var pkg = UnityEditor.PackageManager.PackageInfo.FindForAssembly(
                typeof(ToolError).Assembly);
            if (!string.IsNullOrEmpty(pkg?.resolvedPath)
                && System.IO.Directory.Exists(System.IO.Path.Combine(pkg.resolvedPath, "Editor")))
                return pkg.resolvedPath;

            var fallback = System.IO.Path.GetFullPath("Packages/com.maxymum.mcp");
            if (System.IO.Directory.Exists(System.IO.Path.Combine(fallback, "Editor"))) return fallback;

            Assert.Fail("Could not locate the package source on disk. This guard READS source, so it asserts nothing until it can — and a skip in a suite this size is indistinguishable from a pass.");
            return null;
        }

        private static string SceneToolsPath()
            => System.IO.Path.Combine(PackageRoot(), "Editor/Tools/SceneTools.cs");
    }
}
