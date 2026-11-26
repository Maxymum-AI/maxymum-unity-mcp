// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEditor;
using Maxymum.Mcp.Editor.Unity;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    [AutoStaticsCleanup]
    internal static partial class ToolHelpers
    {
        // Reflection helpers

        /// <summary>Format a type name for tool output, spelling a closed generic like List&lt;Player&gt;.</summary>
        internal static string FormatTypeName(Type t)
        {
            if (t == null) return null;
            if (!t.IsGenericType) return t.FullName ?? t.Name;
            var name = t.GetGenericTypeDefinition().FullName;
            if (name == null) return t.Name;
            name = name.Substring(0, name.IndexOf('`'));
            var args = string.Join(", ", t.GetGenericArguments().Select(a => a.Name));
            return $"{name}<{args}>";
        }

        /// <summary>Check whether a project wide reflection scan skips an assembly.</summary>
        /// <remarks>The base type's own assembly is never skipped.</remarks>
        internal static bool ShouldSkipAssembly(Assembly asm, Type baseType)
        {
            var name = asm.GetName().Name;
            if (baseType != null && baseType.Assembly == asm) return false;
            return name.StartsWith("System.") || name.StartsWith("Microsoft.")
                || name == "mscorlib" || name == "netstandard";
        }

        // GameObject helpers
        public static GameObject FindGameObjectByPath(string path)
            => Editor.Unity.GameObjectPath.FindByPath(path);

        public static string GameObjectToPath(GameObject go)
            => Editor.Unity.GameObjectPath.ToPath(go);

        // Unity namespaces tried as prefixes for a short name, most frequent first.
        private static readonly string[] s_unityNamespaces = {
            "UnityEngine", "UnityEngine.UI", "UnityEngine.EventSystems",
            "UnityEditor", "UnityEngine.AI", "UnityEngine.Audio",
            "UnityEngine.Rendering", "UnityEngine.Animations",
            "UnityEngine.Tilemaps", "UnityEngine.Video",
            "UnityEngine.ParticleSystemJobs", "TMPro"
        };

        // One factory builds the three indexes in a single pass over loaded types. A static constructor would raise UAL0014 under [AutoStaticsCleanup].
        // The first type met wins a name, and System types load first, so FindType tries Unity namespaces before ByShortName.
        // OwnByShortName holds the project's own top level types, so a bare name the project declares means its type.
        private static (Dictionary<string, Type> ByFullName, Dictionary<string, Type> ByShortName, Dictionary<string, List<Type>> OwnByShortName)
            s_typeIndex = BuildTypeIndex();

        private static (Dictionary<string, Type> ByFullName, Dictionary<string, Type> ByShortName, Dictionary<string, List<Type>> OwnByShortName)
            BuildTypeIndex()
        {
            var byFullName = new Dictionary<string, Type>(StringComparer.Ordinal);
            var byShortName = new Dictionary<string, Type>(StringComparer.Ordinal);
            var ownByShortName = new Dictionary<string, List<Type>>(StringComparer.Ordinal);
            var own = OwnAssemblyNames();

            foreach (var assembly in LoadedAssemblies.All())
            {
                Type[] types;
                // GetTypes can throw during a domain reload, so keep the types that loaded.
                try { types = assembly.GetTypes(); }
                catch (System.Reflection.ReflectionTypeLoadException ex) { types = ex.Types; }
                bool isOwn = own.Contains(assembly.GetName().Name);

                foreach (var t in types)
                {
                    if (t == null) continue;
                    if (t.FullName != null && !byFullName.ContainsKey(t.FullName))
                        byFullName[t.FullName] = t;
                    if (t.IsNested) continue;
                    if (!byShortName.ContainsKey(t.Name))
                        byShortName[t.Name] = t;
                    if (isOwn)
                    {
                        if (!ownByShortName.TryGetValue(t.Name, out var list)) ownByShortName[t.Name] = list = new List<Type>();
                        list.Add(t);
                    }
                }
            }

            return (byFullName, byShortName, ownByShortName);
        }

        // Empty when the compilation pipeline cannot say.
        private static HashSet<string> OwnAssemblyNames()
        {
            try
            {
                var roots = Maxymum.Mcp.Editor.Unity.AssetDependencyIndex.ProjectRoots();
                return new HashSet<string>(UnityEditor.Compilation.CompilationPipeline
                    .GetAssemblies(UnityEditor.Compilation.AssembliesType.Editor)
                    .Where(a => a.sourceFiles != null && a.sourceFiles.Any(f => roots.Any(r => Maxymum.Mcp.Editor.Unity.McpPaths.IsUnderAssetFolder(f, r))))
                    .Select(a => a.name), StringComparer.Ordinal);
            }
            catch (Exception)
            {
                return new HashSet<string>(StringComparer.Ordinal);
            }
        }

        /// <summary>Explain why a bare type name resolves to nothing although types of that name exist.</summary>
        internal static string ExplainAmbiguousType(string typeName)
        {
            if (string.IsNullOrEmpty(typeName) || typeName.IndexOf('.') >= 0) return null;
            if (!s_typeIndex.OwnByShortName.TryGetValue(typeName, out var own)) return null;
            var engine = UnityNamespaceMatch(typeName);
            if (own.Count == 1 && engine == null) return null;
            var names = own.Select(t => t.FullName).Concat(engine != null ? new[] { engine.FullName } : new string[0]).Distinct().ToList();
            return $"'{typeName}' names {names.Count} types: {string.Join(", ", names)}. Pass the full name of the one meant.";
        }

        static Type UnityNamespaceMatch(string typeName)
        {
            foreach (var ns in s_unityNamespaces)
                if (s_typeIndex.ByFullName.TryGetValue(ns + "." + typeName, out var type))
                    return type;
            return null;
        }

        public static Type FindType(string typeName)
        {
            if (string.IsNullOrEmpty(typeName))
                return null;

            // Type.GetType handles assembly qualified names.
            var type = Type.GetType(typeName);
            if (type != null)
                return type;

            if (s_typeIndex.ByFullName.TryGetValue(typeName, out type))
                return type;

            // A bare name the project declares once is its type, unless a Unity namespace has it too.
            if (typeName.IndexOf('.') < 0 && s_typeIndex.OwnByShortName.TryGetValue(typeName, out var own))
                return own.Count == 1 && UnityNamespaceMatch(typeName) == null ? own[0] : null;

            // Try known Unity namespaces, so "Rigidbody" finds UnityEngine.Rigidbody.
            type = UnityNamespaceMatch(typeName);
            if (type != null) return type;

            // Last, the short name index finds user types in custom namespaces.
            if (typeName.IndexOf('.') < 0 && s_typeIndex.ByShortName.TryGetValue(typeName, out type))
                return type;

            return null;
        }

        public static JObject SerializeGameObjectInfo(GameObject go)
        {
            var obj = new JObject
            {
                ["name"] = go.name,
                ["path"] = GameObjectToPath(go),
                ["tag"] = go.tag,
                ["layer"] = LayerMask.LayerToName(go.layer),
                ["activeSelf"] = go.activeSelf,
                ["activeInHierarchy"] = go.activeInHierarchy,
                ["isStatic"] = go.isStatic,
                ["childCount"] = go.transform.childCount
            };

            var components = new JArray();
            foreach (var comp in go.GetComponents<Component>())
            {
                if (comp != null)
                    components.Add(comp.GetType().Name);
            }
            obj["components"] = components;

            return obj;
        }

        public static JObject SerializeVector2(Vector2 v)
        {
            return new JObject { ["x"] = v.x, ["y"] = v.y };
        }

        public static JObject SerializeVector3(Vector3 v)
        {
            return new JObject { ["x"] = v.x, ["y"] = v.y, ["z"] = v.z };
        }

        public static JObject SerializeQuaternion(Quaternion q)
        {
            var euler = q.eulerAngles;
            return new JObject { ["x"] = euler.x, ["y"] = euler.y, ["z"] = euler.z };
        }

        public static JObject SerializeColor(Color c)
        {
            return new JObject { ["r"] = c.r, ["g"] = c.g, ["b"] = c.b, ["a"] = c.a };
        }

        // Bounds helpers

        /// <summary>Union the world bounds of every Renderer or Collider on an object and its children.</summary>
        /// <remarks>It seeds from the first bounds so a far object gets no corner at the origin.</remarks>
        public static Bounds? ComputeWorldBounds(GameObject go, GameObjectTools.BoundsSource source, out int componentCount)
        {
            var count = 0;
            Bounds bounds = default;
            var seeded = false;

            if (source == GameObjectTools.BoundsSource.Renderer)
            {
                foreach (var r in go.GetComponentsInChildren<Renderer>())
                {
                    if (r == null) continue;
                    if (!seeded) { bounds = r.bounds; seeded = true; }
                    else bounds.Encapsulate(r.bounds);
                    count++;
                }
            }
            else
            {
                foreach (var c in go.GetComponentsInChildren<Collider>())
                {
                    if (c == null) continue;
                    if (!seeded) { bounds = c.bounds; seeded = true; }
                    else bounds.Encapsulate(c.bounds);
                    count++;
                }
                // Collider2D is not a Collider, so it needs its own pass.
                foreach (var c in go.GetComponentsInChildren<Collider2D>())
                {
                    if (c == null) continue;
                    if (!seeded) { bounds = c.bounds; seeded = true; }
                    else bounds.Encapsulate(c.bounds);
                    count++;
                }
            }

            componentCount = count;
            return seeded ? bounds : (Bounds?)null;
        }

        /// <summary>Get world bounds from renderers, or from colliders when there are none.</summary>
        internal static bool TryGetWorldBounds(GameObject go, out Bounds bounds, out string source)
        {
            var fromRenderers = ComputeWorldBounds(go, GameObjectTools.BoundsSource.Renderer, out _);
            if (fromRenderers.HasValue)
            {
                bounds = fromRenderers.Value;
                source = "renderers";
                return true;
            }

            var fromColliders = ComputeWorldBounds(go, GameObjectTools.BoundsSource.Collider, out _);
            if (fromColliders.HasValue)
            {
                bounds = fromColliders.Value;
                source = "colliders";
                return true;
            }

            bounds = default;
            source = null;
            return false;
        }

        // One path cache for the whole tree. Pathing each node from scratch rereads every
        // ancestor's siblings and every loaded root, which makes the walk quadratic.
        internal static void BuildHierarchy(Transform transform, JArray array, int currentDepth, int maxDepth,
            Editor.Unity.GameObjectPath.Cache paths)
        {
            if (currentDepth > maxDepth)
                return;

            for (int i = 0; i < transform.childCount; i++)
            {
                var child = transform.GetChild(i);
                var childObj = new JObject
                {
                    ["name"] = child.name,
                    ["path"] = paths.ToPath(child),
                    ["activeSelf"] = child.gameObject.activeSelf,
                    ["childCount"] = child.childCount
                };

                if (child.childCount > 0 && currentDepth < maxDepth)
                {
                    var children = new JArray();
                    BuildHierarchy(child, children, currentDepth + 1, maxDepth, paths);
                    childObj["children"] = children;
                }

                array.Add(childObj);
            }
        }

        public static string ToJson(JToken token)
        {
            return token.ToString(Newtonsoft.Json.Formatting.Indented);
        }
    }

    // Registers the ambiguity explainer with ToolError (Editor assembly, which cannot name this one).
    // A class of its own so loading the domain does not build ToolHelpers' type index: the lambda
    // reaches ToolHelpers only when a not-found error for a type is actually being written.
    internal static class TypeAmbiguityHook
    {
        [UnityEditor.InitializeOnLoadMethod]
        static void Register() => Maxymum.Mcp.Editor.ToolError.TypeAmbiguity = name => ToolHelpers.ExplainAmbiguousType(name);
    }
}
