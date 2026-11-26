// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Report a texture's real size, format and memory beside its import settings.</summary>
    [McpToolGroup("Texture")]
    internal static class TextureTools
    {
        [McpTool("A texture's actual size, format, mipmaps, readability and memory, and its main import settings. Change import settings with sprite_set_import_settings or asset_set_import_settings.")]
        public static object GetInfo(
            [McpDescription("Texture asset path, e.g. 'Assets/Textures/Grass.png'")] string path)
        {
            if (string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets)))
                return ToolError.NotFound("Asset", path, suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));
            var texture = AssetDatabase.LoadAssetAtPath<Texture>(path);
            if (texture == null) return ToolError.WrongAssetType(path, "a texture");

            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            return new
            {
                path,
                type = texture.GetType().Name,
                width = texture.width,
                height = texture.height,
                format = texture is Texture2D t2 ? t2.format.ToString() : texture.graphicsFormat.ToString(),
                mipmapCount = texture.mipmapCount,
                isReadable = texture.isReadable,
                filterMode = texture.filterMode.ToString(),
                wrapMode = texture.wrapMode.ToString(),
                memoryBytes = UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(texture),
                import = importer == null ? null : new
                {
                    textureType = importer.textureType.ToString(),
                    maxTextureSize = importer.maxTextureSize,
                    compression = importer.textureCompression.ToString(),
                    sRGB = importer.sRGBTexture,
                    mipmaps = importer.mipmapEnabled,
                },
            };
        }
    }
}
