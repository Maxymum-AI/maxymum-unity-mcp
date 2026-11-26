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
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    // Signature level impact analysis built on reflection and TypeCache. Method call edges are out of scope.
    [McpToolGroup("Dependency")]
    internal static partial class DependencyTools
    {
        // Categories collected by ScanCodeEdges in a single TypeCache walk.
        [Flags]
        private enum EdgeFlags
        {
            None = 0,
            Declarers = 1,
            Usages = 2,
        }

        [McpTool(
            "Query dependency graph for impact analysis BEFORE editing or deleting an asset. " +
            "Call before editing any .cs (see affected subtypes/declarers/asset refs) or before deleting any asset (confirm nothing references it). " +
            "Faster than grep for class names — catches non-textual refs (prefab→script GUID, scene→material) that text search misses. " +
            "Code edges are SIGNATURE-level only (fields, parameters, returns, inheritance): a type used only inside method bodies (GetComponent<Player>(), new Player()) shows no usage, so for a script also run script_find_in_file before concluding nothing uses it.\n\n" +
            "Script (.cs) returns: codeEdges.subtypes (types that inherit/implement), codeEdges.declarers (types with field/property of this type), codeEdges.usages (method param/return refs), assetEdges.referencedBy (prefabs/scenes/SOs referencing the script), assetEdges.dependsOn (assets the script references via [SerializeField] etc.).\n" +
            "Non-script asset (prefab/material/scene/...): assetEdges.referencedBy + assetEdges.dependsOn only.\n" +
            "Either kind: assetEdges.referencedByProjectSettings lists the Project Settings files that reference it (the render pipeline asset has no other referrer).\n" +
            "Generic types: List<Player> declares/uses both List<> and Player. Both surface.\n" +
            "Drill-downs: dependency_declarers, dependency_usages, dependency_types_for_script, script_find_by_type, reflection_find_subclasses, asset_get_dependencies, asset_get_reverse_dependencies.\n" +
            "maxResults caps each category (1-1000, default 200). If truncated.<category>=true, raise maxResults or call drill-down.")]
        public static object Impact(
            [McpDescription("Asset path, e.g. 'Assets/Scripts/Player.cs' or 'Assets/Prefabs/Player.prefab'. Backslashes accepted.")] string path,
            [McpDescription("Max rows per category (1-1000)")] int maxResults = 200)
        {
            if (string.IsNullOrEmpty(path))
                return ToolError.InvalidArgument("path is empty");

            path = NormalizePath(path);
            maxResults = Mathf.Clamp(maxResults, 1, 1000);

            if (string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path)))
                return ToolError.NotFound("Asset", path, suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));

            var assetType = AssetDatabase.GetMainAssetTypeAtPath(path);
            var assetTypeName = assetType?.Name ?? "Unknown";

            Type scriptType = null;
            if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                var mono = AssetDatabase.LoadAssetAtPath<MonoScript>(path);
                scriptType = mono != null ? mono.GetClass() : null;
            }

            var (dependsOn, dependsOnTrunc) = CollectForwardAssetEdges(path, maxResults);
            var (referencedBy, referencedByTrunc) = CollectReverseAssetEdges(path, maxResults);

            object codeEdges = null;
            bool subtypesTrunc = false, declarersTrunc = false, usagesTrunc = false;
            if (scriptType != null)
            {
                var subtypes = CollectSubtypes(scriptType, maxResults, out subtypesTrunc);

                var declarerList = new List<object>();
                var usageList = new List<object>();
                ScanCodeEdges(scriptType,
                              EdgeFlags.Declarers | EdgeFlags.Usages,
                              includeProperties: true,
                              includeUnityTypes: false,
                              maxResults: maxResults,
                              declarers: declarerList,
                              usages: usageList,
                              truncDeclarers: out declarersTrunc,
                              truncUsages: out usagesTrunc);

                codeEdges = new
                {
                    subtypes,
                    declarers = declarerList,
                    usages = usageList,
                };
            }

            return new
            {
                asset = path,
                assetType = assetTypeName,
                type = scriptType != null ? ToolHelpers.FormatTypeName(scriptType) : null,
                codeEdges,
                assetEdges = new
                {
                    dependsOn,
                    referencedBy,
                    referencedByProjectSettings = ProjectSettingsReferences.ReferrersOf(new[] { path }),
                },
                truncated = new
                {
                    subtypes = subtypesTrunc,
                    declarers = declarersTrunc,
                    usages = usagesTrunc,
                    dependsOn = dependsOnTrunc,
                    referencedBy = referencedByTrunc,
                }
            };
        }
    }
}
