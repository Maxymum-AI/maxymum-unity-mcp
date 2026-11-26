// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    [McpToolGroup("Build")]
    internal static partial class BuildTools
    {
        // A named type, since a List of an anonymous type cannot be declared.
        private class BuildDiagnostic
        {
            public string step;
            public string message;
        }

        [McpTool("Get current build settings: target platform, scenes, scripting backend.")]
        public static object GetSettings()
        {
            return new
            {
                activeBuildTarget = EditorUserBuildSettings.activeBuildTarget,
                selectedBuildTargetGroup = EditorUserBuildSettings.selectedBuildTargetGroup,
                development = EditorUserBuildSettings.development,
                scenes = EditorBuildSettings.scenes.Select(scene => new
                {
                    path = scene.path,
                    enabled = scene.enabled,
                    guid = scene.guid.ToString()
                }).ToArray()
            };
        }

        [McpTool("Add a scene to the Build Settings scene list.", RequiresApproval = true,
            Effect = McpToolEffect.MutatesAdditively)]
        public static object AddScene(
            [McpDescription("Scene asset path, e.g. 'Assets/Scenes/Game.unity'")] string scenePath,
            [McpDescription("Whether scene is enabled")] bool enabled = true)
        {
            // Only a real scene asset becomes an entry, so a typo adds nothing.
            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(scenePath) == null)
                return ToolError.NotFound("Scene asset", scenePath,
                    hint: "asset_find with filter 't:Scene' lists the project's scenes. Nothing was added.");

            var scenes = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);

            if (scenes.Any(s => s.path == scenePath))
                return ToolError.Conflict($"Scene already in build settings: {scenePath}",
                    hint: "use build_get_settings to see current list.");

            scenes.Add(new EditorBuildSettingsScene(scenePath, enabled));
            EditorBuildSettings.scenes = scenes.ToArray();
            return $"Added scene to build settings: {scenePath}";
        }

        [McpTool("Remove a scene from the Build Settings scene list.", RequiresApproval = true)]
        public static object RemoveScene(
            [McpDescription("Scene asset path")] string scenePath)
        {
            var scenes = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            int removed = scenes.RemoveAll(s => s.path == scenePath);

            if (removed == 0)
                return ToolError.NotFound("Scene in build settings", scenePath,
                    suggestion: ToolName.Of(typeof(BuildTools), nameof(BuildTools.GetSettings)));

            EditorBuildSettings.scenes = scenes.ToArray();
            return $"Removed scene from build settings: {scenePath}";
        }

        [McpTool("Reorder the Build Settings scenes: pass every listed scene once, in the new order. Each keeps its enabled flag. To add or remove scenes use build_add_scene / build_remove_scene.", RequiresApproval = true)]
        public static object SetSceneOrder(
            [McpDescription("Every scene path now in Build Settings, in the new order")] string[] scenePaths)
        {
            // The list must name exactly the current scenes, so a reorder never drops, enables or invents one.
            var current = EditorBuildSettings.scenes;
            var byPath = current.GroupBy(s => s.path).ToDictionary(g => g.Key, g => g.First());
            var passed = scenePaths ?? new string[0];

            var duplicates = passed.GroupBy(p => p).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            if (duplicates.Count > 0)
                return ToolError.InvalidArgument("scenePaths", string.Join(", ", duplicates),
                    hint: "each scene may appear once; nothing was changed.");
            var unknown = passed.Where(p => !byPath.ContainsKey(p)).ToList();
            var missing = current.Select(s => s.path).Where(p => !passed.Contains(p)).Distinct().ToList();
            if (unknown.Count > 0 || missing.Count > 0)
            {
                var parts = new List<string>();
                if (unknown.Count > 0) parts.Add("not in Build Settings: " + string.Join(", ", unknown));
                if (missing.Count > 0) parts.Add("left out: " + string.Join(", ", missing));
                return ToolError.InvalidArgument("scenePaths", string.Join("; ", parts),
                    hint: "a reorder names every scene in Build Settings once (build_get_settings lists them); add or remove "
                        + "scenes with build_add_scene / build_remove_scene. Nothing was changed.");
            }

            EditorBuildSettings.scenes = passed.Select(p => new EditorBuildSettingsScene(p, byPath[p].enabled)).ToArray();
            return $"Set build scene order ({passed.Length} scenes)";
        }

        [McpTool("Get player settings: company/product name, version, identity, scripting backend, stripping, and icon presence for the active build target.")]
        public static object GetPlayerSettings()
        {
            var named = CurrentNamedTarget();
            int iconCount = 0;
            try { iconCount = PlayerSettings.GetIcons(named, IconKind.Any)?.Length ?? 0; }
            catch { /* GetIcons throws for targets without icon support. */ }

            return new
            {
                companyName = PlayerSettings.companyName,
                productName = PlayerSettings.productName,
                bundleVersion = PlayerSettings.bundleVersion,
                applicationIdentifier = PlayerSettings.GetApplicationIdentifier(named),
                defaultIsFullScreen = PlayerSettings.fullScreenMode,
                runInBackground = PlayerSettings.runInBackground,
                colorSpace = PlayerSettings.colorSpace,
                apiCompatibilityLevel = PlayerSettings.GetApiCompatibilityLevel(named),
                scriptingBackend = PlayerSettings.GetScriptingBackend(named),
                il2CppCompilerConfiguration = PlayerSettings.GetIl2CppCompilerConfiguration(named),
                managedStrippingLevel = PlayerSettings.GetManagedStrippingLevel(named),
                androidBundleVersionCode = PlayerSettings.Android.bundleVersionCode,
                iosBuildNumber = PlayerSettings.iOS.buildNumber,
                buildTargetGroup = EditorUserBuildSettings.selectedBuildTargetGroup.ToString(),
                hasIcons = iconCount > 0,
                iconCount
            };
        }

        [McpTool("Set basic player settings: company name, product name, version.", RequiresApproval = true)]
        public static string SetPlayerSettings(
            [McpDescription("Company name")] string companyName = null,
            [McpDescription("Product name")] string productName = null,
            [McpDescription("Bundle version")] string version = null)
        {
            var changed = new List<string>();

            if (companyName != null)
            {
                PlayerSettings.companyName = companyName;
                changed.Add($"companyName={companyName}");
            }
            if (productName != null)
            {
                PlayerSettings.productName = productName;
                changed.Add($"productName={productName}");
            }
            if (version != null)
            {
                PlayerSettings.bundleVersion = version;
                changed.Add($"version={version}");
            }

            if (changed.Count == 0)
                return "No settings changed";

            return $"Updated player settings: {string.Join(", ", changed)}";
        }
    }
}
