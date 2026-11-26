// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Maxymum.Mcp.Tools
{
    [McpToolGroup("Asset")]
    internal static partial class AssetTools
    {
        // Tools

        [McpTool("Find assets via AssetDatabase. Filters: name, type (t:Texture2D), label (l:MyLabel). Combinable. Example: 't:Texture2D player'. Paginate large result sets with offset/limit; totalCount/truncated reveal whether more matches exist.")]
        // An unfiltered t: query over a real project returns thousands of paths, so results are paged.
        public static object Find(
            [McpDescription("AssetDatabase filter. 't:TypeName' for type-only, combinable: 'enemy t:Prefab l:Enemy'.")] string filter,
            [McpDescription("Folders to search, e.g. ['Assets/Textures']. Default: whole project.")] string[] searchFolders = null,
            [McpDescription("Matching assets to skip (pagination)")] int offset = 0,
            [McpDescription("Max assets to return")] int limit = 200)
        {
            // A negative offset would read as 0, and limit 0 returns an empty page that looks like no matches.
            if (offset < 0)
                return ToolError.InvalidArgument("offset", offset, hint: "offset counts matches to skip, so it must be 0 or more.");
            if (limit < 1)
                return ToolError.InvalidArgument("limit", limit, hint: "limit must be at least 1; page with offset instead.");

            var guids = searchFolders != null && searchFolders.Length > 0
                ? AssetDatabase.FindAssets(filter, searchFolders)
                : AssetDatabase.FindAssets(filter);

            var items = guids.Skip(offset).Take(limit).Select(guid =>
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var type = AssetDatabase.GetMainAssetTypeAtPath(path);
                return new
                {
                    path,
                    guid,
                    type = type?.Name ?? "Unknown"
                };
            }).ToArray();

            return new
            {
                totalCount = guids.Length,
                offset,
                returned = items.Length,
                truncated = offset + items.Length < guids.Length,
                items
            };
        }

        [McpTool("Get asset metadata: type, path, guid, labels, file size.")]
        public static object GetInfo(
            [McpDescription("Asset path, e.g. 'Assets/Textures/player.png'")] string path)
        {
            var guid = AssetDatabase.AssetPathToGUID(path);
            if (string.IsNullOrEmpty(guid))
                return ToolError.NotFound("Asset", path, suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));

            var mainAsset = AssetDatabase.LoadMainAssetAtPath(path);
            var labels = AssetDatabase.GetLabels(mainAsset);
            var dependencies = AssetDatabase.GetDependencies(path, false);
            var type = AssetDatabase.GetMainAssetTypeAtPath(path);

            long fileSize = 0;
            var fullPath = Path.GetFullPath(path);
            if (File.Exists(fullPath))
                fileSize = new FileInfo(fullPath).Length;

            return new
            {
                path,
                guid,
                type = type?.Name ?? "Unknown",
                fullType = type?.FullName,
                name = mainAsset != null ? mainAsset.name : Path.GetFileNameWithoutExtension(path),
                fileSize,
                labels,
                directDependencies = dependencies
            };
        }

        [McpTool("Create a new folder under Assets/.", RequiresApproval = true, Precheck = nameof(CreateFolderPrecheck),
            Effect = McpToolEffect.MutatesAdditively)]
        public static object CreateFolder(
            [McpDescription("Parent path, e.g. 'Assets' or 'Assets/Materials'")] string parentFolder,
            [McpDescription("New folder name")] string folderName)
        {
            var precheck = CreateFolderPrecheck(parentFolder, folderName);
            if (precheck != null) return precheck;

            var fullPath = $"{parentFolder}/{folderName}";
            // Create a missing parent too, as every tool that writes an asset does.
            var missingFolder = AssetFolders.EnsureParentFolder(fullPath);
            if (missingFolder != null) return missingFolder;
            var guid = AssetDatabase.CreateFolder(parentFolder, folderName);
            if (string.IsNullOrEmpty(guid))
                return ToolError.UnityRefused($"Failed to create folder: {fullPath}");
            return $"Created folder: {fullPath}";
        }

        private static McpToolResult CreateFolderPrecheck(string parentFolder, string folderName)
        {
            var fullPath = $"{parentFolder}/{folderName}";
            if (AssetDatabase.IsValidFolder(fullPath))
                return ToolError.Conflict($"Cannot create folder '{fullPath}' — a folder already exists at that path.",
                    hint: "Pick a different folderName, or call asset_delete on the existing folder first.");
            return null;
        }

        [McpTool("Delete an asset. A FOLDER path deletes the folder AND everything under it, so "
            + "'Assets' takes the whole project in one call. Removed from disk, not the undo stack: "
            + "Ctrl+Z does not bring it back.",
            RequiresApproval = true)]
        public static object Delete(
            [McpDescription("Asset path, e.g. 'Assets/Old/unused.mat'")] string path)
        {
            if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path) == null && !AssetDatabase.IsValidFolder(path))
                return ToolError.NotFound("Asset", path);
            if (!AssetDatabase.DeleteAsset(path))
                return ToolError.Conflict($"Failed to delete asset: {path}",
                    hint: "Asset exists but Unity refused to delete it. Likely cause: VCS lock, file open elsewhere, or read-only permissions.");

            return $"Deleted: {path}";
        }

        [McpTool("Rename an asset.", RequiresApproval = true)]
        public static object Rename(
            [McpDescription("Current asset path")] string path,
            [McpDescription("New name, no path or extension")] string newName)
        {
            var result = AssetDatabase.RenameAsset(path, newName);
            if (!string.IsNullOrEmpty(result))
                return ToolError.UnityRefused($"Failed to rename: {result}");

            return $"Renamed to: {newName}";
        }

        [McpTool("Move an asset to a new path.", RequiresApproval = true)]
        public static object Move(
            [McpDescription("Current asset path")] string sourcePath,
            [McpDescription("Destination path including filename")] string destinationPath)
        {
            var missingFolder = AssetFolders.EnsureParentFolder(destinationPath);
            if (missingFolder != null) return missingFolder;
            var result = AssetDatabase.MoveAsset(sourcePath, destinationPath);
            if (!string.IsNullOrEmpty(result))
                return ToolError.UnityRefused($"Failed to move: {result}");

            return $"Moved {sourcePath} to {destinationPath}";
        }

        [McpTool("Copy an asset to a new path. Refuses when something already exists at the destination, like asset_move and asset_rename.",
            RequiresApproval = true, Precheck = nameof(CopyPrecheck), Effect = McpToolEffect.MutatesAdditively)]
        public static object Copy(
            [McpDescription("Source asset path")] string sourcePath,
            [McpDescription("Destination path including filename")] string destinationPath)
        {
            var precheck = CopyPrecheck(sourcePath, destinationPath);
            if (precheck != null) return precheck;
            var missingFolder = AssetFolders.EnsureParentFolder(destinationPath);
            if (missingFolder != null) return missingFolder;

            if (!AssetDatabase.CopyAsset(sourcePath, destinationPath))
                return ToolError.UnityRefused($"Failed to copy {sourcePath} to {destinationPath}");

            return $"Copied {sourcePath} to {destinationPath}";
        }

        // CopyAsset silently replaces whatever is at the destination with a new GUID, breaking every
        // reference to it. Check the disk too, because a file Unity has not imported is overwritten the same.
        private static McpToolResult CopyPrecheck(string sourcePath, string destinationPath)
        {
            if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(sourcePath) == null && !AssetDatabase.IsValidFolder(sourcePath))
                return ToolError.NotFound("Source asset", sourcePath);
            if (string.IsNullOrWhiteSpace(destinationPath))
                return ToolError.InvalidArgument("destinationPath", destinationPath, hint: "Pass the full destination path, including the filename.");

            var occupied = AssetDatabase.LoadMainAssetAtPath(destinationPath) != null
                || AssetDatabase.IsValidFolder(destinationPath)
                || File.Exists(destinationPath) || Directory.Exists(destinationPath);
            if (occupied)
                return ToolError.Conflict(
                    $"Cannot copy to '{destinationPath}': an asset already exists there. Copying over it would give it a new GUID and break every reference to it.",
                    hint: "Pick a destination that does not exist yet, or asset_delete the existing asset first if replacing it is really intended.");
            return null;
        }

        [McpTool("Reimport an asset to refresh it.", RequiresApproval = true)]
        public static object Import(
            [McpDescription("Asset path")] string path)
        {
            // A path that is no asset is refused rather than reported as reimported.
            if (string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets)))
                return ToolError.NotFound("Asset", path, suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));

            // Reimporting a .cs file writes nothing to disk, so mark it for the batch to wait on the recompile.
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            if (!string.IsNullOrEmpty(path) && path.EndsWith(".cs", System.StringComparison.OrdinalIgnoreCase))
                ToolBatch.MarkScriptsChanged();
            return $"Reimported: {path}";
        }

        [McpTool("Get the labels assigned to an asset.")]
        public static object GetLabels(
            [McpDescription("Asset path")] string path)
        {
            var asset = AssetDatabase.LoadMainAssetAtPath(path);
            if (asset == null)
                return ToolError.NotFound("Asset", path, suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));

            return AssetDatabase.GetLabels(asset);
        }

        [McpTool("Set labels on an asset. Replaces existing labels.", RequiresApproval = true)]
        public static object SetLabels(
            [McpDescription("Asset path")] string path,
            [McpDescription("Labels to set")] string[] labels)
        {
            var asset = AssetDatabase.LoadMainAssetAtPath(path);
            if (asset == null)
                return ToolError.NotFound("Asset", path, suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));

            AssetDatabase.SetLabels(asset, labels);
            return $"Set {labels.Length} label(s) on {path}";
        }

        [McpTool("List the assets and subfolders directly in a folder (non-recursive). Paginate via offset/limit; totalCount/truncated say whether more exist.")]
        public static object ListFolder(
            [McpDescription("Folder path, e.g. 'Assets/Textures'")] string folderPath,
            [McpDescription("Entries to skip (pagination)")] int offset = 0,
            [McpDescription("Max entries to return")] int limit = 500)
        {
            if (offset < 0)
                return ToolError.InvalidArgument("offset", offset, hint: "offset counts entries to skip, so it must be 0 or more.");
            if (limit < 1)
                return ToolError.InvalidArgument("limit", limit, hint: "limit must be at least 1; page with offset instead.");

            var folderError = ToolError.ValidateSearchFolder(ref folderPath);
            if (folderError != null) return folderError;

            // FindAssets is recursive, so pick out the direct children before paging.
            var prefix = folderPath.TrimEnd('/') + "/";
            var children = AssetDatabase.FindAssets("", new[] { folderPath })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(assetPath => assetPath.StartsWith(prefix, StringComparison.Ordinal)
                                    && assetPath.IndexOf('/', prefix.Length) < 0)
                .Distinct()
                .OrderBy(assetPath => assetPath, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var items = children.Skip(offset).Take(limit).Select(assetPath =>
            {
                var type = AssetDatabase.GetMainAssetTypeAtPath(assetPath);
                return new
                {
                    path = assetPath,
                    name = Path.GetFileName(assetPath),
                    type = type?.Name ?? "Unknown",
                    isFolder = AssetDatabase.IsValidFolder(assetPath)
                };
            }).ToArray();

            return new
            {
                totalCount = children.Length,
                offset,
                returned = items.Length,
                truncated = offset + items.Length < children.Length,
                items
            };
        }

        [McpTool("List the assets an asset depends on, sorted by path. Paged: totalCount/truncated say whether more exist; offset/limit walk them.")]
        public static object GetDependencies(
            [McpDescription("Asset path")] string path,
            [McpDescription("Include transitive dependencies")] bool recursive = true,
            [McpDescription("Dependencies to skip, for paging")] [McpRange(0, int.MaxValue)] int offset = 0,
            [McpDescription("Dependencies to return")] [McpRange(1, 1000)] int limit = 500)
        {
            // A path that is no asset is refused, since [] reads as depends on nothing.
            if (string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets)))
                return ToolError.NotFound("Asset", path, suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));
            var deps = AssetDatabase.GetDependencies(path, recursive).Where(d => d != path)
                .OrderBy(d => d, StringComparer.Ordinal).ToList();
            var page = ToolPaging.Page(deps, offset, limit);
            return new
            {
                path,
                totalCount = page.TotalCount,
                returned = page.Returned,
                offset = page.Offset,
                truncated = page.Truncated,
                dependencies = page.Items.Select(dep => new
                {
                    path = dep,
                    type = AssetDatabase.GetMainAssetTypeAtPath(dep)?.Name ?? "Unknown"
                }).ToArray(),
            };
        }

        [McpTool(McpToolNames.AssetRefresh, "Force a full AssetDatabase refresh. If scripts were verified via dotnet, triggers deferred Unity import + domain reload so new types become available.", RequiresApproval = true)]
        public static async Task<string> Refresh()
        {
            // A dotnet compile in a batch leaves .cs files on disk that Unity has not imported. Import them now.
            if (ToolBatch.IsUnityImportPending)
            {
                var batch = await ToolBatch.EnsureUnityImportedAsync();
                if (batch.RecompiledAtAll)
                    return $"AssetDatabase refreshed.\n\n{batch.FormattedBlock}";
                if (!string.IsNullOrEmpty(batch.Note))
                    return $"AssetDatabase refreshed.\n\n{batch.Note}";
                return "AssetDatabase refreshed";
            }

            // Mark scripts changed so the batch waits for any recompile and reports its diagnostics.
            AssetDatabase.Refresh();
            ToolBatch.MarkScriptsChanged();
            return "AssetDatabase refreshed";
        }

        [McpTool("Validate prefabs and materials for common issues: missing scripts (anywhere in a prefab), null material slots, materials whose shader is broken. At most 500 prefabs and 500 materials are checked; the result says how many were and how many were left out. Broken object references in fields: asset_find_missing_references.")]
        public static object Validate(
            [McpDescription("Asset or folder path. Default 'Assets'.")] string path = "Assets",
            [McpDescription("Include subfolders")] bool recursive = true)
        {
            // An asset path is valid here too, so only reject a path that is neither.
            if (!AssetDatabase.IsValidFolder(path) && AssetDatabase.LoadMainAssetAtPath(path) == null)
            {
                var pathError = ToolError.ValidateSearchFolder(ref path);
                if (pathError != null) return pathError;
            }

            var issues = new List<object>();

            // Filter to direct children before the cap, or a big folder could leave nothing to check.
            const int MaxPerKind = 500;
            string[] Candidates(string filter)
            {
                var prefix = path.TrimEnd('/') + "/";
                return AssetDatabase.FindAssets(filter, new[] { path })
                    .Select(AssetDatabase.GUIDToAssetPath)
                    .Where(p => recursive || !p.StartsWith(prefix, StringComparison.Ordinal) || p.IndexOf('/', prefix.Length) < 0)
                    .Distinct().ToArray();
            }

            var prefabPaths = Candidates("t:Prefab");
            foreach (var assetPath in prefabPaths.Take(MaxPerKind))
            {
                var prefab = AssetDatabase.LoadMainAssetAtPath(assetPath) as GameObject;
                if (prefab == null) continue;

                // Unity counts missing scripts per GameObject, so count every child.
                int missingScripts = prefab.GetComponentsInChildren<Transform>(true)
                    .Sum(t => GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject));
                if (missingScripts > 0)
                {
                    issues.Add(new
                    {
                        path = assetPath,
                        type = "MissingScript",
                        severity = "error",
                        message = $"{missingScripts} missing script reference(s)"
                    });
                }

                var renderers = prefab.GetComponentsInChildren<Renderer>(true);
                foreach (var renderer in renderers)
                {
                    if (renderer.sharedMaterials == null) continue;
                    for (int i = 0; i < renderer.sharedMaterials.Length; i++)
                    {
                        if (renderer.sharedMaterials[i] == null)
                        {
                            issues.Add(new
                            {
                                path = assetPath,
                                type = "MissingMaterial",
                                severity = "warning",
                                message = $"Null material on '{renderer.name}' slot {i}"
                            });
                            break;
                        }
                    }
                }
            }

            var materialPaths = Candidates("t:Material");
            foreach (var assetPath in materialPaths.Take(MaxPerKind))
            {
                var mat = AssetDatabase.LoadAssetAtPath<Material>(assetPath);
                if (mat != null && mat.shader != null && mat.shader.name == "Hidden/InternalErrorShader")
                {
                    issues.Add(new
                    {
                        path = assetPath,
                        type = "BrokenShader",
                        severity = "error",
                        message = "Material uses error shader (original shader missing or broken)"
                    });
                }
            }

            // Missing dependencies go unchecked, since GetDependencies leaves a deleted asset out.

            return new
            {
                issueCount = issues.Count,
                prefabsChecked = Math.Min(prefabPaths.Length, MaxPerKind),
                prefabsNotChecked = Math.Max(0, prefabPaths.Length - MaxPerKind),
                materialsChecked = Math.Min(materialPaths.Length, MaxPerKind),
                materialsNotChecked = Math.Max(0, materialPaths.Length - MaxPerKind),
                issues
            };
        }

        [McpTool("Find prefabs (under searchFolder) and OPEN scenes holding a missing script — a component whose script is gone. Broken object references in fields are not checked.")]
        public static object FindMissingReferences(
            [McpDescription("Folder to search. Default 'Assets'.")] string searchFolder = "Assets",
            [McpDescription("Also check loaded scenes")] bool includeOpenScenes = true)
        {
            var results = new List<object>();

            var folderError = ToolError.ValidateSearchFolder(ref searchFolder);
            if (folderError != null) return folderError;

            var prefabGuids = AssetDatabase.FindAssets("t:Prefab", new[] { searchFolder });
            foreach (var guid in prefabGuids.Take(1000))
            {
                var assetPath = AssetDatabase.GUIDToAssetPath(guid);
                var prefab = AssetDatabase.LoadMainAssetAtPath(assetPath) as GameObject;
                if (prefab == null) continue;

                CheckGameObjectForMissingScripts(prefab, assetPath, results);
            }

            if (includeOpenScenes)
            {
                for (int s = 0; s < SceneManager.sceneCount; s++)
                {
                    var scene = SceneManager.GetSceneAt(s);
                    if (!scene.isLoaded) continue;

                    foreach (var root in scene.GetRootGameObjects())
                        CheckGameObjectForMissingScripts(root, scene.path, results);
                }
            }

            return new
            {
                count = results.Count,
                results
            };
        }

        private static void CheckGameObjectForMissingScripts(GameObject go, string assetPath, List<object> results)
        {
            // Build the path only when reporting, because building it for every object walked is quadratic.
            string goPath = null;

            var components = go.GetComponents<Component>();
            for (int i = 0; i < components.Length; i++)
            {
                if (components[i] == null)
                {
                    goPath ??= Maxymum.Mcp.Editor.Unity.GameObjectPath.ToPath(go.transform, null);
                    results.Add(new
                    {
                        assetPath = assetPath,
                        gameObjectPath = goPath,
                        componentIndex = i,
                        issue = "Missing script reference"
                    });
                }
            }

            for (int c = 0; c < go.transform.childCount; c++)
                CheckGameObjectForMissingScripts(go.transform.GetChild(c).gameObject, assetPath, results);
        }
    }
}
