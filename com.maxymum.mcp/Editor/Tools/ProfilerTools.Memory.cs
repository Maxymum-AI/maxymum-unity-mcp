// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Profiling;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.Pool;
using UnityEngine.Profiling;

namespace Maxymum.Mcp.Tools
{
    internal static partial class ProfilerTools
    {
        // Memory census
        // Shows which objects use memory, which profiler_snapshot cannot.

        const string MemoryBaselineKey = "MaxymumMcp.MemoryBaseline";

        [McpTool("memory_top_objects",
            "Census of all loaded Unity objects grouped by type: count + total bytes, sorted by bytes. typeFilter expands one type into its top instances. diff=true compares against the memory_set_baseline snapshot ('Texture2D 120 -> 4500' = leak). Includes editor-internal objects — deltas from opening editor windows are not game leaks.")]
        public static object MemoryTopObjects(
            [McpDescription("Max type rows")] [McpRange(1, 200)] int topTypes = 25,
            [McpDescription("Exact type name to expand into instances, e.g. 'Texture2D'")] string typeFilter = null,
            [McpDescription("Top instances when typeFilter set")] [McpRange(1, 100)] int topInstances = 10,
            [McpDescription("Diff against memory_set_baseline instead of an absolute census")] bool diff = false)
        {
            if (diff)
            {
                var baselineJson = SessionState.GetString(MemoryBaselineKey, null);
                if (string.IsNullOrEmpty(baselineJson))
                    return ToolError.WrongMode("a stored baseline", "none",
                        hint: "call memory_set_baseline first, do the suspect work, then diff");

                var baseline = JObject.Parse(baselineJson);
                var baselineTypes = (JObject)baseline["types"];
                var current = TakeCensus();

                var deltas = new List<(string type, int countBefore, int countAfter, long bytesBefore, long bytesAfter)>();
                var seen = new HashSet<string>();
                foreach (var pair in current)
                {
                    var before = baselineTypes[pair.Key] as JArray;
                    var countBefore = before?[0]?.Value<int>() ?? 0;
                    var bytesBefore = before?[1]?.Value<long>() ?? 0;
                    if (pair.Value.count != countBefore || pair.Value.bytes != bytesBefore)
                        deltas.Add((pair.Key, countBefore, pair.Value.count, bytesBefore, pair.Value.bytes));
                    seen.Add(pair.Key);
                }
                foreach (var property in baselineTypes.Properties())
                {
                    if (seen.Contains(property.Name)) continue;
                    var before = (JArray)property.Value;
                    deltas.Add((property.Name, before[0].Value<int>(), 0, before[1].Value<long>(), 0));
                }

                return new
                {
                    baselineTakenUtc = baseline["takenUtc"]?.Value<string>(),
                    changedTypes = deltas.Count,
                    deltas = deltas
                        .OrderByDescending(d => Math.Abs(d.bytesAfter - d.bytesBefore))
                        .Take(topTypes)
                        .Select(d => new
                        {
                            type = d.type,
                            countBefore = d.countBefore,
                            countAfter = d.countAfter,
                            countDelta = d.countAfter - d.countBefore,
                            bytesBefore = d.bytesBefore,
                            bytesAfter = d.bytesAfter,
                            bytesDelta = d.bytesAfter - d.bytesBefore
                        })
                        .ToList()
                };
            }

            if (typeFilter != null)
            {
                var instances = new List<(UnityEngine.Object obj, long bytes)>();
                foreach (var obj in Resources.FindObjectsOfTypeAll(typeof(UnityEngine.Object)))
                {
                    if (obj == null || obj.GetType().Name != typeFilter) continue;
                    instances.Add((obj, Profiler.GetRuntimeMemorySizeLong(obj)));
                }
                if (instances.Count == 0)
                    return ToolError.NotFound("loaded objects of type", typeFilter,
                        hint: "typeFilter is the short type name as listed by memory_top_objects, e.g. 'Texture2D'");

                return new
                {
                    type = typeFilter,
                    count = instances.Count,
                    totalBytes = instances.Sum(i => i.bytes),
                    instances = instances
                        .OrderByDescending(i => i.bytes)
                        .Take(topInstances)
                        .Select(i =>
                        {
                            var path = AssetDatabase.GetAssetPath(i.obj);
                            return new
                            {
                                name = i.obj.name,
                                bytes = i.bytes,
                                assetPath = string.IsNullOrEmpty(path) ? null : path,
                                hideFlags = i.obj.hideFlags.ToString()
                            };
                        })
                        .ToList()
                };
            }

            var census = TakeCensus();
            return new
            {
                totalObjects = census.Sum(c => c.Value.count),
                totalBytes = census.Sum(c => c.Value.bytes),
                typeCount = census.Count,
                types = census
                    .OrderByDescending(c => c.Value.bytes)
                    .Take(topTypes)
                    .Select(c => new { type = c.Key, c.Value.count, c.Value.bytes })
                    .ToList()
            };
        }

        [McpTool("memory_set_baseline",
            "Snapshot current per-type object counts/bytes as the baseline for memory_top_objects diff=true. Survives domain reload (SessionState); cleared when the editor closes.")]
        public static object MemorySetBaseline()
        {
            var census = TakeCensus();
            var types = new JObject();
            foreach (var pair in census)
                types[pair.Key] = new JArray(pair.Value.count, pair.Value.bytes);

            var baseline = new JObject
            {
                ["takenUtc"] = DateTime.UtcNow.ToString("o"),
                ["isPlaying"] = Application.isPlaying,
                ["types"] = types
            };
            SessionState.SetString(MemoryBaselineKey, baseline.ToString(Newtonsoft.Json.Formatting.None));

            return new
            {
                takenUtc = baseline["takenUtc"].Value<string>(),
                typeCount = census.Count,
                totalObjects = census.Sum(c => c.Value.count),
                totalBytes = census.Sum(c => c.Value.bytes)
            };
        }

        static Dictionary<string, (int count, long bytes)> TakeCensus()
        {
            var census = new Dictionary<string, (int count, long bytes)>();
            foreach (var obj in Resources.FindObjectsOfTypeAll(typeof(UnityEngine.Object)))
            {
                if (obj == null) continue;
                var typeName = obj.GetType().Name;
                var bytes = Profiler.GetRuntimeMemorySizeLong(obj);
                census.TryGetValue(typeName, out var entry);
                census[typeName] = (entry.count + 1, entry.bytes + bytes);
            }
            return census;
        }
    }
}
