// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Unsaved change queries for scenes, prefab stages and assets, to check that work persisted.</summary>
    [McpToolGroup("EditorState")]
    internal static class EditorStateTools
    {
        [McpTool("Return which scenes, prefab stages and assets have unsaved edits. Per loaded scene: {name, path, isDirty, isLoaded}. Reports active prefab stage and its dirty flag, and dirtyAssets: assets changed in memory and not yet saved (first 200, dirtyAssetCount for all). Use after mutations to confirm changes — isDirty=true means in memory, not yet on disk; call scene_save or prefab_close to persist.")]
        public static object GetDirtyState()
        {
            var allScenes = Enumerable.Range(0, SceneManager.sceneCount).Select(i =>
            {
                var scene = SceneManager.GetSceneAt(i);
                return new
                {
                    name = scene.name,
                    path = scene.path,
                    isDirty = scene.isDirty,
                    isLoaded = scene.isLoaded,
                    buildIndex = scene.buildIndex
                };
            }).ToArray();
            var dirtyScenes = allScenes.Where(s => s.isDirty).ToArray();

            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            var prefabStageInfo = stage == null ? null : new
            {
                assetPath = stage.assetPath,
                isDirty = stage.scene.isDirty,
                rootName = stage.prefabContentsRoot != null ? stage.prefabContentsRoot.name : null
            };

            // Assets changed in memory but not saved, which are lost unless something saves them.
            const int maxDirtyAssets = 200;
            var dirtyAssetPaths = DirtyAssetPaths();
            var dirtyAssets = dirtyAssetPaths.Take(maxDirtyAssets).Select(p => new { path = p }).ToArray();

            return new
            {
                anyDirty = dirtyScenes.Length > 0 || (prefabStageInfo?.isDirty ?? false) || dirtyAssetPaths.Count > 0,
                dirtyScenes,
                allScenes,
                prefabStage = prefabStageInfo,
                dirtyAssets,
                dirtyAssetCount = dirtyAssetPaths.Count
            };
        }

        [McpTool("Save assets that have unsaved changes (materials, ScriptableObjects, settings edited in memory): the ones listed, or all of them. Scenes are saved with scene_save, prefab stages by closing them.",
            RequiresApproval = true)]
        public static object SaveAssets(
            [McpDescription("Asset paths to save; omit to save every changed asset")] string[] paths = null)
        {
            var dirty = DirtyAssetPaths();
            if (paths == null)
            {
                AssetDatabase.SaveAssets();
                var left = DirtyAssetPaths();
                return new { saved = dirty.Except(left).ToList(), savedCount = dirty.Except(left).Count(), stillUnsaved = left };
            }

            var unknown = paths.Where(p => string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(p, AssetPathToGUIDOptions.OnlyExistingAssets))).ToList();
            if (unknown.Count > 0)
                return ToolError.NotFound("Asset", string.Join(", ", unknown), suggestion: ToolName.Of(typeof(EditorStateTools), nameof(GetDirtyState)));
            var saved = new System.Collections.Generic.List<string>();
            var notChanged = new System.Collections.Generic.List<string>();
            foreach (var path in paths.Distinct())
            {
                if (!dirty.Contains(path)) { notChanged.Add(path); continue; }
                AssetDatabase.SaveAssetIfDirty(new GUID(AssetDatabase.AssetPathToGUID(path)));
                saved.Add(path);
            }
            var stillDirty = DirtyAssetPaths();
            return new
            {
                saved = saved.Where(p => !stillDirty.Contains(p)).ToList(),
                savedCount = saved.Count(p => !stillDirty.Contains(p)),
                notChanged,
                stillUnsaved = saved.Where(stillDirty.Contains).ToList(),
            };
        }

        /// <summary>List assets changed in memory and not saved, leaving out scenes since scene_save covers them.</summary>
        static System.Collections.Generic.List<string> DirtyAssetPaths() =>
            Resources.FindObjectsOfTypeAll<UnityEngine.Object>()
                .Where(o => o != null && EditorUtility.IsPersistent(o) && EditorUtility.IsDirty(o))
                .Select(AssetDatabase.GetAssetPath)
                .Where(p => !string.IsNullOrEmpty(p) && !p.EndsWith(".unity", System.StringComparison.OrdinalIgnoreCase))
                .Distinct()
                .OrderBy(p => p, System.StringComparer.Ordinal)
                .ToList();
    }
}
