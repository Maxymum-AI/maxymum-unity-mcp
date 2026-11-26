// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Linq;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Add, remove and switch URP renderer features the way URP's own inspector does.</summary>
    /// <remarks>Each feature is a subasset listed in m_RendererFeatures, with its local file id at the same index of m_RendererFeatureMap. The two lists change together.</remarks>
    internal static partial class RenderPipelineTools
    {
        const string FeatureBaseType = "UnityEngine.Rendering.Universal.ScriptableRendererFeature";

        [McpTool("Add a renderer feature (RenderObjects, ScreenSpaceAmbientOcclusion, DecalRendererFeature, a project's own...) to a URP renderer, with the type's default settings (they are changed in the Inspector).",
            RequiresApproval = true, Effect = McpToolEffect.MutatesAdditively)]
        public static object AddRendererFeature(
            [McpDescription("Feature type name, e.g. 'RenderObjects' or a full name")] string featureType,
            [McpDescription("Name for the feature; defaults to the type name")] string name = null,
            [McpDescription("Which renderer of the pipeline asset, as renderpipeline_list_renderer_features numbers them")] [McpRange(0, 1000)] int rendererIndex = 0,
            [McpDescription("Pipeline asset. Omit for the project's default pipeline asset.")] RenderPipelineAsset pipeline = null)
        {
            if (!TryRendererData(pipeline, rendererIndex, out var rendererData, out var err)) return err;
            var baseType = ToolHelpers.FindType(FeatureBaseType);
            var candidates = TypeCache.GetTypesDerivedFrom(baseType).Where(t => !t.IsAbstract && !t.IsGenericTypeDefinition).ToList();
            var matches = candidates.Where(t => string.Equals(t.FullName, featureType, StringComparison.Ordinal)).ToList();
            if (matches.Count == 0) matches = candidates.Where(t => string.Equals(t.Name, featureType, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count != 1)
                return ToolError.InvalidArgument("featureType", featureType,
                    allowed: (matches.Count > 1 ? matches : candidates).Select(t => matches.Count > 1 ? t.FullName : t.Name).OrderBy(n => n, StringComparer.Ordinal),
                    hint: matches.Count > 1 ? "Several feature types have that name; pass the full name. Nothing was changed." : "Nothing was changed.");
            var type = matches[0];

            using (var so = new SerializedObject(rendererData))
            {
                var features = so.FindProperty("m_RendererFeatures");
                var map = so.FindProperty("m_RendererFeatureMap");
                if (features == null || map == null || !features.isArray || !map.isArray)
                    return ToolError.UnsupportedVersion("Universal RP", "ScriptableRendererData.m_RendererFeatures / m_RendererFeatureMap");
                var existing = Enumerable.Range(0, features.arraySize).Select(i => features.GetArrayElementAtIndex(i).objectReferenceValue).Where(o => o != null).ToList();
                if (existing.Any(o => o.GetType() == type) && type.GetCustomAttributes(true).Any(a => a.GetType().Name == "DisallowMultipleRendererFeature"))
                    return ToolError.Conflict($"The renderer '{rendererData.name}' already has a {type.Name}, and it allows only one. Nothing was changed.");
                var featureName = string.IsNullOrWhiteSpace(name) ? type.Name : name;
                if (existing.Any(o => o.name == featureName))
                    return ToolError.Conflict($"The renderer '{rendererData.name}' already has a feature called '{featureName}'. Nothing was changed.",
                        hint: "Pass another name.");

                var feature = ScriptableObject.CreateInstance(type);
                feature.name = featureName;
                feature.hideFlags |= HideFlags.HideInHierarchy;
                Undo.RegisterCreatedObjectUndo(feature, "Add Renderer Feature");
                AssetDatabase.AddObjectToAsset(feature, rendererData);
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(feature, out _, out long localId);

                features.arraySize++;
                features.GetArrayElementAtIndex(features.arraySize - 1).objectReferenceValue = feature;
                map.arraySize++;
                map.GetArrayElementAtIndex(map.arraySize - 1).longValue = localId;
                so.ApplyModifiedProperties();
            }
            EditorUtility.SetDirty(rendererData);
            // SaveAssets would also write every other unsaved asset in the project.
            AssetDatabase.SaveAssetIfDirty(rendererData);
            return new { renderer = rendererData.name, rendererPath = AssetDatabase.GetAssetPath(rendererData), feature = string.IsNullOrWhiteSpace(name) ? type.Name : name, type = type.FullName };
        }

        [McpTool("Remove a renderer feature from a URP renderer, by its name as renderpipeline_list_renderer_features shows it.",
            RequiresApproval = true)]
        public static object RemoveRendererFeature(
            [McpDescription("The feature's name")] string name,
            [McpDescription("Which renderer of the pipeline asset")] [McpRange(0, 1000)] int rendererIndex = 0,
            [McpDescription("Pipeline asset. Omit for the project's default pipeline asset.")] RenderPipelineAsset pipeline = null)
        {
            if (!TryRendererData(pipeline, rendererIndex, out var rendererData, out var err)) return err;
            using (var so = new SerializedObject(rendererData))
            {
                var features = so.FindProperty("m_RendererFeatures");
                var map = so.FindProperty("m_RendererFeatureMap");
                if (features == null || map == null || !features.isArray || !map.isArray)
                    return ToolError.UnsupportedVersion("Universal RP", "ScriptableRendererData.m_RendererFeatures / m_RendererFeatureMap");
                if (!TryFindFeature(features, rendererData, name, out var index, out err)) return err;

                var feature = features.GetArrayElementAtIndex(index).objectReferenceValue;
                features.GetArrayElementAtIndex(index).objectReferenceValue = null;
                features.DeleteArrayElementAtIndex(index);
                if (index < map.arraySize) map.DeleteArrayElementAtIndex(index);
                so.ApplyModifiedProperties();
                // After ApplyModifiedProperties, as URP's inspector does, so a redo restores the list first.
                Undo.DestroyObjectImmediate(feature);
                (feature as IDisposable)?.Dispose();
            }
            EditorUtility.SetDirty(rendererData);
            AssetDatabase.SaveAssetIfDirty(rendererData);
            return new { renderer = rendererData.name, removed = name };
        }

        [McpTool("Switch a URP renderer feature on or off, by its name.",
            RequiresApproval = true)]
        public static object SetRendererFeatureEnabled(
            [McpDescription("The feature's name")] string name,
            [McpDescription("On or off")] bool enabled,
            [McpDescription("Which renderer of the pipeline asset")] [McpRange(0, 1000)] int rendererIndex = 0,
            [McpDescription("Pipeline asset. Omit for the project's default pipeline asset.")] RenderPipelineAsset pipeline = null)
        {
            if (!TryRendererData(pipeline, rendererIndex, out var rendererData, out var err)) return err;
            UnityEngine.Object feature;
            using (var so = new SerializedObject(rendererData))
            {
                var features = so.FindProperty("m_RendererFeatures");
                if (features == null || !features.isArray)
                    return ToolError.UnsupportedVersion("Universal RP", "ScriptableRendererData.m_RendererFeatures");
                if (!TryFindFeature(features, rendererData, name, out var index, out err)) return err;
                feature = features.GetArrayElementAtIndex(index).objectReferenceValue;
            }
            using (var fso = new SerializedObject(feature))
            {
                var active = fso.FindProperty("m_Active");
                if (active == null) return ToolError.UnsupportedVersion("Universal RP", "ScriptableRendererFeature.m_Active");
                active.boolValue = enabled;
                fso.ApplyModifiedProperties();
            }
            EditorUtility.SetDirty(rendererData);
            AssetDatabase.SaveAssetIfDirty(rendererData);
            return new { renderer = rendererData.name, feature = name, enabled };
        }

        static bool TryFindFeature(SerializedProperty features, UnityEngine.Object rendererData, string name, out int index, out McpToolResult err)
        {
            err = null;
            var hits = Enumerable.Range(0, features.arraySize)
                .Where(i => features.GetArrayElementAtIndex(i).objectReferenceValue is UnityEngine.Object o && o != null && o.name == name).ToList();
            index = hits.Count == 1 ? hits[0] : -1;
            if (hits.Count == 1) return true;
            var names = Enumerable.Range(0, features.arraySize).Select(i => features.GetArrayElementAtIndex(i).objectReferenceValue).Where(o => o != null).Select(o => o.name);
            err = hits.Count == 0
                ? ToolError.NotFound("Renderer feature", name, hint: $"The renderer '{rendererData.name}' has: {string.Join(", ", names)}.")
                : ToolError.InvalidArgument($"The renderer '{rendererData.name}' has {hits.Count} features called '{name}'.", hint: "Rename one in the Inspector first.");
            return false;
        }

        /// <summary>Get the renderer data at an index of a URP pipeline asset's renderer list.</summary>
        static bool TryRendererData(RenderPipelineAsset pipeline, int rendererIndex, out ScriptableObject rendererData, out McpToolResult err)
        {
            rendererData = null;
            var target = pipeline != null ? pipeline : GraphicsSettings.defaultRenderPipeline;
            if (!IsUrp(target, out err)) return false;
            if (ToolHelpers.FindType(FeatureBaseType) == null)
            {
                err = ToolError.UnsupportedVersion("Universal RP", FeatureBaseType);
                return false;
            }
            using (var so = new SerializedObject(target))
            {
                var list = so.FindProperty("m_RendererDataList");
                if (list == null || !list.isArray)
                {
                    err = ToolError.UnsupportedVersion("Universal RP", "UniversalRenderPipelineAsset.m_RendererDataList");
                    return false;
                }
                if (rendererIndex >= list.arraySize)
                {
                    err = ToolError.InvalidArgument("rendererIndex", rendererIndex,
                        hint: $"'{target.name}' has {list.arraySize} renderer(s), numbered from 0.");
                    return false;
                }
                rendererData = list.GetArrayElementAtIndex(rendererIndex).objectReferenceValue as ScriptableObject;
            }
            if (rendererData == null)
            {
                err = ToolError.Conflict($"Renderer {rendererIndex} of '{target.name}' is empty (a missing reference).", hint: "Assign renderer data to it in the Inspector first.");
                return false;
            }
            return true;
        }
    }
}
