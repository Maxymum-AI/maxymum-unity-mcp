// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Maxymum.Mcp.Editor.Unity.Settings;
using Maxymum.Mcp.Core;
using Maxymum.Mcp.Core.Registration;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Unity.Discovery
{
    internal sealed class DiscoveredTool
    {
        public MethodInfo Method { get; }
        public string Name { get; }
        public string Description { get; }
        /// <summary>Environment capabilities this tool needs (from <see cref="McpToolAttribute.Requires"/>).</summary>
        public McpToolRequirements Requires { get; }
        /// <summary>False when the editor cannot meet <see cref="Requires"/>, such as a graphics tool under <c>-nographics</c>. Such tools stay discovered but are not registered.</summary>
        public bool IsAvailable { get; set; } = true;
        public bool RequiresApproval { get; }
        /// <summary>When false, the approval question never offers to always allow this tool. Not surfaced via MCP.</summary>
        public bool AllowAlwaysAllow { get; }
        /// <summary>When true, the tool's effect is fully revertible by a single Unity Undo, so it may
        /// run unasked while always allow undoable tools is on. Not surfaced via MCP.</summary>
        public bool Undoable { get; }

        /// <summary>Declared effect on state, from <see cref="McpToolAttribute.Effect"/>. <see cref="RequiresApproval"/> is policy and stays separate.</summary>
        public McpToolEffect Effect { get; }
        /// <summary>Tool group, which settings enable or disable as a whole.</summary>
        public string Group { get; }
        /// <summary>Optional read only precheck with <see cref="Method"/>'s parameters. It runs before the approval prompt, and an error result ends the call.</summary>
        public MethodInfo PrecheckMethod { get; set; }

        /// <summary>JSON Schema for the tool's result, from <see cref="McpToolAttribute.OutputSchema"/>. Null when the tool declares none.</summary>
        public JObject OutputSchema { get; set; }

        public DiscoveredTool(MethodInfo method, string name, string description, string group, bool requiresApproval = false, bool allowAlwaysAllow = true, bool undoable = false, McpToolRequirements requires = McpToolRequirements.None, McpToolEffect effect = McpToolEffect.FromApproval)
        {
            Method = method;
            Name = name;
            Description = description;
            Group = group;
            Requires = requires;
            RequiresApproval = requiresApproval;
            AllowAlwaysAllow = allowAlwaysAllow;
            Undoable = undoable;
            Effect = effect;
        }
    }

    [NoAutoStaticsCleanup]
    internal sealed partial class MethodRegistry
    {
        private static readonly string[] s_skipPrefixes = new[]
        {
            "Unity", "UnityEngine", "UnityEditor",
            "System", "mscorlib", "Mono",
            "Microsoft", "netstandard", "nunit",
            "Newtonsoft", "Bee", "NiceIO",
            "ExCSS", "SyntaxTree"
        };

        private static readonly HashSet<string> s_skipExact = new HashSet<string>
        {
            "com.maxymum.mcp",
            "com.maxymum.mcp.Editor"
        };

        /// <summary>Discovered tools per <c>includeTestAssemblies</c> value, cached for the domain.</summary>
        /// <remarks>Tools change only through a recompile, and its reload clears this, so no invalidation is needed. The cache matters for EditMode tests that scan in SetUp.</remarks>
        [global::Unity.Scripting.LifecycleManagement.AutoStaticsCleanup]
        private static readonly Dictionary<bool, List<DiscoveredTool>> s_scans = new Dictionary<bool, List<DiscoveredTool>>();

        /// <summary>
        /// Lists the discovered tools, scanning once per domain for each
        /// <paramref name="includeTestAssemblies"/> value.
        /// </summary>
        /// <param name="includeTestAssemblies">
        /// When false (default), assemblies that reference <c>nunit.framework</c> are skipped, so
        /// tools defined inside test asmdefs never reach the production registry.
        /// Tests that need to exercise the discovery pipeline against their own fixture tools
        /// pass <c>true</c>.
        /// </param>
        public List<DiscoveredTool> ScanAll(bool includeTestAssemblies = false)
        {
            if (!s_scans.TryGetValue(includeTestAssemblies, out var scan))
            {
                scan = DeduplicateByName(Discover(includeTestAssemblies));
                s_scans[includeTestAssemblies] = scan;
                McpLogger.Log($"[Maxymum MCP] Discovered {scan.Count} tools");
            }

            // Copy the list so callers cannot change the cache. The tools inside stay shared.
            return new List<DiscoveredTool>(scan);
        }

        /// <summary>Collect every <c>[McpTool]</c> method in the domain from <see cref="UnityEditor.TypeCache"/>.</summary>
        private static List<DiscoveredTool> Discover(bool includeTestAssemblies)
        {
            var tools = new List<DiscoveredTool>();
            // Cache per assembly, since IsTestAssembly reads its references.
            var testAssembly = new Dictionary<Assembly, bool>();

            bool Included(MethodInfo method)
            {
                // TypeCache also returns instance methods, and only static ones can be tools.
                if (!method.IsStatic) return false;
                var assembly = method.DeclaringType?.Assembly;
                if (assembly == null || ShouldSkipAssembly(assembly)) return false;
                if (includeTestAssemblies) return true;
                if (!testAssembly.TryGetValue(assembly, out var isTest))
                    testAssembly[assembly] = isTest = IsTestAssembly(assembly);
                return !isTest;
            }

            var toolsByType = new Dictionary<Type, List<MethodInfo>>();
            foreach (var method in UnityEditor.TypeCache.GetMethodsWithAttribute<McpToolAttribute>())
            {
                if (!Included(method)) continue;
                if (!toolsByType.TryGetValue(method.DeclaringType, out var list))
                    toolsByType[method.DeclaringType] = list = new List<MethodInfo>();
                list.Add(method);
            }

            // Sort so duplicate resolution and tools/list order are stable.
            foreach (var type in toolsByType.Keys.OrderBy(t => t.FullName, StringComparer.Ordinal))
            {
                try
                {
                    ScanType(toolsByType[type].OrderBy(m => m.Name, StringComparer.Ordinal).ToList(), tools);
                }
                catch (Exception ex)
                {
                    // Log as an error, because Warn shows only in verbose mode and this drops every tool on the type.
                    McpLogger.Error($"[Maxymum MCP] Could not read the tools declared on {type.FullName}. {ex}");
                }
            }

            return tools;
        }

        /// <summary>Keep the first tool for each name and warn about the rest.</summary>
        /// <remarks>Registration keeps one tool per name, while <c>tools/list</c> would show both.</remarks>
        private static List<DiscoveredTool> DeduplicateByName(List<DiscoveredTool> tools)
        {
            var first = new Dictionary<string, DiscoveredTool>(tools.Count);
            var deduped = new List<DiscoveredTool>(tools.Count);
            foreach (var tool in tools)
            {
                if (first.TryGetValue(tool.Name, out var existing))
                {
                    McpLogger.Warn(
                        $"[Maxymum MCP] Duplicate tool name '{tool.Name}' — keeping " +
                        $"{existing.Method.DeclaringType?.FullName}.{existing.Method.Name}, dropping " +
                        $"{tool.Method.DeclaringType?.FullName}.{tool.Method.Name}.");
                    continue;
                }
                first[tool.Name] = tool;
                deduped.Add(tool);
            }
            return deduped;
        }

        internal static bool ShouldSkipAssembly(Assembly assembly)
        {
            if (assembly.IsDynamic)
                return true;

            var name = assembly.GetName().Name;

            if (s_skipExact.Contains(name))
                return true;

            foreach (var prefix in s_skipPrefixes)
            {
                if (name.StartsWith(prefix, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        /// <summary>True when the assembly references nunit.framework, which marks every Unity test assembly whatever its name.</summary>
        internal static bool IsTestAssembly(Assembly assembly)
        {
            foreach (var refName in assembly.GetReferencedAssemblies())
            {
                if (refName.Name == "nunit.framework")
                    return true;
            }
            return false;
        }

        /// <summary>Build a <see cref="DiscoveredTool"/> for each tool method of one declaring type.</summary>
        private static void ScanType(List<MethodInfo> toolMethods, List<DiscoveredTool> tools)
        {
            foreach (var method in toolMethods)
            {
                var toolAttr = method.GetCustomAttribute<McpToolAttribute>();
                if (toolAttr == null) continue;
                var classGroup = method.DeclaringType?.GetCustomAttribute<McpToolGroupAttribute>();
                var name = ToolName.Of(method, toolAttr, classGroup);
                var group = toolAttr.Group ?? classGroup?.Value ?? DeriveGroup(name);
                var tool = new DiscoveredTool(method, name, toolAttr.Description, group, toolAttr.RequiresApproval, toolAttr.AllowAlwaysAllow, toolAttr.Undoable, toolAttr.Requires, toolAttr.Effect);
                tool.IsAvailable = McpEnvironment.Supports(toolAttr.Requires);
                if (!string.IsNullOrEmpty(toolAttr.Precheck))
                    tool.PrecheckMethod = ResolvePrecheckMethod(method, toolAttr.Precheck, name);
                if (!string.IsNullOrEmpty(toolAttr.OutputSchema))
                    tool.OutputSchema = ResolveOutputSchema(method, toolAttr.OutputSchema, name);
                tools.Add(tool);
            }
        }

        /// <summary>Resolve <see cref="McpToolAttribute.OutputSchema"/> to the JSON Schema its named static method returns.</summary>
        /// <remarks>A bad name only warns, so the tool registers without a schema. A schema that could not be built must not be advertised.</remarks>
        private static JObject ResolveOutputSchema(MethodInfo toolMethod, string schemaMethodName, string toolName)
        {
            var declaring = toolMethod.DeclaringType;
            if (declaring == null) return null;

            var candidate = declaring.GetMethod(
                schemaMethodName,
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                null, Type.EmptyTypes, null);
            if (candidate == null)
            {
                McpLogger.Warn($"[Maxymum MCP] Tool '{toolName}' OutputSchema='{schemaMethodName}' — no static parameterless method by that name on {declaring.FullName}; ignoring.");
                return null;
            }

            try
            {
                var produced = candidate.Invoke(null, null);
                if (produced == null)
                {
                    McpLogger.Warn($"[Maxymum MCP] Tool '{toolName}' OutputSchema='{schemaMethodName}' returned null; ignoring.");
                    return null;
                }
                return produced as JObject ?? JObject.FromObject(produced);
            }
            catch (Exception ex)
            {
                McpLogger.Warn($"[Maxymum MCP] Tool '{toolName}' OutputSchema='{schemaMethodName}' threw ({ex.InnerException?.Message ?? ex.Message}); ignoring.");
                return null;
            }
        }

        /// <summary>Resolve a precheck by name on the tool's type and check its parameters match the tool's.</summary>
        /// <remarks>A mismatch only warns, so the tool still registers without the precheck.</remarks>
        private static MethodInfo ResolvePrecheckMethod(MethodInfo toolMethod, string precheckName, string toolName)
        {
            var declaring = toolMethod.DeclaringType;
            if (declaring == null) return null;

            var candidate = declaring.GetMethod(
                precheckName,
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (candidate == null)
            {
                McpLogger.Warn($"[Maxymum MCP] Tool '{toolName}' Precheck='{precheckName}' — no static method by that name on {declaring.FullName}; ignoring.");
                return null;
            }

            var toolParams = toolMethod.GetParameters();
            var preParams = candidate.GetParameters();
            if (preParams.Length != toolParams.Length)
            {
                McpLogger.Warn($"[Maxymum MCP] Tool '{toolName}' Precheck='{precheckName}' — parameter count mismatch (tool has {toolParams.Length}, precheck has {preParams.Length}); ignoring.");
                return null;
            }
            for (int i = 0; i < preParams.Length; i++)
            {
                if (preParams[i].ParameterType != toolParams[i].ParameterType || preParams[i].Name != toolParams[i].Name)
                {
                    McpLogger.Warn($"[Maxymum MCP] Tool '{toolName}' Precheck='{precheckName}' — parameter[{i}] mismatch ({preParams[i].ParameterType.Name} {preParams[i].Name} vs {toolParams[i].ParameterType.Name} {toolParams[i].Name}); ignoring.");
                    return null;
                }
            }

            return candidate;
        }

        /// <summary>
        /// Derive the default group of a tool name, the part before the first underscore. A name
        /// with no underscore belongs to the always on group. Registered names are built as
        /// <c>{Group}_{Method}</c>, so this reverses that.
        /// </summary>
        internal static string DeriveGroup(string toolName)
        {
            if (string.IsNullOrEmpty(toolName)) return McpServerSettings.AlwaysOnGroup;
            int underscoreIndex = toolName.IndexOf('_');
            if (underscoreIndex <= 0) return McpServerSettings.AlwaysOnGroup;
            return toolName.Substring(0, underscoreIndex);
        }

    }
}
