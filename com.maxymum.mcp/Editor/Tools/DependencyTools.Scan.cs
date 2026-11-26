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
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Maxymum.Mcp.Editor.Unity;

namespace Maxymum.Mcp.Tools
{
    /// <summary>The reflection scan, pruned to the assemblies that can reference the target.</summary>
    internal static partial class DependencyTools
    {
        // Internal scan

        // One walk collects declarers and usages when both flags are set.
        private static void ScanCodeEdges(
            Type target,
            EdgeFlags flags,
            bool includeProperties,
            bool includeUnityTypes,
            int maxResults,
            List<object> declarers,
            List<object> usages,
            out bool truncDeclarers,
            out bool truncUsages)
        {
            truncDeclarers = false;
            truncUsages = false;

            var memberFlags = BindingFlags.Instance | BindingFlags.Static
                              | BindingFlags.Public | BindingFlags.NonPublic
                              | BindingFlags.DeclaredOnly;

            foreach (var owner in TypeCache.GetTypesDerivedFrom<object>())
            {
                if (owner == null) continue;
                if (!ShouldIncludeOwner(owner, target, includeUnityTypes)) continue;
                // Reflecting on an open generic definition can trip metadata resolution.
                if (owner.IsGenericTypeDefinition || owner.ContainsGenericParameters) continue;

                if ((flags & EdgeFlags.Declarers) != 0 && declarers.Count < maxResults)
                {
                    foreach (var field in SafeGetFields(owner, memberFlags))
                    {
                        if (!TypeMatches(field.FieldType, target)) continue;
                        declarers.Add(new
                        {
                            owner = ToolHelpers.FormatTypeName(owner),
                            ownerAssembly = owner.Assembly.GetName().Name,
                            member = field.Name,
                            memberType = ToolHelpers.FormatTypeName(field.FieldType),
                            kind = "field",
                        });
                        if (declarers.Count >= maxResults) { truncDeclarers = true; break; }
                    }

                    if (includeProperties && declarers.Count < maxResults)
                    {
                        foreach (var prop in SafeGetProperties(owner, memberFlags))
                        {
                            if (!TypeMatches(prop.PropertyType, target)) continue;
                            declarers.Add(new
                            {
                                owner = ToolHelpers.FormatTypeName(owner),
                                ownerAssembly = owner.Assembly.GetName().Name,
                                member = prop.Name,
                                memberType = ToolHelpers.FormatTypeName(prop.PropertyType),
                                kind = "property",
                            });
                            if (declarers.Count >= maxResults) { truncDeclarers = true; break; }
                        }
                    }
                }

                if ((flags & EdgeFlags.Usages) != 0 && usages.Count < maxResults)
                {
                    foreach (var method in SafeGetMethods(owner, memberFlags))
                    {
                        // Skip property accessors and other special names.
                        if (method.IsSpecialName) continue;
                        // GetParameters on these can hit a Mono assertion that kills the editor and cannot be caught.
                        if ((method.Attributes & MethodAttributes.PinvokeImpl) != 0) continue;
                        if ((method.GetMethodImplementationFlags() & MethodImplAttributes.InternalCall) != 0) continue;
                        // Parameter info on unbound generic parameters can trip metadata too.
                        if (method.ContainsGenericParameters) continue;

                        var returnType = method.ReturnType;
                        if (returnType != typeof(void) && TypeMatches(returnType, target))
                        {
                            usages.Add(new
                            {
                                owner = ToolHelpers.FormatTypeName(owner),
                                ownerAssembly = owner.Assembly.GetName().Name,
                                method = method.Name,
                                kind = "return",
                                memberType = ToolHelpers.FormatTypeName(returnType),
                            });
                            if (usages.Count >= maxResults) { truncUsages = true; break; }
                        }

                        var parameters = SafeGetParameters(method);
                        if (parameters == null) continue;
                        foreach (var param in parameters)
                        {
                            if (!TypeMatches(param.ParameterType, target)) continue;
                            usages.Add(new
                            {
                                owner = ToolHelpers.FormatTypeName(owner),
                                ownerAssembly = owner.Assembly.GetName().Name,
                                method = method.Name,
                                kind = "parameter",
                                paramName = param.Name,
                                memberType = ToolHelpers.FormatTypeName(param.ParameterType),
                            });
                            if (usages.Count >= maxResults) { truncUsages = true; break; }
                        }
                    }
                }

                bool declarersDone = (flags & EdgeFlags.Declarers) == 0 || declarers.Count >= maxResults;
                bool usagesDone = (flags & EdgeFlags.Usages) == 0 || usages.Count >= maxResults;
                if (declarersDone && usagesDone) break;
            }
        }

        // A malformed type can throw during reflection, so it is skipped and the scan goes on. A Mono assertion cannot be caught, which is why the scan loop filters first.
        private static FieldInfo[] SafeGetFields(Type t, BindingFlags flags)
        {
            try { return t.GetFields(flags); }
            catch { return Array.Empty<FieldInfo>(); }
        }

        private static PropertyInfo[] SafeGetProperties(Type t, BindingFlags flags)
        {
            try { return t.GetProperties(flags); }
            catch { return Array.Empty<PropertyInfo>(); }
        }

        private static MethodInfo[] SafeGetMethods(Type t, BindingFlags flags)
        {
            try { return t.GetMethods(flags); }
            catch { return Array.Empty<MethodInfo>(); }
        }

        private static ParameterInfo[] SafeGetParameters(MethodInfo m)
        {
            try { return m.GetParameters(); }
            catch { return null; }
        }

        private static List<object> CollectSubtypes(Type target, int maxResults, out bool truncated)
        {
            var results = new List<object>();
            truncated = false;
            var edgeKind = target.IsInterface ? "implements" : "inheritsFrom";

            foreach (var sub in TypeCache.GetTypesDerivedFrom(target))
            {
                if (sub == null || sub == target) continue;
                results.Add(new
                {
                    type = ToolHelpers.FormatTypeName(sub),
                    assembly = sub.Assembly.GetName().Name,
                    isAbstract = sub.IsAbstract,
                    kind = edgeKind,
                });
                if (results.Count >= maxResults) { truncated = true; break; }
            }

            return results;
        }

        private static (List<object> rows, bool truncated) CollectForwardAssetEdges(string assetPath, int maxResults)
        {
            var rows = new List<object>();
            bool truncated = false;
            foreach (var dep in AssetDatabase.GetDependencies(assetPath, false))
            {
                if (dep == assetPath) continue;
                var t = AssetDatabase.GetMainAssetTypeAtPath(dep);
                rows.Add(new
                {
                    path = dep,
                    type = t?.Name ?? "Unknown",
                });
                if (rows.Count >= maxResults) { truncated = true; break; }
            }
            return (rows, truncated);
        }

        private static (List<object> rows, bool truncated) CollectReverseAssetEdges(string assetPath, int maxResults)
        {
            var referrers = AssetDependencyIndex.ReferrersOf(new[] { assetPath }, AssetDependencyIndex.ProjectRootsFor(assetPath));
            var rows = referrers.Take(maxResults).Select(candidate => (object)new
            {
                path = candidate,
                type = AssetDatabase.GetMainAssetTypeAtPath(candidate)?.Name ?? "Unknown",
            }).ToList();
            return (rows, referrers.Count > maxResults);
        }

        private static bool TypeMatches(Type candidate, Type target)
        {
            if (candidate == null || target == null) return false;
            if (candidate == target) return true;
            if (candidate.IsGenericType)
            {
                if (candidate.GetGenericTypeDefinition() == target) return true;
                foreach (var arg in candidate.GetGenericArguments())
                {
                    if (arg == target) return true;
                }
            }
            if (candidate.HasElementType)
                return TypeMatches(candidate.GetElementType(), target);
            return false;
        }

        /// <summary>Turn off assembly pruning so a test can compare the pruned scan with a full walk.</summary>
        internal static bool DisableAssemblyPruningForTests;

        /// <summary>Find the target's assembly and every assembly that references it directly.</summary>
        /// <remarks>
        /// Pruning is exact, since naming a type in a member signature needs a compile time reference to its assembly.
        /// A full walk takes seconds on every call in a real project. Results are cached per target assembly.
        /// </remarks>
        private static HashSet<Assembly> AssembliesThatCanReference(Type target)
        {
            var targetAsm = target.Assembly;
            if (s_referrers.TryGetValue(targetAsm, out var cached)) return cached;

            var targetName = targetAsm.GetName().Name;
            var set = new HashSet<Assembly> { targetAsm };
            foreach (var asm in LoadedAssemblies.All())
            {
                if (asm == targetAsm) continue;
                AssemblyName[] refs;
                try { refs = asm.GetReferencedAssemblies(); }
                catch { set.Add(asm); continue; } // Include an assembly with unreadable metadata so no edge is missed.
                foreach (var r in refs)
                {
                    if (!string.Equals(r.Name, targetName, StringComparison.Ordinal)) continue;
                    set.Add(asm);
                    break;
                }
            }

            s_referrers[targetAsm] = set;
            return set;
        }

        private static readonly Dictionary<Assembly, HashSet<Assembly>> s_referrers =
            new Dictionary<Assembly, HashSet<Assembly>>();

        // The target's own assembly gets no exemption from includeUnityTypes, since scanning UnityEngine.CoreModule hits P/Invoke metadata that crashes Mono.
        private static bool ShouldIncludeOwner(Type owner, Type target, bool includeUnityTypes)
        {
            var asm = owner.Assembly;
            var name = asm.GetName().Name;

            // Cheapest and strongest filter first.
            if (!DisableAssemblyPruningForTests && !AssembliesThatCanReference(target).Contains(asm))
                return false;

            if (name.StartsWith("System.") || name.StartsWith("Microsoft.")
                || name == "mscorlib" || name == "netstandard")
                return false;

            if (!includeUnityTypes)
            {
                bool isUnityAsm = name == "UnityEngine" || name.StartsWith("UnityEngine.")
                                  || name == "UnityEditor" || name.StartsWith("UnityEditor.")
                                  || name.StartsWith("Unity.");
                if (isUnityAsm) return false;
            }
            return true;
        }

        private static string TypeKindOf(Type t)
        {
            if (t.IsInterface) return "interface";
            if (t.IsEnum) return "enum";
            if (t.IsValueType) return "struct";
            if (t.BaseType == typeof(MulticastDelegate)) return "delegate";
            return "class";
        }

        private static string NormalizePath(string p) => p?.Replace('\\', '/');
    }
}
