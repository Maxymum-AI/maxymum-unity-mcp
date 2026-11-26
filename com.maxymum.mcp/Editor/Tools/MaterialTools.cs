// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    [McpToolGroup("Material")]
    internal static class MaterialTools
    {
        [McpTool("Create a new material with the specified shader.", RequiresApproval = true, Precheck = nameof(CreatePrecheck),
            Effect = McpToolEffect.MutatesAdditively)]
        public static object Create(
            [McpDescription("Asset path, e.g. 'Assets/Materials/NewMat.mat'")] string path,
            [McpDescription("Shader name, e.g. 'Universal Render Pipeline/Lit'. Omit for the render pipeline's default material shader ('Standard' without a pipeline).")] string shaderName = null)
        {
            var precheck = CreatePrecheck(path, shaderName);
            if (precheck != null) return precheck;

            var shader = ResolveShader(shaderName);
            shaderName = shader.name;
            var material = new Material(shader);
            var missingFolder = AssetFolders.EnsureParentFolder(path);
            if (missingFolder != null) return missingFolder;
            AssetDatabase.CreateAsset(material, path);
            AssetDatabase.SaveAssets();
            return $"Created material: '{path}' with shader {shaderName}";
        }

        // The Standard shader renders magenta in a URP or HDRP project. The pipeline's own
        // default material says which shader a new material should use.
        private static Shader ResolveShader(string shaderName)
        {
            if (!string.IsNullOrEmpty(shaderName)) return Shader.Find(shaderName);
            var pipelineDefault = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline?.defaultMaterial?.shader;
            return pipelineDefault != null ? pipelineDefault : Shader.Find("Standard");
        }

        private static McpToolResult CreatePrecheck(string path, string shaderName)
        {
            if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path) != null)
                return ToolError.Conflict($"Cannot create material '{path}' — an asset already exists at that path.",
                    hint: "Pick a different path, or asset_delete the existing asset first.");
            if (ResolveShader(shaderName) == null)
                return ToolError.NotFound("Shader", shaderName, suggestion: ToolName.Of(typeof(MaterialTools), nameof(MaterialTools.ListShaders)));
            return null;
        }

        [McpTool("Get material properties: shader, colors, textures, floats.")]
        public static object GetInfo(Material material)
        {
            var so = new SerializedObject(material);
            var texEnvs = so.FindProperty("m_SavedProperties.m_TexEnvs");
            var floats = so.FindProperty("m_SavedProperties.m_Floats");
            var colors = so.FindProperty("m_SavedProperties.m_Colors");

            // A JObject because the keys are property names. Values kept from earlier shaders go to staleProperties.
            var propsObj = new JObject();
            var stale = new SortedSet<string>(System.StringComparer.Ordinal);
            bool Live(string key) { if (material.HasProperty(key)) return true; stale.Add(key); return false; }

            if (floats != null)
            {
                for (int i = 0; i < floats.arraySize; i++)
                {
                    var element = floats.GetArrayElementAtIndex(i);
                    var key = element.FindPropertyRelative("first");
                    var val = element.FindPropertyRelative("second");
                    if (key != null && val != null && Live(key.stringValue))
                        propsObj[key.stringValue] = val.floatValue;
                }
            }

            if (colors != null)
            {
                for (int i = 0; i < colors.arraySize; i++)
                {
                    var element = colors.GetArrayElementAtIndex(i);
                    var key = element.FindPropertyRelative("first");
                    var val = element.FindPropertyRelative("second");
                    if (key != null && val != null && Live(key.stringValue))
                        propsObj[key.stringValue] = ToolHelpers.SerializeColor(val.colorValue);
                }
            }

            if (texEnvs != null)
            {
                for (int i = 0; i < texEnvs.arraySize; i++)
                {
                    var element = texEnvs.GetArrayElementAtIndex(i);
                    var key = element.FindPropertyRelative("first");
                    var tex = element.FindPropertyRelative("second.m_Texture");
                    if (key != null && tex != null && tex.objectReferenceValue != null && Live(key.stringValue))
                        propsObj[key.stringValue] = AssetDatabase.GetAssetPath(tex.objectReferenceValue);
                }
            }

            var keywords = material.shaderKeywords.ToArray();

            so.Dispose();
            return new
            {
                name = material.name,
                shader = material.shader != null ? material.shader.name : "null",
                renderQueue = material.renderQueue,
                passCount = material.passCount,
                properties = propsObj,
                staleProperties = stale.ToArray(),
                keywords
            };
        }

        [McpTool("Set a color property on a material.", RequiresApproval = true, Undoable = true)]
        public static object SetColor(
            Material material,
            [McpDescription("Property name, e.g. '_BaseColor' (URP, HDRP Lit), '_UnlitColor' (HDRP Unlit), '_Color' (Built-in), '_EmissionColor'. material_get_schema lists them.")] string propertyName,
            // The range stops at the largest half float, which an HDR colour buffer holds.
            [McpDescription("Red: 0-1, or above 1 for an HDR colour such as emission")] [McpRange(0f, 65504f)] float r,
            [McpDescription("Green: 0-1, or above 1 for an HDR colour")] [McpRange(0f, 65504f)] float g,
            [McpDescription("Blue: 0-1, or above 1 for an HDR colour")] [McpRange(0f, 65504f)] float b,
            [McpDescription("Alpha 0-1")] [McpRange(0f, 1f)] float a = 1f)
        {
            var invalid = ValidateProperty(material, propertyName, "color",
                UnityEngine.Rendering.ShaderPropertyType.Color, UnityEngine.Rendering.ShaderPropertyType.Vector);
            if (invalid != null) return invalid;
            Undo.RecordObject(material, $"Set color {propertyName}");
            material.SetColor(propertyName, new Color(r, g, b, a));
            EditorUtility.SetDirty(material);
            return $"Set {propertyName} to ({r}, {g}, {b}, {a})";
        }

        [McpTool("Set a float property on a material.", RequiresApproval = true, Undoable = true)]
        public static object SetFloat(
            Material material,
            [McpDescription("Property name, e.g. '_Metallic', '_Smoothness' (URP/HDRP), '_Glossiness' (Built-in). material_get_schema lists them.")] string propertyName,
            [McpDescription("Float value")] float value)
        {
            var invalid = ValidateProperty(material, propertyName, "float",
                UnityEngine.Rendering.ShaderPropertyType.Float, UnityEngine.Rendering.ShaderPropertyType.Range);
            if (invalid != null) return invalid;
            Undo.RecordObject(material, $"Set float {propertyName}");
            material.SetFloat(propertyName, value);
            EditorUtility.SetDirty(material);
            return $"Set {propertyName} = {value}";
        }

        [McpTool("Set a texture property on a material.", RequiresApproval = true, Undoable = true)]
        public static object SetTexture(
            Material material,
            [McpDescription("Property name, e.g. '_BaseMap' (URP), '_BaseColorMap' (HDRP Lit), '_UnlitColorMap' (HDRP Unlit), '_MainTex' (Built-in), '_BumpMap'. material_get_schema lists them.")] string propertyName,
            Texture texture)
        {
            var invalid = ValidateProperty(material, propertyName, "texture",
                UnityEngine.Rendering.ShaderPropertyType.Texture);
            if (invalid != null) return invalid;
            Undo.RecordObject(material, $"Set texture {propertyName}");
            material.SetTexture(propertyName, texture);
            EditorUtility.SetDirty(material);
            return $"Set {propertyName} to {AssetDatabase.GetAssetPath(texture)}";
        }

        // Hidden properties a render pipeline overwrites on save from the property it renders with, so writing one changes nothing.
        // The real property is the one the shader marks [MainColor] or [MainTexture], else the listed name. _Glossiness has no mark to follow.
        // Refused only when the hidden property and its counterpart both exist, so Built-in Standard is unaffected.
        // A constant table. [AutoStaticsCleanup] would clear it and never refill it.
        [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
        private static readonly System.Collections.Generic.Dictionary<string, (UnityEngine.Rendering.ShaderPropertyFlags MarkedBy, string Otherwise)> s_legacyAliases =
            new System.Collections.Generic.Dictionary<string, (UnityEngine.Rendering.ShaderPropertyFlags, string)>
        {
            ["_Color"] = (UnityEngine.Rendering.ShaderPropertyFlags.MainColor, "_BaseColor"),
            ["_MainTex"] = (UnityEngine.Rendering.ShaderPropertyFlags.MainTexture, "_BaseMap"),
            ["_Glossiness"] = (UnityEngine.Rendering.ShaderPropertyFlags.None, "_Smoothness"),
        };

        /// <summary>Check that <paramref name="name"/> is a property of the material's shader with one of the <paramref name="allowed"/> types. SetFloat and SetColor accept any name, so an unknown one would report success and change nothing.</summary>
        internal static McpToolResult ValidateProperty(Material material, string name, string kind,
                                                       params UnityEngine.Rendering.ShaderPropertyType[] allowed)
        {
            var shader = material.shader;
            if (shader == null)
                return ToolError.Conflict($"Material '{material.name}' has no shader.");
            if (string.IsNullOrEmpty(name))
                return ToolError.InvalidArgument("propertyName", name, hint: "material_get_schema lists the shader's properties.");

            // An absent name and a hidden legacy alias get one refusal, since writing either changes nothing.
            var index = shader.FindPropertyIndex(name);
            var isAlias = IsHiddenLegacyAlias(name, PropertiesOf(shader), out var real);
            if (index < 0 || isAlias)
            {
                var why = isAlias
                    ? $"'{name}' is a hidden legacy property on shader '{shader.name}': it renders with '{real}' and overwrites '{name}' from it on save."
                    : $"Shader '{shader.name}' has no property '{name}'.";
                var use = real != null ? $"Use '{real}'. " : "";
                return McpToolResult.Error(why + " Nothing was changed.",
                    hint: $"{use}Its {kind} properties: {ListProperties(shader, allowed)}.",
                    kind: "NotFound");
            }

            var type = shader.GetPropertyType(index);
            if (Array.IndexOf(allowed, type) < 0)
                return ToolError.InvalidArgument(
                    $"'{name}' on shader '{shader.name}' is a {type} property, not a {kind} one. Nothing was changed.",
                    hint: $"Its {kind} properties: {ListProperties(shader, allowed)}. Or use {ToolName.Of(typeof(MaterialTools), nameof(SetProperties))}, which converts by the shader's declared type.");
            return null;
        }

        /// <summary>Tell whether <paramref name="name"/> is a hidden property the pipeline overwrites from <paramref name="real"/>. <paramref name="real"/> is also set when only the counterpart exists. Takes property data so tests can cover pipelines that are not installed.</summary>
        internal static bool IsHiddenLegacyAlias(string name,
            System.Collections.Generic.IReadOnlyList<(string Name, UnityEngine.Rendering.ShaderPropertyFlags Flags)> properties,
            out string real)
        {
            real = null;
            if (!s_legacyAliases.TryGetValue(name, out var alias)) return false;
            bool present = false, hidden = false, hasFallback = false;
            foreach (var p in properties)
            {
                if (p.Name == name)
                {
                    present = true;
                    hidden = (p.Flags & UnityEngine.Rendering.ShaderPropertyFlags.HideInInspector) != 0;
                }
                else
                {
                    // The shader renders with the property it marks main. The first marked one wins.
                    if (real == null && alias.MarkedBy != UnityEngine.Rendering.ShaderPropertyFlags.None
                        && (p.Flags & alias.MarkedBy) != 0)
                        real = p.Name;
                    if (p.Name == alias.Otherwise) hasFallback = true;
                }
            }
            if (real == null && hasFallback) real = alias.Otherwise;
            return present && hidden && real != null;
        }

        private static (string Name, UnityEngine.Rendering.ShaderPropertyFlags Flags)[] PropertiesOf(Shader shader)
        {
            var properties = new (string Name, UnityEngine.Rendering.ShaderPropertyFlags Flags)[shader.GetPropertyCount()];
            for (int i = 0; i < properties.Length; i++)
                properties[i] = (shader.GetPropertyName(i), shader.GetPropertyFlags(i));
            return properties;
        }

        // Visible properties only, capped so a large shader does not flood the result.
        private static string ListProperties(Shader shader, UnityEngine.Rendering.ShaderPropertyType[] types)
        {
            var names = new System.Collections.Generic.List<string>();
            int count = shader.GetPropertyCount(), total = 0;
            for (int i = 0; i < count; i++)
            {
                if (Array.IndexOf(types, shader.GetPropertyType(i)) < 0) continue;
                if ((shader.GetPropertyFlags(i) & UnityEngine.Rendering.ShaderPropertyFlags.HideInInspector) != 0) continue;
                total++;
                if (names.Count < 25) names.Add(shader.GetPropertyName(i));
            }
            if (total == 0) return "none";
            return string.Join(", ", names) + (total > names.Count ? $", … ({total} total — material_get_schema lists all)" : "");
        }

        [McpTool("Set MULTIPLE shader properties on a material in one idempotent call, all under a single Undo. " +
            "`values` is a map of shader property name → value (e.g. '_BaseColor', '_Metallic' — call " +
            "material_get_schema to list); unknown names are skipped and reported in `skipped` rather than " +
            "failing the call, so it is safe to repeat with changing values.",
            RequiresApproval = true, Undoable = true)]
        public static object SetProperties(
            Material material,
            [McpDescription("Map of shader property name → JSON value (float, '#RRGGBB[AA]' or [r,g,b,a] color, [x,y,z,w] vector, or texture asset path), applied together under one Undo.")]
            JObject values)
        {
            if (values == null || values.Count == 0)
                return ToolError.InvalidArgument("values must contain at least one property.");

            var shader = material.shader;
            Undo.RecordObject(material, "Set material properties");

            var applied = new JArray();
            var skipped = new JArray();
            foreach (var p in values.Properties())
            {
                var propIndex = shader.FindPropertyIndex(p.Name);
                if (propIndex < 0) { skipped.Add($"{p.Name}: not found on shader '{shader.name}'"); continue; }

                var err = ApplyShaderPropertyValue(material, p.Name,
                    shader.GetPropertyType(propIndex), p.Value);
                if (err != null) skipped.Add($"{p.Name}: {err}");
                else applied.Add(p.Name);
            }

            if (applied.Count == 0)
                return ToolError.InvalidArgument(
                    "No properties applied. Skipped: " + string.Join("; ", skipped.ToObject<string[]>()),
                    hint: $"Check the property names with {ToolName.Of(typeof(MaterialTools), nameof(MaterialTools.GetInfo))}.");

            EditorUtility.SetDirty(material);
            return new { applied, skipped };
        }

        private static string ApplyShaderPropertyValue(
            Material material, string name, UnityEngine.Rendering.ShaderPropertyType type, JToken value)
        {
            try
            {
                switch (type)
                {
                    case UnityEngine.Rendering.ShaderPropertyType.Float:
                    case UnityEngine.Rendering.ShaderPropertyType.Range:
                        material.SetFloat(name, value.Value<float>());
                        return null;

                    case UnityEngine.Rendering.ShaderPropertyType.Int:
                        material.SetInteger(name, value.Value<int>());
                        return null;

                    case UnityEngine.Rendering.ShaderPropertyType.Color:
                        if (!TryParseColor(value, out var color))
                            return "expected '#RRGGBB[AA]' or [r,g,b,a]";
                        material.SetColor(name, color);
                        return null;

                    case UnityEngine.Rendering.ShaderPropertyType.Vector:
                        if (!(value is JArray vec) || vec.Count < 2)
                            return "expected [x,y,z,w] array";
                        material.SetVector(name, new Vector4(
                            vec.Count > 0 ? vec[0].Value<float>() : 0f,
                            vec.Count > 1 ? vec[1].Value<float>() : 0f,
                            vec.Count > 2 ? vec[2].Value<float>() : 0f,
                            vec.Count > 3 ? vec[3].Value<float>() : 0f));
                        return null;

                    case UnityEngine.Rendering.ShaderPropertyType.Texture:
                        var texPath = value.Value<string>();
                        var tex = string.IsNullOrEmpty(texPath)
                            ? null
                            : AssetDatabase.LoadAssetAtPath<Texture>(texPath);
                        if (tex == null && !string.IsNullOrEmpty(texPath))
                            return $"texture not found at '{texPath}'";
                        material.SetTexture(name, tex);
                        return null;

                    default:
                        return $"unsupported property type {type}";
                }
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        private static bool TryParseColor(JToken value, out Color color)
        {
            color = default;
            if (value.Type == JTokenType.String)
            {
                var s = value.Value<string>() ?? "";
                if (!s.StartsWith("#", StringComparison.Ordinal)) s = "#" + s;
                return ColorUtility.TryParseHtmlString(s, out color);
            }
            if (value is JArray arr && arr.Count >= 3)
            {
                color = new Color(
                    arr[0].Value<float>(),
                    arr[1].Value<float>(),
                    arr[2].Value<float>(),
                    arr.Count > 3 ? arr[3].Value<float>() : 1f);
                return true;
            }
            if (value is JObject obj && obj["r"] != null)
            {
                color = new Color(
                    obj["r"].Value<float>(),
                    obj["g"]?.Value<float>() ?? 0f,
                    obj["b"]?.Value<float>() ?? 0f,
                    obj["a"]?.Value<float>() ?? 1f);
                return true;
            }
            return false;
        }

        // Lost: property values the new shader has no counterpart for.
        [McpTool("Change the shader on a material.", RequiresApproval = true, Undoable = true,
                 Effect = McpToolEffect.Mutates)]
        public static object SetShader(
            Material material,
            [McpDescription("Shader name, e.g. 'Standard', 'Unlit/Color'")] string shaderName)
        {
            var shader = Shader.Find(shaderName);
            if (shader == null)
                return ToolError.NotFound("Shader", shaderName, suggestion: ToolName.Of(typeof(MaterialTools), nameof(MaterialTools.ListShaders)));

            Undo.RecordObject(material, $"Set shader {shaderName}");
            material.shader = shader;
            EditorUtility.SetDirty(material);
            return $"Set shader to: {shaderName}";
        }

        [McpTool("Assign a material to a Renderer slot.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object Assign(
            Renderer renderer,
            Material material,
            [McpDescription("Slot index (0-based)")] int materialIndex = 0)
        {
            Undo.RecordObject(renderer, "Assign material");
            var materials = renderer.sharedMaterials;
            if (materialIndex < 0 || materialIndex >= materials.Length)
                return ToolError.InvalidArgument(
                    $"Material index {materialIndex} out of range (has {materials.Length} slots)");

            materials[materialIndex] = material;
            renderer.sharedMaterials = materials;
            return $"Assigned {material.name} to slot {materialIndex} on {renderer.gameObject.name}";
        }

        [McpTool("Get all materials assigned to a Renderer.")]
        public static object GetAssigned(Renderer renderer)
        {
            return renderer.sharedMaterials.Select((mat, i) => new
            {
                index = i,
                name = mat != null ? mat.name : "null",
                assetPath = mat != null ? AssetDatabase.GetAssetPath(mat) : null,
                shader = mat?.shader != null ? mat.shader.name : "null"
            }).ToArray();
        }

        [McpTool("List available shaders, optionally filtered.")]
        public static object ListShaders(
            [McpDescription("Optional filter substring")] string filter = "")
        {
            string[] builtinShaders = { "Standard", "Standard (Specular setup)", "Unlit/Color", "Unlit/Texture",
                "Sprites/Default", "UI/Default", "Particles/Standard Unlit", "Skybox/Procedural" };

            var assets = AssetDatabase.FindAssets("t:Shader")
                .Select(guid =>
                {
                    var path = AssetDatabase.GUIDToAssetPath(guid);
                    var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
                    if (shader == null) return null;
                    if (!string.IsNullOrEmpty(filter) &&
                        shader.name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                        return null;
                    return new { name = shader.name, path };
                })
                .Where(x => x != null);

            var builtins = builtinShaders
                .Where(name => string.IsNullOrEmpty(filter) ||
                    name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                .Where(name => Shader.Find(name) != null)
                .Select(name => new { name, path = "Built-in" });

            return assets.Concat(builtins).ToList();
        }

        [McpTool("Enable or disable a shader keyword on a material.", RequiresApproval = true, Undoable = true)]
        public static string SetKeyword(
            Material material,
            [McpDescription("Shader keyword name")] string keyword,
            [McpDescription("Enable or disable")] bool enabled)
        {
            Undo.RecordObject(material, $"Set keyword {keyword}");
            if (enabled)
                material.EnableKeyword(keyword);
            else
                material.DisableKeyword(keyword);

            EditorUtility.SetDirty(material);
            return $"Set keyword {keyword} = {enabled}";
        }
    }
}
