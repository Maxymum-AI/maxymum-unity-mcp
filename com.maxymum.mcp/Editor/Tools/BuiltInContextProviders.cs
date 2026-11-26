// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using System.Text;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Maxymum.Mcp.Tools
{
    /// <summary>The context providers that ship with the plugin.</summary>
    internal static class BuiltInContextProviders
    {
        [McpContext("selection", "Selection",
            Description = "The currently selected GameObject(s) or asset(s) in the editor.",
            DefaultEnabled = true)]
        public static string Selection()
        {
            var objs = UnityEditor.Selection.objects;
            if (objs == null || objs.Length == 0) return null;

            var sb = new StringBuilder();
            const int maxItems = 10;
            for (int i = 0; i < objs.Length && i < maxItems; i++)
            {
                var obj = objs[i];
                if (obj == null) continue;

                if (obj is GameObject go)
                {
                    sb.Append("- GameObject '").Append(GetHierarchyPath(go.transform)).Append("'");
                    sb.Append(" (scene: ").Append(go.scene.name).Append(")");
                }
                else
                {
                    var assetPath = AssetDatabase.GetAssetPath(obj);
                    if (!string.IsNullOrEmpty(assetPath))
                        sb.Append("- ").Append(obj.GetType().Name).Append(" asset '").Append(assetPath).Append("'");
                    else
                        sb.Append("- ").Append(obj.GetType().Name).Append(" '").Append(obj.name).Append("'");
                }
                sb.Append('\n');
            }
            if (objs.Length > maxItems)
                sb.Append("- …and ").Append(objs.Length - maxItems).Append(" more\n");

            return sb.ToString().TrimEnd();
        }

        [McpContext("active_scene", "Active Scene",
            Description = "Name and path of the currently active scene, plus loaded-scene count.",
            DefaultEnabled = true)]
        public static string ActiveScene()
        {
            var active = SceneManager.GetActiveScene();
            if (!active.IsValid()) return null;

            var sb = new StringBuilder();
            // A new scene has no name until it is saved.
            var displayName = string.IsNullOrEmpty(active.name) ? "(untitled — unsaved scene)" : active.name;
            sb.Append("Active: '").Append(displayName).Append("'");
            if (!string.IsNullOrEmpty(active.path))
                sb.Append(" (").Append(active.path).Append(")");
            if (active.isDirty) sb.Append(" [unsaved]");

            if (SceneManager.sceneCount > 1)
            {
                sb.Append("\nAlso loaded: ");
                var names = new System.Collections.Generic.List<string>();
                for (int i = 0; i < SceneManager.sceneCount; i++)
                {
                    var s = SceneManager.GetSceneAt(i);
                    if (s == active) continue;
                    names.Add(s.name);
                }
                sb.Append(string.Join(", ", names));
            }

            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null)
                sb.Append("\nIn prefab mode: '").Append(stage.assetPath).Append("'");

            return sb.ToString();
        }

        [McpContext("play_mode", "Play Mode",
            Description = "Whether the editor is currently in Edit, Play, or Paused mode.",
            DefaultEnabled = true)]
        public static string PlayMode()
        {
            if (!EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isPlaying)
                return "Edit mode";

            if (EditorApplication.isPaused) return "Play mode — PAUSED";
            if (EditorApplication.isPlaying) return "Play mode — running";
            if (EditorApplication.isPlayingOrWillChangePlaymode) return "Entering play mode";
            return null;
        }

        [McpContext("debug_console_log", "Debug Console Log",
            Description = "Recent compile/runtime errors and warnings from the Unity console.")]
        public static string ConsoleErrors()
        {
            var (errors, warnings) = GetRecentConsoleEntries(maxPerCategory: 5);
            if (errors.Count == 0 && warnings.Count == 0) return null;

            var sb = new StringBuilder();
            if (errors.Count > 0)
            {
                sb.Append("Errors (").Append(errors.Count).Append("):\n");
                foreach (var e in errors) sb.Append("- ").Append(Truncate(e, 240)).Append('\n');
            }
            if (warnings.Count > 0)
            {
                if (errors.Count > 0) sb.Append('\n');
                sb.Append("Warnings (").Append(warnings.Count).Append("):\n");
                foreach (var w in warnings) sb.Append("- ").Append(Truncate(w, 240)).Append('\n');
            }
            return sb.ToString().TrimEnd();
        }

        [McpContext("unity_info", "Unity Info",
            Description = "Unity editor version, platform target, and active render pipeline. " +
                          "On by default so the model knows which API generation it's writing against — " +
                          "without this, it tends to fall back on training-data favorites and emit deprecated calls.",
            DefaultEnabled = true)]
        public static string UnityInfo()
        {
            var sb = new StringBuilder();
            sb.Append("Unity ").Append(Application.unityVersion);
            sb.Append(" | Target: ").Append(EditorUserBuildSettings.activeBuildTarget);

            var rp = GraphicsSettings.currentRenderPipeline;
            if (rp != null) sb.Append(" | Pipeline: ").Append(rp.GetType().Name);
            else sb.Append(" | Pipeline: Built-in");
            return sb.ToString();
        }

        [McpContext("inspector", "Inspector",
            Description = "Serialized properties of the currently selected GameObject's components, or selected asset. Verbose; not enabled by default.")]
        public static string Inspector()
        {
            var obj = UnityEditor.Selection.activeObject;
            if (obj == null) return null;

            var sb = new StringBuilder();
            const int maxValueLen = 120;
            const int maxPropsPerObject = 30;

            if (obj is GameObject go)
            {
                sb.Append("GameObject '").Append(GetHierarchyPath(go.transform)).Append("'\n");
                var components = go.GetComponents<Component>();
                for (int ci = 0; ci < components.Length; ci++)
                {
                    var component = components[ci];
                    if (component == null)
                    {
                        sb.Append("  [Missing Script]\n");
                        continue;
                    }
                    sb.Append("  ").Append(component.GetType().Name).Append(":\n");
                    AppendSerializedProperties(sb, new SerializedObject(component), maxPropsPerObject, maxValueLen);
                }
            }
            else
            {
                var assetPath = AssetDatabase.GetAssetPath(obj);
                sb.Append(obj.GetType().Name).Append(" '").Append(string.IsNullOrEmpty(assetPath) ? obj.name : assetPath).Append("':\n");
                AppendSerializedProperties(sb, new SerializedObject(obj), maxPropsPerObject, maxValueLen);
            }

            return sb.ToString().TrimEnd();
        }

        [McpContext("open_prefab", "Open Prefab",
            Description = "The prefab being edited if currently in prefab mode.",
            DefaultEnabled = true)]
        public static string OpenPrefab()
        {
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage == null) return null;

            var sb = new StringBuilder();
            sb.Append("Editing prefab: '").Append(stage.assetPath).Append("'");
            var root = stage.prefabContentsRoot;
            if (root != null)
            {
                sb.Append("\nRoot: '").Append(root.name).Append("'");
                if (root.transform.childCount > 0)
                    sb.Append(" [").Append(root.transform.childCount).Append(" children]");
            }
            return sb.ToString();
        }

        [McpContext("screenshot_game_view", "Game View Screenshot",
            Description = "PNG render of the main camera, as the Game view shows it without overlay UI (screenshot_game_view captures the UI too, in play mode).")]
        public static McpContextResult GameViewScreenshot()
        {
            // A provider cannot await the frame end and the backbuffer is blank here, so render the main camera.
            var camera = Camera.main;
            if (camera == null) return McpContextResult.FromText("No main camera in scene.");
            var bytes = ScreenshotHelpers.CaptureCamera(camera, 1280, 720);
            return McpContextResult.FromImage(bytes, "image/png");
        }

        [McpContext("screenshot_scene_view", "Scene View Screenshot",
            Description = "PNG capture of the active Scene view.")]
        public static McpContextResult SceneViewScreenshot()
        {
            var sceneView = UnityEditor.SceneView.lastActiveSceneView;
            if (sceneView == null || sceneView.camera == null)
                return McpContextResult.FromText("No active Scene view.");
            var bytes = ScreenshotHelpers.CaptureCamera(sceneView.camera, 1280, 720);
            return McpContextResult.FromImage(bytes, "image/png");
        }

        [McpContext("scene_roots", "Scene Roots",
            Description = "Top-level GameObjects in the active scene (names only).")]
        public static string SceneRoots()
        {
            var scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded) return null;

            var roots = scene.GetRootGameObjects();
            if (roots.Length == 0) return null;

            const int max = 30;
            var sb = new StringBuilder();
            for (int i = 0; i < roots.Length && i < max; i++)
            {
                sb.Append("- ").Append(roots[i].name);
                if (!roots[i].activeSelf) sb.Append(" (inactive)");
                if (roots[i].transform.childCount > 0)
                    sb.Append(" [").Append(roots[i].transform.childCount).Append(" children]");
                sb.Append('\n');
            }
            if (roots.Length > max)
                sb.Append("- …and ").Append(roots.Length - max).Append(" more\n");

            return sb.ToString().TrimEnd();
        }

        // Helpers

        private static string GetHierarchyPath(Transform t)
            => Maxymum.Mcp.Editor.Unity.GameObjectPath.ToPath(t);

        private static void AppendSerializedProperties(StringBuilder sb, SerializedObject so, int maxProps, int maxValueLen)
        {
            try
            {
                var iterator = so.GetIterator();
                if (!iterator.Next(true)) return;

                int count = 0;
                do
                {
                    if (count >= maxProps)
                    {
                        sb.Append("    …more properties truncated\n");
                        break;
                    }
                    if (iterator.name == "m_Script") continue;

                    sb.Append("    ").Append(iterator.displayName).Append(" = ");
                    sb.Append(Truncate(FormatPropertyValue(iterator), maxValueLen));
                    sb.Append('\n');
                    count++;
                } while (iterator.NextVisible(iterator.depth < 1));
            }
            finally
            {
                so.Dispose();
            }
        }

        // Exact values in the shape a write accepts, since the model often writes them straight back.
        // ToString would round them.
        private static string FormatPropertyValue(SerializedProperty prop)
        {
            switch (prop.propertyType)
            {
                case SerializedPropertyType.String: return string.IsNullOrEmpty(prop.stringValue) ? "\"\"" : "\"" + prop.stringValue + "\"";
                case SerializedPropertyType.LayerMask: return $"layers({prop.intValue})";
                case SerializedPropertyType.Generic when prop.isArray: return $"array[{prop.arraySize}]";
                default:
                {
                    var value = SerializedPropertyHelpers.ReadValue(prop);
                    return value is Newtonsoft.Json.Linq.JValue v && v.Type == Newtonsoft.Json.Linq.JTokenType.String
                        ? (string)v
                        : value.ToString(Newtonsoft.Json.Formatting.None);
                }
            }
        }

        private static string Truncate(string s, int max)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= max) return s;
            return s.Substring(0, max - 1) + "…";
        }

        private static (System.Collections.Generic.List<string> errors, System.Collections.Generic.List<string> warnings) GetRecentConsoleEntries(int maxPerCategory)
        {
            var errors = new System.Collections.Generic.List<string>();
            var warnings = new System.Collections.Generic.List<string>();
            if (!LogEntriesBridge.CanReadEntries) return (errors, warnings);

            using (var session = LogEntriesBridge.BeginRead())
            {
                for (int i = session.Count - 1; i >= 0 && (errors.Count < maxPerCategory || warnings.Count < maxPerCategory); i--)
                {
                    if (!session.TryReadEntry(i, out var message, out var mode)) continue;
                    var type = LogEntriesBridge.Classify(message, mode);
                    if (type == "Error" && errors.Count < maxPerCategory) errors.Add(message ?? "");
                    else if (type == "Warning" && warnings.Count < maxPerCategory) warnings.Add(message ?? "");
                }
            }

            errors.Reverse();
            warnings.Reverse();
            return (errors, warnings);
        }
    }
}
