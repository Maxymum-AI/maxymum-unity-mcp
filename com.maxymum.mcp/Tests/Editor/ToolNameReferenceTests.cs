// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Maxymum.Mcp.Tools;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Every tool name in text the model reads is a registered tool, spelled as registered.
    /// Lookup is exact, so a misspelt tool in a hint costs the model a turn.
    /// This fixture catches case and underscore respellings. DeadToolNameSweepTests catches wrong words.
    /// </summary>
    [TestFixture]
    [AutoStaticsCleanup]
    public partial class ToolNameReferenceTests
    {
        /// <summary>Drop case and underscores, so a misspelling matches a real tool here without being equal to it.</summary>
        private static string Normalize(string s) => s.ToLowerInvariant().Replace("_", "");

        /// <summary>Any snake_case token of two or more segments. It matches correct names too, so the sweep filters registered names out.</summary>
        internal static readonly Regex TokenRe = new Regex(@"\b[a-z][a-z0-9]*_[a-z0-9_]{2,}\b");

        /// <summary>Use the tool set DeadToolNameSweepTests resolves, so both fixtures agree on what a tool is.</summary>
        internal static HashSet<string> RealToolNames() => DeadToolNameSweepTests.RealToolNames();

        /// <summary>
        /// Lookup is exact and models guess snake_case, so every published name is lower snake_case.
        /// The group is one token and the method is split, as in gameobject_create.
        /// </summary>
        [Test]
        public void EveryToolNameIsLowerSnakeCase()
        {
            var offenders = RealToolNames()
                .Where(n => !Regex.IsMatch(n, @"^[a-z][a-z0-9]*(_[a-z0-9]+)+$"))
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();

            CollectionAssert.IsEmpty(offenders,
                "These tool names are not lower_snake_case. Prefer letting the name DERIVE from " +
                "{group}_{MethodName} — pass a description-only [McpTool(\"...\")] and " +
                "ToolName.Of produces the snake_case form — and only pass an explicit name when " +
                "derivation would produce the wrong WORDS, in which case spell it in this shape: " +
                string.Join(", ", offenders));
        }

        /// <summary>Every folder whose text reaches the model, the Skills~ markdown included.</summary>
        internal static readonly string[] SweptDirectories =
        {
            "Editor/Tools",
            "Editor/Unity",
            "Editor/Core",
            "Attributes",
            "Skills~",
        };

        [Test]
        public void NoModelFacingStringReferencesAToolThatDoesNotExist()
        {
            var real = RealToolNames();
            var byNormalized = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var n in real) byNormalized[Normalize(n)] = n;

            var offenders = new List<string>();
            var scanned = 0;
            foreach (var file in SweptSourceFiles())
            {
                scanned++;
                foreach (var haystack in HaystacksOf(file))
                {
                    foreach (Match m in TokenRe.Matches(haystack))
                    {
                        var token = m.Value;
                        // A registered name is correct as written.
                        if (real.Contains(token)) continue;
                        if (byNormalized.TryGetValue(Normalize(token), out var correct))
                            offenders.Add($"{Path.GetFileName(file)}: '{token}' should be '{correct}'");
                    }
                }
            }

            Assert.Greater(scanned, 100, "Swept too few files — the assertion below would pass vacuously.");
            Assert.IsEmpty(offenders,
                "Model-facing text names tools with the wrong spelling. The model calls these "
                + "verbatim and gets 'No such tool available':\n  " + string.Join("\n  ", offenders));
        }

        [Test]
        public void NoModelFacingStringIsOneWordAwayFromARealTool()
        {
            var matcher = new OneWordOff(RealToolNames(), NotReferences());
            var offenders = new List<string>();
            var scanned = 0;
            foreach (var file in SweptSourceFiles())
            {
                scanned++;
                foreach (var haystack in HaystacksOf(file))
                foreach (var (token, meant) in matcher.Find(haystack))
                    offenders.Add($"{Path.GetFileName(file)}: '{token}' — meant {string.Join(" or ", meant)}?");
            }

            Assert.Greater(scanned, 100, "Swept too few files — the assertion below would pass vacuously.");
            CollectionAssert.IsEmpty(offenders.Distinct().OrderBy(o => o, StringComparer.Ordinal).ToList(),
                "Model-facing text names a tool that is one word off a real one — the wrong group "
                + "(tmp for textmeshpro, physics for physics3d) or a word added, dropped or swapped. "
                + "The model calls these verbatim and gets 'No such tool available'. Fix the name; if "
                + "the token is genuinely not a tool, exempt it in DeadToolNameSweepTests.s_notTools "
                + "with the reason:\n  " + string.Join("\n  ", offenders.Distinct()));
        }

        [Test]
        public void AOneWordOffReferenceIsCaughtThatTheOtherChecksMiss()
        {
            const string description = "List all TMP_FontAsset assets. Use asset path with tmp_set_font_asset.";
            var real = RealToolNames();
            Assert.IsTrue(real.Contains("textmeshpro_set_font_asset"),
                "The tool the dead reference meant must be registered, or this test proves nothing.");

            Assert.IsFalse(real.Any(r => Normalize(r) == Normalize("tmp_set_font_asset")),
                "It normalizes onto no real name, so the re-spelling check cannot see it.");
            Assert.IsFalse(TokenRe.Matches(description).Cast<Match>().Any(m => real.Contains(m.Value)),
                "The string holds no real tool name, so DeadToolNameSweepTests never looks at it.");

            var found = new OneWordOff(real, NotReferences()).Find(description).ToList();
            Assert.AreEqual(1, found.Count, "exactly the one dead reference: " +
                string.Join(", ", found.Select(f => f.token)));
            Assert.AreEqual("tmp_set_font_asset", found[0].token);
            CollectionAssert.AreEqual(new[] { "textmeshpro_set_font_asset" }, found[0].meant);
        }

        [Test]
        public void TheOneWordOffSignalReportsNearMissesAndStaysQuietOnEverythingElse()
        {
            var real = RealToolNames();
            var matcher = new OneWordOff(real, NotReferences());

            // One per rule.
            foreach (var (token, meant) in new[]
            {
                ("inputsystem_list_assets", "input_list_assets"),   // group swapped, two words shared
                ("physics_raycast",         "physics3d_raycast"),   // group abbreviated, one word shared
                ("script_read_file",        "script_read"),         // a word added
            })
            {
                var hit = matcher.Find($"Use `{token}` instead.").ToList();
                Assert.AreEqual(1, hit.Count, token + " should be reported");
                CollectionAssert.Contains(hit[0].meant, meant, token);
            }

            // Tokens shaped like tools that are not references. Their neighbours must be registered or the check proves nothing.
            foreach (var neighbour in new[] { "test_count", "editor_stop", "tag_create", "test_run_all" })
                Assert.IsTrue(real.Contains(neighbour), neighbour + " was expected to be registered");
            foreach (var quiet in new[]
            {
                "stargazers_count",     // a GitHub JSON field, one unrelated word from test_count
                "message_stop",         // a model API stream event, one word from editor_stop
                "tag_name",             // one word from tag_create, but not the group word
                "debug_wait_for_*",     // a family, written as a wildcard
                "test_run",             // a prefix DomainReloadLock matches tool names against
            })
                CollectionAssert.IsEmpty(matcher.Find(quiet).ToList(), quiet);
        }

        /// <summary>Collect tokens shaped like tools that are not tools, which are the other fixture's exemptions plus every [McpContext] id.</summary>
        private static HashSet<string> NotReferences()
        {
            var ids = new HashSet<string>(DeadToolNameSweepTests.NotToolNames, StringComparer.Ordinal);
            foreach (var provider in ContextRegistry.All) ids.Add(provider.Id);
            return ids;
        }

        /// <summary>
        /// Finds references one word off a real tool name, a word being an underscore segment.
        /// A character distance wide enough for tmp to textmeshpro matches half the protocol vocabulary.
        /// A token sharing one word must also swap the group for an abbreviation, as physics and physics3d, since field names like download_count look the same.
        /// </summary>
        internal sealed class OneWordOff
        {
            private readonly HashSet<string> _real;
            private readonly HashSet<string> _notReferences;
            private readonly string[][] _realWords;
            private readonly Dictionary<string, string[]> _memo = new Dictionary<string, string[]>(StringComparer.Ordinal);

            public OneWordOff(HashSet<string> real, HashSet<string> notReferences)
            {
                _real = real;
                _notReferences = notReferences;
                _realWords = real.OrderBy(n => n, StringComparer.Ordinal).Select(n => n.Split('_')).ToArray();
            }

            public IEnumerable<(string token, string[] meant)> Find(string haystack)
            {
                foreach (Match m in TokenRe.Matches(haystack))
                {
                    var meant = Meant(m.Value);
                    if (meant.Length > 0) yield return (m.Value.TrimEnd('_'), meant);
                }
            }

            private string[] Meant(string raw)
            {
                if (_memo.TryGetValue(raw, out var cached)) return cached;

                // A wildcard such as `debug_wait_for_*` leaves a trailing underscore, which is dropped.
                var token = raw.TrimEnd('_');
                var meant = Array.Empty<string>();
                if (!_real.Contains(token) && !_notReferences.Contains(raw) && !_notReferences.Contains(token)
                    // A whole word prefix of a real name is a family or a prefix match, not a misspelling.
                    && !_real.Any(r => r.StartsWith(token + "_", StringComparison.Ordinal)))
                {
                    var words = token.Split('_');
                    meant = _realWords.Where(r => IsNearMiss(words, r)).Select(r => string.Join("_", r)).ToArray();
                }
                return _memo[raw] = meant;
            }

            private static bool IsNearMiss(string[] token, string[] real)
            {
                if (token.Length == real.Length)
                {
                    var differing = -1;
                    for (var i = 0; i < token.Length; i++)
                    {
                        if (token[i] == real[i]) continue;
                        if (differing >= 0) return false;
                        differing = i;
                    }
                    if (differing < 0) return false;
                    if (token.Length >= 3) return true;
                    return differing == 0
                        && (IsAbbreviation(token[0], real[0]) || IsAbbreviation(real[0], token[0]));
                }

                var (shorter, longer) = token.Length < real.Length ? (token, real) : (real, token);
                if (longer.Length - shorter.Length != 1 || shorter.Length < 2) return false;
                for (var skip = 0; skip < longer.Length; skip++)
                    if (longer.Where((_, i) => i != skip).SequenceEqual(shorter)) return true;
                return false;
            }

            /// <summary>Check that shorter's letters appear in order in longer, starting at its first letter.</summary>
            private static bool IsAbbreviation(string shorter, string longer)
            {
                if (shorter.Length == 0 || shorter.Length >= longer.Length || shorter[0] != longer[0]) return false;
                var at = 0;
                foreach (var c in longer)
                    if (at < shorter.Length && shorter[at] == c) at++;
                return at == shorter.Length;
            }
        }

        /// <summary>Read the text the model sees, which is all of a Markdown file and only a C# file's string literals.</summary>
        private static IEnumerable<string> HaystacksOf(string file) =>
            file.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
                ? new[] { TestSourceCache.Text(file) }
                : LiteralsOf(file);

        /// <summary>A parameter written beside a tool name is one that tool takes. The scan stops at the next tool name or the end of the clause.</summary>
        [Test]
        public void EveryParameterNamedBesideAToolIsOneItTakes()
        {
            var tools = Maxymum.Mcp.Editor.Unity.McpServerBootstrap.Server?.Tools;
            if (tools == null) Assert.Inconclusive("no MCP server to read the tools' parameters from");
            var parameters = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var t in tools)
                parameters[t.Name] = new HashSet<string>(
                    (t.InputSchema?["properties"] as Newtonsoft.Json.Linq.JObject)?.Properties().Select(p => p.Name)
                    ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            Assert.Greater(parameters.Count, 100, "the server lists almost no tools; the sweep would pass vacuously");

            var toolRe = new Regex(@"(?<![a-z0-9_])(" + string.Join("|", parameters.Keys.OrderByDescending(n => n.Length).Select(Regex.Escape)) + @")(?![a-z0-9_])");
            var offenders = new List<string>();
            foreach (var file in SweptSourceFiles())
                foreach (var hay in HaystacksOf(file))
                    foreach (Match m in toolRe.Matches(hay))
                    {
                        var tool = m.Groups[1].Value;
                        var after = hay.Substring(m.Index + tool.Length, Math.Min(160, hay.Length - m.Index - tool.Length));
                        foreach (var name in ArgumentNamesAfterTool(after))
                            if (!parameters[tool].Contains(name))
                                offenders.Add($"{Path.GetFileName(file)}: {tool} -> '{name}'  | {tool}{after.Split('\n')[0]}");
                    }
            Assert.IsEmpty(offenders, "a parameter named beside a tool that does not take it:\n" + string.Join("\n", offenders.Distinct()));
        }

        /// <summary>Read the argument names written right after a tool name, skipping whole values so nested braces and quotes are never read as names.</summary>
        internal static IEnumerable<string> ArgumentNamesAfterTool(string text)
        {
            int i = 0, n = text.Length;
            // Only a parenthesis touching the name opens a call. One after a space opens an aside.
            bool paren = n > 0 && text[0] == '(';
            if (paren) i = 1;
            else
            {
                void SkipSpaceAndTicks() { while (i < n && (text[i] == ' ' || text[i] == '`')) i++; }
                SkipSpaceAndTicks();
                if (string.CompareOrdinal(text, i, "with ", 0, 5) == 0) { i += 5; SkipSpaceAndTicks(); }
                if (i == 0) yield break;
            }
            while (true)
            {
                while (i < n && text[i] == ' ') i++;
                int start = i;
                while (i < n && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
                if (i == start || !char.IsLetter(text[start])) yield break;
                var name = text.Substring(start, i - start);
                while (i < n && text[i] == ' ') i++;
                if (i >= n || (text[i] != ':' && text[i] != '=')) yield break;
                i++;
                while (i < n && text[i] == ' ') i++;
                // Outside a call, only a quoted, bracketed, numeric or boolean value makes an argument.
                if (!paren && !(i < n && ("'\"`{[".IndexOf(text[i]) >= 0 || char.IsDigit(text[i])
                    || string.CompareOrdinal(text, i, "true", 0, 4) == 0 || string.CompareOrdinal(text, i, "false", 0, 5) == 0)))
                    yield break;
                yield return name;
                // Skip the value up to a comma or closing parenthesis outside nesting and quotes.
                int depth = 0;
                char quote = '\0';
                for (; i < n; i++)
                {
                    char c = text[i];
                    if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
                    if (c == '\'' || c == '"') quote = c;
                    else if (c == '{' || c == '[' || c == '(') depth++;
                    else if (c == '}' || c == ']') depth--;
                    else if (c == ')') { if (depth == 0) yield break; depth--; }
                    else if (c == ',' && depth == 0) break;
                    else if (depth == 0 && !paren && c == ' ') yield break;
                }
                if (i >= n) yield break;
                i++;
            }
        }

        [Test]
        public void InputSystemHintsResolveTheirToolFromTheMethod()
        {
            // The hint uses the group name input, not the class name inputsystem.
            var real = RealToolNames();
            Assert.IsTrue(real.Contains("input_list_assets"), "input_list_assets is the name the sweep resolved to.");
            Assert.IsTrue(real.Contains("input_get_asset_info"));

            var src = TestSourceCache.Text(Path.Combine(PackageRoot(), "Editor/Tools/InputSystemTools.cs"));
            StringAssert.DoesNotContain("inputsystem_list_assets", src);
            StringAssert.DoesNotContain("inputsystem_get_asset_info", src);

            // The hints name their tool through ToolName.Of, so none is a literal.
            StringAssert.Contains("ToolName.Of(typeof(InputSystemTools), nameof(InputSystemTools.ListAssets))", src);
            foreach (var name in real)
                StringAssert.DoesNotContain($"suggestion: \"{name}\"", src,
                    "hints in this file resolve their tool through ToolName.Of, never a literal");
        }

        [Test]
        public void ToolLookupIsExactSoSpellingIsLoadBearing()
        {
            var real = RealToolNames();
            Assert.IsTrue(real.Contains(McpToolNames.AssetRefresh));
            Assert.IsFalse(real.Contains("Asset_Refresh"),
                "PascalCase must NOT resolve — the whole point is that lookup is exact.");
            Assert.IsFalse(real.Contains("Asset_refresh"));
            Assert.IsFalse(real.Contains("assetrefresh"));
        }

        /// <summary>Cache StringLiterals for one file, since several tests sweep the same files.</summary>
        internal static string[] LiteralsOf(string path)
        {
            if (!s_literals.TryGetValue(path, out var literals))
                s_literals[path] = literals = StringLiterals(TestSourceCache.Text(path)).ToArray();
            return literals;
        }

        private static readonly Dictionary<string, string[]> s_literals =
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

        internal static IEnumerable<string> StringLiterals(string src) =>
            TestSourceCache.StringLiterals(src);

        [Test]
        public void TheLiteralScannerFindsLiteralsAndIgnoresComments()
        {
            // A walker that returns nothing would let the sweep pass on anything.
            var src = "// comment_one_here\nvar x = \"literal_two_here\";\n/* block_three_here */\n"
                    + "var y = @\"verbatim_four_here\";";
            var found = StringLiterals(src).ToList();

            CollectionAssert.Contains(found, "literal_two_here");
            CollectionAssert.Contains(found, "verbatim_four_here");
            Assert.IsFalse(found.Any(l => l.Contains("comment_one_here")), "line comments must be skipped");
            Assert.IsFalse(found.Any(l => l.Contains("block_three_here")), "block comments must be skipped");
        }

        private static IEnumerable<string> SweptSourceFiles()
        {
            var root = PackageRoot();
            var files = new List<string>();
            foreach (var rel in SweptDirectories)
            {
                var dir = Path.Combine(root, rel);
                if (!Directory.Exists(dir))
                {
                    // Only a ~ folder such as Skills~ can be absent, in a trimmed install. A missing code folder has moved.
                    Assert.IsTrue(rel.EndsWith("~"),
                        "Swept directory '" + rel + "' does not exist. Repoint it — a silent skip " +
                        "quietly removes it from the sweep.");
                    continue;
                }
                files.AddRange(TestSourceCache.Files(dir, "*.cs"));
                files.AddRange(TestSourceCache.Files(dir, "*.md"));
            }

            Assert.Greater(files.Count, 100, "Found suspiciously few source files to sweep.");
            return files;
        }

        internal static string PackageRoot()
        {
            var pkg = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(ToolError).Assembly);
            if (!string.IsNullOrEmpty(pkg?.resolvedPath)
                && Directory.Exists(Path.Combine(pkg.resolvedPath, "Editor")))
                return pkg.resolvedPath;

            var fallback = Path.GetFullPath("Packages/com.maxymum.mcp");
            if (Directory.Exists(Path.Combine(fallback, "Editor"))) return fallback;

            Assert.Fail("Could not locate the package source on disk. This guard READS source, so it asserts nothing until it can — and a skip in a suite this size is indistinguishable from a pass.");
            return null;
        }
    }
}
