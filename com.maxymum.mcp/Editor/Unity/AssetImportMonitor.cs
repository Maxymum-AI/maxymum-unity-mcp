// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>
    /// Monitors asset imports and pushes notifications for issues via standard MCP logging.
    /// </summary>
    internal class AssetImportMonitor : AssetPostprocessor
    {
        static void OnPostprocessAllAssets(
            string[] importedAssets, string[] deletedAssets,
            string[] movedAssets, string[] movedFromAssetPaths)
        {
            if (importedAssets.Length == 0) return;

            var issues = new List<string>();

            foreach (var path in importedAssets)
            {
                if (path.EndsWith(".prefab"))
                {
                    var prefab = AssetDatabase.LoadMainAssetAtPath(path) as GameObject;
                    if (prefab != null)
                    {
                        int missing = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(prefab);
                        if (missing > 0)
                            issues.Add($"Prefab '{path}' has {missing} missing script reference(s)");
                    }
                }

                if (path.EndsWith(".mat"))
                {
                    var material = AssetDatabase.LoadAssetAtPath<Material>(path);
                    if (material != null && material.shader != null && material.shader.name == "Hidden/InternalErrorShader")
                        issues.Add($"Material '{path}' has a broken/missing shader");
                }
            }

            if (deletedAssets.Length > 0 && deletedAssets.Length <= 20)
            {
                McpNotify.LogAsync("info",
                    $"{deletedAssets.Length} asset(s) deleted: {string.Join(", ", deletedAssets)}",
                    "AssetImportMonitor");
            }
            else if (deletedAssets.Length > 20)
            {
                McpNotify.LogAsync("info",
                    $"{deletedAssets.Length} asset(s) deleted",
                    "AssetImportMonitor");
            }

            foreach (var issue in issues)
                McpNotify.LogAsync("warning", issue, "AssetImportMonitor");
        }

        // Detect models imported with missing materials
        void OnPostprocessModel(GameObject g)
        {
            var renderers = g.GetComponentsInChildren<Renderer>(true);
            foreach (var renderer in renderers)
            {
                if (renderer.sharedMaterials == null) continue;
                for (int i = 0; i < renderer.sharedMaterials.Length; i++)
                {
                    if (renderer.sharedMaterials[i] == null)
                    {
                        McpNotify.LogAsync("warning",
                            $"Model '{assetPath}' has null material on '{renderer.name}' (slot {i})",
                            "AssetImportMonitor");
                        return; // One notification per model is enough
                    }
                }
            }
        }
    }
}
