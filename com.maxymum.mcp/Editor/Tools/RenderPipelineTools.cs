// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System.Collections.Generic;
using Maxymum.Mcp;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering; // GraphicsSettings / RenderPipelineAsset (CoreModule, always present)
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Configure URP and HDRP pipeline assets.</summary>
    /// <remarks>The concrete asset types live in optional packages the Tools asmdef does not reference, so URP settings go through reflection and SerializedObject.</remarks>
    [McpToolGroup("RenderPipeline")]
    [NoAutoStaticsCleanup]
    internal static partial class RenderPipelineTools
    {
        // URP scalar properties reached by reflection. A read returns those that resolve, and a write reports each field as applied or skipped.
        private static readonly string[] s_urpReadProps =
        {
            "supportsHDR", "msaaSampleCount", "renderScale", "shadowDistance", "shadowCascadeCount",
            "supportsCameraDepthTexture", "supportsCameraOpaqueTexture", "useSRPBatcher"
        };

        [McpTool("renderpipeline_get_info", "Render pipeline config: default + active-for-current-quality pipeline asset (URP scalars: HDR, MSAA, render scale, shadows, SRP batcher) and per-quality-level pipeline overrides. Reports BuiltIn when no SRP asset is assigned.")]
        public static object GetInfo()
        {
            var perQuality = new JArray();
            var names = QualitySettings.names;
            for (int i = 0; i < names.Length; i++)
            {
                var qAsset = QualitySettings.GetRenderPipelineAssetAt(i);
                perQuality.Add(new JObject
                {
                    ["index"] = i,
                    ["name"] = names[i],
                    ["pipelineAssetPath"] = qAsset != null ? AssetDatabase.GetAssetPath(qAsset) : null
                });
            }

            return new JObject
            {
                ["defaultPipeline"] = DescribePipeline(GraphicsSettings.defaultRenderPipeline),
                ["activeForCurrentQuality"] = DescribePipeline(GraphicsSettings.currentRenderPipeline),
                ["perQualityLevel"] = perQuality
            };
        }

        [McpTool("renderpipeline_set", "Set URP pipeline-asset scalars: HDR, MSAA, render scale, shadow distance/cascades, depth/opaque texture. Omit a field to leave it unchanged. Targets the project default pipeline asset unless 'pipelinePath' is given. URP only.",
            RequiresApproval = true)]
        public static object Set(
            [McpDescription("Enable HDR rendering")] bool? supportsHDR = null,
            [McpDescription("MSAA sample count: 1 (off), 2, 4, or 8")] int? msaaSampleCount = null,
            [McpDescription("Render scale (resolution multiplier)")] [McpRange(0.1f, 2f)] float? renderScale = null,
            [McpDescription("Max shadow rendering distance")] float? shadowDistance = null,
            [McpDescription("Shadow cascade count")] [McpRange(1, 4)] int? shadowCascadeCount = null,
            [McpDescription("Cameras can request a depth texture")] bool? supportsCameraDepthTexture = null,
            [McpDescription("Cameras can request an opaque color texture")] bool? supportsCameraOpaqueTexture = null,
            [McpDescription("Pipeline asset to edit. Omit for the project's default pipeline asset.")] RenderPipelineAsset pipeline = null)
        {
            if (supportsHDR == null && msaaSampleCount == null && renderScale == null &&
                shadowDistance == null && shadowCascadeCount == null &&
                supportsCameraDepthTexture == null && supportsCameraOpaqueTexture == null)
            {
                return ToolError.InvalidArgument("Nothing to set",
                    hint: "pass at least one pipeline setting");
            }

            // Validate arguments first, so a bad value reports InvalidArgument even on Built-in projects.
            if (msaaSampleCount.HasValue && msaaSampleCount != 1 && msaaSampleCount != 2 &&
                msaaSampleCount != 4 && msaaSampleCount != 8)
                return ToolError.InvalidArgument("msaaSampleCount", msaaSampleCount,
                    allowed: new[] { "1", "2", "4", "8" });
            if (renderScale.HasValue && (renderScale < 0.1f || renderScale > 2f))
                return ToolError.InvalidArgument("renderScale", renderScale, hint: "range 0.1-2");
            if (shadowCascadeCount.HasValue && (shadowCascadeCount < 1 || shadowCascadeCount > 4))
                return ToolError.InvalidArgument("shadowCascadeCount", shadowCascadeCount, hint: "range 1-4");

            var target = pipeline != null ? pipeline : GraphicsSettings.defaultRenderPipeline;
            if (!IsUrp(target, out var err)) return err;

            var applied = new List<string>();
            var skipped = new List<object>();
            TrySet(target, "supportsHDR", supportsHDR, applied, skipped);
            TrySet(target, "msaaSampleCount", msaaSampleCount, applied, skipped);
            TrySet(target, "renderScale", renderScale, applied, skipped);
            TrySet(target, "shadowDistance", shadowDistance, applied, skipped);
            TrySet(target, "shadowCascadeCount", shadowCascadeCount, applied, skipped);
            TrySet(target, "supportsCameraDepthTexture", supportsCameraDepthTexture, applied, skipped);
            TrySet(target, "supportsCameraOpaqueTexture", supportsCameraOpaqueTexture, applied, skipped);

            EditorUtility.SetDirty(target);
            AssetDatabase.SaveAssets();

            return new
            {
                assetPath = AssetDatabase.GetAssetPath(target),
                applied,
                skipped
            };
        }

        [McpTool("renderpipeline_list_renderer_features", "List renderer features on a URP pipeline asset's renderers (name, type, enabled). Targets the project default pipeline asset unless 'pipelinePath' is given.")]
        public static object ListRendererFeatures(
            [McpDescription("Pipeline asset to inspect. Omit for the project's default pipeline asset.")] RenderPipelineAsset pipeline = null)
        {
            var target = pipeline != null ? pipeline : GraphicsSettings.defaultRenderPipeline;
            if (!IsUrp(target, out var err)) return err;

            // SerializedObject holds steadier across URP versions than private fields.
            var so = new SerializedObject(target);
            var list = so.FindProperty("m_RendererDataList");
            if (list == null || !list.isArray)
            {
                so.Dispose();
                return ToolError.Unsupported("m_RendererDataList not found on this URP version.",
                    hint: "the serialized renderer-list layout changed — inspect the asset with scriptableobject_get.");
            }

            var renderers = new JArray();
            for (int i = 0; i < list.arraySize; i++)
            {
                var rendererData = list.GetArrayElementAtIndex(i).objectReferenceValue;
                var features = new JArray();
                if (rendererData != null)
                {
                    var rdSo = new SerializedObject(rendererData);
                    var feats = rdSo.FindProperty("m_RendererFeatures");
                    if (feats != null && feats.isArray)
                    {
                        for (int f = 0; f < feats.arraySize; f++)
                        {
                            var feature = feats.GetArrayElementAtIndex(f).objectReferenceValue;
                            if (feature == null)
                            {
                                features.Add(new JObject { ["name"] = null, ["typeName"] = null, ["enabled"] = null, ["note"] = "missing (null) feature reference" });
                                continue;
                            }
                            bool? enabled = null;
                            var fSo = new SerializedObject(feature);
                            var active = fSo.FindProperty("m_Active");
                            if (active != null) enabled = active.boolValue;
                            fSo.Dispose();
                            features.Add(new JObject
                            {
                                ["name"] = feature.name,
                                ["typeName"] = feature.GetType().Name,
                                ["enabled"] = enabled
                            });
                        }
                    }
                    rdSo.Dispose();
                }

                renderers.Add(new JObject
                {
                    ["index"] = i,
                    ["name"] = rendererData != null ? rendererData.name : null,
                    ["features"] = features
                });
            }
            so.Dispose();

            return new JObject
            {
                ["assetPath"] = AssetDatabase.GetAssetPath(target),
                ["rendererCount"] = renderers.Count,
                ["renderers"] = renderers
            };
        }

        // Helpers

        private static JObject DescribePipeline(RenderPipelineAsset asset)
        {
            if (asset == null) return new JObject { ["pipeline"] = "BuiltIn" };

            var type = asset.GetType();
            var info = new JObject
            {
                ["pipeline"] = PipelineKind(type),
                ["typeName"] = type.Name,
                ["assetPath"] = AssetDatabase.GetAssetPath(asset)
            };

            if (PipelineKind(type) == "URP")
            {
                var settings = new JObject();
                foreach (var name in s_urpReadProps)
                {
                    var prop = type.GetProperty(name);
                    if (prop == null || !prop.CanRead) continue;
                    settings[name] = JToken.FromObject(prop.GetValue(asset));
                }
                info["settings"] = settings;
            }
            else if (PipelineKind(type) == "HDRP")
            {
                info["note"] = "HDRP scalar settings live in nested settings structs (RenderPipelineSettings) — not exposed by this tool. Use scriptableobject_get on the asset to inspect them.";
            }

            return info;
        }

        private static string PipelineKind(System.Type type)
        {
            if (type.Name == "UniversalRenderPipelineAsset") return "URP";
            if (type.Name == "HDRenderPipelineAsset") return "HDRP";
            return type.Name;
        }

        // Built-in has nothing to configure, and HDRP or a custom SRP is unsupported.
        private static bool IsUrp(RenderPipelineAsset target, out McpToolResult err)
        {
            if (target == null)
            {
                err = ToolError.Conflict("No render pipeline asset assigned — the project uses the Built-in render pipeline.",
                    hint: "Built-in has no pipeline asset to configure; use settings_get_quality / Lighting tools instead.");
                return false;
            }
            if (PipelineKind(target.GetType()) != "URP")
            {
                err = ToolError.Conflict($"This tool supports URP pipeline assets only — '{target.name}' is {PipelineKind(target.GetType())} ({target.GetType().Name}).",
                    hint: "for HDRP, settings live in nested structs; use scriptableobject_get / scriptableobject_set_property on the asset.");
                return false;
            }
            err = null;
            return true;
        }

        private static void TrySet(RenderPipelineAsset target, string propName, object value,
            List<string> applied, List<object> skipped)
        {
            if (value == null) return; // field not requested
            var prop = target.GetType().GetProperty(propName);
            if (prop == null)
            {
                skipped.Add(new { field = propName, reason = "property not found on this URP version" });
                return;
            }
            if (!prop.CanWrite)
            {
                skipped.Add(new { field = propName, reason = "property is read-only on this URP version" });
                return;
            }
            prop.SetValue(target, value);
            applied.Add(propName);
        }
    }
}
