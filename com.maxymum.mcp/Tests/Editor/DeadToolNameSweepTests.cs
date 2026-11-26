// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks text the model reads names no tool that never existed. ToolNameReferenceTests catches misspellings and one word misses.
    /// A tool shaped token counts as evidence only beside a real tool name, since protocol words like tool_use share the shape.
    /// </summary>
    [TestFixture]
    [AutoStaticsCleanup]
    public partial class DeadToolNameSweepTests
    {
        /// <summary>
        /// Tool shaped tokens allowed beside tool names, each with its reason. Each must name something that was never a tool.
        /// <see cref="TheExemptionsAreAllStillReachable"/> fails on an entry that no longer appears.
        /// </summary>
        // The cleanup generator cannot rebuild an indexed initializer, so this constant table opts out.
        [NoAutoStaticsCleanup]
        private static readonly Dictionary<string, string> s_notTools = new Dictionary<string, string>
        {
            ["active_scene"] = "[McpContext] provider id, not a tool",
            ["addressables_content_state"] = "Addressables' own file name",
            ["snake_case"] = "the naming convention, discussed in prose",
        };

        /// <summary>
        /// The exemptions, shared with ToolNameReferenceTests so the staleness check covers both.
        /// </summary>
        internal static IEnumerable<string> NotToolNames => s_notTools.Keys;

        internal static readonly Regex TokenRe = new Regex(@"\b[a-z][a-z0-9]*_[a-z0-9_]{2,}\b");

        /// <summary>
        /// Swept because every one of them can carry text the model reads. An entry missing
        /// means a folder moved and the sweep silently shrank.
        /// </summary>
        internal static readonly string[] SweptDirectories =
        {
            "Editor/Tools", "Editor/Unity", "Editor/Core", "Attributes", "Skills~",
        };

        [Test]
        public void NoModelFacingStringNamesAToolThatDoesNotExist()
        {
            var real = RealToolNames();
            var offenders = new List<string>();
            var scanned = 0;

            foreach (var file in SweptFiles())
            {
                scanned++;
                var isMarkdown = file.EndsWith(".md", StringComparison.OrdinalIgnoreCase);

                // Read all of a Markdown file but only C# string literals, since a comment may name a renamed tool.
                var haystacks = isMarkdown
                    ? SplitLines(TestSourceCache.Text(file))
                    : TestSourceCache.StringLiterals(TestSourceCache.Text(file)).ToArray();

                foreach (var haystack in haystacks)
                {
                    var tokens = TokenRe.Matches(haystack).Cast<Match>().Select(m => m.Value).ToList();
                    if (!tokens.Any(real.Contains)) continue;   // no real tool here, so no evidence

                    foreach (var token in tokens)
                    {
                        if (real.Contains(token)) continue;
                        if (s_notTools.ContainsKey(token)) continue;
                        offenders.Add($"{Path.GetFileName(file)}: '{token}' — listed beside " +
                                      $"{string.Join(", ", tokens.Where(real.Contains).Take(2))}");
                    }
                }
            }

            Assert.Greater(scanned, 100,
                "Swept too few files — the assertion below would pass vacuously.");

            CollectionAssert.IsEmpty(offenders.Distinct().OrderBy(o => o, StringComparer.Ordinal).ToList(),
                "Model-facing text names something tool-shaped, beside real tool names, that is not " +
                "a tool. The model calls these verbatim and gets 'No such tool available' — and it " +
                "does so while recovering from something that already went wrong, which is where " +
                "this class of bug hurts most. Fix the name, or add it to s_notTools WITH the " +
                "reason it is not a tool:\n  " + string.Join("\n  ", offenders.Distinct()));
        }

        [Test]
        public void TheExemptionsAreAllStillReachable()
        {
            // An exemption for a token that appears nowhere lets the next token with that name pass.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in SweptFiles())
            foreach (Match m in TokenRe.Matches(TestSourceCache.Text(file)))
                seen.Add(m.Value);

            var stale = s_notTools.Keys.Where(k => !seen.Contains(k))
                                       .OrderBy(k => k, StringComparer.Ordinal).ToList();

            CollectionAssert.IsEmpty(stale,
                "These are exempted but appear nowhere in the swept sources any more. Remove them: " +
                string.Join(", ", stale));
        }

        [Test]
        public void BothToolNameSweepsReadExactlyTheSameText()
        {
            // The two sweeps split one question, so they must read the same directories.
            CollectionAssert.AreEquivalent(SweptDirectories, ToolNameReferenceTests.SweptDirectories,
                "The two tool-name sweeps no longer read the same directories, so one half of the "
                + "check silently stops applying to whatever only the other one reads.");

            Assert.AreEqual(TokenRe.ToString(), ToolNameReferenceTests.TokenRe.ToString(),
                "Both sweeps must consider the same tokens tool-shaped, or one of them stops "
                + "seeing candidates the other reports on.");

            Assert.Greater(SweptDirectories.Length, 3,
                "A floor: an emptied list would make every assertion above pass against nothing.");
        }

        // Helpers

        internal static HashSet<string> RealToolNames()
        {
            var tools = new MethodRegistry().ScanAll();
            var names = tools.Select(t => t.Name)
                             .Where(n => !string.IsNullOrEmpty(n))
                             .ToHashSet(StringComparer.Ordinal);

            // Registered in code, not by [McpTool], and still callable.
            foreach (var extra in McpServerBootstrap.Server?.Tools.Select(t => t.Name) ?? Enumerable.Empty<string>())
                if (!string.IsNullOrEmpty(extra)) names.Add(extra);

            Assert.Greater(names.Count, 100,
                "Tool discovery returned almost nothing — the sweep would pass vacuously.");
            return names;
        }

        private static string[] SplitLines(string text)
            => text.Replace("\r\n", "\n").Split('\n');

        private static IEnumerable<string> SweptFiles()
        {
            var root = PackageRoot();
            var files = new List<string>();

            foreach (var rel in SweptDirectories)
            {
                var dir = Path.Combine(root, rel);
                if (!Directory.Exists(dir))
                {
                    // A "~" folder may be absent in a trimmed install. A missing code folder means it moved.
                    Assert.IsTrue(rel.EndsWith("~"),
                        "Swept directory '" + rel + "' does not exist. Repoint it rather than " +
                        "letting the sweep quietly get smaller.");
                    continue;
                }
                files.AddRange(TestSourceCache.Files(dir, "*.cs"));
                files.AddRange(TestSourceCache.Files(dir, "*.md"));
            }

            return files;
        }

        private static string PackageRoot()
        {
            var pkg = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(ToolError).Assembly);
            if (!string.IsNullOrEmpty(pkg?.resolvedPath) && Directory.Exists(pkg.resolvedPath))
                return pkg.resolvedPath;

            var fallback = Path.GetFullPath("Packages/com.maxymum.mcp");
            if (Directory.Exists(fallback)) return fallback;

            Assert.Fail("Could not locate the package source on disk. This guard READS source, so " +
                        "it asserts nothing until it can — and a skip in a suite this size is " +
                        "indistinguishable from a pass.");
            return null;
        }
    }
}
