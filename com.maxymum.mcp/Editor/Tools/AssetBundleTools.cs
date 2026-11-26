// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System.IO;
using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Tools for the raw AssetBundle workflow, apart from Addressables.</summary>
    [McpToolGroup("AssetBundle")]
    internal static class AssetBundleTools
    {
        [McpTool("List all AssetBundle names with their asset count.")]
        public static object List()
        {
            var names = AssetDatabase.GetAllAssetBundleNames();
            var bundles = names.Select(name => new
            {
                name,
                assetCount = AssetDatabase.GetAssetPathsFromAssetBundle(name).Length
            }).ToArray();
            return new
            {
                count = bundles.Length,
                bundles
            };
        }

        [McpTool("Return asset paths assigned to an AssetBundle name.")]
        public static object GetAssets(
            [McpDescription("Bundle name")] string bundleName)
        {
            if (string.IsNullOrEmpty(bundleName))
                return ToolError.InvalidArgument("bundleName", bundleName, hint: "provide a non-empty bundle name");

            // An unknown bundle is an error, since count 0 reads as an empty bundle.
            if (!AssetDatabase.GetAllAssetBundleNames().Contains(bundleName))
                return ToolError.NotFound("AssetBundle", bundleName,
                    hint: "assetbundle_list lists the bundle names assets are assigned to.");
            var paths = AssetDatabase.GetAssetPathsFromAssetBundle(bundleName);
            return new
            {
                bundle = bundleName,
                count = paths.Length,
                assets = paths
            };
        }

        [McpTool("Tag an asset with an AssetBundle name (and optional variant).", RequiresApproval = true)]
        public static object SetName(
            [McpDescription("Asset path")] string path,
            [McpDescription("Bundle name. Empty string removes the asset from any bundle.")] string bundleName,
            [McpDescription("Optional variant name")] string variant = "")
        {
            var importer = AssetImporter.GetAtPath(path);
            if (importer == null)
                return ToolError.NotFound("Asset", path, suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));

            importer.SetAssetBundleNameAndVariant(bundleName ?? "", variant ?? "");
            importer.SaveAndReimport();

            return new
            {
                assetPath = path,
                bundle = importer.assetBundleName,
                variant = importer.assetBundleVariant
            };
        }

        [McpTool("Build all AssetBundles to the output directory. Long-running.", RequiresApproval = true)]
        public static object Build(
            [McpDescription("Output directory (relative paths resolve from project root). Created if missing.")] string outputDirectory = "AssetBundles",
            [McpDescription("Build target. Defaults to active build target.")] string target = null,
            [McpDescription("'None', 'LZMA' (smallest), or 'LZ4' (faster load).")] string compression = "LZMA")
        {
            BuildTarget buildTarget;
            if (string.IsNullOrEmpty(target))
                buildTarget = EditorUserBuildSettings.activeBuildTarget;
            else if (!System.Enum.TryParse(target, ignoreCase: true, result: out buildTarget))
                return ToolError.InvalidArgument("target", target,
                    allowed: System.Enum.GetNames(typeof(BuildTarget)));

            BuildAssetBundleOptions options = BuildAssetBundleOptions.None;
            switch ((compression ?? "LZMA").ToLowerInvariant())
            {
                case "none": options = BuildAssetBundleOptions.UncompressedAssetBundle; break;
                case "lzma": options = BuildAssetBundleOptions.None; break;
                case "lz4": options = BuildAssetBundleOptions.ChunkBasedCompression; break;
                default:
                    return ToolError.InvalidArgument("compression", compression,
                        allowed: new[] { "None", "LZMA", "LZ4" });
            }

            var projectRoot = Path.GetDirectoryName(Application.dataPath);
            var resolved = Path.IsPathRooted(outputDirectory)
                ? outputDirectory
                : Path.GetFullPath(Path.Combine(projectRoot, outputDirectory));

            if (!Directory.Exists(resolved))
                Directory.CreateDirectory(resolved);

            var manifest = BuildPipeline.BuildAssetBundles(resolved, options, buildTarget);
            if (manifest == null)
                return ToolError.UnityRefused("BuildAssetBundles returned null manifest", kind: "BuildFailed");

            var bundles = manifest.GetAllAssetBundles();
            return new
            {
                success = true,
                outputDirectory = resolved,
                target = buildTarget,
                bundleCount = bundles.Length,
                bundles
            };
        }
    }
}
