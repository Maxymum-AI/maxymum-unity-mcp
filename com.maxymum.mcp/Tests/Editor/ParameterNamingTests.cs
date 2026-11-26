// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Checks an asset path parameter is called path everywhere. Four other things key on parameter names and three fail in silence, so a rename takes more than search and replace.</summary>
    [TestFixture]
    public class ParameterNamingTests
    {
        private static string[] Retired => new[] { "assetPath", "savePath" };

        private static List<DiscoveredTool> Tools()
        {
            var tools = new MethodRegistry().ScanAll().ToList();
            Assert.Greater(tools.Count, 100, "tool discovery returned almost nothing — this would pass vacuously");
            return tools;
        }

        /// <summary>
        /// The schema appends "(default X)" unless the description already states a default. That
        /// check must catch prose such as "Default HEAD" or "-1 (default)", or the model reads the
        /// default twice, sometimes two different ways.
        /// </summary>
        [Test]
        public void NoParameterStatesItsDefaultTwice()
        {
            var server = Maxymum.Mcp.Editor.Unity.McpServerBootstrap.Server;
            if (server == null) Assert.Ignore("MCP server not running in this editor session.");

            var offenders = new List<string>();
            var described = 0;
            foreach (var t in Tools())
            {
                if (!(server.FindTool(t.Name)?.InputSchema?["properties"] is JObject props)) continue;
                foreach (var prop in props.Properties())
                {
                    var text = prop.Value["description"]?.Value<string>() ?? "";
                    if (text.Length == 0) continue;
                    described++;
                    // The generated suffix sits at the end. Prose about another default is fine.
                    var suffix = Regex.Match(text, @"\(default [^()]*\)$");
                    if (suffix.Success && Regex.IsMatch(text.Substring(0, suffix.Index), @"\bdefault", RegexOptions.IgnoreCase))
                        offenders.Add($"{t.Name}.{prop.Name}: {text}");
                }
            }
            Assert.Greater(described, 500, "found almost no parameter descriptions; the sweep would pass vacuously");
            Assert.IsEmpty(offenders, "a parameter that states its default twice:\n" + string.Join("\n", offenders));
        }

        /// <summary>The binder renames a typed RenderPipelineAsset asset parameter to assetPath, so this reads the registered schema.</summary>
        [Test]
        public void NoToolExposesARetiredParameterName()
        {
            var server = Maxymum.Mcp.Editor.Unity.McpServerBootstrap.Server;
            if (server == null) Assert.Ignore("MCP server not running in this editor session.");

            var offenders = new List<string>();
            var checkedTools = 0;
            foreach (var t in Tools())
            {
                var tool = server.FindTool(t.Name);
                if (!(tool?.InputSchema?["properties"] is JObject props)) continue;
                checkedTools++;
                foreach (var name in Retired)
                    if (props.ContainsKey(name)) offenders.Add($"{t.Name}.{name}");
            }
            Assert.Greater(checkedTools, 100, "almost no registered schemas were read");
            CollectionAssert.IsEmpty(offenders,
                "asset paths are called 'path'; these tools take a retired name: " + string.Join(", ", offenders));
        }

        /// <summary>A description or error that names a removed argument tells the model to pass it.</summary>
        [Test]
        public void NoDescriptionOrSkillNamesARetiredParameter()
        {
            var word = new Regex(@"(?<![\w.\[""])(assetPath|savePath)\b");
            var hits = new List<string>();
            foreach (var t in Tools())
            {
                if (word.IsMatch(t.Description ?? "")) hits.Add($"{t.Name} (description)");
                foreach (var p in t.Method.GetParameters())
                {
                    var d = p.GetCustomAttribute<McpDescriptionAttribute>()?.Description;
                    if (d != null && word.IsMatch(d)) hits.Add($"{t.Name}.{p.Name} (parameter description)");
                }
            }

            foreach (var folder in new[] { "Skills~" })
            {
                var skills = Path.Combine(SceneOnlyToolTests.FindToolsRoot() ?? "", "..", "..", folder);
                if (Directory.Exists(skills))
                    foreach (var f in Directory.GetFiles(skills, "*.md", SearchOption.AllDirectories))
                        if (word.IsMatch(File.ReadAllText(f))) hits.Add(Path.GetFileName(Path.GetDirectoryName(f)) + " (skill)");
            }

            CollectionAssert.IsEmpty(hits, "these name an argument that no tool takes: " + string.Join(", ", hits));
        }

        /// <summary>On a name mismatch the registry warns and drops the precheck, so the tool runs with no occupied path check. A dropped precheck never resolves, so this reads the declared ones.</summary>
        [Test]
        public void EveryDeclaredPrecheckIsActuallyResolved()
        {
            var dropped = new List<string>();
            var declared = 0;
            foreach (var t in Tools())
            {
                var attr = t.Method.GetCustomAttribute<McpToolAttribute>();
                if (string.IsNullOrEmpty(attr?.Precheck)) continue;
                declared++;
                if (t.PrecheckMethod == null) dropped.Add($"{t.Name} (Precheck = {attr.Precheck})");
            }
            Assert.Greater(declared, 5, "almost no prechecks declared — the scan is broken");
            CollectionAssert.IsEmpty(dropped,
                "these tools declare a precheck the registry dropped (signature mismatch), so it never runs:\n"
                + string.Join("\n", dropped));
        }
    }
}
