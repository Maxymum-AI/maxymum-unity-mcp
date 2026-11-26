// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks only ChildProcess, or a file listed here with where it disposes its process, reads output with BeginOutputReadLine or BeginErrorReadLine.
    /// Disposing such a process on a thread a reload aborted, while those readers wait, hangs the reload for good.
    /// The hang shows only when a reload aborts the disposal, so the sweep finds every reader. A listed file that stops using them fails too.
    /// </summary>
    [TestFixture]
    [NoAutoStaticsCleanup]
    public class ChildProcessReloadSafetyTests
    {
        static readonly Regex AsyncLineReader = new Regex(@"\.Begin(Output|Error)ReadLine\s*\(", RegexOptions.Compiled);

        static readonly Dictionary<string, string> Known = new Dictionary<string, string>
        {
            ["Editor/Unity/ChildProcess.cs"] =
                "Run disposes a process only once both readers have seen the end of their streams, and kills the "
                + "tree and waits for the call before a reload.",
        };

        static string PackageRoot()
        {
            var pkg = UnityEditor.PackageManager.PackageInfo.FindForAssembly(
                typeof(Maxymum.Mcp.Editor.ToolError).Assembly);
            if (!string.IsNullOrEmpty(pkg?.resolvedPath) && Directory.Exists(Path.Combine(pkg.resolvedPath, "Editor")))
                return pkg.resolvedPath;
            var fallback = Path.GetFullPath("Packages/com.maxymum.mcp");
            if (Directory.Exists(Path.Combine(fallback, "Editor"))) return fallback;
            Assert.Fail("Could not locate the package source on disk — this guard would pass vacuously.");
            return null;
        }

        /// <summary>Find the code lines under <c>Editor/</c> that match <paramref name="pattern"/>, by file.</summary>
        static SortedDictionary<string, List<int>> Find(Regex pattern, out int scanned)
        {
            var root = PackageRoot();
            var found = new SortedDictionary<string, List<int>>();
            scanned = 0;

            foreach (var file in TestSourceCache.Files(Path.Combine(root, "Editor"), "*.cs"))
            {
                scanned++;
                var rel = file.Substring(root.Length).TrimStart('/', '\\').Replace('\\', '/');
                var lines = TestSourceCache.Text(file).Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    var trimmed = lines[i].TrimStart();
                    // Comments about the hazard may stay, so only code counts.
                    if (trimmed.StartsWith("//") || trimmed.StartsWith("*")) continue;
                    if (!pattern.IsMatch(lines[i])) continue;
                    if (!found.TryGetValue(rel, out var at)) found[rel] = at = new List<int>();
                    at.Add(i + 1);
                }
            }
            return found;
        }

        [Test]
        public void EveryAsyncLineReaderOfAChildIsChildProcessOrListed()
        {
            var found = Find(AsyncLineReader, out var scanned);

            Assert.Greater(scanned, 150, "scanned almost nothing — the path is wrong, not the package clean");

            var unlisted = found.Keys.Where(f => !Known.ContainsKey(f))
                .Select(f => $"{f} (line {string.Join(", ", found[f])})").ToList();
            CollectionAssert.IsEmpty(unlisted,
                "These read a child process's output with BeginOutputReadLine/BeginErrorReadLine and are neither "
                + "ChildProcess nor listed. Disposing such a process on a thread a script reload has aborted, while "
                + "its readers still wait, freezes the reload for good. Run the child through ChildProcess.Run; or "
                + "read it with ReadToEndAsync/ReadLineAsync; or, if it outlives one call, dispose it only on the "
                + "main thread and list it here saying so:\n  " + string.Join("\n  ", unlisted));

            var stale = Known.Keys.Where(f => !found.ContainsKey(f)).ToList();
            CollectionAssert.IsEmpty(stale,
                "Listed, but no longer reading a child's output this way (or moved). Take the entry off the list:\n  "
                + string.Join("\n  ", stale));
        }

        /// <summary>
        /// taskkill /T walks the tree from a live root, so it must kill the root last. Only ChildProcess.KillTree starts it, so no copy can get the order wrong.
        /// </summary>
        [Test]
        public void OnlyChildProcessStartsTaskkill()
        {
            var found = Find(new Regex("\"taskkill\"", RegexOptions.Compiled), out var scanned);

            Assert.Greater(scanned, 150, "scanned almost nothing — the path is wrong, not the package clean");
            Assert.IsTrue(found.ContainsKey("Editor/Unity/ChildProcess.cs"),
                "ChildProcess.KillTree no longer starts taskkill, so this guard is looking for the wrong thing");

            var others = found.Keys.Where(f => f != "Editor/Unity/ChildProcess.cs")
                .Select(f => $"{f} (line {string.Join(", ", found[f])})").ToList();
            CollectionAssert.IsEmpty(others,
                "These start taskkill themselves. Call ChildProcess.KillTree instead, which kills the tree while "
                + "its root is still alive:\n  " + string.Join("\n  ", others));
        }
    }
}
