// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Tool that lists a material's shader properties with their types, ranges and current values.</summary>
    [McpToolGroup("Material")]
    internal static class MaterialSchemaTools
    {
        [McpTool("Return full shader-property schema of a material: name, type (Float, Range, Color, Vector, Texture, Int), range limits, texture dimension, current value. Use before material_set_float/material_set_color/material_set_texture when shader properties are unknown. Hidden properties ([HideInInspector]) omitted by default.")]
        public static object GetSchema(
            Material material,
            [McpDescription("Include [HideInInspector] properties. Default false.")] bool includeHidden = false)
        {
            var assetPath = AssetDatabase.GetAssetPath(material);
            var shader = material.shader;
            if (shader == null)
                return ToolError.Conflict($"Material '{assetPath}' has no shader assigned");

            var properties = new List<object>();
            int count = shader.GetPropertyCount();
            for (int i = 0; i < count; i++)
            {
                var flags = shader.GetPropertyFlags(i);
                if (!includeHidden && (flags & UnityEngine.Rendering.ShaderPropertyFlags.HideInInspector) != 0) continue;
                var hideInInspector = (flags & UnityEngine.Rendering.ShaderPropertyFlags.HideInInspector) != 0;
                var perRendererData = (flags & UnityEngine.Rendering.ShaderPropertyFlags.PerRendererData) != 0;
                properties.Add(DescribeProperty(shader, i, material, hideInInspector, perRendererData));
            }

            return new
            {
                assetPath,
                shader = shader.name,
                renderQueue = material.renderQueue,
                properties
            };
        }

        private static object DescribeProperty(Shader shader, int index, Material material, bool hideInInspector, bool perRendererData)
        {
            var name = shader.GetPropertyName(index);
            var propertyType = shader.GetPropertyType(index);
            var description = shader.GetPropertyDescription(index);

            object currentValue = null;
            float? min = null;
            float? max = null;
            string textureDimension = null;
            object tiling = null;
            object offset = null;

            switch (propertyType)
            {
                case UnityEngine.Rendering.ShaderPropertyType.Float:
                    currentValue = material.GetFloat(name);
                    break;
                case UnityEngine.Rendering.ShaderPropertyType.Range:
                {
                    currentValue = material.GetFloat(name);
                    var range = shader.GetPropertyRangeLimits(index);
                    min = range.x;
                    max = range.y;
                    break;
                }
                case UnityEngine.Rendering.ShaderPropertyType.Int:
                    currentValue = material.GetInt(name);
                    break;
                case UnityEngine.Rendering.ShaderPropertyType.Color:
                    currentValue = ToolHelpers.SerializeColor(material.GetColor(name));
                    break;
                case UnityEngine.Rendering.ShaderPropertyType.Vector:
                {
                    var v = material.GetVector(name);
                    currentValue = new { x = v.x, y = v.y, z = v.z, w = v.w };
                    break;
                }
                case UnityEngine.Rendering.ShaderPropertyType.Texture:
                {
                    var tex = material.GetTexture(name);
                    textureDimension = shader.GetPropertyTextureDimension(index).ToString();
                    currentValue = tex != null
                        ? (object)new
                        {
                            name = tex.name,
                            type = tex.GetType().Name,
                            path = AssetDatabase.GetAssetPath(tex)
                        }
                        : null;
                    var scale = material.GetTextureScale(name);
                    var offs = material.GetTextureOffset(name);
                    tiling = new { x = scale.x, y = scale.y };
                    offset = new { x = offs.x, y = offs.y };
                    break;
                }
            }

            return new
            {
                name,
                displayName = description,
                type = propertyType.ToString(),
                currentValue,
                min,
                max,
                textureDimension,
                tiling,
                offset,
                hideInInspector = hideInInspector ? (bool?)true : null,
                perRendererData = perRendererData ? (bool?)true : null
            };
        }
    }
}
