// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>
    /// URP camera stacking. The Tools assembly does not reference URP, so UniversalAdditionalCameraData is reached by type name and SerializedObject.
    /// Its cameraStack getter warns on an Overlay camera, so the serialized list is read instead.
    /// </summary>
    internal static partial class CameraTools
    {
        const string UrpCameraDataType = "UnityEngine.Rendering.Universal.UniversalAdditionalCameraData";

        [McpTool("Make a camera a URP Base camera (renders first, can have a stack of overlays) or an Overlay camera (drawn on top of a Base camera that lists it in its stack).",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetRenderType(
            Camera camera,
            [McpDescription("Base or Overlay")] string renderType)
        {
            var type = ToolHelpers.FindType(UrpCameraDataType);
            if (type == null) return ToolError.MissingPackage("com.unity.render-pipelines.universal");
            int value;
            switch ((renderType ?? "").Trim().ToLowerInvariant())
            {
                case "base": value = 0; break;
                case "overlay": value = 1; break;
                default: return ToolError.InvalidArgument("renderType", renderType, allowed: new[] { "Base", "Overlay" });
            }
            var data = camera.GetComponent(type);
            if (data == null) data = Undo.AddComponent(camera.gameObject, type);
            using (var so = new SerializedObject(data))
            {
                var prop = so.FindProperty("m_CameraType");
                if (prop == null) return ToolError.UnsupportedVersion("Universal RP", "UniversalAdditionalCameraData.m_CameraType");
                prop.intValue = value;
                so.ApplyModifiedProperties();
            }
            return UrpCameraInfo(camera);
        }

        [McpTool("Set a URP Base camera's stack: the Overlay cameras drawn on top of it, in order. Replaces the whole stack; an empty list clears it.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetStack(
            Camera camera,
            [McpDescription("Hierarchy paths of the Overlay cameras, bottom first")] string[] overlayPaths)
        {
            var type = ToolHelpers.FindType(UrpCameraDataType);
            if (type == null) return ToolError.MissingPackage("com.unity.render-pipelines.universal");
            if (RenderTypeOf(camera, type) != "Base")
                return ToolError.InvalidArgument($"'{camera.name}' is an Overlay camera, and only a Base camera has a stack. Nothing was changed.",
                    hint: $"Use the Base camera, or make this one Base with {ToolName.Of(typeof(CameraTools), nameof(SetRenderType))}.");

            var stack = new List<Camera>();
            foreach (var path in overlayPaths ?? new string[0])
            {
                var go = GameObjectPath.FindByPath(path);
                if (go == null) return ToolError.NotFound("GameObject", path);
                var overlay = go.GetComponent<Camera>();
                if (overlay == null) return ToolError.MissingComponent("Camera", path);
                if (overlay == camera) return ToolError.InvalidArgument($"'{camera.name}' cannot be in its own stack. Nothing was changed.");
                if (RenderTypeOf(overlay, type) != "Overlay")
                    return ToolError.InvalidArgument($"'{overlay.name}' is a Base camera, and a stack holds only Overlay cameras. Nothing was changed.",
                        hint: $"Make it an Overlay camera first with {ToolName.Of(typeof(CameraTools), nameof(SetRenderType))}.");
                if (stack.Contains(overlay)) return ToolError.InvalidArgument($"'{overlay.name}' is listed twice. Nothing was changed.");
                stack.Add(overlay);
            }

            var data = camera.GetComponent(type);
            if (data == null) data = Undo.AddComponent(camera.gameObject, type);
            using (var so = new SerializedObject(data))
            {
                var list = so.FindProperty("m_Cameras");
                if (list == null || !list.isArray) return ToolError.UnsupportedVersion("Universal RP", "UniversalAdditionalCameraData.m_Cameras");
                list.arraySize = stack.Count;
                for (int i = 0; i < stack.Count; i++) list.GetArrayElementAtIndex(i).objectReferenceValue = stack[i];
                so.ApplyModifiedProperties();
            }
            return UrpCameraInfo(camera);
        }

        /// <summary>Read a camera's URP render type. A camera with no URP data is Base, as in URP.</summary>
        static string RenderTypeOf(Camera camera, System.Type dataType)
        {
            var data = camera.GetComponent(dataType);
            if (data == null) return "Base";
            using (var so = new SerializedObject(data))
                return so.FindProperty("m_CameraType")?.intValue == 1 ? "Overlay" : "Base";
        }

        /// <summary>Describe a camera's URP render type and stack.</summary>
        static object UrpCameraInfo(Camera camera)
        {
            var type = ToolHelpers.FindType(UrpCameraDataType);
            if (type == null) return null;
            var data = camera.GetComponent(type);
            var stack = new List<string>();
            if (data != null)
                using (var so = new SerializedObject(data))
                {
                    var list = so.FindProperty("m_Cameras");
                    for (int i = 0; list != null && i < list.arraySize; i++)
                        if (list.GetArrayElementAtIndex(i).objectReferenceValue is Camera c && c != null)
                            stack.Add(GameObjectPath.ToPath(c.gameObject));
                }
            return new { camera = GameObjectPath.ToPath(camera.gameObject), renderType = RenderTypeOf(camera, type), stack };
        }
    }
}
