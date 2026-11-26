// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using System;
using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Newtonsoft.Json.Linq;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Animator layers, their weights, masks and blending mode.</summary>
    internal static partial class AnimationTools
    {
        // Layer management

        [McpTool("Add a layer to an AnimatorController, with optional weight, AvatarMask, and blending mode.",
            RequiresApproval = true,
            Effect = McpToolEffect.MutatesAdditively)]
        public static object AddLayer(
            AnimatorController controller,
            [McpDescription("Layer name")] string layerName,
            [McpDescription("Layer weight (0..1)")] [McpRange(0f, 1f)] float weight = 1f,
            [McpDescription("Optional AvatarMask asset limiting the layer to a subset of body parts")] AvatarMask avatarMask = null,
            [McpDescription("'Override' or 'Additive'. Default Override.")] string blendingMode = null)
        {
            if (controller.layers.Any(l => l.name == layerName))
                return ToolError.Conflict($"Layer '{layerName}' already exists on '{controller.name}'");

            var mode = AnimatorLayerBlendingMode.Override;
            if (!string.IsNullOrEmpty(blendingMode))
            {
                if (!Enum.TryParse<AnimatorLayerBlendingMode>(blendingMode, ignoreCase: true, out var parsed))
                    return ToolError.InvalidArgument("blendingMode", blendingMode,
                        allowed: new[] { "Override", "Additive" });
                mode = parsed;
            }

            // A hand built layer does not save its state machine, so add it as a sub-asset or a reload loses it.
            var sm = new AnimatorStateMachine { name = layerName, hideFlags = HideFlags.HideInHierarchy };
            if (!string.IsNullOrEmpty(AssetDatabase.GetAssetPath(controller)))
                AssetDatabase.AddObjectToAsset(sm, controller);

            controller.AddLayer(new AnimatorControllerLayer
            {
                name = layerName,
                defaultWeight = weight,
                blendingMode = mode,
                avatarMask = avatarMask,
                stateMachine = sm
            });

            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();

            return new
            {
                layer = layerName,
                index = controller.layers.Length - 1,
                weight,
                blendingMode = mode,
                avatarMask = avatarMask != null ? AssetDatabase.GetAssetPath(avatarMask) : null
            };
        }

        [McpTool("Remove a layer from an AnimatorController, by index or by name (pass exactly one).",
            RequiresApproval = true)]
        public static object RemoveLayer(
            AnimatorController controller,
            [McpDescription("Layer index to remove")] int? layerIndex = null,
            [McpDescription("Layer name to remove (alternative to layerIndex)")] string layerName = null)
        {
            var index = ResolveLayerIndex(controller, layerIndex, layerName, out var error);
            if (error != null) return error;

            var removed = controller.layers[index].name;
            controller.RemoveLayer(index);
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            return new { removed, index, remainingLayers = controller.layers.Length };
        }

        [McpTool("Update properties of an AnimatorController layer: weight, AvatarMask (assign or clear), blending mode. Omitted params are left unchanged. Identify the layer by index or name (pass exactly one).",
            RequiresApproval = true)]
        public static object SetLayerProperties(
            AnimatorController controller,
            [McpDescription("Layer index")] int? layerIndex = null,
            [McpDescription("Layer name (alternative to layerIndex)")] string layerName = null,
            [McpDescription("New layer weight (0..1). Omit to leave unchanged.")] float? weight = null,
            [McpDescription("AvatarMask asset to assign. Omit to leave unchanged.")] AvatarMask avatarMask = null,
            [McpDescription("Set true to clear the layer's AvatarMask")] bool clearMask = false,
            [McpDescription("'Override' or 'Additive'. Omit to leave unchanged.")] string blendingMode = null)
        {
            var index = ResolveLayerIndex(controller, layerIndex, layerName, out var error);
            if (error != null) return error;

            if (clearMask && avatarMask != null)
                return ToolError.InvalidArgument("clearMask", true,
                    hint: "pass either avatarMask or clearMask, not both.");

            AnimatorLayerBlendingMode? mode = null;
            if (!string.IsNullOrEmpty(blendingMode))
            {
                if (!Enum.TryParse<AnimatorLayerBlendingMode>(blendingMode, ignoreCase: true, out var parsed))
                    return ToolError.InvalidArgument("blendingMode", blendingMode,
                        allowed: new[] { "Override", "Additive" });
                mode = parsed;
            }

            // controller.layers returns a copy, so assign it back after the change.
            var layers = controller.layers;
            var layer = layers[index];
            if (weight != null) layer.defaultWeight = weight.Value;
            if (avatarMask != null) layer.avatarMask = avatarMask;
            if (clearMask) layer.avatarMask = null;
            if (mode != null) layer.blendingMode = mode.Value;
            controller.layers = layers;

            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();

            return new
            {
                layer = layer.name,
                index,
                weight = layer.defaultWeight,
                blendingMode = layer.blendingMode,
                avatarMask = layer.avatarMask != null ? AssetDatabase.GetAssetPath(layer.avatarMask) : null
            };
        }

        static int ResolveLayerIndex(AnimatorController controller, int? layerIndex, string layerName, out McpToolResult error)
        {
            error = null;
            if (layerIndex == null && string.IsNullOrEmpty(layerName))
            {
                error = ToolError.InvalidArgument("layerIndex", "<null>",
                    hint: "pass layerIndex or layerName to identify the layer.");
                return -1;
            }
            if (layerIndex != null && !string.IsNullOrEmpty(layerName))
            {
                error = ToolError.InvalidArgument("layerName", layerName,
                    hint: "pass layerIndex OR layerName, not both.");
                return -1;
            }
            if (layerIndex != null)
            {
                if (layerIndex.Value < 0 || layerIndex.Value >= controller.layers.Length)
                {
                    error = ToolError.InvalidArgument("layerIndex", layerIndex.Value,
                        hint: $"controller has {controller.layers.Length} layer(s).");
                    return -1;
                }
                return layerIndex.Value;
            }
            var index = Array.FindIndex(controller.layers, l => l.name == layerName);
            if (index < 0)
                error = ToolError.NotFound("Layer", layerName, suggestion: ToolName.Of(typeof(AnimationTools), nameof(AnimationTools.GetControllerInfo)));
            return index;
        }
    }
}
