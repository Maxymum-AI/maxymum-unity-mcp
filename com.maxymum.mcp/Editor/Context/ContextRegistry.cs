// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Maxymum.Mcp;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor
{
    /// <summary>A static method marked [McpContext], found by reflection.</summary>
    internal sealed class ContextProvider
    {
        public string Id { get; }
        public string DisplayName { get; }
        public string Description { get; }
        public bool DefaultEnabled { get; }
        public MethodInfo Method { get; }

        /// <summary>Declared in a test assembly. Such providers stay in All and are left out of Listed.</summary>
        public bool FromTestAssembly { get; }

        public ContextProvider(string id, string displayName, string description, bool defaultEnabled, MethodInfo method,
            bool fromTestAssembly = false)
        {
            FromTestAssembly = fromTestAssembly;
            Id = id;
            DisplayName = displayName;
            Description = description;
            DefaultEnabled = defaultEnabled;
            Method = method;
        }

        /// <summary>Run the provider and wrap a string result as text.</summary>
        public McpContextResult Invoke()
        {
            try
            {
                var raw = Method.Invoke(null, Array.Empty<object>());
                if (raw == null) return null;
                if (raw is string s)
                    return string.IsNullOrWhiteSpace(s) ? null : McpContextResult.FromText(s);
                if (raw is McpContextResult mcr)
                    return mcr.IsEmpty ? null : mcr;
                Debug.LogWarning($"[Maxymum MCP] The context provider '{Id}' returned something that is not a string or McpContextResult ({raw.GetType()}); it was left out.");
                return null;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Maxymum MCP] The context provider '{Id}' failed: {ex.InnerException?.Message ?? ex.Message}");
                return null;
            }
        }
    }

    /// <summary>
    /// Finds and caches the [McpContext] methods.
    /// It reads TypeCache, since an AppDomain walk is slow enough to dominate a test suite that rescans in
    /// SetUp, and reuses MethodRegistry.ShouldSkipAssembly so the skip rules live in one place. The cache
    /// needs no invalidation, because a new provider means a recompile and a domain reload.
    /// </summary>
    [NoAutoStaticsCleanup]
    internal static partial class ContextRegistry
    {
        private static List<ContextProvider> s_cache;

        public static IReadOnlyList<ContextProvider> All => s_cache ?? (s_cache = ScanAll());

        /// <summary>Providers a client is offered, which leaves out those from test assemblies.</summary>
        public static IReadOnlyList<ContextProvider> Listed => All.Where(p => !p.FromTestAssembly).ToList();

        public static ContextProvider FindListed(string id)
        {
            var p = Find(id);
            return p != null && !p.FromTestAssembly ? p : null;
        }

        public static ContextProvider Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (var p in All)
                if (p.Id == id) return p;
            return null;
        }

        private static List<ContextProvider> ScanAll()
        {
            var providers = new Dictionary<string, ContextProvider>(StringComparer.Ordinal);

            // Sorted first, so a duplicate id always resolves to the same method whatever order TypeCache returns.
            var candidates = UnityEditor.TypeCache.GetMethodsWithAttribute<McpContextAttribute>()
                .Where(m => m?.DeclaringType != null
                            && !Unity.Discovery.MethodRegistry.ShouldSkipAssembly(
                                   m.DeclaringType.Assembly))
                .OrderBy(m => m.DeclaringType.FullName, StringComparer.Ordinal)
                .ThenBy(m => m.Name, StringComparer.Ordinal);

            foreach (var method in candidates)
            {
                try { Register(method, providers); }
                catch (Exception ex)
                {
                    Debug.LogWarning(
                        $"[Maxymum MCP] Failed to scan {method.DeclaringType?.FullName}.{method.Name}: {ex.Message}");
                }
            }

            return providers.Values.OrderBy(p => p.DisplayName, StringComparer.Ordinal).ToList();
        }

        private static void Register(MethodInfo method, Dictionary<string, ContextProvider> providers)
        {
            var attr = method.GetCustomAttribute<McpContextAttribute>();
            if (attr == null) return;
            var where = $"{method.DeclaringType?.FullName}.{method.Name}";

            // TypeCache also returns instance methods, which Invoke cannot call with a null target.
            if (!method.IsStatic)
            {
                Debug.LogWarning($"[Maxymum MCP] A context provider was skipped because it is not static: {where}.");
                return;
            }

            if (method.GetParameters().Length != 0
                || (method.ReturnType != typeof(string) && method.ReturnType != typeof(McpContextResult)))
            {
                Debug.LogWarning(
                    $"[Maxymum MCP] [McpContext] method '{where}' must be parameterless and return string or McpContextResult. Skipping.");
                return;
            }

            if (providers.ContainsKey(attr.Id))
            {
                Debug.LogWarning(
                    $"[Maxymum MCP] Duplicate [McpContext] id '{attr.Id}' on {where} — keeping first registration.");
                return;
            }

            providers[attr.Id] = new ContextProvider(
                attr.Id, attr.DisplayName, attr.Description, attr.DefaultEnabled, method,
                fromTestAssembly: method.DeclaringType != null && Unity.Discovery.MethodRegistry.IsTestAssembly(method.DeclaringType.Assembly));
        }
    }
}
