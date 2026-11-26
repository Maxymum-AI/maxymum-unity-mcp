// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity;
using UnityEditor.Compilation;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Find the file and line that declare a type or member.</summary>
    /// <remarks>Reflection decides what exists, and the declaring assembly's source files say where. Only files that mention the type's name are scanned.</remarks>
    internal static partial class ScriptTools
    {
        sealed class FoundDeclaration
        {
            public string Path, LineText;
            public CSharpDeclarations.Declaration Declaration;
        }

        const BindingFlags DeclaredMembers =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        [McpTool("Where a type or member is declared: file, line and column, read from the project's source. symbol is 'Type', 'Namespace.Type', 'Outer.Inner' or 'Type.Member'; a method gives every overload, and an inherited member is found in the type that declares it. A bare name several types share means the project's own one (the others are listed in alsoNamed); with two of its own, or none and several others, it asks for the full name. A type also gets an outline of its members with kind and line, paged with offset/limit. Reflection decides what exists, so the type must be compiled (a script written since the last compile is not known yet; script_find_in_file searches text). A type from a compiled assembly with no source in the project (UnityEngine, a DLL) has no lines. Read fresh each call. Read-only.")]
        public static object FindSymbol(
            [McpDescription("'PlayerController', 'Game.PlayerController', 'Outer.Inner' or 'PlayerController.Jump'")] string symbol,
            [McpDescription("Outline entries to skip, for paging (type queries)")] [McpRange(0, 1_000_000)] int offset = 0,
            [McpDescription("Outline entries to return (type queries)")] [McpRange(1, 1000)] int limit = 200)
        {
            if (string.IsNullOrWhiteSpace(symbol)) return ToolError.InvalidArgument("symbol is empty");
            var readings = ResolveCandidates(symbol.Trim(), out var typeWithoutMember);
            if (readings.Count == 0)
                return typeWithoutMember != null
                    ? ToolError.NotFound("Member", symbol,
                        hint: $"{typeWithoutMember.Name} and its base types declare no such member. Its own members: "
                              + string.Join(", ", MemberNames(typeWithoutMember).Take(40)) + ".")
                    : ToolError.NotFound("Type", symbol,
                        hint: "This answers about COMPILED types: a script written since the last compile is not known yet "
                              + "(script_find_in_file searches its text). reflection_list_types lists the types that exist.");

            var pipeline = CompilationPipeline.GetAssemblies(AssembliesType.Editor);
            var (type, memberName) = readings[0];
            List<string> alsoNamed = null;
            if (readings.Count > 1)
            {
                // The project's own type wins. Two of its own, or several from elsewhere, are left to the caller.
                var own = OwnAssemblies(pipeline);
                var mine = readings.Where(r => own.Contains(r.type.Assembly.GetName().Name)).ToList();
                if (mine.Count != 1)
                    return ToolError.InvalidArgument(
                        $"'{symbol}' names {readings.Count} types: "
                        + string.Join(", ", readings.Select(r => r.type.FullName).Distinct().Take(20))
                        + ". Pass the full name of the one meant.");
                (type, memberName) = mine[0];
                alsoNamed = readings.Where(r => r.type != type).Select(r => r.type.FullName).Distinct().ToList();
            }

            List<FoundDeclaration> Scan(Type t)
            {
                var name = t.Assembly.GetName().Name;
                var sources = pipeline.FirstOrDefault(a => a.name == name)?.sourceFiles;
                return sources == null ? null : ScanSources(sources, SimpleName(t));
            }

            if (memberName == null)
            {
                var found = Scan(type);
                var key = ReflectionKey(type);
                var declarations = (found ?? new List<FoundDeclaration>()).Where(f => f.Declaration.FullName == key).Select(Location).ToList();
                var outline = (found ?? new List<FoundDeclaration>()).Where(f => f.Declaration.Container == key)
                    .OrderBy(f => f.Path, StringComparer.Ordinal).ThenBy(f => f.Declaration.Line).ToList();
                var page = outline.Skip(offset).Take(limit).Select(f => new
                {
                    name = f.Declaration.Name, kind = f.Declaration.Kind, path = f.Path, line = f.Declaration.Line,
                }).ToList();
                return new
                {
                    symbol,
                    type = type.FullName,
                    assembly = type.Assembly.GetName().Name,
                    kind = KindOf(type),
                    alsoNamed,
                    declarations,
                    members = new { totalCount = outline.Count, offset, truncated = offset + page.Count < outline.Count, items = page },
                    note = found == null ? NoSourceNote(type)
                        : declarations.Count == 0 ? "No declaration of it in its assembly's source: it is generated (a source generator or the compiler)." : null,
                };
            }

            var declaring = DeclaringType(type, memberName, out var memberKind);

            var inDeclaring = Scan(declaring);
            var declaringKey = ReflectionKey(declaring);
            var locations = (inDeclaring ?? new List<FoundDeclaration>())
                .Where(f => f.Declaration.Container == declaringKey && NamesMember(f.Declaration, memberName, declaring))
                .Select(Location).ToList();
            return new
            {
                symbol,
                type = type.FullName,
                assembly = type.Assembly.GetName().Name,
                member = memberName,
                memberKind,
                declaringType = declaring.FullName,
                alsoNamed,
                locations,
                note = inDeclaring == null ? NoSourceNote(declaring)
                    : locations.Count == 0 ? "No declaration of it in the source: it is generated (a record's members, a source generator)." : null,
            };
        }

        static object Location(FoundDeclaration f) => new
        {
            path = f.Path, line = f.Declaration.Line, column = f.Declaration.Column, kind = f.Declaration.Kind, text = f.LineText,
        };

        static string NoSourceNote(Type type) =>
            $"{type.FullName} is compiled into {type.Assembly.GetName().Name}, which has no source in this project, so there are no lines to give.";

        /// <summary>List every reading of a dotted symbol as a type plus an optional member.</summary>
        /// <remarks>A bare type name matches every loaded type of that name. typeWithoutMember is a type that matched when its member did not.</remarks>
        internal static List<(Type type, string member)> ResolveCandidates(string symbol, out Type typeWithoutMember)
        {
            typeWithoutMember = null;
            var paren = symbol.IndexOf('(');
            if (paren >= 0) symbol = symbol.Substring(0, paren);
            var segments = symbol.Replace('+', '.').Split('.').Where(s => s.Length > 0).ToArray();
            var readings = new List<(Type, string)>();
            if (segments.Length == 0) return readings;
            for (var k = segments.Length; k >= 2; k--)
            {
                var type = ToolHelpers.FindType(string.Join(".", segments.Take(k)));
                if (type != null && Walk(type, segments, k, readings, ref typeWithoutMember)) return readings;
            }
            foreach (var type in TypesNamed(segments[0]))
                Walk(type, segments, 1, readings, ref typeWithoutMember);
            return readings;
        }

        static bool Walk(Type type, string[] segments, int i, List<(Type, string)> readings, ref Type typeWithoutMember)
        {
            for (; i < segments.Length; i++)
            {
                var nested = type.GetNestedType(segments[i], BindingFlags.Public | BindingFlags.NonPublic);
                if (nested == null) break;
                type = nested;
            }
            if (i == segments.Length) { readings.Add((type, null)); return true; }
            if (i != segments.Length - 1) return false;
            if (DeclaringType(type, segments[i], out _) != null) { readings.Add((type, segments[i])); return true; }
            typeWithoutMember = typeWithoutMember ?? type;
            return false;
        }

        /// <summary>List every loaded type with this simple name.</summary>
        static List<Type> TypesNamed(string name)
        {
            var found = new List<Type>();
            foreach (var assembly in LoadedAssemblies.All())
            {
                Type[] types;
                try { types = assembly.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { types = ex.Types; }
                foreach (var t in types)
                    if (t != null && (t.Name == name || t.Name.StartsWith(name + "`", StringComparison.Ordinal))) found.Add(t);
            }
            return found;
        }

        /// <summary>Collect the assemblies compiled from Assets and embedded or local packages.</summary>
        static HashSet<string> OwnAssemblies(UnityEditor.Compilation.Assembly[] pipeline)
        {
            var roots = AssetDependencyIndex.ProjectRoots();
            return new HashSet<string>(pipeline
                .Where(a => a.sourceFiles != null && a.sourceFiles.Any(f => roots.Any(r => McpPaths.IsUnderAssetFolder(f, r))))
                .Select(a => a.name), StringComparer.Ordinal);
        }

        /// <summary>Find the type or base type that declares a member.</summary>
        static Type DeclaringType(Type type, string member, out string kind)
        {
            kind = null;
            var reflectionName = member == "this" ? "Item" : member;
            for (var t = type; t != null; t = t.BaseType)
            {
                if ((member == ".ctor" || member == SimpleName(t)) && t.GetConstructors(DeclaredMembers).Length > 0)
                {
                    kind = "constructor";
                    return t;
                }
                var members = t.GetMember(reflectionName, DeclaredMembers);
                if (members.Length == 0) continue;
                kind = KindOfMember(members[0]);
                return t;
            }
            return null;
        }

        static bool NamesMember(CSharpDeclarations.Declaration d, string member, Type declaring)
        {
            if (member == ".ctor" || member == SimpleName(declaring)) return d.Kind == "constructor";
            if (member == "Finalize") return d.Kind == "finalizer";
            if (member == "this" || member == "Item") return d.Kind == "indexer";
            return d.Name == member && d.FullName == null && d.Kind != "constructor" && d.Kind != "finalizer";
        }

        static string KindOfMember(MemberInfo member)
        {
            switch (member)
            {
                case MethodInfo _: return "method";
                case PropertyInfo p: return p.GetIndexParameters().Length > 0 ? "indexer" : "property";
                case FieldInfo f: return f.DeclaringType != null && f.DeclaringType.IsEnum ? "enumMember" : "field";
                case EventInfo _: return "event";
                case ConstructorInfo _: return "constructor";
                case Type t: return KindOf(t);
            }
            return member.MemberType.ToString().ToLowerInvariant();
        }

        static string KindOf(Type type)
        {
            if (type.IsEnum) return "enum";
            if (type.IsInterface) return "interface";
            if (typeof(Delegate).IsAssignableFrom(type)) return "delegate";
            if (type.IsValueType) return "struct";
            return "class";
        }

        static IEnumerable<string> MemberNames(Type type) =>
            type.GetMembers(DeclaredMembers)
                .Where(m => !(m is MethodBase method && method.IsSpecialName) && !m.Name.StartsWith("<", StringComparison.Ordinal))
                .Select(m => m.Name).Distinct().OrderBy(n => n, StringComparer.Ordinal);

        /// <summary>Get reflection's full name for a declaration's generic definition, such as "Ns.Outer`1+Inner".</summary>
        static string ReflectionKey(Type type) => (type.IsGenericType ? type.GetGenericTypeDefinition() : type).FullName;

        static string SimpleName(Type type)
        {
            var tick = type.Name.IndexOf('`');
            return tick < 0 ? type.Name : type.Name.Substring(0, tick);
        }

        /// <summary>Collect the declarations in every source file that mentions a name.</summary>
        static List<FoundDeclaration> ScanSources(IEnumerable<string> sources, string name)
        {
            var found = new List<FoundDeclaration>();
            foreach (var path in sources)
            {
                string text;
                try { text = File.ReadAllText(FileOnDisk(path)); }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                if (text.IndexOf(name, StringComparison.Ordinal) < 0) continue;
                var lines = text.Split('\n');
                foreach (var d in CSharpDeclarations.Scan(text))
                {
                    var line = d.Line - 1 < lines.Length ? lines[d.Line - 1].Trim() : "";
                    found.Add(new FoundDeclaration { Path = path, Declaration = d, LineText = line.Length > 200 ? line.Substring(0, 200) : line });
                }
            }
            return found;
        }

        /// <summary>Map a project path to its file on disk, where a package's files sit at its resolved path.</summary>
        internal static string FileOnDisk(string assetPath)
        {
            if (!assetPath.StartsWith("Packages/", StringComparison.Ordinal)) return assetPath;
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(assetPath);
            return package == null
                ? assetPath
                : Path.Combine(package.resolvedPath, assetPath.Substring(package.assetPath.Length).TrimStart('/'));
        }
    }
}
