// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System.Linq;
using Maxymum.Mcp;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Tools for Camera components.</summary>
    [McpToolGroup("Camera")]
    internal static partial class CameraTools
    {
        // Tools

        [McpTool("List Camera components in the active scene with summary: path, tag, depth, FOV, target texture.")]
        public static object List()
        {
            var cameras = ObjectFindCompat.All<Camera>()
                .OrderByDescending(cam => cam.depth)
                .Select(cam => new
                {
                    gameObjectPath = ToolHelpers.GameObjectToPath(cam.gameObject),
                    name = cam.name,
                    tag = cam.tag,
                    enabled = cam.enabled,
                    depth = cam.depth,
                    orthographic = cam.orthographic,
                    fieldOfView = cam.fieldOfView,
                    nearClip = cam.nearClipPlane,
                    farClip = cam.farClipPlane,
                    isMain = cam == Camera.main,
                    targetTexture = cam.targetTexture != null ? cam.targetTexture.name : null
                })
                .ToArray();
            return new
            {
                count = cameras.Length,
                cameras = cameras
            };
        }

        [McpTool("Return full Camera component properties: projection, FOV/orthographic size, clip planes, clear flags, culling mask, viewport, render path, target texture, and in URP the render type (Base or Overlay) and camera stack.")]
        public static object GetInfo(Camera camera)
        {
            return new
            {
                name = camera.name,
                enabled = camera.enabled,
                depth = camera.depth,
                orthographic = camera.orthographic,
                orthographicSize = camera.orthographicSize,
                fieldOfView = camera.fieldOfView,
                nearClipPlane = camera.nearClipPlane,
                farClipPlane = camera.farClipPlane,
                clearFlags = camera.clearFlags,
                backgroundColor = ToolHelpers.SerializeColor(camera.backgroundColor),
                cullingMask = camera.cullingMask,
                viewportRect = new
                {
                    x = camera.rect.x,
                    y = camera.rect.y,
                    width = camera.rect.width,
                    height = camera.rect.height
                },
                renderingPath = camera.renderingPath,
                allowHDR = camera.allowHDR,
                allowMSAA = camera.allowMSAA,
                targetTexture = camera.targetTexture != null ? AssetDatabase.GetAssetPath(camera.targetTexture) : null,
                isMain = camera == Camera.main,
                tag = camera.tag,
                urp = UrpCameraInfo(camera),
            };
        }

        [McpTool("List active Renderers inside a camera's view frustum, sorted nearest-first. Frustum-only: occlusion is NOT considered — objects hidden behind walls or other geometry still count as visible.")]
        public static object GetVisibleObjects(
            Camera camera,
            [McpDescription("Max results (nearest first).")] [McpRange(1, 500)] int maxResults = 50,
            [McpDescription("Case-insensitive substring filter on GameObject name. Omit for all.")] string nameFilter = null)
        {
            var planes = GeometryUtility.CalculateFrustumPlanes(camera);
            var cameraPosition = camera.transform.position;

            var visible = ObjectFindCompat.All<Renderer>()
                .Where(r => r.enabled && r.gameObject.activeInHierarchy)
                .Where(r => string.IsNullOrEmpty(nameFilter)
                    || r.gameObject.name.IndexOf(nameFilter, System.StringComparison.OrdinalIgnoreCase) >= 0)
                .Where(r => GeometryUtility.TestPlanesAABB(planes, r.bounds))
                .Select(r => new
                {
                    path = ToolHelpers.GameObjectToPath(r.gameObject),
                    distance = Vector3.Distance(cameraPosition, r.bounds.center),
                    screenRect = ViewportRectOf(camera, r.bounds),
                    boundsCenter = ToolHelpers.SerializeVector3(r.bounds.center)
                })
                .OrderBy(entry => entry.distance)
                .ToList();

            return new
            {
                count = System.Math.Min(visible.Count, maxResults),
                truncated = visible.Count > maxResults,
                objects = visible.Take(maxResults).ToArray()
            };
        }

        /// <summary>Project the bounds corners into a viewport rect clamped to the visible area. Origin is bottom left.</summary>
        private static object ViewportRectOf(Camera camera, Bounds bounds)
        {
            var min = bounds.min;
            var max = bounds.max;
            float xMin = float.MaxValue, yMin = float.MaxValue, xMax = float.MinValue, yMax = float.MinValue;
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3(
                    (i & 1) == 0 ? min.x : max.x,
                    (i & 2) == 0 ? min.y : max.y,
                    (i & 4) == 0 ? min.z : max.z);
                var viewport = camera.WorldToViewportPoint(corner);
                xMin = Mathf.Min(xMin, viewport.x);
                yMin = Mathf.Min(yMin, viewport.y);
                xMax = Mathf.Max(xMax, viewport.x);
                yMax = Mathf.Max(yMax, viewport.y);
            }

            var x = Mathf.Clamp01(xMin);
            var y = Mathf.Clamp01(yMin);
            return new
            {
                x,
                y,
                width = Mathf.Clamp01(xMax) - x,
                height = Mathf.Clamp01(yMax) - y
            };
        }

        [McpTool("Update Camera properties. Omit a property to leave it unchanged.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetProperties(
            Camera camera,
            [McpDescription("FOV degrees (perspective only)")] float? fieldOfView = null,
            [McpDescription("Orthographic size (orthographic only)")] float? orthographicSize = null,
            [McpDescription("Set orthographic projection")] bool? orthographic = null,
            [McpDescription("Near clip plane")] float? nearClipPlane = null,
            [McpDescription("Far clip plane")] float? farClipPlane = null,
            [McpDescription("'Skybox', 'SolidColor', 'Depth', 'Nothing'")] string clearFlags = null,
            [McpDescription("Render depth (drawing order)")] float? depth = null,
            [McpDescription("Culling mask bitmask (1 << layerIndex; OR for multiple). -1 = all, 0 = none, 33 = layers 0+5.")] int? cullingMask = null)
        {
            // Validate everything before changing anything, so an error leaves the camera untouched.
            CameraClearFlags flags = camera.clearFlags;
            if (!string.IsNullOrEmpty(clearFlags) && !System.Enum.TryParse(clearFlags, ignoreCase: true, result: out flags))
                return ToolError.InvalidArgument("clearFlags", clearFlags,
                    allowed: new[] { "Skybox", "SolidColor", "Depth", "Nothing" }, hint: "nothing was changed.");
            if (fieldOfView.HasValue && (fieldOfView.Value <= 0f || fieldOfView.Value >= 180f))
                return ToolError.InvalidArgument("fieldOfView", fieldOfView.Value, hint: "must be between 0 and 180 degrees; nothing was changed.");
            if (orthographicSize.HasValue && orthographicSize.Value <= 0f)
                return ToolError.InvalidArgument("orthographicSize", orthographicSize.Value, hint: "must be above 0; nothing was changed.");
            var near = nearClipPlane ?? camera.nearClipPlane;
            var far = farClipPlane ?? camera.farClipPlane;
            if (near <= 0f || far <= near)
                return ToolError.InvalidArgument($"Clip planes near {near} / far {far}",
                    hint: "near must be above 0 and far above near; nothing was changed.");

            Undo.RecordObject(camera, "Set Camera Properties");

            if (orthographic.HasValue) camera.orthographic = orthographic.Value;
            if (fieldOfView.HasValue) camera.fieldOfView = fieldOfView.Value;
            if (orthographicSize.HasValue) camera.orthographicSize = orthographicSize.Value;
            if (nearClipPlane.HasValue) camera.nearClipPlane = nearClipPlane.Value;
            if (farClipPlane.HasValue) camera.farClipPlane = farClipPlane.Value;
            if (depth.HasValue) camera.depth = depth.Value;
            if (cullingMask.HasValue) camera.cullingMask = cullingMask.Value;

            if (!string.IsNullOrEmpty(clearFlags)) camera.clearFlags = flags;

            return new
            {
                camera = camera.name,
                orthographic = camera.orthographic,
                fieldOfView = camera.fieldOfView,
                orthographicSize = camera.orthographicSize,
                nearClipPlane = camera.nearClipPlane,
                farClipPlane = camera.farClipPlane,
                clearFlags = camera.clearFlags.ToString(),
                depth = camera.depth,
                cullingMask = camera.cullingMask
            };
        }

        [McpTool("Assign a RenderTexture to a camera's targetTexture — renders into texture instead of screen.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static string SetTargetTexture(
            Camera camera,
            [McpDescription("RenderTexture. Omit to clear.")] RenderTexture renderTexture = null)
        {
            Undo.RecordObject(camera, "Set Target Texture");

            if (renderTexture == null)
            {
                camera.targetTexture = null;
                return "Cleared target texture";
            }

            camera.targetTexture = renderTexture;
            return $"Set target texture to {AssetDatabase.GetAssetPath(renderTexture)}";
        }

        [McpTool("Tag camera as 'MainCamera' so Camera.main resolves to it. Untags any other camera with the tag.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static string SetMain(Camera camera)
        {
            var go = camera.gameObject;

            using (var scope = UndoScope.Begin("Set MainCamera"))
            {
                foreach (var existing in GameObject.FindGameObjectsWithTag("MainCamera"))
                {
                    if (existing != go)
                    {
                        Undo.RecordObject(existing, scope.Name);
                        existing.tag = "Untagged";
                    }
                }
                Undo.RecordObject(go, scope.Name);
                go.tag = "MainCamera";
            }
            return $"'{ToolHelpers.GameObjectToPath(go)}' is now the MainCamera";
        }
    }
}
