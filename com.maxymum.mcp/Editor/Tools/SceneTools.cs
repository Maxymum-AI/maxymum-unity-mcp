// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Maxymum.Mcp.Tools
{
    [McpToolGroup("Scene")]
    internal static class SceneTools
    {
        [McpTool("Get active scene info (name, path, isDirty, rootCount, buildIndex).")]
        public static object GetActive()
        {
            var scene = SceneManager.GetActiveScene();
            return new
            {
                name = scene.name,
                path = scene.path,
                buildIndex = scene.buildIndex,
                isDirty = scene.isDirty,
                isLoaded = scene.isLoaded,
                rootCount = scene.rootCount
            };
        }

        [McpTool("List all currently loaded scenes + their status.")]
        public static object ListAll()
        {
            return Enumerable.Range(0, SceneManager.sceneCount)
                .Select(i => SceneManager.GetSceneAt(i))
                .Select(scene => new
                {
                    name = scene.name,
                    path = scene.path,
                    buildIndex = scene.buildIndex,
                    isDirty = scene.isDirty,
                    isLoaded = scene.isLoaded,
                    rootCount = scene.rootCount
                })
                .ToArray();
        }

        [McpTool("List all scenes configured in Build Settings.")]
        public static object ListBuild()
        {
            return EditorBuildSettings.scenes
                .Select((s, i) => new
                {
                    index = i,
                    path = s.path,
                    enabled = s.enabled,
                    guid = s.guid.ToString()
                })
                .ToArray();
        }

        [McpTool("Create a new scene (default camera and light) beside the open ones and make it the active scene, unsaved: scene_save with a path keeps it. Refused while an untitled scene is open.", RequiresApproval = true,
            Effect = McpToolEffect.MutatesAdditively)]
        public static object Create(
            [McpDescription("Name for new scene")] string name)
        {
            var wrongMode = ToolError.RequireEditMode(EditorApplication.isPlaying, "Creating a scene");
            if (wrongMode != null) return wrongMode;

            // Unity throws on an additive new scene beside an untitled one, so refuse that first.
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var open = SceneManager.GetSceneAt(i);
                if (open.isLoaded && string.IsNullOrEmpty(open.path))
                    return ToolError.Conflict("Unity cannot add a new scene while an untitled (never saved) scene is open.",
                        hint: "save that scene first (scene_save with a path), or open a saved scene (scene_open). Nothing was created.");
            }

            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Additive);
            if (!string.IsNullOrEmpty(name))
                scene.name = name;
            // Active, so the objects created next land in it rather than in the old scene.
            SceneManager.SetActiveScene(scene);
            return new
            {
                scene = scene.name,
                active = true,
                saved = false,
                note = "The scene is open beside the others, active and not yet saved: scene_save with a path keeps it (the file name becomes its name)."
            };
        }

        [McpTool("Open a scene by asset path. Single mode replaces the open scene WITHOUT prompting "
            + "to save it — unsaved edits there are lost and cannot be undone. Call scene_save first, "
            + "or pass mode='Additive'.",
            RequiresApproval = true)]
        public static object Open(
            [McpDescription("Scene asset path, e.g. 'Assets/Scenes/Main.unity'")] string path,
            [McpDescription("'Single' replaces current, 'Additive' adds")] string mode = "Single")
        {
            var wrongMode = ToolError.RequireEditMode(EditorApplication.isPlaying, "Opening a scene");
            if (wrongMode != null) return wrongMode;

            // An unknown mode is refused, so a typo like "Addtive" cannot replace the open scenes.
            OpenSceneMode openMode;
            if (string.Equals(mode, "Additive", StringComparison.OrdinalIgnoreCase)) openMode = OpenSceneMode.Additive;
            else if (string.IsNullOrEmpty(mode) || string.Equals(mode, "Single", StringComparison.OrdinalIgnoreCase)) openMode = OpenSceneMode.Single;
            else return ToolError.InvalidArgument("mode", mode, allowed: new[] { "Single", "Additive" }, hint: "nothing was opened.");

            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(path) == null)
                return ToolError.NotFound("Scene asset", path, hint: "asset_find with filter 't:Scene' lists the project's scenes; nothing was opened.");
            var scene = EditorSceneManager.OpenScene(path, openMode);
            return $"Opened scene: '{scene.name}' ({path})";
        }

        [McpTool("Save a loaded scene (the active scene unless 'sceneName' names another). No path = save over existing asset (fails for never-saved scenes — provide 'path' then). Edit mode only: in play mode it is refused at once, since play-mode scene changes are reverted when play mode ends.",
                 RequiresApproval = true, Precheck = nameof(SavePrecheck))]
        public static object Save(
            [McpDescription("Asset path under 'Assets/' ending in '.unity'. Empty = re-save over existing asset.")] string path = null,
            [McpDescription("Loaded scene name or asset path to save. Omit for the active scene.")] string sceneName = null)
        {
            // Repeats the server's precheck for a caller that runs the tool without it.
            var wrongMode = SavePrecheck(path, sceneName);
            if (wrongMode != null) return wrongMode;

            Scene scene;
            if (string.IsNullOrEmpty(sceneName))
            {
                scene = SceneManager.GetActiveScene();
            }
            else
            {
                var found = FindLoadedScene(sceneName);
                if (found == null)
                    return LoadedSceneNotFound(sceneName);
                scene = found.Value;
            }

            var usedPath = string.IsNullOrEmpty(path) ? scene.path : path;
            var ok = string.IsNullOrEmpty(path)
                ? EditorSceneManager.SaveScene(scene)
                : EditorSceneManager.SaveScene(scene, path);

            if (ok)
                return $"Saved scene '{scene.name}' at '{usedPath}'";

            var hint = string.IsNullOrEmpty(path)
                ? "Scene has no asset path yet — provide one via the 'path' parameter."
                : "Path must be under 'Assets/' and end with '.unity'.";
            return ToolError.Conflict($"Failed to save scene '{scene.name}' to '{usedPath}'", hint: hint);
        }

        /// <summary>
        /// Play mode is refused as a precheck, which the server runs before the approval prompt,
        /// so nobody is asked to approve a save that cannot happen.
        /// </summary>
        private static McpToolResult SavePrecheck(string path = null, string sceneName = null) =>
            SaveRefusedInPlayMode(EditorApplication.isPlaying);

        /// <summary>Build the refusal for a save in play mode.</summary>
        /// <remarks>It also says what survives play mode, so the model does not refuse useful work.</remarks>
        internal static McpToolResult SaveRefusedInPlayMode(bool isPlaying) =>
            ToolError.RequireEditMode(isPlaying, "Saving a scene",
                message: "The editor is in play mode, and a scene cannot be saved in play mode.",
                hint: "Nothing was saved. Every change made to the scene during play mode is reverted "
                    + "when play mode ends. Call editor_stop, make the scene changes again in edit mode, "
                    + "then save. Asset and script files written during play mode are kept.");

        [McpTool("Get the GameObject tree of a loaded scene (the active one by default), or of one GameObject's children. The top-level nodes are paged: totalCount/truncated say whether more exist; offset/limit walk them; a deep subtree is read by passing its path as rootPath.")]
        public static object GetHierarchy(
            [McpDescription("Levels below each top-level node")] [McpRange(0, 100)] int maxDepth = 10,
            [McpDescription("Hierarchy path of a GameObject whose children are the top level; omit for the scene's roots")] string rootPath = null,
            [McpDescription("Loaded scene name or path; omit for the active scene")] string sceneName = null,
            [McpDescription("Top-level nodes to skip, for paging")] [McpRange(0, int.MaxValue)] int offset = 0,
            [McpDescription("Top-level nodes to return")] [McpRange(1, 1000)] int limit = 200)
        {
            Scene scene;
            if (string.IsNullOrEmpty(sceneName)) scene = SceneManager.GetActiveScene();
            else
            {
                var found = FindLoadedScene(sceneName);
                if (found == null) return LoadedSceneNotFound(sceneName);
                scene = found.Value;
            }

            List<GameObject> top;
            if (string.IsNullOrEmpty(rootPath)) top = scene.GetRootGameObjects().ToList();
            else
            {
                var parent = ToolHelpers.FindGameObjectByPath(rootPath);
                if (parent == null) return ToolError.NotFound("GameObject", rootPath);
                top = new List<GameObject>();
                foreach (Transform child in parent.transform) top.Add(child.gameObject);
            }

            var page = ToolPaging.Page(top, offset, limit);
            var arr = new JArray();
            // Share one path cache for the whole tree.
            var paths = new Maxymum.Mcp.Editor.Unity.GameObjectPath.Cache();

            foreach (var root in page.Items)
            {
                var rootObj = new JObject
                {
                    ["name"] = root.name,
                    ["path"] = paths.ToPath(root),
                    ["activeSelf"] = root.activeSelf,
                    ["childCount"] = root.transform.childCount
                };

                if (root.transform.childCount > 0 && maxDepth > 0)
                {
                    var children = new JArray();
                    ToolHelpers.BuildHierarchy(root.transform, children, 1, maxDepth, paths);
                    rootObj["children"] = children;
                }

                arr.Add(rootObj);
            }

            return new JObject
            {
                ["scene"] = scene.name,
                ["rootPath"] = rootPath,
                ["totalCount"] = page.TotalCount,
                ["returned"] = page.Returned,
                ["offset"] = page.Offset,
                ["truncated"] = page.Truncated,
                ["nodes"] = arr,
            };
        }

        [McpTool("Set a loaded scene as active by name.", RequiresApproval = true)]
        public static object SetActive(
            [McpDescription("Loaded scene name")] string name)
        {
            var scene = SceneManager.GetSceneByName(name);
            if (!scene.IsValid() || !scene.isLoaded)
                return ToolError.NotFound("Loaded scene", name, suggestion: ToolName.Of(typeof(SceneTools), nameof(SceneTools.ListAll)));

            SceneManager.SetActiveScene(scene);
            return $"Set active scene: {name}";
        }

        [McpTool("Move a root GameObject to another loaded scene.", RequiresApproval = true, Undoable = true)]
        public static object MoveGameObject(
            [McpDescription("Root GameObject to move")] GameObject gameObject,
            [McpDescription("Target scene name or asset path. Must be loaded.")] string sceneName)
        {
            if (gameObject.transform.parent != null)
                return ToolError.Conflict($"'{gameObject.name}' is not a root GameObject — only root objects can move between scenes.",
                    hint: "reparent it to the scene root first (gameobject_reparent without newParent).");

            var found = FindLoadedScene(sceneName);
            if (found == null)
                return LoadedSceneNotFound(sceneName);
            var scene = found.Value;

            Undo.MoveGameObjectToScene(gameObject, scene, $"Move '{gameObject.name}' to scene '{scene.name}'");
            return new
            {
                moved = gameObject.name,
                scene = scene.name,
                scenePath = string.IsNullOrEmpty(scene.path) ? null : scene.path
            };
        }

        private static Scene? FindLoadedScene(string nameOrPath)
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (scene.isLoaded && (scene.name == nameOrPath || scene.path == nameOrPath))
                    return scene;
            }
            return null;
        }

        private static McpToolResult LoadedSceneNotFound(string sceneName)
        {
            var loaded = string.Join(", ", Enumerable.Range(0, SceneManager.sceneCount)
                .Select(i => SceneManager.GetSceneAt(i))
                .Where(s => s.isLoaded)
                .Select(s => $"'{s.name}'"));
            return ToolError.NotFound("Loaded scene", sceneName,
                hint: $"Loaded scenes: {loaded}. Use scene_open to load another scene first.");
        }

        [McpTool("Unload (close) a loaded scene by name. A scene with unsaved changes is refused unless discardChanges is true.", RequiresApproval = true)]
        public static object Unload(
            [McpDescription("Scene name")] string name,
            [McpDescription("Unload even when the scene has unsaved changes, which are then lost. Default false: a scene with unsaved changes is refused.")] bool discardChanges = false)
        {
            var wrongMode = ToolError.RequireEditMode(EditorApplication.isPlaying, "Unloading a scene");
            if (wrongMode != null) return wrongMode;

            var scene = SceneManager.GetSceneByName(name);
            if (!scene.IsValid())
                return ToolError.NotFound("Scene", name, suggestion: ToolName.Of(typeof(SceneTools), nameof(SceneTools.ListAll)));

            // CloseScene drops a scene's unsaved edits without asking, so say so first.
            if (scene.isDirty && !discardChanges)
                return ToolError.Conflict($"Scene '{name}' has unsaved changes; unloading it would lose them.",
                    hint: "save it first (scene_save), or pass discardChanges: true to drop them. Nothing was unloaded.");

            // Unity refuses to close the last loaded scene and says so only through this bool.
            if (!EditorSceneManager.CloseScene(scene, true))
                return ToolError.Conflict($"Unity did not unload scene '{name}'.",
                    hint: SceneManager.sceneCount <= 1
                        ? "it is the only loaded scene; open another one first (scene_open)."
                        : "check scene_list_all for its state.");
            return $"Unloaded scene: {name}";
        }
    }
}
