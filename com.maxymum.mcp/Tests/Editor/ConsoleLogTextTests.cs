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
    /// <summary>
    /// Checks every warning and error the package logs opens with a plain sentence. The tag names a product or area a person knows, and the first words are no git command, protocol term or plugin machinery.
    /// </summary>
    [TestFixture]
    [global::Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
    public class ConsoleLogTextTests
    {
        static readonly HashSet<string> Tags = new HashSet<string>
        {
            "Maxymum MCP",
        };

        // Openings that name machinery instead of saying what did not work.
        static readonly Regex MachineryOpening = new Regex(
            @"^(git |SSE|Listen loop|Batch end|Batch compile|Processor|Prune |POST |Unknown session|notifications/|"
            + @"Auto-checkpoint|Pre-checkpoint|Request handler|Notification handler|Session-initialized|Precheck|"
            + @"Elicitation|Progress report|Error disposing|Failed to (enumerate|parse|persist|notify|dispose|scan|write sparse)|"
            + @"Tool '[^']*' (error|threw)|Context provider '[^']*' (threw|returned))");

        static readonly Regex LogCall = new Regex(
            @"(Debug\.Log(Warning|Error)|McpLogger\.(Warn|Error))\(\s*\$?""\[([^\]]+)\]\s*([^""]*)");

        [Test]
        public void EveryWarningAndErrorStartsWithAPlainSentence()
        {
            var editor = Path.Combine(ToolNameReferenceTests.PackageRoot(), "Editor");
            var offenders = new List<string>();
            var seen = 0;
            foreach (var file in Directory.GetFiles(editor, "*.cs", SearchOption.AllDirectories))
            {
                var lines = File.ReadAllLines(file);
                for (var i = 0; i < lines.Length; i++)
                {
                    var m = LogCall.Match(lines[i]);
                    if (!m.Success || lines[i].TrimStart().StartsWith("//")) continue;
                    seen++;
                    var tag = m.Groups[4].Value;
                    var text = m.Groups[5].Value;
                    if (!Tags.Contains(tag) || MachineryOpening.IsMatch(text))
                        offenders.Add($"{Path.GetFileName(file)}:{i + 1}  [{tag}] {text}");
                }
            }
            Assert.Greater(seen, 100, "found almost no log calls; the sweep would pass vacuously");
            Assert.IsEmpty(offenders, "a Console warning or error opens with a class name or machinery:\n" + string.Join("\n", offenders));
        }
    }
}
