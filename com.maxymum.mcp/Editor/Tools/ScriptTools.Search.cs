// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Find scripts by folder, by text and by compiled type.</summary>
    /// <remarks>script_find_by_type reads loaded assemblies, so a script written but not yet compiled is not found there.</remarks>
    internal static partial class ScriptTools
    {
        [McpTool("List all C# scripts in the project or a folder. Capped (limit, default 500); paginate with offset. Returns { scripts, totalCount, returned, offset, truncated }.")]
        public static object List(
            [McpDescription("Folder to search (default 'Assets')")] string folder = "Assets",
            [McpDescription("Max scripts to return")] int limit = 500,
            [McpDescription("Scripts to skip (pagination)")] int offset = 0)
        {
            if (limit < 0) limit = 0;
            if (offset < 0) offset = 0;
            // FindAssets logs a console error for a missing folder.
            var folderError = ToolError.ValidateSearchFolder(ref folder);
            if (folderError != null) return folderError;

            // Collect every match before paging, so totalCount stays exact.
            var all = AssetDatabase.FindAssets("t:MonoScript", new[] { folder })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(path => path.EndsWith(".cs"))
                .ToArray();

            var scripts = all
                .Skip(offset)
                .Take(limit)
                .Select(path => new
                {
                    path,
                    name = Path.GetFileNameWithoutExtension(path)
                })
                .ToArray();

            return new
            {
                scripts,
                totalCount = all.Length,
                returned = scripts.Length,
                offset,
                truncated = offset + scripts.Length < all.Length
            };
        }

        // Content search
        // Text search for a client without its own file search. Pair it with script_read and script_update or script_replace_text.

        /// <summary>How long one line may take a pattern before the search gives up on it.</summary>
        private const int PatternTimeoutSeconds = 2;

        [McpTool("Search text files for a literal substring or regex, like grep. By default it searches the project's own sources: Assets/ and every embedded or local package (Packages/<name>/...); a path or glob under Packages/<name>/ searches that package, installed ones included, and any other path is read as under Assets/. File types: .cs, shaders (.shader .hlsl .cginc .compute), UI Toolkit (.uss .uxml) and assembly definitions (.asmdef .asmref), unless fileTypes narrows it. The files are read in the background, so the editor keeps running. Returns paginated { totalMatches, returned, offset, truncated, filesSearched, roots, matches:[{path, line, column, text, context?}] }; one match per line. Files over ~2MB are skipped. Pair with script_read + script_update for a read→search→edit loop.")]
        public static async Task<object> FindInFile(
            [McpDescription("Text or regex to search for")] string query,
            [McpDescription("Treat query as a .NET regular expression instead of a literal substring")] bool regex = false,
            [McpDescription("Case-sensitive match (default false)")] bool caseSensitive = false,
            [McpDescription("Limit to a file, folder or glob, e.g. 'Assets/Scripts', 'Assets/Scripts/**/*.cs' or 'Packages/com.company.tools/**'. Default: Assets/ and the project's own packages.")] string pathGlob = null,
            [McpDescription("Max matches to return")] int maxResults = 100,
            [McpDescription("Matches to skip (pagination)")] int offset = 0,
            [McpDescription("Lines of surrounding context to include with each match")] int contextLines = 0,
            [McpDescription("File types to search, as extensions without the dot, e.g. [\"cs\"]. Default: cs, shader, hlsl, cginc, compute, uss, uxml, asmdef, asmref.")] string[] fileTypes = null,
            System.Threading.CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(query))
                return ToolError.InvalidArgument("query is empty");
            if (maxResults < 0) maxResults = 0;
            if (offset < 0) offset = 0;
            if (contextLines < 0) contextLines = 0;

            // A bad regex gets its own hint.
            Regex compiledRegex = null;
            if (regex)
            {
                var options = RegexOptions.CultureInvariant;
                if (!caseSensitive) options |= RegexOptions.IgnoreCase;
                try
                {
                    compiledRegex = new Regex(query, options, TimeSpan.FromSeconds(PatternTimeoutSeconds));
                }
                catch (ArgumentException ex)
                {
                    return ToolError.InvalidArgument($"Invalid regex pattern: {ex.Message}",
                        hint: "Fix the pattern, or set regex=false to search for the text literally.");
                }
            }

            var extensions = new HashSet<string>(
                (fileTypes == null || fileTypes.Length == 0 ? TextSearch.DefaultFileTypes : fileTypes)
                    .Select(e => (e ?? "").Trim().TrimStart('.')).Where(e => e.Length > 0),
                StringComparer.OrdinalIgnoreCase);
            if (extensions.Count == 0)
                return ToolError.InvalidArgument("fileTypes", string.Join(",", fileTypes), hint: "Extensions without the dot, e.g. [\"cs\", \"shader\"].");

            // Ask the Package Manager for the folders on the main thread. The reading runs in the background.
            var (roots, filter, scopeError) = TextSearch.Scope(pathGlob, Application.dataPath, TextSearch.InstalledPackages());
            if (scopeError != null)
                return ToolError.NotFound("Search path", pathGlob, hint: scopeError);

            var spec = new TextSearch.Spec
            {
                Query = query, Regex = compiledRegex, ContextLines = contextLines, Extensions = extensions,
                Comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase,
            };
            List<TextSearch.Hit> hits;
            int filesSearched;
            try
            {
                (hits, filesSearched) = await Task.Run(() => TextSearch.Scan(roots, filter, spec, cancellationToken), cancellationToken).ConfigureAwait(false);
            }
            catch (RegexMatchTimeoutException)
            {
                return ToolError.InvalidArgument("query", query,
                    hint: $"The pattern took more than {PatternTimeoutSeconds}s on one line, so the search was stopped. Simplify it (avoid nested quantifiers such as (a+)+), or search literally.");
            }

            var page = hits.Skip(offset).Take(maxResults).Select(h =>
            {
                var entry = new JObject { ["path"] = h.Path, ["line"] = h.Line, ["column"] = h.Column, ["text"] = h.Text };
                if (h.Context != null)
                    entry["context"] = new JArray(h.Context.Select(c => new JObject { ["line"] = c.line, ["text"] = c.text }));
                return entry;
            }).ToList();

            return new
            {
                totalMatches = hits.Count,
                returned = page.Count,
                offset,
                truncated = offset + page.Count < hits.Count,
                filesSearched,
                roots = roots.Select(r => r.Display).ToList(),
                matches = page,
            };
        }

        [McpTool("Find script asset(s) that define a class by type name. Works for MonoBehaviour, ScriptableObject, and plain C# classes in .cs under the project. Returns path/guid/namespace/assembly per match (usually one; multiple for partials).")]
        public static object FindByType(
            [McpDescription("Simple ('PlayerController') or fully-qualified ('Game.Player.PlayerController')")] string typeName)
        {
            if (string.IsNullOrEmpty(typeName))
                return ToolError.InvalidArgument("typeName is empty");

            var type = ToolHelpers.FindType(typeName);
            if (type == null)
            {
                // Only compiled types resolve, so point at a file on disk whose compile has not landed.
                var guess = FindScriptFileByTypeName(typeName);
                return ToolError.NotFound("Type", typeName,
                    hint: guess != null
                        ? $"No COMPILED type by that name — but '{guess}' exists on disk, so it is "
                          + "probably written and not yet recompiled. Read it (script_read) or call "
                          + "asset_refresh / script_compile_check before concluding it is missing; do "
                          + "NOT rewrite it."
                        : "This answers about COMPILED types only. If a script was just written, its "
                          + "type does not exist until Unity recompiles — check the file with "
                          + "script_read / script_list before deciding it was never created. "
                          + "Otherwise use reflection_list_types or scriptableobject_list_subclasses to list what exists.");
            }

            // Narrow to MonoScripts whose file name holds the type name, then confirm with GetClass().
            var matches = CollectMatches(type, AssetDatabase.FindAssets("t:MonoScript " + type.Name));

            // Scan every MonoScript when no file name holds the type name.
            if (matches.Count == 0)
                matches = CollectMatches(type, AssetDatabase.FindAssets("t:MonoScript"));

            return new
            {
                typeName = type.Name,
                fullName = type.FullName,
                assembly = type.Assembly.GetName().Name,
                matches
            };
        }

        /// <summary>Find an uncompiled .cs file that could define a type, for the NotFound hint.</summary>
        internal static string FindScriptFileByTypeName(string typeName)
        {
            if (string.IsNullOrEmpty(typeName)) return null;
            var simple = typeName;
            var dot = simple.LastIndexOf('.');
            if (dot >= 0 && dot < simple.Length - 1) simple = simple.Substring(dot + 1);

            foreach (var guid in AssetDatabase.FindAssets("t:MonoScript " + simple))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path) || !path.EndsWith(".cs")) continue;
                if (!string.Equals(Path.GetFileNameWithoutExtension(path), simple, StringComparison.Ordinal)) continue;

                // A package's files sit at its resolved path, and only an embedded or local package is editable.
                var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(path);
                var editable = package == null
                    || package.source == UnityEditor.PackageManager.PackageSource.Embedded
                    || package.source == UnityEditor.PackageManager.PackageSource.Local;
                if (!editable) continue;
                var file = FileOnDisk(path);
                string source;
                try { source = File.ReadAllText(file); }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                if (CouldDefine(typeName, path, source, editable)) return path;
            }
            return null;
        }

        /// <summary>Check whether a script could be the uncompiled definition of a type.</summary>
        /// <remarks>It is a text check, so a declaration inside a comment passes.</remarks>
        internal static bool CouldDefine(string typeName, string assetPath, string source, bool editable)
        {
            if (!editable || string.IsNullOrEmpty(typeName) || string.IsNullOrEmpty(source)) return false;
            var dot = typeName.LastIndexOf('.');
            if (dot == typeName.Length - 1) return false;
            var simple = dot >= 0 ? typeName.Substring(dot + 1) : typeName;
            var qualifier = dot > 0 ? typeName.Substring(0, dot) : null;
            if (!string.Equals(Path.GetFileNameWithoutExtension(assetPath), simple, StringComparison.Ordinal)) return false;
            if (!Regex.IsMatch(source, @"\b(class|struct|interface|enum|record)\s+" + Regex.Escape(simple) + @"\b")) return false;
            if (qualifier == null) return true;
            foreach (Match m in Regex.Matches(source, @"\bnamespace\s+([A-Za-z_][\w.]*)"))
                if (m.Groups[1].Value == qualifier) return true;
            return false;
        }

        static List<object> CollectMatches(System.Type type, string[] guids)
        {
            var matches = new List<object>();
            foreach (var guid in guids)
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (!path.EndsWith(".cs")) continue;

                var mono = AssetDatabase.LoadAssetAtPath<MonoScript>(path);
                if (mono == null) continue;
                if (mono.GetClass() != type) continue;

                matches.Add(new
                {
                    path,
                    guid,
                    className = mono.GetClass()?.Name
                });
            }
            return matches;
        }
    }
}
