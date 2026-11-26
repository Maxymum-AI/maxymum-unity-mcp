// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Reflection;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Unity.Discovery
{
    /// <summary>Decides every tool's published name, so code can name a tool from its method.</summary>
    /// <remarks>Discovery uses this same rule, so an answer here is always a served name. It cannot reach Editor code, constant contexts or the <c>Skills~</c> prose. It is public because other packages declare their own tools.</remarks>
    [NoAutoStaticsCleanup]
    public static partial class ToolName
    {
        private static readonly ConcurrentDictionary<(Type, string), string> s_cache =
            new ConcurrentDictionary<(Type, string), string>();

        /// <summary>Get the published tool name of a method.</summary>
        /// <remarks>Pass <c>typeof</c> and <c>nameof</c> so the compiler checks both. There is no <c>Of&lt;T&gt;()</c> because C# forbids a static class as a type argument.</remarks>
        public static string Of(Type declaringType, string methodName)
        {
            if (declaringType == null) throw new ArgumentNullException(nameof(declaringType));
            if (string.IsNullOrEmpty(methodName)) throw new ArgumentException("Method name is required.", nameof(methodName));

            return s_cache.GetOrAdd((declaringType, methodName), key => Resolve(key.Item1, key.Item2));
        }

        /// <summary>Get the tool name from attributes the caller already holds.</summary>
        /// <remarks>An explicit <c>[McpTool]</c> name overrides the derived one.</remarks>
        internal static string Of(MethodInfo method, McpToolAttribute toolAttr, McpToolGroupAttribute classGroup)
            => toolAttr.Name ?? Derive(method, classGroup);

        private static string Resolve(Type declaringType, string methodName)
        {
            const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic
                                       | BindingFlags.Static | BindingFlags.Instance
                                       | BindingFlags.DeclaredOnly;

            // Pick the overload that is a tool. Two tool overloads would collide in the registry, so that case throws.
            var candidates = declaringType.GetMethods(Flags)
                .Where(m => m.Name == methodName && m.IsDefined(typeof(McpToolAttribute), inherit: false))
                .ToList();

            if (candidates.Count == 0)
            {
                var exists = declaringType.GetMethods(Flags).Any(m => m.Name == methodName);
                throw new InvalidOperationException(
                    $"{declaringType.FullName}.{methodName} " +
                    (exists ? "is not a tool — it has no [McpTool] attribute." : "does not exist.") +
                    " ToolName.Of only names published tools.");
            }

            if (candidates.Count > 1)
                throw new InvalidOperationException(
                    $"{declaringType.FullName}.{methodName} has {candidates.Count} overloads carrying " +
                    "[McpTool]. They would collide on tool name in the registry — give all but one a " +
                    "different method name.");

            var method = candidates[0];
            return Of(method,
                method.GetCustomAttribute<McpToolAttribute>(),
                declaringType.GetCustomAttribute<McpToolGroupAttribute>());
        }

        /// <summary>Derive a tool name from the group and the snake case method name, as <c>AudioTools.GetClipInfo</c> becomes <c>audio_get_clip_info</c>.</summary>
        /// <remarks>The group comes from <c>[McpToolGroup]</c> or the class name without Tools. It stays one token so <c>MethodRegistry.DeriveGroup</c> can read it back. Snake case matches what models guess.</remarks>
        private static string Derive(MethodInfo method, McpToolGroupAttribute classGroup)
        {
            var group = classGroup?.Value;
            if (group == null)
            {
                group = method.DeclaringType?.Name ?? "tool";
                if (group.EndsWith("Tools", StringComparison.Ordinal) && group.Length > 5)
                    group = group.Substring(0, group.Length - 5);
            }
            return group.ToLowerInvariant() + "_" + ToSnakeCase(method.Name);
        }

        /// <summary>Convert PascalCase to snake_case and keep an acronym as one word, as <c>UIDocument</c> becomes <c>ui_document</c>.</summary>
        internal static string ToSnakeCase(string name)
        {
            if (string.IsNullOrEmpty(name)) return name ?? "";
            var sb = new System.Text.StringBuilder(name.Length + 8);
            for (int i = 0; i < name.Length; i++)
            {
                var c = name[i];
                if (char.IsUpper(c) && i > 0)
                {
                    var prev = name[i - 1];
                    var nextIsLower = i + 1 < name.Length && char.IsLower(name[i + 1]);
                    if (!char.IsUpper(prev) || nextIsLower) sb.Append('_');
                }
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }
    }
}
