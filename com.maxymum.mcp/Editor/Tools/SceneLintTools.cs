// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Lint open scenes for common defects. It reports and never blocks, since a false positive must not stop work.</summary>
    [McpToolGroup("Scene")]
    internal static class SceneLintTools
    {
        [McpTool("Lint all loaded scenes for common defects: dangling object references ('Missing (…)' fields), missing scripts, duplicate sibling names (break path lookups), AudioListener count != 1, Rigidbody without collider. Advisory only. Also lists the largest textures used by scene renderers. Large scenes can take seconds.")]
        public static object Lint(
            [McpDescription("Max issues returned")] [McpRange(1, 1000)] int maxIssues = 200,
            [McpDescription("How many largest textures to report")] [McpRange(0, 50)] int topTextures = 10)
        {
            var issues = new List<object>();
            var truncated = false;

            bool AddIssue(string severity, string kind, string path, string message, string hint)
            {
                if (issues.Count >= maxIssues)
                {
                    truncated = true;
                    return false;
                }
                issues.Add(new { severity, kind, path, message, hint });
                return true;
            }

            var audioListeners = new List<string>();
            // Share one path cache, because pathing each object from scratch rereads every ancestor's siblings.
            var paths = new Maxymum.Mcp.Editor.Unity.GameObjectPath.Cache();

            for (var i = 0; i < SceneManager.sceneCount && !truncated; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;

                foreach (var root in scene.GetRootGameObjects())
                {
                    if (truncated) break;
                    LintGameObjectRecursive(root, AddIssue, audioListeners, paths, ref truncated);
                }

                LintSiblingNames(scene.GetRootGameObjects().Select(go => go.transform), parentPath: scene.name + " (scene roots)", AddIssue);
            }

            // Count AudioListeners once after the walk.
            if (!truncated)
            {
                if (audioListeners.Count == 0)
                {
                    AddIssue("warning", "AudioListenerCount", null,
                        "No enabled AudioListener in any loaded scene — no audio will be heard.",
                        "Cameras usually carry the AudioListener; add one to the main camera.");
                }
                else if (audioListeners.Count > 1)
                {
                    AddIssue("warning", "AudioListenerCount", audioListeners[0],
                        $"{audioListeners.Count} enabled AudioListeners (Unity supports exactly one): {string.Join(", ", audioListeners.Take(4))}{(audioListeners.Count > 4 ? ", …" : "")}",
                        "Disable or remove all but one.");
                }
            }

            return new
            {
                issueCount = issues.Count,
                truncated,
                issues,
                topTexturesByMemory = topTextures > 0 ? CollectTopTextures(topTextures) : null
            };
        }

        delegate bool AddIssueFunc(string severity, string kind, string path, string message, string hint);

        static void LintGameObjectRecursive(GameObject go, AddIssueFunc addIssue,
            List<string> audioListeners, Maxymum.Mcp.Editor.Unity.GameObjectPath.Cache paths, ref bool truncated)
        {
            if (truncated) return;
            var path = paths.ToPath(go);

            var components = go.GetComponents<Component>();
            foreach (var component in components)
            {
                if (component == null)
                {
                    if (!addIssue("warning", "MissingScript", path,
                            "Component references a script that no longer exists.",
                            "Remove the component or restore the script (asset_find_missing_references covers assets)."))
                    { truncated = true; return; }
                    continue;
                }

                if (component is AudioListener listener && listener.enabled && go.activeInHierarchy)
                    audioListeners.Add(path);

                if (!LintDanglingReferences(component, path, addIssue))
                { truncated = true; return; }
            }

            // A Rigidbody with no collider on itself or its children falls through everything.
            if (go.TryGetComponent<Rigidbody>(out _) && go.GetComponentInChildren<Collider>(true) == null)
            {
                if (!addIssue("warning", "RigidbodyWithoutCollider", path,
                        "Rigidbody has no Collider on itself or any child — it will fall through everything.",
                        "Add a collider (physics3d_add_collider) or remove the Rigidbody."))
                { truncated = true; return; }
            }
            if (go.TryGetComponent<Rigidbody2D>(out _) && go.GetComponentInChildren<Collider2D>(true) == null)
            {
                if (!addIssue("warning", "RigidbodyWithoutCollider", path,
                        "Rigidbody2D has no Collider2D on itself or any child.",
                        "Add a 2D collider (physics2d_add_collider) or remove the Rigidbody2D."))
                { truncated = true; return; }
            }

            LintSiblingNames(EnumerateChildren(go.transform), path, addIssue);

            foreach (Transform child in go.transform)
            {
                if (truncated) return;
                LintGameObjectRecursive(child.gameObject, addIssue, audioListeners, paths, ref truncated);
            }
        }

        static IEnumerable<Transform> EnumerateChildren(Transform parent)
        {
            foreach (Transform child in parent) yield return child;
        }

        /// <summary>Report object references that are null although their serialized id is set.</summary>
        static bool LintDanglingReferences(Component component, string path, AddIssueFunc addIssue)
        {
            using var serialized = new SerializedObject(component);
            var property = serialized.GetIterator();
            while (property.NextVisible(true))
            {
                if (property.propertyType != SerializedPropertyType.ObjectReference) continue;
                if (property.objectReferenceValue != null) continue;
#if UNITY_6000_5_OR_NEWER
                if (property.objectReferenceEntityIdValue == EntityId.None) continue; // legitimately unassigned
#else
                if (property.objectReferenceInstanceIDValue == 0) continue; // legitimately unassigned
#endif

                if (!addIssue("warning", "DanglingReference", path,
                        $"{component.GetType().Name}.{property.propertyPath} → Missing (destroyed or deleted reference).",
                        "Will NullReference at runtime — reassign or clear the field (component_set_property with null)."))
                    return false;
            }
            return true;
        }

        static void LintSiblingNames(IEnumerable<Transform> siblings, string parentPath, AddIssueFunc addIssue)
        {
            var counts = new Dictionary<string, int>();
            foreach (var sibling in siblings)
            {
                counts.TryGetValue(sibling.name, out var n);
                counts[sibling.name] = n + 1;
            }
            foreach (var pair in counts)
            {
                if (pair.Value < 2) continue;
                if (!addIssue("warning", "DuplicateSiblingName", parentPath + "/" + pair.Key,
                        $"{pair.Value} siblings named '{pair.Key}' under '{parentPath}'.",
                        "Path-addressed tools (gameobject paths) resolve first-match — rename to unique names (gameobject_rename)."))
                    return;
            }
        }

        /// <summary>List the largest textures scene renderers reference, by editor memory and not build size. They never count as issues.</summary>
        static List<object> CollectTopTextures(int topTextures)
        {
            var usage = new Dictionary<Texture, int>();
            foreach (var renderer in ObjectFindCompat.All<Renderer>(FindObjectsInactive.Include))
            {
                foreach (var material in renderer.sharedMaterials)
                {
                    if (material == null) continue;
                    foreach (var propertyId in material.GetTexturePropertyNameIDs())
                    {
                        var texture = material.GetTexture(propertyId);
                        if (texture == null) continue;
                        usage.TryGetValue(texture, out var n);
                        usage[texture] = n + 1;
                    }
                }
            }

            return usage
                .OrderByDescending(pair => UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(pair.Key))
                .Take(topTextures)
                .Select(pair =>
                {
                    var assetPath = AssetDatabase.GetAssetPath(pair.Key);
                    return (object)new
                    {
                        name = pair.Key.name,
                        assetPath = string.IsNullOrEmpty(assetPath) ? null : assetPath,
                        width = pair.Key.width,
                        height = pair.Key.height,
                        sizeBytes = UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(pair.Key),
                        usedByMaterialSlots = pair.Value
                    };
                })
                .ToList();
        }
    }
}
