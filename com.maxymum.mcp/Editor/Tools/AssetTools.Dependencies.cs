// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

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
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Walking asset dependencies and reverse dependencies, including into scene objects.</summary>
    internal static partial class AssetTools
    {
        // Dependency tools

        const int MaxListed = 500;

        [McpTool("Reverse dependency lookup: every asset under searchFolder that references the given asset directly, plus the Project Settings files that do (referencedByProjectSettings). Read from an index checked against Unity's dependency hashes on each call, so it is current; the first call after a recompile or a new asset reads the folder's assets again.")]
        public static object GetReverseDependencies(
            [McpDescription("Asset to find dependents of")] string path,
            [McpDescription("Folder to search. Default 'Assets'.")] string searchFolder = "Assets")
        {
            path = path?.Replace('\\', '/');
            if (!File.Exists(path) && !Directory.Exists(path))
                return ToolError.NotFound("Asset", path, suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));

            var folderError = ToolError.ValidateSearchFolder(ref searchFolder);
            if (folderError != null) return folderError;

            var all = AssetDependencyIndex.ReferrersOf(new[] { path }, new[] { searchFolder });
            var dependents = all.Take(MaxListed)
                .Select(candidatePath => new
                {
                    path = candidatePath,
                    type = AssetDatabase.GetMainAssetTypeAtPath(candidatePath)?.Name ?? "Unknown"
                })
                .ToList();

            return new
            {
                asset = path,
                dependentCount = all.Count,
                truncated = dependents.Count < all.Count,
                dependents,
                // Project Settings sit outside any searchFolder and are often the only referrer of the render pipeline asset.
                referencedByProjectSettings = ProjectSettingsReferences.ReferrersOf(new[] { path }),
            };
        }

        [McpTool("Get the full recursive dependency tree of an asset.")]
        public static object GetDependencyTree(
            [McpDescription("Asset path")] string path,
            [McpDescription("Max traversal depth. Default 3.")] int maxDepth = 3)
        {
            if (!File.Exists(path) && !Directory.Exists(path))
                return ToolError.NotFound("Asset", path, suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));

            return BuildDepTree(path, 0, maxDepth, new HashSet<string>(), new HashSet<string>());
        }

        private const int MaxDependenciesPerNode = 100;

        // "circular" is a real loop, where the asset is its own ancestor on this branch. One reached
        // again through another branch (two materials sharing a texture) is "listedAbove".
        private static object BuildDepTree(string path, int depth, int maxDepth, HashSet<string> expanded, HashSet<string> ancestors)
        {
            var type = AssetDatabase.GetMainAssetTypeAtPath(path);
            var typeName = type?.Name ?? "Unknown";

            if (ancestors.Contains(path))
                return new { path, type = typeName, circular = true };
            if (expanded.Contains(path))
                return new { path, type = typeName, listedAbove = true };
            if (depth >= maxDepth)
                return new { path, type = typeName };

            expanded.Add(path);
            var deps = AssetDatabase.GetDependencies(path, false)
                .Where(d => d != path).ToArray();

            if (deps.Length == 0)
                return new { path, type = typeName };

            ancestors.Add(path);
            var dependencies = deps.Take(MaxDependenciesPerNode)
                .Select(dep => BuildDepTree(dep, depth + 1, maxDepth, expanded, ancestors))
                .ToList();
            ancestors.Remove(path);
            if (deps.Length > MaxDependenciesPerNode)
                return new { path, type = typeName, dependencies, dependenciesNotListed = deps.Length - MaxDependenciesPerNode };
            return new { path, type = typeName, dependencies };
        }

        [McpTool("Find assets under searchFolder that no asset in the project references directly and that are not a scene in the build — cleanup candidates. Every asset in Assets/ and in embedded or local packages counts as a referrer, whatever searchFolder and extensions select. Never listed, and counted in notListed: what the compiler or build reads by path (scripts, plugins, shader includes, assembly definitions, link.xml), what is loaded by name (Resources folders, StreamingAssets, Gizmos, Editor Default Resources), what Project Settings reference (the render pipeline, for one), and Addressables entries (an addressable folder's contents too). Not seen as used: assets code finds by path or name (Shader.Find, for one).")]
        public static object FindUnused(
            [McpDescription("Folder whose assets are checked. Default 'Assets'.")] string searchFolder = "Assets",
            [McpDescription("Comma-separated extension filter for the assets checked, e.g. '.mat,.png,.prefab'. Default: all.")] string extensions = null)
        {
            var extFilter = extensions != null
                ? new HashSet<string>(extensions.Split(',').Select(e => e.Trim().ToLower()))
                : null;
            var folderError = ToolError.ValidateSearchFolder(ref searchFolder);
            if (folderError != null) return folderError;

            var candidates = new List<string>();
            foreach (var guid in AssetDatabase.FindAssets("", new[] { searchFolder }))
            {
                var assetPath = AssetDatabase.GUIDToAssetPath(guid);
                if (AssetDatabase.IsValidFolder(assetPath)) continue;
                if (extFilter != null && !extFilter.Contains(Path.GetExtension(assetPath).ToLower())) continue;
                candidates.Add(assetPath);
            }

            // Referrers come from the whole project, since a material outside the folder can use a texture in it.
            var referenced = AssetDependencyIndex.ReferencedFrom(AssetDependencyIndex.ProjectRootsFor(searchFolder));
            foreach (var scene in EditorBuildSettings.scenes)
                if (scene.enabled) referenced.Add(scene.path);
            var inSettings = new HashSet<string>(ProjectSettingsReferences.Edges().Select(e => e.asset));
            var addressable = AddressableAssetPaths?.Invoke();

            // Never list what the compiler or build reads by path, what loads by name, or what only Project Settings use.
            int compiledOrIncluded = 0, loadedByName = 0, referencedFromProjectSettings = 0, addressableCount = 0;
            var all = new List<string>();
            foreach (var assetPath in candidates)
            {
                if (referenced.Contains(assetPath)) continue;
                if (CompiledOrIncluded(assetPath)) compiledOrIncluded++;
                else if (LoadedByName(assetPath)) loadedByName++;
                else if (inSettings.Contains(assetPath)) referencedFromProjectSettings++;
                else if (addressable != null && addressable.Contains(assetPath)) addressableCount++;
                else all.Add(assetPath);
            }
            var unused = all
                .Take(MaxListed)
                .Select(assetPath => new
                {
                    path = assetPath,
                    type = AssetDatabase.GetMainAssetTypeAtPath(assetPath)?.Name ?? "Unknown",
                    size = new FileInfo(assetPath).Length,
                })
                .ToList();

            return new
            {
                searchFolder,
                totalScanned = candidates.Count,
                unusedCount = all.Count,
                truncated = unused.Count < all.Count,
                unused,
                notListed = new { compiledOrIncluded, loadedByName, referencedFromProjectSettings, addressable = addressableCount },
                note = addressable == null ? AddressablesNote(EditorBuildSettings.GetConfigObjectNames()) : null,
            };
        }

        /// <summary>
        /// Check whether Unity finds the asset by name or path, such as in a Resources folder.
        /// Case is ignored, because calling a used asset unused is the costly mistake.
        /// </summary>
        internal static bool LoadedByName(string assetPath)
        {
            var segments = (assetPath ?? "").Split('/');
            for (var i = 1; i < segments.Length - 1; i++)
                if (segments[i].Equals("Resources", System.StringComparison.OrdinalIgnoreCase)) return true;
            if (segments.Length < 3 || !segments[0].Equals("Assets", System.StringComparison.OrdinalIgnoreCase)) return false;
            var top = segments[1];
            return top.Equals("StreamingAssets", System.StringComparison.OrdinalIgnoreCase)
                || top.Equals("Gizmos", System.StringComparison.OrdinalIgnoreCase)
                || top.Equals("Editor Default Resources", System.StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Check whether the compiler or build reads the file by path. A shader's #include is not among its dependencies.</summary>
        static bool CompiledOrIncluded(string assetPath)
        {
            var importer = AssetImporter.GetAtPath(assetPath);
            if (importer is MonoImporter || importer is PluginImporter) return true;
            switch (AssetDatabase.GetMainAssetTypeAtPath(assetPath)?.Name)
            {
                case "MonoScript":
                case "ShaderInclude":
                case "AssemblyDefinitionAsset":
                case "AssemblyDefinitionReferenceAsset":
                    return true;
            }
            var name = Path.GetFileName(assetPath);
            return name.Equals("link.xml", System.StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".rsp", System.StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Hook for the addressable asset paths, set by the Addressables tools assembly when the package is installed.</summary>
        [NoAutoStaticsCleanup]
        internal static System.Func<ICollection<string>> AddressableAssetPaths;

        /// <summary>Warn that addressable entries went uncounted in a project that uses Addressables.</summary>
        internal static string AddressablesNote(IEnumerable<string> configObjectNames) =>
            configObjectNames != null && configObjectNames.Contains("com.unity.addressableassets")
                ? "This project uses Addressables. An addressable asset is loaded by its address, which is not counted as a use here: check its Addressables group before deleting it."
                : null;

        [McpTool("Find GameObjects in the loaded scenes that reference a given asset through a serialized field, and for a prefab its instances. At most 500 are listed (truncated says so).")]
        public static object GetReferencesInScene(
            [McpDescription("Asset to find references to")] string path)
        {
            var asset = AssetDatabase.LoadMainAssetAtPath(path);
            if (asset == null)
                return ToolError.NotFound("Asset", path, suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));

            // Search every loaded scene. Prefab instances count, since no serialized field points at their prefab.
            var results = new List<object>();
            for (int s = 0; s < SceneManager.sceneCount; s++)
            {
                var scene = SceneManager.GetSceneAt(s);
                if (!scene.isLoaded) continue;
                foreach (var root in scene.GetRootGameObjects())
                    FindReferencesInGameObject(root, path, results);
            }

            return new
            {
                asset = path,
                assetType = asset.GetType().Name,
                referenceCount = results.Count,
                truncated = results.Count >= MaxSceneReferences,
                references = results,
            };
        }

        private const int MaxSceneReferences = 500;

        private static void FindReferencesInGameObject(GameObject go, string targetPath, List<object> results)
        {
            if (results.Count >= MaxSceneReferences) return;

            if (PrefabUtility.IsOutermostPrefabInstanceRoot(go)
                && PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(go) == targetPath)
            {
                results.Add(new
                {
                    gameObject = ToolHelpers.GameObjectToPath(go),
                    component = (string)null,
                    property = (string)null,
                    prefabInstance = true,
                });
            }

            var components = go.GetComponents<Component>();
            foreach (var comp in components)
            {
                if (comp == null) continue;
                var so = new SerializedObject(comp);
                var prop = so.GetIterator();
                while (prop.NextVisible(true))
                {
                    if (prop.propertyType != SerializedPropertyType.ObjectReference) continue;
                    if (prop.objectReferenceValue == null) continue;

                    var refPath = AssetDatabase.GetAssetPath(prop.objectReferenceValue);
                    if (refPath != targetPath) continue;

                    results.Add(new
                    {
                        gameObject = ToolHelpers.GameObjectToPath(go),
                        component = comp.GetType().Name,
                        property = prop.propertyPath,
                    });
                }
                so.Dispose();
            }

            for (int i = 0; i < go.transform.childCount; i++)
                FindReferencesInGameObject(go.transform.GetChild(i).gameObject, targetPath, results);
        }
    }
}
