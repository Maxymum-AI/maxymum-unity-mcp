// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Linq;
using Maxymum.Mcp;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Maxymum.Mcp.Tools
{
    [McpToolGroup("Lighting")]
    internal static class LightingTools
    {
        [McpTool("List every Light component in the active scene with a summary: path, type, color, intensity, range, bake mode, shadows, enabled state.")]
        public static object List()
        {
            var lights = ObjectFindCompat.All<Light>()
                .Select(l => new
                {
                    gameObjectPath = ToolHelpers.GameObjectToPath(l.gameObject),
                    name = l.name,
                    enabled = l.enabled && l.gameObject.activeInHierarchy,
                    type = l.type,
                    color = ToolHelpers.SerializeColor(l.color),
                    intensity = l.intensity,
                    range = l.range,
                    spotAngle = l.spotAngle,
                    mode = l.lightmapBakeType,
                    shadows = l.shadows
                })
                .ToArray();
            return new
            {
                count = lights.Length,
                lights
            };
        }

        [McpTool("Create a new light in the scene.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object Create(
            [McpDescription("'Directional', 'Point', 'Spot', or 'Area'")] string type,
            [McpDescription("Optional name")] string name = null)
        {
            if (!Enum.TryParse<LightType>(type, true, out var lightType))
                return ToolError.InvalidArgument("type", type,
                    allowed: new[] { "Directional", "Point", "Spot", "Area" });

            var go = new GameObject(name ?? $"{type} Light");
            var light = go.AddComponent<Light>();
            light.type = lightType;
            Undo.RegisterCreatedObjectUndo(go, $"Create {type} Light");

            return new
            {
                name = go.name,
                path = ToolHelpers.GameObjectToPath(go),
                type = type,
                intensity = light.intensity,
                color = ToolHelpers.SerializeColor(light.color)
            };
        }

        [McpTool("Get Light properties from a GameObject.")]
        public static object GetInfo(Light light)
        {
            return new
            {
                type = light.type,
                color = ToolHelpers.SerializeColor(light.color),
                intensity = light.intensity,
                range = light.range,
                spotAngle = light.spotAngle,
                shadows = light.shadows,
                shadowStrength = light.shadowStrength,
                renderMode = light.renderMode,
                // cookieSize2D exists from 6000.3. Older versions have only the scalar cookieSize, with the same value.
#if UNITY_6000_3_OR_NEWER
                cookieSize = $"{light.cookieSize2D.x}, {light.cookieSize2D.y}",
#else
                cookieSize = $"{light.cookieSize}, {light.cookieSize}",
#endif
                bounceIntensity = light.bounceIntensity
            };
        }

        [McpTool("Set the color of a light.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static string SetColor(
            Light light,
            [McpDescription("Red 0-1")] [McpRange(0f, 1f)] float r,
            [McpDescription("Green 0-1")] [McpRange(0f, 1f)] float g,
            [McpDescription("Blue 0-1")] [McpRange(0f, 1f)] float b)
        {
            Undo.RecordObject(light, "Set light color");
            light.color = new Color(r, g, b);
            return $"Set light color to ({r}, {g}, {b})";
        }

        [McpTool("Set the intensity of a light.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetIntensity(
            Light light,
            [McpDescription("Intensity, 0 or more. No upper bound: physically based setups use values in the thousands.")] float intensity)
        {
            if (intensity < 0f || float.IsNaN(intensity) || float.IsInfinity(intensity))
                return ToolError.InvalidArgument("intensity", intensity, hint: "0 or more.");
            Undo.RecordObject(light, "Set light intensity");
            light.intensity = intensity;
            return $"Set light intensity to {intensity}";
        }

        [McpTool("Set the range of a point or spot light.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static string SetRange(
            Light light,
            [McpDescription("Range")] [McpRange(0f, 1000f)] float range)
        {
            Undo.RecordObject(light, "Set light range");
            light.range = range;
            return $"Set light range to {range}";
        }

        [McpTool("Get RenderSettings environment and ambient lighting info.")]
        public static object GetEnvironment()
        {
            return new
            {
                ambientMode = RenderSettings.ambientMode,
                ambientColor = ToolHelpers.SerializeColor(RenderSettings.ambientLight),
                ambientSkyColor = ToolHelpers.SerializeColor(RenderSettings.ambientSkyColor),
                ambientEquatorColor = ToolHelpers.SerializeColor(RenderSettings.ambientEquatorColor),
                ambientGroundColor = ToolHelpers.SerializeColor(RenderSettings.ambientGroundColor),
                ambientIntensity = RenderSettings.ambientIntensity,
                fogEnabled = RenderSettings.fog,
                fogColor = ToolHelpers.SerializeColor(RenderSettings.fogColor),
                fogMode = RenderSettings.fogMode,
                fogDensity = RenderSettings.fogDensity,
                fogStartDistance = RenderSettings.fogStartDistance,
                fogEndDistance = RenderSettings.fogEndDistance,
                reflectionIntensity = RenderSettings.reflectionIntensity,
                skybox = RenderSettings.skybox != null ? RenderSettings.skybox.name : "null",
                skyboxPath = RenderSettings.skybox != null ? AssetDatabase.GetAssetPath(RenderSettings.skybox) : null
            };
        }

        [McpTool("Set RenderSettings environment lighting: skybox, fog, ambient mode/colors, intensities. Omit a field to leave it unchanged. Mirrors lighting_get_environment. Note: in URP/HDRP, Volume overrides may take visual precedence over some of these values.",
            RequiresApproval = true, SceneOnly = true)]
        public static object SetEnvironment(
            [McpDescription("Skybox material asset path")] Material skybox = null,
            [McpDescription("Enable fog")] bool? fogEnabled = null,
            [McpDescription("'Linear', 'Exponential', 'ExponentialSquared'")] string fogMode = null,
            [McpDescription("Fog color {r,g,b,a}")] Color? fogColor = null,
            [McpDescription("Fog density (Exponential modes)")] [McpRange(0f, 1f)] float? fogDensity = null,
            [McpDescription("Fog start distance (Linear mode)")] float? fogStartDistance = null,
            [McpDescription("Fog end distance (Linear mode)")] float? fogEndDistance = null,
            [McpDescription("'Skybox', 'Trilight', or 'Flat'")] string ambientMode = null,
            [McpDescription("Sky/top ambient color {r,g,b,a}")] Color? ambientSkyColor = null,
            [McpDescription("Equator ambient color (Trilight) {r,g,b,a}")] Color? ambientEquatorColor = null,
            [McpDescription("Ground ambient color (Trilight) {r,g,b,a}")] Color? ambientGroundColor = null,
            [McpDescription("Ambient intensity multiplier (Skybox mode)")] [McpRange(0f, 8f)] float? ambientIntensity = null,
            [McpDescription("Reflection intensity multiplier")] [McpRange(0f, 1f)] float? reflectionIntensity = null)
        {
            if (skybox == null && fogEnabled == null && fogMode == null && fogColor == null &&
                fogDensity == null && fogStartDistance == null && fogEndDistance == null &&
                ambientMode == null && ambientSkyColor == null && ambientEquatorColor == null &&
                ambientGroundColor == null && ambientIntensity == null && reflectionIntensity == null)
            {
                return ToolError.InvalidArgument("Nothing to set",
                    hint: "pass at least one environment field");
            }

            FogMode parsedFogMode = default;
            if (fogMode != null && !Enum.TryParse(fogMode, ignoreCase: true, result: out parsedFogMode))
                return ToolError.InvalidArgument("fogMode", fogMode,
                    allowed: new[] { "Linear", "Exponential", "ExponentialSquared" });

            AmbientMode parsedAmbientMode = default;
            if (ambientMode != null && !Enum.TryParse(ambientMode, ignoreCase: true, result: out parsedAmbientMode))
                return ToolError.InvalidArgument("ambientMode", ambientMode,
                    allowed: new[] { "Skybox", "Trilight", "Flat" });

            // RenderSettings has no Undo support and saves with the scene, so the scene is marked dirty below.
            if (skybox != null) RenderSettings.skybox = skybox;
            if (fogEnabled.HasValue) RenderSettings.fog = fogEnabled.Value;
            if (fogMode != null) RenderSettings.fogMode = parsedFogMode;
            if (fogColor.HasValue) RenderSettings.fogColor = fogColor.Value;
            if (fogDensity.HasValue) RenderSettings.fogDensity = fogDensity.Value;
            if (fogStartDistance.HasValue) RenderSettings.fogStartDistance = fogStartDistance.Value;
            if (fogEndDistance.HasValue) RenderSettings.fogEndDistance = fogEndDistance.Value;
            if (ambientMode != null) RenderSettings.ambientMode = parsedAmbientMode;
            if (ambientSkyColor.HasValue) RenderSettings.ambientSkyColor = ambientSkyColor.Value;
            if (ambientEquatorColor.HasValue) RenderSettings.ambientEquatorColor = ambientEquatorColor.Value;
            if (ambientGroundColor.HasValue) RenderSettings.ambientGroundColor = ambientGroundColor.Value;
            if (ambientIntensity.HasValue) RenderSettings.ambientIntensity = ambientIntensity.Value;
            if (reflectionIntensity.HasValue) RenderSettings.reflectionIntensity = reflectionIntensity.Value;

            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(
                UnityEngine.SceneManagement.SceneManager.GetActiveScene());

            return GetEnvironment();
        }

        [McpTool("Set the ambient lighting color (used while the ambient mode is Flat). Saved with the active scene.", RequiresApproval = true, SceneOnly = true)]
        public static string SetAmbient(
            [McpDescription("Red 0-1")] [McpRange(0f, 1f)] float r,
            [McpDescription("Green 0-1")] [McpRange(0f, 1f)] float g,
            [McpDescription("Blue 0-1")] [McpRange(0f, 1f)] float b)
        {
            // RenderSettings has no Undo support and saves with the scene, so mark it dirty or the change is lost.
            RenderSettings.ambientLight = new Color(r, g, b);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
            var result = $"Set ambient color to ({r}, {g}, {b})";
            if (RenderSettings.ambientMode != UnityEngine.Rendering.AmbientMode.Flat)
                result += $". Note: the ambient mode is {RenderSettings.ambientMode}, which does not use this colour; it applies once the mode is Flat (lighting_set_environment).";
            return result;
        }

        [McpTool("Start an async lightmap bake of every loaded scene. Returns immediately — poll lighting_get_bake_status for progress and completion.", RequiresApproval = true)]
        public static object Bake()
        {
            if (Lightmapping.isRunning)
                return ToolError.Conflict("A lightmap bake is already running.",
                    hint: "poll lighting_get_bake_status, or lighting_cancel_bake to stop it");

            if (!Lightmapping.BakeAsync())
                return ToolError.Conflict("Unity could not start the bake.",
                    hint: "check the Lighting window for blocking issues (e.g. no contributing static geometry, missing graphics device)");

            return new { started = true, note = "Bake running in background — poll lighting_get_bake_status." };
        }

        [McpTool("Status of lightmap baking: whether a bake is running, how many lightmaps the active scene currently has, and when the last bake completed this editor session.")]
        public static object GetBakeStatus()
        {
            var completedUtc = SessionState.GetString(LightingBakeEvents.LastBakeCompletedKey, null);
            double? secondsSinceCompleted = null;
            if (completedUtc != null &&
                DateTime.TryParse(completedUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out var completed))
            {
                secondsSinceCompleted = (DateTime.UtcNow - completed).TotalSeconds;
            }

            return new
            {
                isRunning = Lightmapping.isRunning,
                lightmapCount = LightmapSettings.lightmaps?.Length ?? 0,
                lastBakeCompletedUtc = completedUtc,
                secondsSinceCompleted
            };
        }

        [McpTool("Cancel the running lightmap bake.", RequiresApproval = true)]
        public static object CancelBake()
        {
            if (!Lightmapping.isRunning)
                return ToolError.Conflict("No lightmap bake is running.");

            Lightmapping.Cancel();
            return "Bake cancelled";
        }

        // Probes and settings

        [McpTool("Create a LightProbeGroup with a grid of probe positions inside given bounds. For baked lighting of dynamic objects.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object AddLightProbeGroup(
            [McpDescription("Center X")] float centerX,
            [McpDescription("Center Y")] float centerY,
            [McpDescription("Center Z")] float centerZ,
            [McpDescription("Grid size X")] float sizeX,
            [McpDescription("Grid size Y")] float sizeY,
            [McpDescription("Grid size Z")] float sizeZ,
            [McpDescription("Probes per axis (4 = 4x4x4 = 64 probes)")] [McpRange(2, 16)] int probesPerAxis = 4,
            [McpDescription("GameObject name")] string name = "LightProbes")
        {
            var go = new GameObject(name);
            go.transform.position = new Vector3(centerX, centerY, centerZ);
            var group = go.AddComponent<LightProbeGroup>();

            var positions = new System.Collections.Generic.List<Vector3>();
            var step = new Vector3(
                probesPerAxis > 1 ? sizeX / (probesPerAxis - 1) : 0,
                probesPerAxis > 1 ? sizeY / (probesPerAxis - 1) : 0,
                probesPerAxis > 1 ? sizeZ / (probesPerAxis - 1) : 0);
            var origin = new Vector3(-sizeX / 2, -sizeY / 2, -sizeZ / 2);

            for (int x = 0; x < probesPerAxis; x++)
                for (int y = 0; y < probesPerAxis; y++)
                    for (int z = 0; z < probesPerAxis; z++)
                        positions.Add(origin + new Vector3(step.x * x, step.y * y, step.z * z));

            group.probePositions = positions.ToArray();
            Undo.RegisterCreatedObjectUndo(go, "Add LightProbeGroup");

            return new
            {
                name = name,
                path = ToolHelpers.GameObjectToPath(go),
                probeCount = positions.Count
            };
        }

        [McpTool("Create a ReflectionProbe at the given position. Modes: 'Baked' (offline, no runtime cost), 'Realtime' (per-frame), 'Custom' (manual cubemap).",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object AddReflectionProbe(
            [McpDescription("Center X")] float centerX,
            [McpDescription("Center Y")] float centerY,
            [McpDescription("Center Z")] float centerZ,
            [McpDescription("Box size X")] float sizeX = 10f,
            [McpDescription("Box size Y")] float sizeY = 10f,
            [McpDescription("Box size Z")] float sizeZ = 10f,
            [McpDescription("'Baked', 'Realtime', or 'Custom'")] string mode = "Baked",
            [McpDescription("GameObject name")] string name = "ReflectionProbe")
        {
            if (!Enum.TryParse<ReflectionProbeMode>(mode, ignoreCase: true, result: out var probeMode))
                return ToolError.InvalidArgument("mode", mode,
                    allowed: new[] { "Baked", "Realtime", "Custom" });

            var go = new GameObject(name);
            go.transform.position = new Vector3(centerX, centerY, centerZ);
            var probe = go.AddComponent<ReflectionProbe>();
            probe.size = new Vector3(sizeX, sizeY, sizeZ);
            probe.mode = probeMode;
            Undo.RegisterCreatedObjectUndo(go, "Add ReflectionProbe");

            return new
            {
                name = name,
                path = ToolHelpers.GameObjectToPath(go),
                mode = probe.mode
            };
        }

        [McpTool("Return the active LightingSettings asset properties: lightmapper, sample counts, lightmap size, indirect resolution.")]
        public static object GetSettings()
        {
            // lightingSettings throws when the active scene has no asset assigned.
            LightingSettings settings;
            try { settings = Lightmapping.lightingSettings; }
            catch (System.Exception)
            {
                return new
                {
                    note = "No LightingSettings assigned to the active scene — Unity uses default values. Assign one via Window > Rendering > Lighting > Scene > Lighting Settings."
                };
            }
            if (settings == null)
            {
                return new
                {
                    note = "No LightingSettings assigned to the active scene — Unity uses default values. Assign one via Window > Rendering > Lighting > Scene > Lighting Settings."
                };
            }

            return new
            {
                assetPath = AssetDatabase.GetAssetPath(settings),
                lightmapper = settings.lightmapper,
                lightmapMaxSize = settings.lightmapMaxSize,
                directSampleCount = settings.directSampleCount,
                indirectSampleCount = settings.indirectSampleCount,
                environmentSampleCount = settings.environmentSampleCount,
                bounces = settings.maxBounces,
                lightmapCompression = settings.lightmapCompression,
                mixedBakeMode = settings.mixedBakeMode,
                realtimeGI = settings.realtimeGI,
                bakedGI = settings.bakedGI,
                filteringMode = settings.filteringMode
            };
        }

        [McpTool("Set properties on the active LightingSettings asset: lightmapper, sample counts, GI toggles, compression, mixed mode. Omit a field to leave it unchanged. Creates + assigns a LightingSettings asset when the scene has none. Mirrors lighting_get_settings.",
            RequiresApproval = true, SceneOnly = true)]
        public static object SetSettings(
            [McpDescription("'ProgressiveCPU' or 'ProgressiveGPU'")] string lightmapper = null,
            [McpDescription("Max lightmap size in pixels (power of two, e.g. 512, 1024, 2048)")] int? lightmapMaxSize = null,
            [McpDescription("Direct lighting sample count (draft: 8, final: 32)")] int? directSampleCount = null,
            [McpDescription("Indirect lighting sample count (draft: 64, final: 512)")] int? indirectSampleCount = null,
            [McpDescription("Environment lighting sample count")] int? environmentSampleCount = null,
            [McpDescription("Max indirect light bounces")] [McpRange(0, 100)] int? maxBounces = null,
            [McpDescription("'None', 'LowQuality', 'NormalQuality', or 'HighQuality'")] string lightmapCompression = null,
            [McpDescription("'IndirectOnly', 'Shadowmask', or 'Subtractive'")] string mixedBakeMode = null,
            [McpDescription("Enable realtime (Enlighten) GI")] bool? realtimeGI = null,
            [McpDescription("Enable baked GI (lightmaps)")] bool? bakedGI = null,
            [McpDescription("Lightmap denoising: 'None', 'Auto', or 'Advanced'")] string filteringMode = null,
            [McpDescription("Where to save a NEW LightingSettings asset when the scene has none assigned. Ignored when one is already assigned.")] string saveAssetPath = "Assets/LightingSettings.asset")
        {
            if (lightmapper == null && lightmapMaxSize == null && directSampleCount == null &&
                indirectSampleCount == null && environmentSampleCount == null && maxBounces == null &&
                lightmapCompression == null && mixedBakeMode == null && realtimeGI == null &&
                bakedGI == null && filteringMode == null)
            {
                return ToolError.InvalidArgument("Nothing to set",
                    hint: "pass at least one LightingSettings field");
            }

            // Parse every enum first, so a bad value creates no asset and changes nothing.
            LightingSettings.Lightmapper parsedLightmapper = default;
            if (lightmapper != null && !Enum.TryParse(lightmapper, ignoreCase: true, result: out parsedLightmapper))
                return ToolError.InvalidArgument("lightmapper", lightmapper,
                    allowed: Enum.GetNames(typeof(LightingSettings.Lightmapper)));

            LightmapCompression parsedCompression = default;
            if (lightmapCompression != null && !Enum.TryParse(lightmapCompression, ignoreCase: true, result: out parsedCompression))
                return ToolError.InvalidArgument("lightmapCompression", lightmapCompression,
                    allowed: Enum.GetNames(typeof(LightmapCompression)));

            MixedLightingMode parsedMixedMode = default;
            if (mixedBakeMode != null && !Enum.TryParse(mixedBakeMode, ignoreCase: true, result: out parsedMixedMode))
                return ToolError.InvalidArgument("mixedBakeMode", mixedBakeMode,
                    allowed: Enum.GetNames(typeof(MixedLightingMode)));

            LightingSettings.FilterMode parsedFilterMode = default;
            if (filteringMode != null && !Enum.TryParse(filteringMode, ignoreCase: true, result: out parsedFilterMode))
                return ToolError.InvalidArgument("filteringMode", filteringMode,
                    allowed: Enum.GetNames(typeof(LightingSettings.FilterMode)));

            // lightingSettings throws when none is assigned. A new one is saved as an asset, or a scene reload loses it.
            LightingSettings settings = null;
            try { settings = Lightmapping.lightingSettings; }
            catch (System.Exception) { /* None is assigned. */ }

            bool created = false;
            if (settings == null)
            {
                var path = string.IsNullOrEmpty(saveAssetPath) ? "Assets/LightingSettings.asset" : saveAssetPath;
                if (!path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase)) path += ".asset";

                var existing = AssetDatabase.LoadAssetAtPath<LightingSettings>(path);
                if (existing != null)
                {
                    settings = existing;
                }
                else if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path) != null)
                {
                    return ToolError.Conflict($"Cannot create LightingSettings at '{path}' — a different asset already exists there.",
                        hint: "pass a different saveAssetPath");
                }
                else
                {
                    settings = new LightingSettings { name = System.IO.Path.GetFileNameWithoutExtension(path) };
                    var missingFolder = AssetFolders.EnsureParentFolder(path);
                    if (missingFolder != null) return missingFolder;
                    AssetDatabase.CreateAsset(settings, path);
                    created = true;
                }

                Lightmapping.lightingSettings = settings;
                // The scene stores the reference, so mark it dirty or the assignment is lost.
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(
                    UnityEngine.SceneManagement.SceneManager.GetActiveScene());
            }

            if (lightmapper != null) settings.lightmapper = parsedLightmapper;
            if (lightmapMaxSize.HasValue) settings.lightmapMaxSize = lightmapMaxSize.Value;
            if (directSampleCount.HasValue) settings.directSampleCount = directSampleCount.Value;
            if (indirectSampleCount.HasValue) settings.indirectSampleCount = indirectSampleCount.Value;
            if (environmentSampleCount.HasValue) settings.environmentSampleCount = environmentSampleCount.Value;
            if (maxBounces.HasValue) settings.maxBounces = maxBounces.Value;
            if (lightmapCompression != null) settings.lightmapCompression = parsedCompression;
            if (mixedBakeMode != null) settings.mixedBakeMode = parsedMixedMode;
            if (realtimeGI.HasValue) settings.realtimeGI = realtimeGI.Value;
            if (bakedGI.HasValue) settings.bakedGI = bakedGI.Value;
            if (filteringMode != null) settings.filteringMode = parsedFilterMode;

            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();

            return new
            {
                created,
                assetPath = AssetDatabase.GetAssetPath(settings),
                lightmapper = settings.lightmapper,
                lightmapMaxSize = settings.lightmapMaxSize,
                directSampleCount = settings.directSampleCount,
                indirectSampleCount = settings.indirectSampleCount,
                environmentSampleCount = settings.environmentSampleCount,
                bounces = settings.maxBounces,
                lightmapCompression = settings.lightmapCompression,
                mixedBakeMode = settings.mixedBakeMode,
                realtimeGI = settings.realtimeGI,
                bakedGI = settings.bakedGI,
                filteringMode = settings.filteringMode
            };
        }
    }

    /// <summary>Records when the last lightmap bake completed, for lighting_get_bake_status. SessionState keeps it across domain reloads and clears it on editor restart.</summary>
    [InitializeOnLoad]
    internal static class LightingBakeEvents
    {
        internal const string LastBakeCompletedKey = "MaxymumMcp.LastBakeCompletedUtc";

        static LightingBakeEvents()
        {
            Lightmapping.bakeCompleted += () =>
                SessionState.SetString(LastBakeCompletedKey, DateTime.UtcNow.ToString("o"));
        }
    }
}
