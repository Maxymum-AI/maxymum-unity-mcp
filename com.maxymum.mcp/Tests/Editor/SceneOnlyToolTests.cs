// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks every tool whose effect lives only in the loaded scene declares <see cref="McpToolAttribute.SceneOnly"/>, so the dispatcher warns during play mode.
    /// Otherwise the model builds scene state in play mode, reports success, and Unity discards it at Stop.
    /// The tool list is derived from source, so nobody has to maintain it.
    /// </summary>
    [TestFixture]
    [AutoStaticsCleanup]
    public partial class SceneOnlyToolTests
    {
        /// <summary>Calls that create scene content, whatever their parameters.</summary>
        private static readonly Regex SceneCreation = new Regex(
            @"new\s+GameObject\s*\(|Object\.Instantiate|PrefabUtility\.InstantiatePrefab"
            + @"|\.AddComponent\s*[<(]|Undo\.RegisterCreatedObjectUndo"
            + @"|EditorSceneManager\.MarkSceneDirty|EditorSceneManager\.MarkAllScenesDirty",
            RegexOptions.Compiled);

        /// <summary>Calls that modify or destroy content. Undo.RecordObject edits assets too, so a match counts only when <see cref="TargetsSceneObject"/> holds.</summary>
        private static readonly Regex SceneModification = new Regex(
            @"Undo\.RecordObject|Undo\.DestroyObjectImmediate|Undo\.SetTransformParent"
            + @"|DestroyImmediate\s*\(|\.SetActive\s*\(",
            RegexOptions.Compiled);

        /// <summary>
        /// Check whether a parameter type or a gameObjectPath name shows the tool aims at a scene object.
        /// A Component or GameObject parameter is a scene object. A Material, ScriptableObject, AudioClip or assetPath is an asset whose edits persist.
        /// Tools that only destroy a temporary object take no scene parameter, so they need no allowlist.
        /// </summary>
        private static bool TargetsSceneObject(MethodInfo method)
        {
            foreach (var p in method.GetParameters())
            {
                if (typeof(Component).IsAssignableFrom(p.ParameterType)) return true;
                if (p.ParameterType == typeof(GameObject)) return true;
                if (p.Name != null && p.Name.IndexOf("gameObjectPath", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        /// <summary>Tools with a scene mutating call that must not be marked, with the reason. Each mutation is incidental, either a temporary object or one saved to disk before returning.</summary>
        // The statics cleanup generator clears a filled readonly dictionary and never refills it.
        [NoAutoStaticsCleanup]
        private static readonly Dictionary<string, string> s_notSceneOnly = new Dictionary<string, string>
        {
            // See the failure message for the candidate list.
            ["animation_set_curve"] = "creates a HideAndDontSave probe GameObject to ask AnimationUtility.GetAnimatableBindings whether the property exists, and destroys it before returning; the clip it writes is an asset",
            ["renderpipeline_add_renderer_feature"] = "the object it registers with Undo.RegisterCreatedObjectUndo is a ScriptableObject made a sub-asset of the renderer data and saved before returning, the way URP's own inspector adds a feature; nothing is created in a scene",
        };

        /// <summary>An exemption naming a renamed or removed tool exempts nothing and approves whatever tool takes the name next. An empty list is valid, so there is no floor.</summary>
        [Test]
        public void EveryNotSceneOnlyExemptionStillNamesARegisteredTool()
        {
            if (s_notSceneOnly.Count == 0) return;

            var registered = new MethodRegistry().ScanAll()
                .Select(t => t.Name)
                .ToHashSet(System.StringComparer.Ordinal);
            Assert.Greater(registered.Count, 100,
                "tool discovery returned almost nothing, so every exemption would read as stale.");

            var stale = s_notSceneOnly.Keys
                .Where(k => !registered.Contains(k))
                .Select(k => k + " (was: " + s_notSceneOnly[k] + ")")
                .ToList();

            CollectionAssert.IsEmpty(stale,
                "these exemptions name tools that are no longer registered under that name, so they "
                + "exempt nothing and would silently pre-approve a future tool taking the name:\n  "
                + string.Join("\n  ", stale));
        }

        [Test]
        public void ToolsThatMutateTheSceneDeclareSceneOnly()
        {
            var root = FindToolsRoot();
            Assert.IsNotNull(root, "package sources not locatable. This guard READS source, so it asserts nothing until it can — and a skip in a suite this size is indistinguishable from a pass.");

            var real = new MethodRegistry().ScanAll()
                .ToDictionary(t => t.Method, t => t.Name);
            Assert.Greater(real.Count, 100, "Tool discovery returned almost nothing — this would pass vacuously.");

            var missing = new List<string>();
            var unreadable = new List<string>();
            int external = 0;
            foreach (var kv in real)
            {
                var method = kv.Key;
                var toolName = kv.Value;
                var attr = method.GetCustomAttribute<McpToolAttribute>();
                if (attr == null || attr.SceneOnly) continue;
                if (s_notSceneOnly.ContainsKey(toolName)) continue;

                // A tool from a downstream package is out of scope, since its source is not under this tools root.
                if (!IsThisPackagesTool(method)) { external++; continue; }

                var body = MethodBody(root, method);
                if (body == null)
                {
                    // A guard that cannot see a tool must say so, or it reports clean for tools it never read.
                    unreadable.Add($"{toolName} ({method.DeclaringType?.Name}.{method.Name})");
                    continue;
                }

                // Creation always counts. Modification counts only when the signature targets a scene object.
                var mutates = SceneCreation.IsMatch(body)
                    || (SceneModification.IsMatch(body) && TargetsSceneObject(method));
                if (mutates) missing.Add(toolName);
            }

            unreadable.Sort(StringComparer.Ordinal);
            CollectionAssert.IsEmpty(unreadable,
                "This sweep could not read the source of these tools, so it checked nothing about "
                + "them while still reporting a result for every other tool. They are OURS — a "
                + "downstream package's tools are excluded above — so the declaring type has most "
                + "likely been split or renamed and FindDeclaringFiles no longer matches it: "
                + string.Join(", ", unreadable));

            missing.Sort(StringComparer.Ordinal);
            CollectionAssert.IsEmpty(missing,
                "These tools mutate the loaded scene but do not declare SceneOnly = true, so a call "
                + "during play mode silently loses its work with no warning. Add the flag, or — if "
                + "the mutation is incidental (a temp object destroyed again, or saved to disk before "
                + "returning) — add the tool to s_notSceneOnly with that reason: "
                + string.Join(", ", missing));
        }

        [Test]
        public void TheWarningFiresOnlyForSceneOnlyToolsInPlayMode()
        {
            var payload = new JObject { ["created"] = "Cube" }.ToString(Newtonsoft.Json.Formatting.None);

            Assert.IsNull(Warning(McpToolResult.Success(payload), warn: false),
                "a scene-only tool in EDIT mode must not warn — nothing is at risk");
            Assert.IsNotNull(Warning(McpToolResult.Success(payload), warn: true),
                "a scene-only tool in play mode must warn");

            StringAssert.Contains("PLAY MODE", Warning(McpToolResult.Success(payload), warn: true));
            StringAssert.Contains("Asset and script writes are NOT affected",
                Warning(McpToolResult.Success(payload), warn: true),
                "the warning must say what DOES survive, or the model over-corrects and refuses "
                + "useful work — the same reason ToolError.RequireEditMode spells it out");
        }

        /// <summary>The user's scene work is about to be discarded, so the warning must arrive. The payload is never edited, and the warning is its own content block.</summary>
        [Test]
        public void TheWarningNeverCorruptsAPayloadAndNeverGoesMissing()
        {
            // An error created nothing, so there is nothing to lose and nothing to say.
            var err = ToolError.InvalidArgument("nope");
            Assert.AreSame(err, UnityToolRegistration.WithPlayModeWarning(err, warn: true));

            // The model parses structured payloads, so they are never edited, but the warning still arrives.
            foreach (var text in new[] { "[1,2,3]", "{not json at all", "" })
            {
                var r = McpToolResult.Success(text);
                UnityToolRegistration.WithPlayModeWarning(r, warn: true);
                Assert.AreEqual(text, r.Content[0].Text, "structured payload was altered: " + text);
                Assert.IsTrue(
                    r.Content.Skip(1).Any(c => c?.Text != null
                                               && c.Text.Contains(UnityToolRegistration.PlayModeWarningText)),
                    "no warning was delivered for payload: " + text);
            }

            // A TOON table passes allowProseAppend false, and the warning still arrives beside it.
            var toon = McpToolResult.Success("name,count\ncube,3");
            UnityToolRegistration.WithPlayModeWarning(toon, warn: true, allowProseAppend: false);
            Assert.AreEqual("name,count\ncube,3", toon.Content[0].Text);
            Assert.IsTrue(
                toon.Content.Skip(1).Any(c => c?.Text != null
                                              && c.Text.Contains(UnityToolRegistration.PlayModeWarningText)),
                "a TOON table lost its play-mode warning");

            // A second application, as in a nested batch, must not stack duplicates.
            UnityToolRegistration.WithPlayModeWarning(toon, warn: true, allowProseAppend: false);
            Assert.AreEqual(2, toon.Content.Count, "the warning was added twice");
        }

        [Test]
        public void ADelegatedMutationIsNotMissed()
        {
            // cinemachine_add_rotation_composer mutates only through a helper, so the scan must follow helpers.
            var root = FindToolsRoot();
            Assert.IsNotNull(root, "package sources not locatable. This guard READS source, so it asserts nothing until it can — and a skip in a suite this size is indistinguishable from a pass.");

            var tool = new MethodRegistry().ScanAll()
                .FirstOrDefault(t => t.Name == "cinemachine_add_rotation_composer");
            if (tool == null) Assert.Ignore("Cinemachine not installed in this editor.");

            Assert.IsTrue(tool.Method.GetCustomAttribute<McpToolAttribute>()?.SceneOnly == true,
                "the tool must be marked");
            StringAssert.Contains("AddComponent", MethodBody(root, tool.Method),
                "and the scan must reach the mutation through the helper");
        }

        [Test]
        public void AProseResultGetsTheWarningAppended()
        {
            // Some marked tools answer with a plain sentence, and the warning must reach those too.
            var r = McpToolResult.Success("Set 'ModProbe' active = 'True'");
            UnityToolRegistration.WithPlayModeWarning(r, warn: true);

            StringAssert.StartsWith("Set 'ModProbe' active = 'True'", r.Content[0].Text,
                "the tool's own sentence must still come first and unaltered");
            StringAssert.Contains("PLAY MODE", r.Content[0].Text);

            // A second pass must not add a second copy.
            var once = r.Content[0].Text;
            UnityToolRegistration.WithPlayModeWarning(r, warn: true);
            Assert.AreEqual(once, r.Content[0].Text);
        }

        [Test]
        public void AToolThatWordsItsOwnWarningKeepsIt()
        {
            // script_evaluate explains the play mode hazard for its own mechanism, so its note wins over the generic one.
            var own = new JObject { ["playModeWarning"] = "mine, and more specific" }
                .ToString(Newtonsoft.Json.Formatting.None);
            var r = McpToolResult.Success(own);
            UnityToolRegistration.WithPlayModeWarning(r, warn: true);
            Assert.AreEqual("mine, and more specific",
                JObject.Parse(r.Content[0].Text)["playModeWarning"]?.Value<string>());
        }

        // Helpers

        private static string Warning(McpToolResult result, bool warn)
        {
            UnityToolRegistration.WithPlayModeWarning(result, warn);
            var text = result.Content[0].Text;
            if (string.IsNullOrEmpty(text) || text[0] != '{') return null;
            return JObject.Parse(text)["playModeWarning"]?.Value<string>();
        }

        /// <summary>
        /// Read the tool's own body plus the bodies of the same file helpers it calls, followed transitively.
        /// Bodies are brace matched from the signature, so a call in a neighbouring method does not count.
        /// Helper calls match unqualified names only, because a bare name match turns list.Add into a call to an Add tool.
        /// </summary>
        internal static string MethodBody(string toolsRoot, MethodInfo method)
        {
            // Read every partial of the declaring type, since a moved body would otherwise return null.
            var files = FindDeclaringFiles(toolsRoot, method.DeclaringType?.Name);
            if (files.Count == 0) return null;

            string own = "";
            foreach (var f in files)
            {
                var b = TestSourceCache.BodiesNamed(f, method.Name);
                if (b.Length != 0) own += b;
            }
            if (own.Length == 0) return null;

            // Follow helpers across every partial to a fixed point, which also ends on recursion.
            var sb = new System.Text.StringBuilder(own);
            var taken = new HashSet<string> { method.Name };
            var frontier = new List<string> { own };

            while (frontier.Count > 0)
            {
                var next = new List<string>();
                foreach (var text in frontier)
                {
                    foreach (var f in files)
                    {
                        foreach (var kv in TestSourceCache.DeclaredBodies(f))
                        {
                            if (taken.Contains(kv.Key)) continue;
                            if (!TestSourceCache.CallsUnqualified(text, kv.Key)) continue;
                            taken.Add(kv.Key);
                            sb.Append(kv.Value);
                            next.Add(kv.Value);
                        }
                    }
                }
                frontier = next;
            }
            return sb.ToString();
        }

        /// <summary>Concatenate every brace matched body with this name, so a mutation cannot hide in an overload.</summary>
        internal static string BodiesNamed(string src, string name)
        {
            var sb = new System.Text.StringBuilder();
            foreach (Match m in Regex.Matches(src, @"\b" + Regex.Escape(name) + @"\s*\("))
            {
                var body = ExtractBody(src, m.Index);
                if (body != null) sb.Append(body);
            }
            return sb.ToString();
        }

        /// <summary>Brace match a method body, skipping string and char literals and comments. A brace inside a description string would otherwise return prose as the body.</summary>
        internal static string ExtractBody(string src, int fromIndex)
        {
            var open = -1;
            var semiBefore = false;
            for (var i = fromIndex; i < src.Length && open < 0; i++)
            {
                i = SkipLiteralOrComment(src, i);
                if (i >= src.Length) break;
                if (src[i] == ';') { semiBefore = true; break; }
                if (src[i] == '{') open = i;
            }
            // An expression-bodied member or a call site rather than a declaration.
            if (open < 0 || semiBefore) return null;

            var depth = 0;
            for (var i = open; i < src.Length; i++)
            {
                i = SkipLiteralOrComment(src, i);
                if (i >= src.Length) break;
                if (src[i] == '{') depth++;
                else if (src[i] == '}')
                {
                    depth--;
                    if (depth == 0) return src.Substring(open, i - open + 1);
                }
            }
            return null;
        }

        /// <summary>Skip a literal or comment that starts at i to its last character, so the caller's i++ lands past it.</summary>
        private static int SkipLiteralOrComment(string src, int i)
        {
            if (i >= src.Length) return i;
            var c = src[i];

            if (c == '/' && i + 1 < src.Length && src[i + 1] == '/')
            {
                var nl = src.IndexOf('\n', i);
                return nl < 0 ? src.Length : nl;
            }
            if (c == '/' && i + 1 < src.Length && src[i + 1] == '*')
            {
                var end = src.IndexOf("*/", i + 2, StringComparison.Ordinal);
                return end < 0 ? src.Length : end + 1;
            }
            // In a verbatim string "" is an escaped quote and backslashes are literal.
            var verbatim = c == '@' && i + 1 < src.Length && src[i + 1] == '"';
            var interpolatedVerbatim = c == '$' && i + 2 < src.Length && src[i + 1] == '@' && src[i + 2] == '"';
            if (verbatim || interpolatedVerbatim)
            {
                var j = i + (interpolatedVerbatim ? 3 : 2);
                while (j < src.Length)
                {
                    if (src[j] == '"')
                    {
                        if (j + 1 < src.Length && src[j + 1] == '"') { j += 2; continue; }
                        return j;
                    }
                    j++;
                }
                return src.Length;
            }
            if (c == '"' || (c == '$' && i + 1 < src.Length && src[i + 1] == '"'))
            {
                var j = i + (c == '$' ? 2 : 1);
                while (j < src.Length)
                {
                    if (src[j] == '\\') { j += 2; continue; }
                    if (src[j] == '"') return j;
                    j++;
                }
                return src.Length;
            }
            if (c == '\'')
            {
                var j = i + 1;
                while (j < src.Length)
                {
                    if (src[j] == '\\') { j += 2; continue; }
                    if (src[j] == '\'') return j;
                    j++;
                }
                return src.Length;
            }
            return i;
        }

        /// <summary>Check whether this package declares the tool. Source sweeps read only this package's tree, so another package's tools are out of scope.</summary>
        internal static bool IsThisPackagesTool(MethodInfo method)
        {
            var asm = method?.DeclaringType?.Assembly.GetName().Name;
            return asm != null && asm.StartsWith("com.maxymum.mcp", StringComparison.Ordinal);
        }

        /// <summary>Find every file declaring typeName, both TypeName.cs and each TypeName.Something.cs partial, so splitting a class keeps its members in every sweep.</summary>
        internal static IReadOnlyList<string> FindDeclaringFiles(string toolsRoot, string typeName)
        {
            if (string.IsNullOrEmpty(typeName)) return System.Array.Empty<string>();
            var found = new List<string>();
            foreach (var path in TestSourceCache.Files(toolsRoot, typeName + "*.cs"))
            {
                var name = System.IO.Path.GetFileName(path);
                if (name == typeName + ".cs"
                    || name.StartsWith(typeName + ".", System.StringComparison.Ordinal))
                    found.Add(path);
            }
            found.Sort(System.StringComparer.Ordinal);
            return found;
        }

        internal static string FindToolsRoot()
        {
            var pkg = UnityEditor.PackageManager.PackageInfo.FindForAssembly(
                typeof(UnityToolRegistration).Assembly);
            var roots = new List<string>();
            if (!string.IsNullOrEmpty(pkg?.resolvedPath)) roots.Add(pkg.resolvedPath);
            roots.Add(Path.GetFullPath("Packages/com.maxymum.mcp"));

            foreach (var root in roots)
            {
                var dir = Path.Combine(root, "Editor", "Tools");
                if (Directory.Exists(dir)) return dir;
            }
            return null;
        }
    }
}
