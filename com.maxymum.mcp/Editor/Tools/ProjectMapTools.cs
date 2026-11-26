// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Map the project for a model that has not seen it, read fresh from Unity on every call.</summary>
    /// <remarks>The project's own code is Assets/ plus every embedded or local package.</remarks>
    [McpToolGroup("Project")]
    [NoAutoStaticsCleanup]
    internal static class ProjectMapTools
    {
        public enum MapSection { Summary, Types }
        public enum TypeKind { Any, MonoBehaviour, ScriptableObject, EditorWindow, Editor, Class, Struct, Interface, Enum }

        [McpTool("The project at a glance, read fresh from Unity. section=summary (default): the project's own code — every assembly in Assets/ or an embedded or local package, with its folder, kind (runtime, editor or tests), script and type counts, main namespaces and the project assemblies it references — plus assets by kind and by top-level folder, the scenes in the build, and the packages the project owns. section=types: the types of those assemblies with kind, base type and script, filtered by assembly, namespacePrefix, kind or search, and paged. Call it first in a project you do not know. Read-only.")]
        public static object GetMap(
            [McpDescription("What to return: summary (the overview) or types (every type, paged)")] MapSection section = MapSection.Summary,
            [McpDescription("section=types: only this assembly, e.g. 'Assembly-CSharp'")] string assembly = null,
            [McpDescription("section=types: only namespaces starting with this")] string namespacePrefix = null,
            [McpDescription("section=types: only this kind")] TypeKind kind = TypeKind.Any,
            [McpDescription("section=types: only type names containing this (case-insensitive)")] string search = null,
            [McpDescription("Entries to skip, for paging (assemblies in summary, types in types)")] [McpRange(0, 1_000_000)] int offset = 0,
            [McpDescription("Entries to return (assemblies in summary, types in types)")] [McpRange(1, 1000)] int limit = 50)
        {
            var owned = OwnedPackages();
            var code = OwnAssemblies(owned);
            return section == MapSection.Types
                ? Types(code, assembly, namespacePrefix, kind, search, offset, limit)
                : Summary(code, owned, offset, limit);
        }

        [McpContext("project_map", "Project Map",
            Description = "A few lines on the project's own code (its largest assemblies and where they live), assets by kind and folder, the build scenes and the packages it owns. project_get_map gives the whole map.")]
        public static McpContextResult MapContext()
        {
            var owned = OwnedPackages();
            var code = OwnAssemblies(owned).OrderByDescending(a => a.SourceFiles.Length).ThenBy(a => a.Name, StringComparer.Ordinal).ToList();
            var (byKind, folders, _, total, _) = CountAssets();
            var sb = new System.Text.StringBuilder();
            void Line(string s) => sb.Append(sb.Length == 0 ? "" : ((char)10).ToString()).Append(s);
            Line($"Code: {code.Count} assemblies, {code.Sum(a => a.SourceFiles.Length)} scripts.");
            foreach (var a in code.Take(8)) Line($"- {a.Name} ({a.Kind}, {a.Folder}, {a.SourceFiles.Length} scripts)");
            if (code.Count > 8) Line($"- and {code.Count - 8} more");
            Line($"Assets: {total} ({string.Join(", ", byKind.Where(k => k.Value > 0).OrderByDescending(k => k.Value).Select(k => k.Value + " " + k.Key))})");
            if (folders.Count > 0) Line("Top folders: " + string.Join(", ", folders.Take(8).Select(f => f.path + " " + f.assets)));
            Line("Scenes in the build: " + (EditorBuildSettings.scenes.Length == 0 ? "none" : string.Join(", ", EditorBuildSettings.scenes.Select(s => s.path + (s.enabled ? "" : " (off)")))));
            if (owned.Count > 0) Line("Own packages: " + string.Join(", ", owned.Select(p => p.name)));
            Line("project_get_map gives the whole map; section=types lists every type with its script.");
            return McpContextResult.FromText(sb.ToString());
        }

        // The project's own code

        internal sealed class CodeAssembly
        {
            public string Name, Kind, Folder;
            public string[] SourceFiles;
            public List<string> References = new List<string>();
            public List<TypeEntry> Types = new List<TypeEntry>();
        }

        internal sealed class TypeEntry
        {
            public string Name, Namespace, Assembly, Kind, BaseType, Script;
        }

        static List<UnityEditor.PackageManager.PackageInfo> OwnedPackages() =>
            UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages()
                .Where(p => p.source == UnityEditor.PackageManager.PackageSource.Embedded || p.source == UnityEditor.PackageManager.PackageSource.Local)
                .OrderBy(p => p.name, StringComparer.Ordinal).ToList();

        static List<CodeAssembly> OwnAssemblies(List<UnityEditor.PackageManager.PackageInfo> owned)
        {
            var prefixes = owned.Select(p => "Packages/" + p.name + "/").ToList();
            bool Own(string path) => path.StartsWith("Assets/", StringComparison.Ordinal) || prefixes.Any(p => path.StartsWith(p, StringComparison.Ordinal));

            var pipeline = CompilationPipeline.GetAssemblies(AssembliesType.Editor)
                .Where(a => a.sourceFiles != null && a.sourceFiles.Any(Own)).ToList();
            var ownNames = new HashSet<string>(pipeline.Select(a => a.name), StringComparer.Ordinal);
            var loaded = LoadedAssemblies.All()
                .GroupBy(a => a.GetName().Name).ToDictionary(g => g.Key, g => g.First());

            var result = new List<CodeAssembly>();
            foreach (var a in pipeline)
            {
                var entry = new CodeAssembly
                {
                    Name = a.name,
                    SourceFiles = a.sourceFiles,
                    Folder = CommonFolder(a.sourceFiles),
                    Kind = IsTestAssembly(a) ? "tests" : (a.flags & AssemblyFlags.EditorAssembly) != 0 ? "editor" : "runtime",
                };
                entry.References.AddRange(a.assemblyReferences.Select(r => r.name).Where(ownNames.Contains).OrderBy(n => n, StringComparer.Ordinal));
                if (loaded.TryGetValue(a.name, out var compiled)) entry.Types.AddRange(TypesOf(compiled, a));
                result.Add(entry);
            }
            return result;
        }

        /// <summary>Apply Unity's test assembly rule to an assembly's .asmdef.</summary>
        /// <remarks>It needs UNITY_INCLUDE_TESTS or the TestAssemblies references. NUnit alone does not count, since com.maxymum.mcp.Tools references it.</remarks>
        static bool IsTestAssembly(UnityEditor.Compilation.Assembly a)
        {
            var asmdef = CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(a.name);
            var text = string.IsNullOrEmpty(asmdef) ? null : AssetDatabase.LoadAssetAtPath<TextAsset>(asmdef)?.text;
            if (string.IsNullOrEmpty(text)) return false;
            try
            {
                var json = Newtonsoft.Json.Linq.JObject.Parse(text);
                bool Lists(string key, string value) => json[key] is Newtonsoft.Json.Linq.JArray list && list.Any(v => v.Type == Newtonsoft.Json.Linq.JTokenType.String && (string)v == value);
                return Lists("defineConstraints", "UNITY_INCLUDE_TESTS") || Lists("optionalUnityReferences", "TestAssemblies");
            }
            catch (Newtonsoft.Json.JsonException) { return false; }
        }

        /// <summary>Find the deepest folder holding every file, by whole path segments.</summary>
        internal static string CommonFolder(IReadOnlyList<string> files)
        {
            if (files == null || files.Count == 0) return "";
            var common = files[0].Split('/').Take(files[0].Split('/').Length - 1).ToList();
            foreach (var f in files.Skip(1))
            {
                var parts = f.Split('/');
                var n = 0;
                while (n < common.Count && n < parts.Length - 1 && parts[n] == common[n]) n++;
                common.RemoveRange(n, common.Count - n);
            }
            return string.Join("/", common);
        }

        static IEnumerable<TypeEntry> TypesOf(System.Reflection.Assembly compiled, UnityEditor.Compilation.Assembly source)
        {
            Type[] types;
            try { types = compiled.GetTypes(); }
            catch (System.Reflection.ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }

            // Unity names a MonoBehaviour or ScriptableObject file after its type, and most code follows suit.
            var byFileName = source.sourceFiles.GroupBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

            foreach (var t in types)
            {
                if (t.IsNested || t.IsDefined(typeof(CompilerGeneratedAttribute), false) || t.Name.StartsWith("<", StringComparison.Ordinal)) continue;
                var simple = t.IsGenericType && t.Name.Contains('`') ? t.Name.Substring(0, t.Name.IndexOf('`')) : t.Name;
                byFileName.TryGetValue(simple, out var files);
                yield return new TypeEntry
                {
                    Name = t.Name,
                    Namespace = t.Namespace ?? "",
                    Assembly = source.name,
                    Kind = KindOf(t),
                    BaseType = t.BaseType == null || t.BaseType == typeof(object) || t.BaseType == typeof(ValueType) || t.BaseType == typeof(Enum) ? null : t.BaseType.Name,
                    Script = files != null && files.Count == 1 ? files[0] : null,
                };
            }
        }

        static string KindOf(Type t)
        {
            if (typeof(EditorWindow).IsAssignableFrom(t)) return "editorwindow";
            if (typeof(UnityEditor.Editor).IsAssignableFrom(t)) return "editor";
            if (typeof(MonoBehaviour).IsAssignableFrom(t)) return "monobehaviour";
            if (typeof(ScriptableObject).IsAssignableFrom(t)) return "scriptableobject";
            if (t.IsInterface) return "interface";
            if (t.IsEnum) return "enum";
            if (t.IsValueType) return "struct";
            return "class";
        }

        // Summary

        static object Summary(List<CodeAssembly> code, List<UnityEditor.PackageManager.PackageInfo> owned, int offset, int limit)
        {
            var ordered = code.OrderByDescending(a => a.SourceFiles.Length).ThenBy(a => a.Name, StringComparer.Ordinal).ToList();
            var page = ordered.Skip(offset).Take(limit).Select(a => new
            {
                name = a.Name,
                kind = a.Kind,
                folder = a.Folder,
                scripts = a.SourceFiles.Length,
                types = a.Types.Count,
                monoBehaviours = a.Types.Count(t => t.Kind == "monobehaviour"),
                scriptableObjects = a.Types.Count(t => t.Kind == "scriptableobject"),
                namespaces = a.Types.GroupBy(t => t.Namespace == "" ? "(global)" : t.Namespace)
                    .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Take(3)
                    .Select(g => new { name = g.Key, types = g.Count() }).ToList(),
                references = a.References,
            }).ToList();

            var (byKind, folders, otherFolders, total, sceneCount) = CountAssets();
            return new
            {
                unityVersion = Application.unityVersion,
                assemblies = new
                {
                    totalCount = ordered.Count,
                    offset,
                    truncated = offset + page.Count < ordered.Count,
                    scripts = code.Sum(a => a.SourceFiles.Length),
                    types = code.Sum(a => a.Types.Count),
                    items = page,
                },
                assets = new { total, byKind, folders = folders.Select(f => new { path = f.path, assets = f.assets }).ToList(), otherFolders },
                scenes = new
                {
                    total = sceneCount,
                    inBuild = EditorBuildSettings.scenes.Select(s => new { path = s.path, enabled = s.enabled }).ToList(),
                },
                packages = new
                {
                    installed = UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages().Length,
                    projectOwned = owned.Select(p => new { name = p.name, version = p.version, source = p.source.ToString() }).ToList(),
                },
            };
        }

        static readonly (string kind, string[] extensions)[] AssetKinds =
        {
            ("scenes", new[] { ".unity" }),
            ("prefabs", new[] { ".prefab" }),
            ("materials", new[] { ".mat" }),
            ("textures", new[] { ".png", ".jpg", ".jpeg", ".tga", ".psd", ".tif", ".tiff", ".exr", ".hdr", ".bmp", ".gif", ".iff", ".pict" }),
            ("models", new[] { ".fbx", ".obj", ".blend", ".dae", ".3ds", ".max", ".ma", ".mb" }),
            ("audio", new[] { ".wav", ".mp3", ".ogg", ".aif", ".aiff", ".flac" }),
            ("animations", new[] { ".anim" }),
            ("animatorControllers", new[] { ".controller", ".overridecontroller" }),
            ("shaders", new[] { ".shader", ".shadergraph", ".shadersubgraph", ".compute", ".hlsl", ".cginc" }),
            ("scripts", new[] { ".cs" }),
            ("ui", new[] { ".uxml", ".uss", ".tss" }),
            ("fonts", new[] { ".ttf", ".otf" }),
            ("video", new[] { ".mp4", ".mov", ".webm" }),
            ("dataAssets", new[] { ".asset" }),
        };

        const int MaxFolders = 25;

        /// <summary>Count assets under Assets/ by kind and by top folder, leaving out folders.</summary>
        static (Dictionary<string, int> byKind, List<(string path, int assets)> folders, int otherFolders, int total, int scenes) CountAssets()
        {
            var kindOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (kind, extensions) in AssetKinds)
                foreach (var ext in extensions) kindOf[ext] = kind;

            var byKind = AssetKinds.ToDictionary(k => k.kind, _ => 0);
            byKind["other"] = 0;
            var byFolder = new Dictionary<string, int>(StringComparer.Ordinal);
            var total = 0;
            foreach (var path in AssetDatabase.GetAllAssetPaths())
            {
                if (!path.StartsWith("Assets/", StringComparison.Ordinal)) continue;
                var ext = Path.GetExtension(path);
                if (ext.Length == 0 && AssetDatabase.IsValidFolder(path)) continue;
                total++;
                byKind[kindOf.TryGetValue(ext, out var kind) ? kind : "other"]++;
                var segments = path.Split('/');
                var folder = segments.Length >= 3 ? "Assets/" + segments[1] : "Assets";
                byFolder[folder] = byFolder.TryGetValue(folder, out var n) ? n + 1 : 1;
            }
            var folders = byFolder.OrderByDescending(f => f.Value).ThenBy(f => f.Key, StringComparer.Ordinal)
                .Take(MaxFolders).Select(f => (f.Key, f.Value)).ToList();
            return (byKind, folders, Math.Max(0, byFolder.Count - MaxFolders), total, byKind["scenes"]);
        }

        // Types

        static object Types(List<CodeAssembly> code, string assembly, string namespacePrefix, TypeKind kind, string search, int offset, int limit)
        {
            var wanted = kind == TypeKind.Any ? null : kind.ToString().ToLowerInvariant();
            var all = code
                .Where(a => string.IsNullOrEmpty(assembly) || string.Equals(a.Name, assembly, StringComparison.OrdinalIgnoreCase))
                .SelectMany(a => a.Types)
                .Where(t => string.IsNullOrEmpty(namespacePrefix) || t.Namespace.StartsWith(namespacePrefix, StringComparison.Ordinal))
                .Where(t => wanted == null || t.Kind == wanted)
                .Where(t => string.IsNullOrEmpty(search) || t.Name.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(t => t.Assembly, StringComparer.Ordinal).ThenBy(t => t.Namespace, StringComparer.Ordinal).ThenBy(t => t.Name, StringComparer.Ordinal)
                .ToList();
            var page = all.Skip(offset).Take(limit).Select(t => new
            {
                name = t.Name, @namespace = t.Namespace, assembly = t.Assembly, kind = t.Kind, baseType = t.BaseType, script = t.Script,
            }).ToList();
            return new { totalCount = all.Count, offset, truncated = offset + page.Count < all.Count, types = page };
        }
    }
}
