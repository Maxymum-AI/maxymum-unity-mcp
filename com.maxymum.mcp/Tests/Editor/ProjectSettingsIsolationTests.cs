// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Checks no test writes McpServerSettings. Every setter saves a committed asset, so a crash before TearDown changes the project for good.</summary>
    [TestFixture]
    // Holds one compiled Regex, which is a constant.
    [NoAutoStaticsCleanup]
    public class ProjectSettingsIsolationTests
    {
        // `McpServerSettings.instance.Foo = ...` (not `==`), and SaveSettings(), in test code.
        static readonly Regex PersistedWrite = new Regex(
            @"McpServerSettings\s*\.\s*instance\s*\.\s*(?:\w+\s*=(?!=)|SaveSettings\s*\()", RegexOptions.Compiled);

        static string TestsRoot()
        {
            var pkg = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(Maxymum.Mcp.Editor.ToolError).Assembly);
            var root = !string.IsNullOrEmpty(pkg?.resolvedPath) ? pkg.resolvedPath : Path.GetFullPath("Packages/com.maxymum.mcp");
            var tests = Path.Combine(root, "Tests");
            if (!Directory.Exists(tests)) Assert.Fail("Could not locate the package's Tests folder — this guard would pass vacuously.");
            return tests;
        }

        [Test]
        public void NoTestWritesTheProjectsMcpServerSettings()
        {
            var root = TestsRoot();
            var files = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories);
            Assert.Greater(files.Length, 100, "scanned almost nothing — the path is wrong, not the tests clean");

            var offenders = (from file in files
                             let lines = File.ReadAllLines(file)
                             from i in Enumerable.Range(0, lines.Length)
                             let code = lines[i].Split(new[] { "//" }, System.StringSplitOptions.None)[0]
                             where PersistedWrite.IsMatch(code)
                             select Path.GetFileName(file) + ":" + (i + 1) + "  " + lines[i].Trim()).ToList();

            CollectionAssert.IsEmpty(offenders,
                "These tests write McpServerSettings, whose setters save ProjectSettings/McpServerSettings.asset — "
                + "an editor killed before TearDown leaves the project changed. Pass the setting's value "
                + "to the logic under test instead:\n  "
                + string.Join("\n  ", offenders));
        }
    }
}
