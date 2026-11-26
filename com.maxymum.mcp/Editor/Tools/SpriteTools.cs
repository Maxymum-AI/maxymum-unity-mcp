// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Read and set sprite and texture import settings.</summary>
    [McpToolGroup("Sprite")]
    [NoAutoStaticsCleanup]
    internal static partial class SpriteTools
    {
        // Tools

        [McpTool("Return TextureImporter settings for an image/sprite: texture type, sprite mode, filter, max size, PPU, mipmaps, alpha, compression.")]
        public static object GetImportSettings(
            [McpDescription("Texture/sprite asset path, e.g. 'Assets/Sprites/Foo.png'")] string path)
        {
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer == null)
                return ToolError.WrongAssetType(path, "an image",
                    hint: $"Pass the path of an image asset (png, jpg, psd, …); call {ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find))} with filter 't:Texture2D' for the ones in the project.");

            return new
            {
                assetPath = path,
                textureType = importer.textureType,
                spriteImportMode = importer.spriteImportMode,
                spritePixelsPerUnit = importer.spritePixelsPerUnit,
                filterMode = importer.filterMode,
                maxTextureSize = importer.maxTextureSize,
                mipmapEnabled = importer.mipmapEnabled,
                isReadable = importer.isReadable,
                alphaIsTransparency = importer.alphaIsTransparency,
                alphaSource = importer.alphaSource,
                sRGBTexture = importer.sRGBTexture,
                wrapMode = importer.wrapMode,
                textureCompression = importer.textureCompression,
                crunchedCompression = importer.crunchedCompression,
                compressionQuality = importer.compressionQuality,
                anisoLevel = importer.anisoLevel,
                // Platforms with an active override, edited through sprite_set_platform_settings.
                overriddenPlatforms = GetOverriddenPlatforms(importer)
                // No spritePackingTag, because SpriteAtlas assets handle packing.
            };
        }

        static readonly string[] s_knownPlatforms = { "Standalone", "Android", "iPhone", "WebGL" };

        static System.Collections.Generic.List<string> GetOverriddenPlatforms(TextureImporter importer)
        {
            var overridden = new System.Collections.Generic.List<string>();
            foreach (var platform in s_knownPlatforms)
                if (importer.GetPlatformTextureSettings(platform).overridden)
                    overridden.Add(platform);
            return overridden;
        }

        [McpTool("Update TextureImporter settings. Omit field to leave unchanged.", RequiresApproval = true)]
        public static object SetImportSettings(
            [McpDescription("Texture/sprite asset path")] string path,
            [McpDescription("'Default', 'Sprite', 'NormalMap', 'Cookie', 'Cursor', 'Lightmap', 'SingleChannel'")] string textureType = null,
            [McpDescription("'Single', 'Multiple', 'Polygon'")] string spriteMode = null,
            [McpDescription("Pixels per unit")] float? pixelsPerUnit = null,
            [McpDescription("'Point', 'Bilinear', 'Trilinear'")] string filterMode = null,
            [McpDescription("Max size (32-16384, power-of-two)")] int? maxTextureSize = null,
            [McpDescription("Generate mipmaps")] bool? mipmapEnabled = null,
            [McpDescription("CPU-readable")] bool? isReadable = null,
            [McpDescription("Treat alpha as transparency")] bool? alphaIsTransparency = null,
            [McpDescription("sRGB color space")] bool? sRGB = null,
            [McpDescription("'Uncompressed', 'Compressed', 'CompressedHQ', 'CompressedLQ'")] string compression = null,
            [McpDescription("Use crunch compression (smaller on disk, slower import)")] bool? crunchedCompression = null,
            [McpDescription("Compression quality 0-100 (crunch quality when crunched)")] [McpRange(0, 100)] int? compressionQuality = null,
            [McpDescription("Anisotropic filtering level")] [McpRange(0, 16)] int? anisoLevel = null,
            [McpDescription("'Repeat', 'Clamp', 'Mirror', 'MirrorOnce'")] string wrapMode = null)
        {
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer == null)
                return ToolError.WrongAssetType(path, "an image",
                    hint: $"Pass the path of an image asset (png, jpg, psd, …); call {ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find))} with filter 't:Texture2D' for the ones in the project.");

            if (textureType != null)
            {
                if (!System.Enum.TryParse<TextureImporterType>(textureType, ignoreCase: true, result: out var tt))
                    return ToolError.InvalidArgument("textureType", textureType,
                        allowed: System.Enum.GetNames(typeof(TextureImporterType)));
                importer.textureType = tt;
            }
            if (spriteMode != null)
            {
                if (!System.Enum.TryParse<SpriteImportMode>(spriteMode, ignoreCase: true, result: out var sm))
                    return ToolError.InvalidArgument("spriteMode", spriteMode,
                        allowed: System.Enum.GetNames(typeof(SpriteImportMode)));
                importer.spriteImportMode = sm;
            }
            if (pixelsPerUnit.HasValue) importer.spritePixelsPerUnit = pixelsPerUnit.Value;
            if (filterMode != null)
            {
                if (!System.Enum.TryParse<FilterMode>(filterMode, ignoreCase: true, result: out var fm))
                    return ToolError.InvalidArgument("filterMode", filterMode,
                        allowed: System.Enum.GetNames(typeof(FilterMode)));
                importer.filterMode = fm;
            }
            if (maxTextureSize.HasValue) importer.maxTextureSize = maxTextureSize.Value;
            if (mipmapEnabled.HasValue) importer.mipmapEnabled = mipmapEnabled.Value;
            if (isReadable.HasValue) importer.isReadable = isReadable.Value;
            if (alphaIsTransparency.HasValue) importer.alphaIsTransparency = alphaIsTransparency.Value;
            if (sRGB.HasValue) importer.sRGBTexture = sRGB.Value;
            if (compression != null)
            {
                if (!System.Enum.TryParse<TextureImporterCompression>(compression, ignoreCase: true, result: out var c))
                    return ToolError.InvalidArgument("compression", compression,
                        allowed: System.Enum.GetNames(typeof(TextureImporterCompression)));
                importer.textureCompression = c;
            }
            if (crunchedCompression.HasValue) importer.crunchedCompression = crunchedCompression.Value;
            if (compressionQuality.HasValue) importer.compressionQuality = compressionQuality.Value;
            if (anisoLevel.HasValue) importer.anisoLevel = anisoLevel.Value;
            if (wrapMode != null)
            {
                if (!System.Enum.TryParse<TextureWrapMode>(wrapMode, ignoreCase: true, result: out var wm))
                    return ToolError.InvalidArgument("wrapMode", wrapMode,
                        allowed: new[] { "Repeat", "Clamp", "Mirror", "MirrorOnce" });
                importer.wrapMode = wm;
            }

            importer.SaveAndReimport();
            return $"Updated import settings on '{path}'";
        }

        [McpTool("Return per-platform TextureImporter overrides. overridden=false means the default settings apply on that platform. Platform overrides (format/size per target) are the main lever for mobile/WebGL build size and VRAM.")]
        public static object GetPlatformSettings(
            [McpDescription("Texture/sprite asset path")] string path,
            [McpDescription("'Standalone', 'Android', 'iPhone', 'WebGL'")] string platform)
        {
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer == null)
                return ToolError.WrongAssetType(path, "an image",
                    hint: $"Pass the path of an image asset (png, jpg, psd, …); call {ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find))} with filter 't:Texture2D' for the ones in the project.");

            var platformError = ValidatePlatform(ref platform);
            if (platformError != null) return platformError;

            var settings = importer.GetPlatformTextureSettings(platform);
            return new
            {
                assetPath = path,
                platform,
                settings.overridden,
                settings.maxTextureSize,
                format = settings.format,
                settings.compressionQuality,
                crunchedCompression = settings.crunchedCompression,
                textureCompression = settings.textureCompression
            };
        }

        [McpTool("Set per-platform TextureImporter overrides. Omit field to leave unchanged. Setting any field enables the override unless overridden=false is passed explicitly (which disables it). 'Automatic' format is the safe default; format validity is platform-dependent and not validated here.",
            RequiresApproval = true)]
        public static object SetPlatformSettings(
            [McpDescription("Texture/sprite asset path")] string path,
            [McpDescription("'Standalone', 'Android', 'iPhone', 'WebGL'")] string platform,
            [McpDescription("TextureImporterFormat name, e.g. 'Automatic', 'ASTC_6x6', 'ETC2_RGBA8', 'DXT5', 'BC7', 'RGBA32'")] string format = null,
            [McpDescription("Max size (32-16384, power-of-two)")] int? maxTextureSize = null,
            [McpDescription("Compression quality 0-100 (crunch quality when crunched)")] [McpRange(0, 100)] int? compressionQuality = null,
            [McpDescription("Use crunch compression")] bool? crunchedCompression = null,
            [McpDescription("Explicitly enable/disable this platform override")] bool? overridden = null)
        {
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer == null)
                return ToolError.WrongAssetType(path, "an image",
                    hint: $"Pass the path of an image asset (png, jpg, psd, …); call {ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find))} with filter 't:Texture2D' for the ones in the project.");

            var platformError = ValidatePlatform(ref platform);
            if (platformError != null) return platformError;

            // GetPlatformTextureSettings returns a copy, so patch it and write it back.
            var settings = importer.GetPlatformTextureSettings(platform);
            if (format != null)
            {
                if (!System.Enum.TryParse<TextureImporterFormat>(format, ignoreCase: true, result: out var fmt))
                    return ToolError.InvalidArgument("format", format,
                        allowed: new[] { "Automatic", "ASTC_4x4", "ASTC_6x6", "ASTC_8x8", "ETC2_RGBA8", "DXT1", "DXT5", "BC7", "RGBA32" },
                        hint: "any TextureImporterFormat enum name is accepted — this list is just the common subset");
                settings.format = fmt;
            }
            if (maxTextureSize.HasValue) settings.maxTextureSize = maxTextureSize.Value;
            if (compressionQuality.HasValue) settings.compressionQuality = compressionQuality.Value;
            if (crunchedCompression.HasValue) settings.crunchedCompression = crunchedCompression.Value;
            settings.overridden = overridden ?? true;

            importer.SetPlatformTextureSettings(settings);
            importer.SaveAndReimport();
            return $"Updated {platform} texture settings on '{path}' (overridden={settings.overridden})";
        }

        static McpToolResult ValidatePlatform(ref string platform)
        {
            // GetPlatformTextureSettings takes any string case sensitively, so canonicalize it. iOS is "iPhone".
            foreach (var known in s_knownPlatforms)
            {
                if (known.Equals(platform, System.StringComparison.OrdinalIgnoreCase))
                {
                    platform = known;
                    return null;
                }
            }
            return ToolError.InvalidArgument("platform", platform, allowed: s_knownPlatforms,
                hint: "iOS textures use the platform name 'iPhone'");
        }
    }
}
