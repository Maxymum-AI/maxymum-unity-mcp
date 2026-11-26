// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using System.Linq;
using UnityEditor;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Tools that create and remove project layers.
    /// The TagManager layer array always holds 32 slots. Slots 0 to 7 are built in, and removing a layer empties its name.</summary>
    [McpToolGroup("Layer")]
    internal static class LayerTools
    {
        [McpTool("Create a project layer in a free user slot (8-31) so it can be assigned with gameobject_set_layer.",
            RequiresApproval = true, Effect = McpToolEffect.MutatesAdditively)]
        public static object Create(
            [McpDescription("Layer name")] string layer,
            [McpDescription("Specific slot 8-31, or -1 for the first free slot")] int slot = -1)
        {
            if (string.IsNullOrEmpty(layer)) return ToolError.InvalidArgument("layer is empty");
            var so = TagManagerAsset.Load();
            if (so == null) return ToolError.UnityRefused("ProjectSettings/TagManager.asset not found");

            var layers = so.FindProperty("layers");
            for (int i = 0; i < layers.arraySize; i++)
                if (layers.GetArrayElementAtIndex(i).stringValue == layer)
                    return ToolError.Conflict($"Layer '{layer}' already exists at slot {i}.");

            int target;
            if (slot >= 0)
            {
                if (slot < 8 || slot > 31)
                    return ToolError.InvalidArgument("slot", slot, hint: "user layers occupy slots 8-31.");
                var occupant = layers.GetArrayElementAtIndex(slot).stringValue;
                if (!string.IsNullOrEmpty(occupant))
                    return ToolError.Conflict($"Slot {slot} is occupied by '{occupant}'.");
                target = slot;
            }
            else
            {
                target = -1;
                for (int i = 8; i < layers.arraySize && i <= 31; i++)
                    if (string.IsNullOrEmpty(layers.GetArrayElementAtIndex(i).stringValue)) { target = i; break; }
                if (target < 0)
                    return ToolError.Conflict("All user layer slots (8-31) are in use.", hint: "remove one with layer_remove.");
            }

            layers.GetArrayElementAtIndex(target).stringValue = layer;
            so.ApplyModifiedProperties();
            AssetDatabase.SaveAssets();
            return new { layer, slot = target };
        }

        [McpTool("Remove a user layer by name (slots 8-31; built-in layers can't be removed).", RequiresApproval = true)]
        public static object Remove([McpDescription("Layer name")] string layer)
        {
            var so = TagManagerAsset.Load();
            if (so == null) return ToolError.UnityRefused("ProjectSettings/TagManager.asset not found");

            var layers = so.FindProperty("layers");
            int idx = -1;
            for (int i = 0; i < layers.arraySize; i++)
                if (layers.GetArrayElementAtIndex(i).stringValue == layer) { idx = i; break; }
            if (idx < 0) return ToolError.NotFound("Layer", layer, suggestion: ToolName.Of(typeof(EditorTools), nameof(EditorTools.GetLayers)));
            if (idx < 8) return ToolError.InvalidArgument("layer", layer, hint: "cannot remove a built-in layer (slots 0-7).");

            // Objects keep the layer index, so the result reports how many loaded scene objects still use it.
            var stillOn = 0;
            for (int s = 0; s < UnityEngine.SceneManagement.SceneManager.sceneCount; s++)
            {
                var scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(s);
                if (!scene.isLoaded) continue;
                foreach (var root in scene.GetRootGameObjects())
                    stillOn += root.GetComponentsInChildren<UnityEngine.Transform>(true).Count(t => t.gameObject.layer == idx);
            }

            layers.GetArrayElementAtIndex(idx).stringValue = "";
            so.ApplyModifiedProperties();
            AssetDatabase.SaveAssets();
            var note = stillOn > 0
                ? $" {stillOn} object(s) in the loaded scenes are still on layer {idx}, now unnamed (prefabs and other scenes not counted); move them with gameobject_set_layer."
                : "";
            return $"Removed layer '{layer}' (slot {idx}). The slot keeps its physics collision settings for the next layer created there.{note}";
        }
    }
}
