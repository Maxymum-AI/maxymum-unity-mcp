// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using Maxymum.Mcp;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Aim the editor Scene view camera, for example before screenshot_scene_view.</summary>
    /// <remarks>It touches only the transient camera, so it needs no approval.</remarks>
    [McpToolGroup("Sceneview")]
    internal static class SceneViewTools
    {
        private static bool TryGetSceneView(out SceneView sv, out McpToolResult err)
        {
            sv = SceneView.lastActiveSceneView;
            err = null;
            if (sv == null)
            {
                err = ToolError.Conflict("No active Scene view found", hint: "open the Scene view window first");
                return false;
            }
            return true;
        }

        [McpTool("Frame a GameObject in the editor Scene view (zoom to fit its renderer bounds). Pairs with screenshot_scene_view.")]
        public static object Frame(
            GameObject gameObject,
            [McpDescription("Bounds padding multiplier; 1.0 tight, 1.5 looser.")] [McpRange(1f, 5f)] float padding = 1.2f,
            [McpDescription("Snap instantly (true) vs animate. Default true for deterministic screenshots.")] bool instant = true)
        {
            if (!TryGetSceneView(out var sv, out var err)) return err;

            // Frame explicit bounds, not FrameSelected, so Selection stays untouched.
            var renderers = gameObject.GetComponentsInChildren<Renderer>();
            Bounds bounds;
            if (renderers.Length > 0)
            {
                bounds = renderers[0].bounds;
                for (int i = 1; i < renderers.Length; i++) bounds.Encapsulate(renderers[i].bounds);
            }
            else
            {
                // Frame a unit cube for an object with no renderer so the view does not zoom to a dot.
                bounds = new Bounds(gameObject.transform.position, Vector3.one);
            }
            bounds.size *= padding;

            sv.Frame(bounds, instant);
            sv.Repaint();
            return new
            {
                framed = ToolHelpers.GameObjectToPath(gameObject),
                pivot = ToolHelpers.SerializeVector3(sv.pivot),
                size = sv.size
            };
        }

        [McpTool("Position the editor Scene view camera: pivot, euler rotation, orbit size, projection. Omit a field to leave it unchanged.")]
        public static object LookAt(
            [McpDescription("Pivot world position [x,y,z] the camera orbits. Omit to keep current.")] float[] pivot = null,
            [McpDescription("Camera rotation euler degrees [x,y,z]. Omit to keep current.")] float[] eulerAngles = null,
            [McpDescription("Orbit distance / view size. Omit to keep current.")] float? size = null,
            [McpDescription("Orthographic projection. Omit to keep current.")] bool? orthographic = null,
            [McpDescription("Snap instantly vs animate. Default true.")] bool instant = true)
        {
            if (!TryGetSceneView(out var sv, out var err)) return err;

            if (pivot != null && pivot.Length != 3)
                return ToolError.InvalidArgument("pivot", string.Join(",", pivot), hint: "pivot must be [x,y,z] (3 numbers).");
            if (eulerAngles != null && eulerAngles.Length != 3)
                return ToolError.InvalidArgument("eulerAngles", string.Join(",", eulerAngles), hint: "eulerAngles must be [x,y,z] (3 numbers).");

            var point = pivot != null ? new Vector3(pivot[0], pivot[1], pivot[2]) : sv.pivot;
            var rot = eulerAngles != null ? Quaternion.Euler(eulerAngles[0], eulerAngles[1], eulerAngles[2]) : sv.rotation;
            var newSize = size ?? sv.size;
            var ortho = orthographic ?? sv.orthographic;

            sv.LookAt(point, rot, newSize, ortho, instant);
            sv.Repaint();
            return new
            {
                pivot = ToolHelpers.SerializeVector3(sv.pivot),
                rotation = ToolHelpers.SerializeQuaternion(sv.rotation),
                size = sv.size,
                orthographic = sv.orthographic
            };
        }

        [McpTool("Align the editor Scene view to a scene Camera so screenshot_scene_view matches that camera's framing.")]
        public static object AlignToCamera(
            Camera camera,
            [McpDescription("True copies the camera's exact pose; false uses Unity's frame-to-object behavior. Default true.")] bool exact = true)
        {
            if (!TryGetSceneView(out var sv, out var err)) return err;

            if (exact)
                sv.LookAt(camera.transform.position, camera.transform.rotation, sv.size, camera.orthographic, true);
            else
                sv.AlignViewToObject(camera.transform);
            sv.Repaint();
            return new
            {
                aligned = ToolHelpers.GameObjectToPath(camera.gameObject),
                exact
            };
        }
    }
}
