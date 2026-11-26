// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Maxymum.Mcp.Tools;
using NUnit.Framework;
using UnityEditor;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks that injected input comes from synthetic devices, so moving the physical mouse does not overwrite the injected position.
    /// An EditMode test must never disable the developer's devices, so this covers when isolation may engage and that every injection routes through it.
    /// The device work is checked by hand in a real play session.
    /// </summary>
    [TestFixture]
    public class PlayInputIsolationTests
    {
        private bool _saved;

        [SetUp]
        public void SetUp() => _saved = PlayInputIsolation.SuppressForTests;

        [TearDown]
        public void TearDown()
        {
            PlayInputIsolation.SuppressForTests = _saved;
            PlayInputIsolation.Restore();
        }

        // Policy

        [Test]
        public void ItNeverEngagesOutsidePlayMode()
        {
            // Real input is never suppressed in edit mode, so the suite cannot disable devices either.
            PlayInputIsolation.SuppressForTests = false;
            Assert.IsFalse(EditorApplication.isPlaying, "precondition: EditMode tests do not run in play mode");

            PlayInputIsolation.Engage();

            Assert.IsFalse(PlayInputIsolation.IsEngaged);
        }

        [Test]
        public void SuppressForTestsBlocksIt()
        {
            PlayInputIsolation.SuppressForTests = true;
            PlayInputIsolation.Engage();
            Assert.IsFalse(PlayInputIsolation.IsEngaged);
        }

        [Test]
        public void RestoreIsSafeWhenNothingWasEngaged()
        {
            // Restore runs on every reload, quit and play mode exit, engaged or not. A throw there could stop a later handler.
            Assert.DoesNotThrow(() => PlayInputIsolation.Restore());
            Assert.DoesNotThrow(() => PlayInputIsolation.Restore());
            Assert.IsFalse(PlayInputIsolation.IsEngaged);
        }

        // Structure

        [Test]
        public void EveryInjectionRoutesThroughTheIsolationSeam()
        {
            // A tool that reads Mouse.current directly bypasses isolation.
            var source = ReadPlayInputToolsSource();

            var offenders = source
                .Split('\n')
                .Select((line, i) => (line: line.Trim(), n: i + 1))
                .Where(x => !x.line.StartsWith("//") && !x.line.StartsWith("///") && !x.line.StartsWith("*"))
                .Where(x => Regex.IsMatch(x.line, @"\b(Mouse|Keyboard|Gamepad|Touchscreen)\.current\b"))
                .Select(x => "line " + x.n + ": " + x.line)
                .ToList();

            CollectionAssert.IsEmpty(offenders,
                "these reach for a real device directly instead of going through PlayInputIsolation, " +
                "so the user's own mouse would fight them: " + string.Join(" | ", offenders));
        }

        [Test]
        public void TheGuardAboveActuallyReadSomething()
        {
            // The check above passes on an empty string, so this proves the source was read.
            var source = ReadPlayInputToolsSource();

            StringAssert.Contains("EnsureMouse", source);
            StringAssert.Contains("QueueStateEvent", source);
            Assert.Greater(source.Length, 5000, "a read this short means the scan is broken");
        }

        /// <summary>Read every PlayInputTools partial, so moving members between files cannot empty the guard.</summary>
        private static string ReadPlayInputToolsSource()
        {
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(
                typeof(PlayInputIsolation).Assembly);
            var root = package?.resolvedPath ?? Path.GetFullPath("Packages/com.maxymum.mcp");
            var dir = Path.Combine(root, "Editor", "Tools", "Input");

            Assert.IsTrue(Directory.Exists(dir),
                "cannot locate the Input tools source, so this guard asserts nothing: " + dir);

            var parts = Directory.GetFiles(dir, "PlayInputTools*.cs");
            Assert.IsNotEmpty(parts, "no source file for PlayInputTools — a guard reading nothing must fail");

            return string.Join("\n", parts.Select(File.ReadAllText));
        }
    }
}
