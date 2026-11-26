// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Write shaders and report their compile messages in the same call.</summary>
    /// <remarks>A shader import does not reload the domain, so the C# compile batching does not apply.</remarks>
    [McpToolGroup("Shader")]
    [NoAutoStaticsCleanup]
    internal static partial class ShaderTools
    {
        static readonly string[] s_writableExtensions = { ".shader", ".hlsl", ".cginc" };

        [McpTool("Create a .shader/.hlsl/.cginc file and import it synchronously. For .shader files the result includes compile errors/warnings — no domain reload involved.",
            RequiresApproval = true, Precheck = nameof(CreatePrecheck),
            Effect = McpToolEffect.MutatesAdditively)]
        public static object Create(
            [McpDescription("Shader path, e.g. 'Assets/Shaders/Dissolve.shader' (.shader/.hlsl/.cginc)")] string path,
            [McpDescription("Full shader source")] string content)
        {
            var precheck = CreatePrecheck(path, content);
            if (precheck != null) return precheck;

            return WriteAndImport(path, content, $"Created shader: '{path}'");
        }

        private static McpToolResult CreatePrecheck(string path, string content)
        {
            var pathError = EnsureShaderPath(path, ToolName.Of(typeof(ShaderTools), nameof(ShaderTools.Create)));
            if (pathError != null) return pathError;

            // Identical content falls through to the skip in the body. Only different content is a conflict.
            var fullPath = Path.GetFullPath(path);
            if (File.Exists(fullPath) && File.ReadAllText(fullPath) != content)
                return ToolError.Conflict($"Cannot create shader '{path}' — a file already exists at that path with different content.",
                    hint: "Use shader_update to overwrite the existing file, or asset_delete it first.");
            return null;
        }

        [McpTool("Replace entire content of a shader file and reimport synchronously. For .shader files the result includes fresh compile errors/warnings.",
            RequiresApproval = true)]
        public static object Update(
            [McpDescription("Shader path (.shader/.hlsl/.cginc)")] string path,
            [McpDescription("Full shader source")] string content)
        {
            var pathError = EnsureShaderPath(path, ToolName.Of(typeof(ShaderTools), nameof(ShaderTools.Update)));
            if (pathError != null) return pathError;

            var fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath))
                return ToolError.FileNotFound(path, hint: "use shader_create for new files");

            return WriteAndImport(path, content, $"Updated shader: '{path}'");
        }

        [McpTool("Structured shader compile messages: [{message, messageDetails, line, platform, severity}]. Empty list = compiles clean. The agent-readable replacement for 'the material is pink'.")]
        public static object GetErrors(
            [McpDescription("Shader asset path, e.g. 'Assets/Shaders/Dissolve.shader'")] Shader shader)
        {
            return new
            {
                shaderName = shader.name,
                hasErrors = ShaderUtil.ShaderHasError(shader),
                messageCount = ShaderUtil.GetShaderMessageCount(shader),
                messages = CollectMessages(shader)
            };
        }

        [McpTool("Shader overview: name, render queue, subshaders with their pass names, keywords, and declared properties with types, ranges, and defaults. Works on a .shader and on a Shader Graph (.shadergraph) alike — both import as a Shader; isShaderGraph says which. Materials made from it are edited with the material_* tools.")]
        public static object GetInfo(
            [McpDescription("Shader asset path")] Shader shader)
        {
            var properties = new List<object>();
            var propertyCount = shader.GetPropertyCount();
            for (var i = 0; i < propertyCount; i++)
            {
                var type = shader.GetPropertyType(i);
                var property = new Newtonsoft.Json.Linq.JObject
                {
                    ["name"] = shader.GetPropertyName(i),
                    ["type"] = type.ToString(),
                    ["description"] = shader.GetPropertyDescription(i)
                };
                switch (type)
                {
                    case ShaderPropertyType.Float:
                        property["default"] = shader.GetPropertyDefaultFloatValue(i);
                        break;
                    case ShaderPropertyType.Range:
                        property["default"] = shader.GetPropertyDefaultFloatValue(i);
                        var limits = shader.GetPropertyRangeLimits(i);
                        property["min"] = limits.x;
                        property["max"] = limits.y;
                        break;
                    case ShaderPropertyType.Color:
                    case ShaderPropertyType.Vector:
                        var v = shader.GetPropertyDefaultVectorValue(i);
                        property["default"] = new Newtonsoft.Json.Linq.JObject
                        { ["x"] = v.x, ["y"] = v.y, ["z"] = v.z, ["w"] = v.w };
                        break;
                    case ShaderPropertyType.Texture:
                        property["textureDimension"] = shader.GetPropertyTextureDimension(i).ToString();
                        property["defaultTexture"] = shader.GetPropertyTextureDefaultName(i);
                        break;
                }
                properties.Add(property);
            }

            var subshaders = new List<object>();
            var shaderData = ShaderUtil.GetShaderData(shader);
            for (var s = 0; shaderData != null && s < shaderData.SubshaderCount; s++)
            {
                var subshader = shaderData.GetSubshader(s);
                var passes = new List<string>();
                for (var p = 0; p < subshader.PassCount; p++)
                    passes.Add(subshader.GetPass(p).Name);
                subshaders.Add(new { index = s, passes });
            }

            var assetPath = AssetDatabase.GetAssetPath(shader);
            return new
            {
                shaderName = shader.name,
                assetPath,
                isShaderGraph = assetPath.EndsWith(".shadergraph", StringComparison.OrdinalIgnoreCase),
                renderQueue = shader.renderQueue,
                passCount = shader.passCount,
                subshaderCount = shader.subshaderCount,
                subshaders,
                keywordCount = shader.keywordSpace.keywordCount,
                keywords = shader.keywordSpace.keywordNames,
                isSupported = shader.isSupported,
                hasErrors = ShaderUtil.ShaderHasError(shader),
                propertyCount,
                properties
            };
        }

        [McpTool("Materials in the project that use a shader (a .shader or a Shader Graph), sorted by path, paged. Leaves out materials an importer builds inside another file (a Shader Graph's own default material, a model's embedded materials): they are rebuilt on reimport, so they cannot be edited.")]
        public static object FindMaterials(
            [McpDescription("Shader asset path")] Shader shader,
            [McpDescription("Index of the first material to return.")] int offset = 0,
            [McpDescription("Max materials to return.")] [McpRange(1, 500)] int limit = 100)
        {
            if (offset < 0)
                return ToolError.InvalidArgument("offset", offset.ToString(), hint: "offset must be 0 or more.");

            var paths = new List<string>();
            foreach (var guid in AssetDatabase.FindAssets("t:Material"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var material = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (material == null || material.shader != shader) continue;
                // Skip a material an importer rebuilds on reimport, since edits to it are lost.
                if (AssetDatabase.IsSubAsset(material) && !AssetDatabase.IsNativeAsset(material)) continue;
                paths.Add(path);
            }
            paths.Sort(StringComparer.Ordinal);

            var page = paths.Skip(offset).Take(limit).ToList();
            return new
            {
                shader = AssetDatabase.GetAssetPath(shader),
                totalCount = paths.Count,
                offset,
                truncated = offset + page.Count < paths.Count,
                materials = page
            };
        }

        // Helpers

        static McpToolResult EnsureShaderPath(string path, string toolName)
        {
            if (!string.IsNullOrEmpty(path))
            {
                if (path.EndsWith(".shadergraph", StringComparison.OrdinalIgnoreCase))
                    return ToolError.InvalidArgument(
                        $"{toolName} writes hand-authored shader text, not Shader Graph assets.",
                        hint: "Shader Graph (.shadergraph) is a node-graph JSON format — author an equivalent .shader file instead.");
                if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    return ToolError.InvalidArgument(
                        $"{toolName} only writes shader files. Got a C# path: '{path}'.",
                        hint: "use script_create / script_update for C# scripts");
                foreach (var ext in s_writableExtensions)
                    if (path.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                        return null;
            }
            return ToolError.InvalidArgument(
                $"{toolName} only writes {string.Join("/", s_writableExtensions)} files. Got '{path}'.");
        }

        static object WriteAndImport(string path, string content, string successPrefix)
        {
            var fullPath = Path.GetFullPath(path);

            // Skip an identical rewrite and its reimport.
            if (File.Exists(fullPath) && File.ReadAllText(fullPath) == content)
                return $"{successPrefix} (no change — file already has identical content).";

            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllText(fullPath, content);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);

            // A .shader compiles on import, so its messages come back in this call. A .hlsl or .cginc has none.
            if (path.EndsWith(".shader", StringComparison.OrdinalIgnoreCase))
            {
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
                if (shader == null)
                    return ToolError.Conflict($"{successPrefix} — but Unity failed to import it as a Shader.",
                        hint: "check the file starts with a valid Shader \"Name\" block");

                CompileEveryPass(shader);
                return new
                {
                    note = successPrefix,
                    shaderName = shader.name,
                    hasErrors = ShaderUtil.ShaderHasError(shader),
                    messages = CollectMessages(shader)
                };
            }

            return $"{successPrefix} (include file — dependent shaders reimport automatically).";
        }

        /// <summary>Compile every pass of a shader for the current graphics API and wait.</summary>
        /// <remarks>The import can return before the compiler connects, and ShaderHasError then misses a syntax error.</remarks>
        static void CompileEveryPass(Shader shader)
        {
            var material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                for (var pass = 0; pass < material.passCount; pass++)
                    ShaderUtil.CompilePass(material, pass, forceSync: true);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(material);
            }
        }

        static List<object> CollectMessages(Shader shader)
        {
            var messages = new List<object>();
            foreach (var message in ShaderUtil.GetShaderMessages(shader))
            {
                messages.Add(new
                {
                    message = message.message,
                    messageDetails = string.IsNullOrEmpty(message.messageDetails) ? null : message.messageDetails,
                    line = message.line,
                    platform = message.platform.ToString(),
                    severity = message.severity.ToString()
                });
            }
            return messages;
        }
    }
}
