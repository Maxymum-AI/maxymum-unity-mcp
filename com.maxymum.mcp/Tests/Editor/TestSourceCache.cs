// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Source tree reads, cached for the life of the AppDomain.
    /// Importing a .cs file reloads the domain and clears these statics, so a cached file is never stale.
    /// </summary>
    [AutoStaticsCleanup]
    internal static partial class TestSourceCache
    {
        private static readonly Dictionary<string, string> s_text =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string[]> s_listings =
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Dictionary<string, string>> s_declared =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> s_bodies =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Regex> s_callRe =
            new Dictionary<string, Regex>(StringComparer.Ordinal);

        /// <summary>Read a file's text once and cache it.</summary>
        internal static string Text(string path)
        {
            if (!s_text.TryGetValue(path, out var text))
                s_text[path] = text = File.ReadAllText(path);
            return text;
        }

        /// <summary>List files under a directory recursively, cached.</summary>
        internal static string[] Files(string directory, string pattern)
        {
            var key = directory + "\0" + pattern;
            if (!s_listings.TryGetValue(key, out var files))
                s_listings[key] = files = Directory.GetFiles(directory, pattern, SearchOption.AllDirectories);
            return files;
        }

        /// <summary>Cache SceneOnlyToolTests.BodiesNamed for one file, keyed by path and name.</summary>
        internal static string BodiesNamed(string path, string name)
        {
            var key = path + "\0" + name;
            if (!s_bodies.TryGetValue(key, out var body))
                s_bodies[key] = body = SceneOnlyToolTests.BodiesNamed(Text(path), name);
            return body;
        }

        /// <summary>Map every method declared in a file to its body, the first declaration winning.</summary>
        /// <remarks>The pattern accepts static with no access modifier, which a same file helper often has.</remarks>
        internal static IReadOnlyDictionary<string, string> DeclaredBodies(string path)
        {
            if (s_declared.TryGetValue(path, out var declared)) return declared;

            var src = Text(path);
            declared = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match d in Regex.Matches(src,
                @"^\s+(?:public|internal|private|protected|static)[^\n(]*?\s(\w+)\s*\(", RegexOptions.Multiline))
            {
                var name = d.Groups[1].Value;
                if (declared.ContainsKey(name)) continue;
                var body = SceneOnlyToolTests.ExtractBody(src, d.Index);
                if (body != null) declared[name] = body;
            }

            s_declared[path] = declared;
            return declared;
        }

        /// <summary>Check whether a body calls a name without a qualifier, so list.Add does not match a tool method named Add.</summary>
        internal static bool CallsUnqualified(string body, string name)
        {
            if (!s_callRe.TryGetValue(name, out var re))
                s_callRe[name] = re = new Regex(@"(?<![.\w])" + Regex.Escape(name) + @"\s*\(", RegexOptions.Compiled);
            return re.IsMatch(body);
        }

        /// <summary>Concatenate Foo.cs and every Foo.*.cs beside it.</summary>
        /// <remarks>Keying a source guard on the type means splitting the class into partials cannot weaken it.</remarks>
        internal static string AllPartsOf(string directory, string typeName)
        {
            var sb = new System.Text.StringBuilder();
            int found = 0;
            foreach (var path in Files(directory, typeName + "*.cs"))
            {
                var name = Path.GetFileName(path);
                // Match Foo.cs and partials such as Foo.Part.cs, but not FooBar.cs.
                if (name != typeName + ".cs" && !name.StartsWith(typeName + ".", StringComparison.Ordinal)) continue;
                sb.Append(Text(path)).Append('\n');
                found++;
            }
            if (found == 0)
                throw new FileNotFoundException($"No source file for type '{typeName}' under {directory} — a guard reading this would assert nothing.");
            return sb.ToString();
        }

        /// <summary>Extract the bodies of regular, verbatim and interpolated string literals.</summary>
        /// <remarks>Comments are skipped, because prose that discusses a rename would fail the registry spelling.</remarks>
        internal static IEnumerable<string> StringLiterals(string src)
        {
            const char q = '"';
            int i = 0;
            while (i < src.Length)
            {
                char c = src[i];

                if (c == '/' && i + 1 < src.Length && src[i + 1] == '/')
                {
                    while (i < src.Length && src[i] != '\n') i++;
                    continue;
                }
                if (c == '/' && i + 1 < src.Length && src[i + 1] == '*')
                {
                    i += 2;
                    while (i + 1 < src.Length && !(src[i] == '*' && src[i + 1] == '/')) i++;
                    i += 2;
                    continue;
                }
                // In a verbatim string, "" is an escaped quote.
                if (c == '@' && i + 1 < src.Length && src[i + 1] == q)
                {
                    i += 2;
                    var start = i;
                    while (i < src.Length)
                    {
                        if (src[i] == q)
                        {
                            if (i + 1 < src.Length && src[i + 1] == q) { i += 2; continue; }
                            break;
                        }
                        i++;
                    }
                    yield return src.Substring(start, Math.Min(i, src.Length) - start);
                    i++;
                    continue;
                }
                if (c == q)
                {
                    i++;
                    var start = i;
                    while (i < src.Length)
                    {
                        if (src[i] == '\\') { i += 2; continue; }
                        if (src[i] == q || src[i] == '\n') break;
                        i++;
                    }
                    yield return src.Substring(start, Math.Min(i, src.Length) - start);
                    i++;
                    continue;
                }
                i++;
            }
        }
    }
}
