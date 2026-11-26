// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System.Linq;
using Maxymum.Mcp;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Read and set quality, graphics, time and EditorPrefs settings.</summary>
    [McpToolGroup("Settings")]
    internal static class SettingsTools
    {
        // Quality

        [McpTool("Return current quality level + all defined levels (names + indexes). Use settings_set_quality_level to switch.")]
        public static object GetQuality()
        {
            var names = QualitySettings.names;
            return new
            {
                currentLevel = QualitySettings.GetQualityLevel(),
                currentName = names[QualitySettings.GetQualityLevel()],
                count = names.Length,
                levels = names.Select((n, i) => new { index = i, name = n }).ToArray(),
                vSyncCount = QualitySettings.vSyncCount,
                antiAliasing = QualitySettings.antiAliasing,
                shadowDistance = QualitySettings.shadowDistance,
                shadowResolution = QualitySettings.shadowResolution,
                pixelLightCount = QualitySettings.pixelLightCount
            };
        }

        [McpTool("Switch active quality level by index.", RequiresApproval = true)]
        public static object SetQualityLevel(
            [McpDescription("0-based level index. See settings_get_quality.")] int level)
        {
            var names = QualitySettings.names;
            if (level < 0 || level >= names.Length)
                return ToolError.InvalidArgument("level", level,
                    hint: $"valid range 0..{names.Length - 1}; names: {string.Join(", ", names)}");
            QualitySettings.SetQualityLevel(level, applyExpensiveChanges: true);
            return $"Quality level: {names[level]} ({level})";
        }

        [McpTool("Edit scalar values of a specific quality level (vSync, anti-aliasing, shadows, pixel lights, texture mip limit). Omit 'level' to edit the active level. Omit a value to leave it unchanged. QualitySettings writes the active level, so this switches level, applies, then restores the previous active level.",
                 RequiresApproval = true)]
        public static object SetQualityLevelValues(
            [McpDescription("0-based level index to edit. Omit to edit the currently active level. See settings_get_quality.")] int? level = null,
            [McpDescription("VSync count: 0 (off), 1 (every VBlank), 2 (every 2nd VBlank)")] int? vSyncCount = null,
            [McpDescription("MSAA sample count: 0/1 (off), 2, 4, 8")] int? antiAliasing = null,
            [McpDescription("Max shadow rendering distance in world units")] float? shadowDistance = null,
            [McpDescription("Max per-pixel real-time lights")] int? pixelLightCount = null,
            [McpDescription("Global texture mipmap limit: 0 = full res, 1 = half, 2 = quarter (higher = lower-res textures)")] int? globalTextureMipmapLimit = null)
        {
            var names = QualitySettings.names;
            int target = level ?? QualitySettings.GetQualityLevel();
            if (target < 0 || target >= names.Length)
                return ToolError.InvalidArgument("level", target,
                    hint: $"valid range 0..{names.Length - 1}; names: {string.Join(", ", names)}");

            if (vSyncCount.HasValue && (vSyncCount < 0 || vSyncCount > 4))
                return ToolError.InvalidArgument("vSyncCount", vSyncCount, hint: "range 0-4");
            if (pixelLightCount.HasValue && pixelLightCount < 0)
                return ToolError.InvalidArgument("pixelLightCount", pixelLightCount, hint: "must be >= 0");
            if (globalTextureMipmapLimit.HasValue && globalTextureMipmapLimit < 0)
                return ToolError.InvalidArgument("globalTextureMipmapLimit", globalTextureMipmapLimit, hint: "must be >= 0");

            // QualitySettings setters target the active level, so switch, apply, then restore the user's level.
            int previous = QualitySettings.GetQualityLevel();
            bool switched = previous != target;
            try
            {
                if (switched) QualitySettings.SetQualityLevel(target, applyExpensiveChanges: false);

                if (vSyncCount.HasValue) QualitySettings.vSyncCount = vSyncCount.Value;
                if (antiAliasing.HasValue) QualitySettings.antiAliasing = antiAliasing.Value;
                if (shadowDistance.HasValue) QualitySettings.shadowDistance = shadowDistance.Value;
                if (pixelLightCount.HasValue) QualitySettings.pixelLightCount = pixelLightCount.Value;
                if (globalTextureMipmapLimit.HasValue) QualitySettings.globalTextureMipmapLimit = globalTextureMipmapLimit.Value;

                return new
                {
                    level = target,
                    name = names[target],
                    vSyncCount = QualitySettings.vSyncCount,
                    antiAliasing = QualitySettings.antiAliasing,
                    shadowDistance = QualitySettings.shadowDistance,
                    pixelLightCount = QualitySettings.pixelLightCount,
                    globalTextureMipmapLimit = QualitySettings.globalTextureMipmapLimit
                };
            }
            finally
            {
                if (switched) QualitySettings.SetQualityLevel(previous, applyExpensiveChanges: false);
            }
        }

        // Time

        [McpTool("Return Time settings (fixedDeltaTime, timeScale, maximumDeltaTime, maximumParticleDeltaTime). fixedDeltaTime drives FixedUpdate/physics step rate.")]
        public static object GetTime()
        {
            return new
            {
                fixedDeltaTime = Time.fixedDeltaTime,
                timeScale = Time.timeScale,
                maximumDeltaTime = Time.maximumDeltaTime,
                maximumParticleDeltaTime = Time.maximumParticleDeltaTime,
                captureDeltaTime = Time.captureDeltaTime,
                realtimeSinceStartup = Time.realtimeSinceStartup
            };
        }

        [McpTool("Set Time fields. Omit field to leave unchanged. fixedDeltaTime affects physics step rate; timeScale=0 pauses sim.",
                 RequiresApproval = true)]
        public static string SetTime(
            [McpDescription("FixedUpdate step in seconds, e.g. 0.02 = 50Hz")] float? fixedDeltaTime = null,
            [McpDescription("Multiplier: 1=normal, 0=paused, 0.5=slow-mo")] float? timeScale = null,
            [McpDescription("Cap on Time.deltaTime per frame")] float? maximumDeltaTime = null)
        {
            if (fixedDeltaTime.HasValue) Time.fixedDeltaTime = fixedDeltaTime.Value;
            if (timeScale.HasValue) Time.timeScale = timeScale.Value;
            if (maximumDeltaTime.HasValue) Time.maximumDeltaTime = maximumDeltaTime.Value;
            return "Updated Time settings";
        }

        // Graphics

        [McpTool("Return GraphicsSettings: current + default render pipeline asset paths, transparency sort mode, probe blending flags.")]
        public static object GetGraphics()
        {
            var current = GraphicsSettings.currentRenderPipeline;
            var def = GraphicsSettings.defaultRenderPipeline;
            return new
            {
                currentRenderPipeline = current != null ? current.GetType().Name : "Built-in",
                currentRenderPipelinePath = current != null ? AssetDatabase.GetAssetPath(current) : null,
                defaultRenderPipeline = def != null ? def.GetType().Name : "Built-in",
                defaultRenderPipelinePath = def != null ? AssetDatabase.GetAssetPath(def) : null,
                transparencySortMode = GraphicsSettings.transparencySortMode,
                lightsUseLinearIntensity = GraphicsSettings.lightsUseLinearIntensity,
                lightsUseColorTemperature = GraphicsSettings.lightsUseColorTemperature
            };
        }

        [McpTool("Assign the project's default render pipeline asset (GraphicsSettings). Pass a URP/HDRP pipeline asset path to switch off Built-in, or omit/null to clear back to the Built-in pipeline. Use renderpipeline_set to tune an assigned asset's scalars.",
                 RequiresApproval = true)]
        public static object SetGraphicsPipeline(
            [McpDescription("Render pipeline asset (e.g. a URP/HDRP asset under Assets/). Omit or null to clear back to the Built-in pipeline.")] RenderPipelineAsset pipeline = null)
        {
            GraphicsSettings.defaultRenderPipeline = pipeline;
            AssetDatabase.SaveAssets();

            var assigned = GraphicsSettings.defaultRenderPipeline;
            return new
            {
                pipeline = assigned != null ? assigned.name : "BuiltIn",
                type = assigned != null ? assigned.GetType().Name : null,
                path = assigned != null ? AssetDatabase.GetAssetPath(assigned) : null
            };
        }

        // EditorPrefs

        internal static bool LooksLikeCredentialKey(string key)
        {
            var k = key.ToLowerInvariant().Replace("_", "").Replace("-", "").Replace(".", "");
            return k.Contains("apikey") || k.Contains("token") || k.Contains("password") || k.Contains("passwd")
                || k.Contains("secret") || k.Contains("credential") || k.Contains("privatekey");
        }

        [McpTool("Read an EditorPrefs entry. Tries string/int/float/bool — returns first that has a value. EditorPrefs are user-machine-wide, NOT project-scoped. A key named like a credential (api key, token, password, secret) is not read.")]
        public static object GetPref(
            [McpDescription("EditorPref key")] string key)
        {
            if (string.IsNullOrEmpty(key))
                return ToolError.InvalidArgument("key", key, hint: "key cannot be empty");

            // This tool runs unasked, and packages keep plain text credentials in EditorPrefs.
            if (LooksLikeCredentialKey(key))
                return ToolError.InvalidArgument("key", key,
                    hint: "that key is named like a credential (key, token, password, secret); this tool does not read credentials.");

            var has = EditorPrefs.HasKey(key);
            if (!has)
                return new
                {
                    key,
                    exists = false
                };

            // EditorPrefs has no GetType API, so read every type. The store coerces.
            return new
            {
                key,
                exists = true,
                asString = EditorPrefs.GetString(key),
                asInt = EditorPrefs.GetInt(key, int.MinValue),
                asFloat = EditorPrefs.GetFloat(key, float.MinValue),
                asBool = EditorPrefs.GetBool(key)
            };
        }

        [McpTool("Write an EditorPrefs entry. Pick typed parameter matching the value. EditorPrefs are user-machine-wide and persist across projects — be cautious.",
                 RequiresApproval = true)]
        public static object SetPref(
            [McpDescription("EditorPref key")] string key,
            [McpDescription("String value")] string stringValue = null,
            [McpDescription("Int value")] long? intValue = null,
            [McpDescription("Float value")] float? floatValue = null,
            [McpDescription("Bool value")] bool? boolValue = null)
        {
            if (string.IsNullOrEmpty(key))
                return ToolError.InvalidArgument("key", key, hint: "key cannot be empty");

            // EditorPrefs stores a 32 bit int, so a larger value is refused.
            if (intValue.HasValue && (intValue.Value < int.MinValue || intValue.Value > int.MaxValue))
                return ToolError.InvalidArgument("intValue", intValue.Value,
                    hint: $"EditorPrefs holds a 32-bit int ({int.MinValue} to {int.MaxValue}); pass a larger number as stringValue. Nothing was written.");

            int set = 0;
            if (stringValue != null) { EditorPrefs.SetString(key, stringValue); set++; }
            if (intValue.HasValue) { EditorPrefs.SetInt(key, (int)intValue.Value); set++; }
            if (floatValue.HasValue) { EditorPrefs.SetFloat(key, floatValue.Value); set++; }
            if (boolValue.HasValue) { EditorPrefs.SetBool(key, boolValue.Value); set++; }

            if (set == 0)
                return ToolError.InvalidArgument("value",
                    "<none specified>",
                    hint: "pass exactly one of stringValue / intValue / floatValue / boolValue.");

            return $"Set EditorPref '{key}'";
        }

        [McpTool("Delete an EditorPrefs entry. EditorPrefs are user-machine-wide and shared across "
            + "every project on this machine, so this removes it everywhere, and there is no undo.",
            RequiresApproval = true)]
        public static object DeletePref(
            [McpDescription("EditorPref key")] string key)
        {
            if (string.IsNullOrEmpty(key))
                return ToolError.InvalidArgument("key", key, hint: "key cannot be empty");
            if (!EditorPrefs.HasKey(key))
                return ToolError.NotFound("EditorPref", key);
            EditorPrefs.DeleteKey(key);
            return $"Deleted EditorPref '{key}'";
        }
    }
}
