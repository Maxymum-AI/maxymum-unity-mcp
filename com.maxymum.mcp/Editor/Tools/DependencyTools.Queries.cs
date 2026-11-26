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
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Drill down queries behind Impact.</summary>
    [AutoStaticsCleanup]
    internal static partial class DependencyTools
    {
        [McpTool(
            "Find types whose field/property has the given type. Reverse of reflection_get_fields. " +
            "Answers 'what holds a reference to T?' before refactoring T. Generic-arg matches surface — List<Player> declares Player.")]
        public static object Declarers(
            [McpDescription("Type name, full ('UnityEngine.Transform') or short ('Player')")] string typeName,
            [McpDescription("Match property declarations too")] bool includeProperties = true,
            [McpDescription("Include UnityEngine.*/UnityEditor.* in scan.")] bool includeUnityTypes = false,
            [McpDescription("Results to skip, for paging")] [McpRange(0, int.MaxValue)] int offset = 0,
            [McpDescription("Results to return")] [McpRange(1, 1000)] int limit = 200)
        {
            var target = ToolHelpers.FindType(typeName);
            if (target == null)
                return ToolError.NotFound("Type", typeName, suggestion: ToolName.Of(typeof(ReflectionTools), nameof(ReflectionTools.ListTypes)));

            var declarers = new List<object>();
            var unused = new List<object>();
            ScanCodeEdges(target,
                          EdgeFlags.Declarers,
                          includeProperties: includeProperties,
                          includeUnityTypes: includeUnityTypes,
                          maxResults: int.MaxValue,
                          declarers: declarers,
                          usages: unused,
                          truncDeclarers: out _,
                          truncUsages: out _);

            return PageOfEdges(target, declarers, offset, limit);
        }

        [McpTool(
            "Find types with a method whose param/return type references the given type. Reverse of reflection_get_methods. Answers 'who reads/writes T?' before refactoring T. Void returns + property accessors not surfaced.")]
        public static object Usages(
            [McpDescription("Type name, full ('UnityEngine.Transform') or short ('Player')")] string typeName,
            [McpDescription("Include UnityEngine.*/UnityEditor.* in scan.")] bool includeUnityTypes = false,
            [McpDescription("Results to skip, for paging")] [McpRange(0, int.MaxValue)] int offset = 0,
            [McpDescription("Results to return")] [McpRange(1, 1000)] int limit = 200)
        {
            var target = ToolHelpers.FindType(typeName);
            if (target == null)
                return ToolError.NotFound("Type", typeName, suggestion: ToolName.Of(typeof(ReflectionTools), nameof(ReflectionTools.ListTypes)));

            var usages = new List<object>();
            var unused = new List<object>();
            ScanCodeEdges(target,
                          EdgeFlags.Usages,
                          includeProperties: false,
                          includeUnityTypes: includeUnityTypes,
                          maxResults: int.MaxValue,
                          declarers: unused,
                          usages: usages,
                          truncDeclarers: out _,
                          truncUsages: out _);

            return PageOfEdges(target, usages, offset, limit);
        }

        // Sort and page the full edge list the caller collected.
        private static object PageOfEdges(Type target, List<object> edges, int offset, int limit)
        {
            var rows = edges.Select(JObject.FromObject)
                .OrderBy(e => (string)e["owner"], StringComparer.Ordinal)
                .ThenBy(e => (string)(e["member"] ?? e["method"]), StringComparer.Ordinal)
                .ThenBy(e => (string)e["kind"], StringComparer.Ordinal)
                .ThenBy(e => (string)e["paramName"] ?? "", StringComparer.Ordinal)
                .ToList();
            var page = ToolPaging.Page(rows, offset, limit);
            return new
            {
                target = ToolHelpers.FormatTypeName(target),
                totalCount = page.TotalCount,
                returned = page.Returned,
                offset = page.Offset,
                truncated = page.Truncated,
                results = page.Items,
            };
        }

        [McpTool(
            "Return the type defined in a .cs script asset (canonical MonoScript class). For files with only interface/struct/enum, no class, or compile errors, returns empty array with hint — not error. Inverse of script_find_by_type.")]
        public static object TypesForScript(
            [McpDescription("Asset path to a .cs file, e.g. 'Assets/Scripts/Player.cs'. Backslashes accepted.")] string path)
        {
            if (string.IsNullOrEmpty(path))
                return ToolError.InvalidArgument("path is empty");

            path = NormalizePath(path);

            if (string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path)))
                return ToolError.NotFound("Asset", path, suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));

            if (!path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                return new
                {
                    types = Array.Empty<object>(),
                    hint = "Path is not a .cs script. TypesForScript only resolves MonoScript assets.",
                };
            }

            var mono = AssetDatabase.LoadAssetAtPath<MonoScript>(path);
            var cls = mono != null ? mono.GetClass() : null;

            if (cls == null)
            {
                return new
                {
                    types = Array.Empty<object>(),
                    hint = "Script may be an interface/struct/enum, span multiple files via partial, or have compile errors. Use reflection_list_types instead.",
                };
            }

            return new
            {
                types = new[]
                {
                    new
                    {
                        fullName = ToolHelpers.FormatTypeName(cls),
                        name = cls.Name,
                        kind = TypeKindOf(cls),
                    }
                }
            };
        }
    }
}
