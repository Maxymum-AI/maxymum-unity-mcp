// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks every doc comment sits on the member it describes.
    /// C# keeps only the last of two adjacent <c>///</c> blocks, so the first reaches nobody. An insertion between a doc block and its member causes it, and a diff hides it.
    /// </summary>
    [TestFixture]
    public class DocCommentPlacementTests
    {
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

        [Test]
        public void NoSummaryBlockIsDetachedFromItsMember()
        {
            var root = PackageRoot();
            var offenders = new List<string>();
            int scanned = 0;

            foreach (var dir in new[] { "Editor", "Attributes", "Tests" })
            {
                var path = Path.Combine(root, dir);
                if (!Directory.Exists(path)) continue;

                foreach (var file in TestSourceCache.Files(path, "*.cs"))
                {
                    scanned++;
                    var lines = TestSourceCache.Text(file).Split('\n');
                    for (int i = 1; i < lines.Length; i++)
                    {
                        if (lines[i].Trim() != "/// <summary>") continue;
                        if (lines[i - 1].Trim() != "/// </summary>") continue;
                        offenders.Add($"{file.Substring(root.Length).TrimStart('/', '\\')}:{i + 1}");
                    }
                }
            }

            // A sweep that scanned no files passes for nothing, so it must have read the package.
            Assert.Greater(scanned, 200,
                $"Only {scanned} source files were scanned; this guard is not reading the package.");

            Assert.IsEmpty(offenders,
                "A </summary> immediately followed by a <summary> means two doc blocks with no member "
                + "between them. The compiler keeps the last and DISCARDS the first, so the earlier "
                + "explanation is invisible everywhere. Either move it down onto the member it "
                + "describes, or — if both describe the same member — merge them into one:\n  "
                + string.Join("\n  ", offenders));
        }
    }
}
