// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// A domain reload destroys every managed handle but none of the things those handles refer
    /// to. State that outlives the code that owned it is the defect this guards. A class that
    /// keeps a process or a borrowed user setting in static state hooks
    /// <c>beforeAssemblyReload</c> and <c>quitting</c>, as <c>PlayInputIsolation</c> does.
    /// <para/>
    /// The owners are derived, not listed, so a file nobody has written yet is covered too.
    /// </summary>
    [TestFixture]
    public class ReloadOrphanGuardTests
    {
        // A Process kept in static state, the shape the sweep below looks for.
        const string HolderPattern = @"static\s+(readonly\s+)?(System\.Diagnostics\.)?Process\s+\w";

        [Test]
        public void EveryTypeHoldingAnOsProcessInAStaticCleansUpOnReload()
        {
            var root = FindEditorRoot();
            Assert.IsNotNull(root, "package sources not locatable. This guard READS source, so it asserts nothing until it can -- and a skip in a suite this size is indistinguishable from a pass.");

            var holders = new List<string>();
            var unguarded = new List<string>();
            var scanned = 0;

            foreach (var file in Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                scanned++;
                var text = File.ReadAllText(file);
                // A static Process outlives the call that started it. A local one in a using block is not matched.
                if (!Regex.IsMatch(text, HolderPattern)) continue;

                var name = Path.GetFileName(file);
                holders.Add(name);

                var killsOnReload = text.Contains("beforeAssemblyReload");
                var killsOnQuit = text.Contains("EditorApplication.quitting");
                if (!killsOnReload || !killsOnQuit)
                    unguarded.Add($"{name} (reload:{killsOnReload} quit:{killsOnQuit})");
            }

            // A broken walk or regex also gives an empty set, so check both before trusting it.
            Assert.Greater(scanned, 100, "scanned almost no .cs files -- the walk is broken, not the package clean");

            // No type holds a static Process today, so only this proves the pattern still matches.
            Assert.IsTrue(Regex.IsMatch("private static Process s_child;", HolderPattern)
                          && Regex.IsMatch("static readonly System.Diagnostics.Process s_login = null;", HolderPattern),
                "the detection does not match a Process held in a static, so an empty result means nothing");

            CollectionAssert.IsEmpty(unguarded,
                "a Process in a static survives the reload that destroys the handle to it, so the child is orphaned with nothing tracking it. " +
                "Subscribe AssemblyReloadEvents.beforeAssemblyReload AND EditorApplication.quitting to a kill: " +
                string.Join(" | ", unguarded));
        }

        [Test]
        public void ProfilerRecordingRestoresWhatItFound_ratherThanForcingOff()
        {
            // Forcing the three borrowed Profiler values off would end a recording the user started.
            var root = FindEditorRoot();
            Assert.IsNotNull(root, "package sources not locatable.");

            var path = Path.Combine(root, "Tools", "ProfilerTools.cs");
            Assert.IsTrue(File.Exists(path), "ProfilerTools.cs not found at " + path);
            var text = File.ReadAllText(path);

            StringAssert.Contains("Profiler.logFile = priorLogFile", text,
                "the caller's log destination must be handed back, not blanked");
            StringAssert.Contains("Profiler.enableBinaryLog = priorBinaryLog", text);
            StringAssert.Contains("Profiler.enabled = priorEnabled", text,
                "a user who was already recording must still be recording afterwards");
        }

        private static string FindEditorRoot()
        {
            var pkg = UnityEditor.PackageManager.PackageInfo.FindForAssembly(
                typeof(Maxymum.Mcp.Tools.EvalTools).Assembly);
            var roots = new[] { pkg?.resolvedPath, Path.GetFullPath("Packages/com.maxymum.mcp") };

            foreach (var root in roots)
            {
                if (string.IsNullOrEmpty(root)) continue;
                var dir = Path.Combine(root, "Editor");
                if (Directory.Exists(dir)) return dir;
            }
            return null;
        }
    }
}
