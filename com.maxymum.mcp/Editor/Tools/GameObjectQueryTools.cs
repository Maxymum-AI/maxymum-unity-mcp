// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Query scene objects by path glob, component and serialized property values.</summary>
    [McpToolGroup("GameObject")]
    internal static class GameObjectQueryTools
    {
        [McpTool("Query GameObjects in loaded scenes with richer filters than gameobject_find. Combine path globs ('Enemies/**', 'UI/*Button'), component presence ('Rigidbody'), and serialized-property value comparisons. Example: 'all Rigidbodies with m_Mass > 1 under Enemies/'. Filters AND together. Paged: totalCount/truncated say whether more matched; offset/limit walk them.")]
        public static object Query(
            [McpDescription("Optional path glob. '*' (segment), '**' (any depth). Example: 'Enemies/**'")] string pathGlob = null,
            [McpDescription("Required component type. Simple name ('Rigidbody') or namespace-qualified.")] string hasComponent = null,
            [McpDescription("JSON filter by SerializedProperty values. Keys are property paths (Unity built-ins use `m_`-prefixed: `m_Mass`, `m_IsKinematic`; custom MonoBehaviour fields use C# field name). Example: {\"m_Mass\": {\">\": 1}, \"m_IsKinematic\": false}. Bare value = `{\"==\": value}`. Operators: ==, !=, <, <=, >, >=. Applies to hasComponent component (if set) or each matched component. Supports numeric, bool, string, enum (by name).")] string propertyFilter = null,
            [McpDescription("Include inactive GameObjects. Default true.")] bool includeInactive = true,
            [McpDescription("Matches to skip, for paging")] [McpRange(0, int.MaxValue)] int offset = 0,
            [McpDescription("Matches to return")] [McpRange(1, 5000)] int limit = 200)
        {
            Type componentType = null;
            if (!string.IsNullOrEmpty(hasComponent))
            {
                componentType = ToolHelpers.FindType(hasComponent);
                if (componentType == null)
                    return ToolError.NotFound("Type", hasComponent, suggestion: ToolName.Of(typeof(ComponentTools), nameof(ComponentTools.ListAvailable)));
            }

            List<PropertyPredicate> predicates = null;
            if (!string.IsNullOrEmpty(propertyFilter))
            {
                var parsed = ParsePropertyFilter(propertyFilter, out var err);
                if (err != null) return ToolError.InvalidArgument(err,
                    hint: "Example: {\"m_Mass\": {\">\": 1}, \"m_IsKinematic\": {\"==\": false}}");
                predicates = parsed;
            }

            Regex globRegex = null;
            if (!string.IsNullOrEmpty(pathGlob))
            {
                globRegex = CompileGlob(pathGlob);
            }

            // Collect every match before paging, so totalCount and truncated stay exact.
            var results = new List<object>();
            // Share one path cache across the walk, since a glob paths every visited object.
            var paths = new Maxymum.Mcp.Editor.Unity.GameObjectPath.Cache();
            foreach (var root in Maxymum.Mcp.Editor.Unity.GameObjectPath.AllRoots())
                WalkAndFilter(root, globRegex, componentType, predicates, includeInactive, results, paths);

            var page = ToolPaging.Page(results, offset, limit);
            return new
            {
                totalCount = page.TotalCount,
                returned = page.Returned,
                offset = page.Offset,
                truncated = page.Truncated,
                results = page.Items,
            };
        }

        private static void WalkAndFilter(
            GameObject go, Regex glob, Type componentType, List<PropertyPredicate> predicates,
            bool includeInactive, List<object> results,
            Maxymum.Mcp.Editor.Unity.GameObjectPath.Cache paths)
        {
            if (!includeInactive && !go.activeInHierarchy) { }

            bool selfMatch = (includeInactive || go.activeInHierarchy);
            if (selfMatch && glob != null)
            {
                var path = paths.ToPath(go);
                if (!glob.IsMatch(path)) selfMatch = false;
            }

            if (selfMatch)
            {
                Component matched = null;
                if (componentType != null)
                {
                    matched = go.GetComponent(componentType);
                    if (matched == null) selfMatch = false;
                }

                if (selfMatch && predicates != null && predicates.Count > 0)
                {
                    UnityEngine.Object target = (UnityEngine.Object)matched ?? go;
                    var so = new SerializedObject(target);
                    foreach (var predicate in predicates)
                    {
                        if (!predicate.Evaluate(so))
                        {
                            selfMatch = false;
                            break;
                        }
                    }
                }

                if (selfMatch)
                {
                    results.Add(new
                    {
                        name = go.name,
                        path = paths.ToPath(go),
                        active = go.activeInHierarchy,
                        scene = go.scene.name,
                        matchedComponent = matched?.GetType().FullName
                    });
                }
            }

            foreach (Transform child in go.transform)
            {
                WalkAndFilter(child.gameObject, glob, componentType, predicates, includeInactive, results, paths);
            }
        }

        private static Regex CompileGlob(string glob)
        {
            var pattern = "^";
            int i = 0;
            while (i < glob.Length)
            {
                char c = glob[i];
                if (c == '*' && i + 1 < glob.Length && glob[i + 1] == '*')
                {
                    pattern += ".*"; // ** matches any depth
                    i += 2;
                    if (i < glob.Length && glob[i] == '/') i++;
                }
                else if (c == '*')
                {
                    pattern += "[^/]*"; // * matches within segment
                    i++;
                }
                else if (c == '?')
                {
                    pattern += "[^/]";
                    i++;
                }
                else
                {
                    pattern += Regex.Escape(c.ToString());
                    i++;
                }
            }
            pattern += "$";
            return new Regex(pattern, RegexOptions.Compiled);
        }

        // Property filter

        private sealed class PropertyPredicate
        {
            public string PropertyPath;
            public string Op;
            public JToken Operand;

            public bool Evaluate(SerializedObject so)
            {
                var prop = so.FindProperty(PropertyPath);
                if (prop == null) return false;

                switch (prop.propertyType)
                {
                    case SerializedPropertyType.Integer:
                        return CompareNumber(prop.intValue, Operand.ToObject<double>(), Op);
                    case SerializedPropertyType.Float:
                        return CompareNumber(prop.floatValue, Operand.ToObject<double>(), Op);
                    case SerializedPropertyType.Boolean:
                    {
                        var expected = Operand.ToObject<bool>();
                        return Op == "==" ? prop.boolValue == expected
                             : Op == "!=" ? prop.boolValue != expected
                             : false;
                    }
                    case SerializedPropertyType.String:
                    {
                        var expected = Operand.ToObject<string>() ?? "";
                        return Op == "==" ? prop.stringValue == expected
                             : Op == "!=" ? prop.stringValue != expected
                             : false;
                    }
                    case SerializedPropertyType.Enum:
                    {
                        var expected = Operand.ToObject<string>();
                        var current = prop.enumValueIndex >= 0 && prop.enumValueIndex < prop.enumNames.Length
                            ? prop.enumNames[prop.enumValueIndex]
                            : null;
                        return Op == "==" ? string.Equals(current, expected, StringComparison.OrdinalIgnoreCase)
                             : Op == "!=" ? !string.Equals(current, expected, StringComparison.OrdinalIgnoreCase)
                             : false;
                    }
                    default:
                        return false;
                }
            }

            private static bool CompareNumber(double a, double b, string op)
            {
                switch (op)
                {
                    case "==": return a == b;
                    case "!=": return a != b;
                    case "<":  return a < b;
                    case "<=": return a <= b;
                    case ">":  return a > b;
                    case ">=": return a >= b;
                    default:   return false;
                }
            }
        }

        private static List<PropertyPredicate> ParsePropertyFilter(string json, out string error)
        {
            error = null;
            JObject obj;
            try { obj = JObject.Parse(json); }
            catch (Exception ex) { error = $"propertyFilter must be a JSON object: {ex.Message}"; return null; }

            var list = new List<PropertyPredicate>();
            foreach (var kv in obj)
            {
                var path = kv.Key;
                if (kv.Value is JObject opObj)
                {
                    foreach (var opKv in opObj)
                    {
                        list.Add(new PropertyPredicate
                        {
                            PropertyPath = path,
                            Op = opKv.Key,
                            Operand = opKv.Value
                        });
                    }
                }
                else
                {
                    // A bare value means equality.
                    list.Add(new PropertyPredicate
                    {
                        PropertyPath = path,
                        Op = "==",
                        Operand = kv.Value
                    });
                }
            }
            return list;
        }
    }
}
