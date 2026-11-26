// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks every file this package writes outside Assets is located by <see cref="McpPaths"/>.
    /// Unity wipes Temp on restart and keeps Library until deleted, so the choice decides whether a credential or a cache survives. A hand built Path.Combine makes that choice again with nothing to report it.
    /// The sweep reads the tree, and the allow list holds only paths outside the consuming project.
    /// </summary>
    [TestFixture]
    [AutoStaticsCleanup]
    public partial class ScratchPathTests
    {
        /// <summary>
        /// The only permitted hand-built <c>"Library"</c> / <c>"Temp"</c> segments, with the reason
        /// each one cannot go through <see cref="McpPaths"/>.
        /// <para/>
        /// One is the user's macOS home <c>~/Library</c>, which only shares the name. The other is
        /// the legacy checkpoint location, read only to migrate a store.
        /// </summary>
        // The cleanup generator cannot rebuild an indexed initializer, so this constant table opts out.
        [NoAutoStaticsCleanup]
        static readonly Dictionary<string, string> Allowed = new Dictionary<string, string>
        {
            ["Editor/Unity/EditorLogReader.cs"] =
                "macOS ~/Library/Logs/Unity/Editor.log — Unity's own log location, not ours.",
            ["Editor/Relay/RelayEndpoint.cs"] =
                "The relay runs outside Unity, where McpPaths cannot run, so it spells the endpoint file and the "
                + "token file itself. McpRelayConfigTests.TheEditorAndTheRelay_NameTheSameFiles holds both to McpPaths.",
            ["Editor/Relay/RelayProgram.cs"] =
                "The relay's log file under Library/MaxymumMcp/relay, built outside Unity like RelayEndpoint.cs.",
            ["Editor/Unity/GitCheckpointStore.cs"] =
                "Library/McpCheckpoints is the legacy location, read only to move an existing "
                + "store out of it on first load. Nothing is written there. The live "
                + "store is outside the project entirely, which is the one place McpPaths does not "
                + "describe. It also composes against an INJECTED root so the fixtures can drive it "
                + "against a scratch project, which McpPaths.ProjectRoot deliberately cannot do.",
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

        // A Library or Temp segment, as a Path.Combine argument or a slash joined literal. The literal must hold no whitespace, which tells a path from prose in a string such as a tool description.
        static readonly Regex SegmentArg = new Regex("\"(Library|Temp)\"", RegexOptions.Compiled);
        static readonly Regex SegmentPath = new Regex("\"(Library|Temp)/[^\"\\s]*\"", RegexOptions.Compiled);

        [Test]
        public void NoFileOutsideMcpPathsBuildsItsOwnLibraryOrTempPath()
        {
            var root = PackageRoot();
            var offenders = new List<string>();
            int scanned = 0, allowedHits = 0;

            foreach (var file in TestSourceCache.Files(Path.Combine(root, "Editor"), "*.cs"))
            {
                scanned++;
                var rel = file.Substring(root.Length).TrimStart('/', '\\').Replace('\\', '/');
                if (rel.EndsWith("/McpPaths.cs", StringComparison.OrdinalIgnoreCase)) continue;

                var lines = TestSourceCache.Text(file).Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    var line = lines[i];

                    // Comments may name these paths, so skip them.
                    var trimmed = line.TrimStart();
                    if (trimmed.StartsWith("//") || trimmed.StartsWith("*")) continue;

                    if (!SegmentArg.IsMatch(line) && !SegmentPath.IsMatch(line)) continue;

                    if (Allowed.ContainsKey(rel)) { allowedHits++; continue; }
                    offenders.Add($"{rel}:{i + 1}  {trimmed.Trim()}");
                }
            }

            // A wrong root or folder rename would scan nothing and pass.
            Assert.Greater(scanned, 150,
                $"Only {scanned} source files were scanned; this guard is not reading the package.");

            Assert.IsEmpty(offenders,
                "These build a Library/ or Temp/ path by hand instead of asking McpPaths.\n"
                + "Temp/ is wiped on editor restart and Library/ is not, so choosing between them is "
                + "a decision that belongs in one place. Use McpPaths.Temp / .Persistent, or add an "
                + "entry to ScratchPathTests.Allowed stating why the path cannot go through it.\n  "
                + string.Join("\n  ", offenders));

            // An entry whose file holds no such path would cover a new one in silence.
            Assert.Greater(allowedHits, 0, "The allow-list matched nothing — it is stale.");
            foreach (var entry in Allowed)
            {
                var path = Path.Combine(root, entry.Key.Replace('/', Path.DirectorySeparatorChar));
                Assert.IsTrue(File.Exists(path),
                    $"Allow-listed file no longer exists: {entry.Key} ({entry.Value})");
                var text = TestSourceCache.Text(path);
                Assert.IsTrue(SegmentArg.IsMatch(text) || SegmentPath.IsMatch(text),
                    $"{entry.Key} is allow-listed but no longer builds such a path — drop the entry, "
                    + $"or it will silently exempt the next one. Reason on file: {entry.Value}");
            }
        }

        /// <summary>Screenshot tools use the containment check to keep a caller named file in the scratch folder, so it is tested directly.</summary>
        [Test]
        public void IsUnderTemp_RejectsEveryEscapeFromTheScratchFolder()
        {
            Assert.IsTrue(McpPaths.IsUnderTemp(McpPaths.Temp("Captures", "shot.png")));
            Assert.IsTrue(McpPaths.IsUnderTemp(McpPaths.Temp("a", "b", "c.txt")));

            Assert.IsFalse(McpPaths.IsUnderTemp(McpPaths.Temp("..", "..", "evil.txt")),
                "A '..' must normalise BEFORE the comparison, or the check is decorative.");
            Assert.IsFalse(McpPaths.IsUnderTemp(McpPaths.Persistent("GitHubToken")));
            Assert.IsFalse(McpPaths.IsUnderTemp(Path.Combine(McpPaths.ProjectRoot, "Assets", "x.png")));
            Assert.IsFalse(McpPaths.IsUnderTemp(null));
            Assert.IsFalse(McpPaths.IsUnderTemp(""));

            // Nothing is written as the folder itself, so the root does not count as under it.
            Assert.IsFalse(McpPaths.IsUnderTemp(McpPaths.Temp()));
        }

        /// <summary>Temp and Library are the two halves of the lifetime choice, so a collapse would make every caller's choice a no op while every test above passed.</summary>
        [Test]
        public void TempAndPersistentAreDistinctAndBothSitBesideAssets()
        {
            var temp = Path.GetFullPath(McpPaths.Temp());
            var lib = Path.GetFullPath(McpPaths.Persistent());
            Assert.AreNotEqual(temp, lib);

            var root = Path.GetFullPath(McpPaths.ProjectRoot);
            Assert.AreEqual(Path.Combine(root, "Temp", "MaxymumMcp"), temp);
            Assert.AreEqual(Path.Combine(root, "Library", "MaxymumMcp"), lib);
            Assert.IsTrue(Directory.Exists(Path.Combine(root, "Assets")),
                "ProjectRoot should be the folder that contains Assets/.");
        }
    }
}
