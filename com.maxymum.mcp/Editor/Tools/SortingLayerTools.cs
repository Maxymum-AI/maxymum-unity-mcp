// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>List, create and remove Sorting Layers through a SerializedObject over TagManagerAsset.</summary>
    [McpToolGroup("SortingLayer")]
    internal static class SortingLayerTools
    {
        [McpTool("List sorting layers with name, id, and value (draw order).")]
        public static object List()
        {
            return SortingLayer.layers
                .Select(l => new { name = l.name, id = l.id, value = l.value })
                .ToArray();
        }

        [McpTool("Create a sorting layer (for 2D / sprite draw order).", RequiresApproval = true,
            Effect = McpToolEffect.MutatesAdditively)]
        public static object Create([McpDescription("Sorting layer name")] string name)
        {
            if (string.IsNullOrEmpty(name)) return ToolError.InvalidArgument("name is empty");
            if (SortingLayer.layers.Any(l => l.name == name))
                return ToolError.Conflict($"Sorting layer '{name}' already exists.");

            var so = TagManagerAsset.Load();
            if (so == null) return ToolError.UnityRefused("ProjectSettings/TagManager.asset not found");

            var sl = so.FindProperty("m_SortingLayers");
            sl.InsertArrayElementAtIndex(sl.arraySize);
            var elem = sl.GetArrayElementAtIndex(sl.arraySize - 1);
            elem.FindPropertyRelative("name").stringValue = name;

            // uniqueID must be unique and not 0, which the Default layer uses.
            int id = name.GetHashCode() & 0x7fffffff;
            if (id == 0) id = 1;
            var existing = new HashSet<int>(SortingLayer.layers.Select(l => l.id));
            while (existing.Contains(id)) id++;
            elem.FindPropertyRelative("uniqueID").intValue = id;
            elem.FindPropertyRelative("locked").boolValue = false;

            so.ApplyModifiedProperties();
            AssetDatabase.SaveAssets();
            return new { name, uniqueID = id };
        }

        [McpTool("Remove a sorting layer by name (the 'Default' layer can't be removed).", RequiresApproval = true)]
        public static object Remove([McpDescription("Sorting layer name")] string name)
        {
            if (string.Equals(name, "Default", StringComparison.Ordinal))
                return ToolError.InvalidArgument("name", name, hint: "the Default sorting layer can't be removed.");

            var so = TagManagerAsset.Load();
            if (so == null) return ToolError.UnityRefused("ProjectSettings/TagManager.asset not found");

            var sl = so.FindProperty("m_SortingLayers");
            int idx = -1;
            for (int i = 0; i < sl.arraySize; i++)
                if (sl.GetArrayElementAtIndex(i).FindPropertyRelative("name").stringValue == name) { idx = i; break; }
            if (idx < 0) return ToolError.NotFound("Sorting layer", name, suggestion: ToolName.Of(typeof(SortingLayerTools), nameof(List)));

            sl.DeleteArrayElementAtIndex(idx);
            so.ApplyModifiedProperties();
            AssetDatabase.SaveAssets();
            return $"Removed sorting layer '{name}'";
        }
    }
}
