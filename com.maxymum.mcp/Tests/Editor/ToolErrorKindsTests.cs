// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Every kind a tool error uses is in the kind list at the top of ToolError.cs.</summary>
    [TestFixture]
    public class ToolErrorKindsTests
    {
        static string EditorRoot => Path.Combine(ToolNameReferenceTests.PackageRoot(), "Editor");

        static HashSet<string> DocumentedKinds()
        {
            var src = File.ReadAllText(Path.Combine(EditorRoot, "Core", "ToolError.cs"));
            var kinds = new HashSet<string>(Regex.Matches(src, @"^\s*//\s{2,}([A-Z][A-Za-z]+)\s+—", RegexOptions.Multiline)
                .Cast<Match>().Select(m => m.Groups[1].Value));
            Assert.Greater(kinds.Count, 5, "found almost no documented kinds; the header's shape changed");
            return kinds;
        }

        [Test]
        public void EveryKindAToolErrorIsGiven_IsOnToolErrorsList()
        {
            var documented = DocumentedKinds();
            var offenders = new List<string>();
            int seen = 0;
            foreach (var file in Directory.GetFiles(EditorRoot, "*.cs", SearchOption.AllDirectories))
            {
                var src = File.ReadAllText(file);
                foreach (Match m in Regex.Matches(src, @"\bkind:\s*""([A-Z][A-Za-z]+)"""))
                {
                    // Count it only when its statement builds a tool error.
                    int start = src.LastIndexOf(';', m.Index) + 1;
                    var statement = src.Substring(start, m.Index - start);
                    if (!statement.Contains("McpToolResult.Error(") && !statement.Contains("ToolError.")) continue;
                    seen++;
                    if (!documented.Contains(m.Groups[1].Value))
                        offenders.Add($"{Path.GetFileName(file)}:{src.Substring(0, m.Index).Split('\n').Length}  {m.Groups[1].Value}");
                }
            }
            Assert.Greater(seen, 30, "found almost no error kinds; the sweep would pass vacuously");
            Assert.IsEmpty(offenders, "a tool error kind ToolError's header does not list:\n" + string.Join("\n", offenders));
        }
    }
}
