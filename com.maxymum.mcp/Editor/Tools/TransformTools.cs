// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    [McpToolGroup("Transform")]
    internal static class TransformTools
    {
        [McpTool("Get position, rotation, scale of a GameObject (local + world).")]
        public static object Get(Transform transform)
        {
            return new
            {
                worldPosition = ToolHelpers.SerializeVector3(transform.position),
                localPosition = ToolHelpers.SerializeVector3(transform.localPosition),
                worldRotation = ToolHelpers.SerializeQuaternion(transform.rotation),
                localRotation = ToolHelpers.SerializeQuaternion(transform.localRotation),
                localScale = ToolHelpers.SerializeVector3(transform.localScale),
                lossyScale = ToolHelpers.SerializeVector3(transform.lossyScale),
                siblingIndex = transform.GetSiblingIndex()
            };
        }

        [McpTool("Set the sibling index (hierarchy order) of a GameObject among its siblings. -1 = last; out-of-range indices are clamped. Undo covers parented objects; root-level moves cannot be registered with Undo.",
            RequiresApproval = true)]
        public static object SetSiblingIndex(
            Transform transform,
            [McpDescription("Target sibling index (0-based). -1 = move to last.")] int index)
        {
            if (index < -1)
                return ToolError.InvalidArgument("index", index,
                    hint: "use a 0-based sibling index, or -1 to move to last.");

            var parent = transform.parent;
            var siblingCount = parent != null ? parent.childCount : transform.gameObject.scene.rootCount;
            var target = index == -1 ? siblingCount - 1 : Mathf.Clamp(index, 0, siblingCount - 1);

            // RegisterChildrenOrderUndo needs a parent Object, so a root move is not undoable.
            var undoable = parent != null;
            if (undoable)
                Undo.RegisterChildrenOrderUndo(parent, $"Set sibling index of '{transform.name}'");
            transform.SetSiblingIndex(target);

            return new
            {
                requestedIndex = index,
                actualIndex = transform.GetSiblingIndex(),
                siblingCount,
                undoable,
                note = undoable ? null : "Root-level sibling moves cannot be registered with the Undo system."
            };
        }

        [McpTool("Drop a GameObject onto the surface below it: raycasts straight down (ignoring the object's own colliders) and rests its bounds bottom on the hit point. alignToNormal also turns the object so its up axis follows the surface (slopes, walls of a ramp).",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object PlaceOnSurface(
            Transform transform,
            [McpDescription("Max raycast distance below the object.")] float maxDropHeight = 100f,
            [McpDescription("Extra gap to leave between the surface and the object's bounds bottom.")] float surfaceOffset = 0f,
            [McpDescription("Also rotate the object so its up axis matches the surface normal at the hit point.")] bool alignToNormal = false)
        {
            // Read bounds before the raycast, because disabled colliders report empty bounds.
            var hasBounds = ToolHelpers.TryGetWorldBounds(transform.gameObject, out var bounds, out var boundsSource);

            // Sync so the raycast sees colliders where the transforms are.
            Physics.SyncTransforms();

            // Disable the object's own colliders during the raycast so it cannot hit itself.
            var ownColliders = transform.GetComponentsInChildren<Collider>().Where(c => c.enabled).ToArray();
            RaycastHit hit;
            bool didHit;
            try
            {
                foreach (var collider in ownColliders) collider.enabled = false;
                // Cast from the bounds top. A ray from a pivot sunk into the floor would miss that floor.
                var startY = hasBounds ? Mathf.Max(bounds.max.y, transform.position.y) : transform.position.y;
                var origin = new Vector3(transform.position.x, startY + 0.01f, transform.position.z);
                didHit = Physics.Raycast(origin, Vector3.down, out hit, maxDropHeight + (startY - transform.position.y));
            }
            finally
            {
                foreach (var collider in ownColliders) collider.enabled = true;
            }

            if (!didHit)
                return ToolError.Conflict($"No collider found within {maxDropHeight} units below '{transform.name}'",
                    hint: "the surface needs a Collider component; increase maxDropHeight if the ground is farther away.");

            Undo.RecordObject(transform, $"Place '{transform.name}' on surface");
            var position = transform.position;
            if (alignToNormal)
            {
                // On a slope the world AABB bottom is the downhill corner, so measure the reach upright.
                var turned = Quaternion.FromToRotation(transform.up, hit.normal) * transform.rotation;
                transform.rotation = Quaternion.FromToRotation(transform.up, Vector3.up) * transform.rotation;
                // Collider bounds come from the physics scene, so sync after the rotation.
                Physics.SyncTransforms();
                hasBounds = ToolHelpers.TryGetWorldBounds(transform.gameObject, out bounds, out boundsSource);
                var reach = hasBounds ? transform.position.y - bounds.min.y : 0f;
                transform.rotation = turned;
                // The pivot stays above the hit, so divide the gap by the normal's vertical part. The floor keeps it finite.
                position.y = hit.point.y + (reach + surfaceOffset) / Mathf.Max(hit.normal.y, 1e-3f);
            }
            else
            {
                position.y = hasBounds
                    ? hit.point.y + (transform.position.y - bounds.min.y) + surfaceOffset
                    : hit.point.y + surfaceOffset;
            }
            transform.position = position;

            return new
            {
                newPosition = ToolHelpers.SerializeVector3(transform.position),
                surface = ToolHelpers.GameObjectToPath(hit.collider.gameObject),
                hitPoint = ToolHelpers.SerializeVector3(hit.point),
                surfaceNormal = ToolHelpers.SerializeVector3(hit.normal),
                aligned = alignToNormal,
                boundsSource = hasBounds ? boundsSource : null
            };
        }

        public enum TransformSpace { World, Local }

        [McpTool("Set any combination of position, rotation (euler degrees), scale on a GameObject. Position/rotation in given space (default World); scale always local. Omitted fields unchanged.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object Set(
            Transform transform,
            [McpDescription("Position {x,y,z}. Omit to leave unchanged.")] Vector3? position = null,
            [McpDescription("Rotation euler degrees {x,y,z}. Omit to leave unchanged.")] Vector3? rotation = null,
            [McpDescription("Local scale {x,y,z}. Omit to leave unchanged.")] Vector3? scale = null,
            [McpDescription("'World' or 'Local'. Scale always local.")] TransformSpace space = TransformSpace.World)
        {
            if (position == null && rotation == null && scale == null)
                return ToolError.InvalidArgument("Nothing to set",
                    hint: "pass at least one of position, rotation, or scale");

            Undo.RecordObject(transform, $"Set transform {transform.name}");

            if (position.HasValue)
            {
                if (space == TransformSpace.Local) transform.localPosition = position.Value;
                else transform.position = position.Value;
            }
            if (rotation.HasValue)
            {
                var q = Quaternion.Euler(rotation.Value);
                if (space == TransformSpace.Local) transform.localRotation = q;
                else transform.rotation = q;
            }
            if (scale.HasValue)
            {
                transform.localScale = scale.Value;
            }

            var isLocal = space == TransformSpace.Local;
            return new
            {
                localPosition = position.HasValue && isLocal ? ToolHelpers.SerializeVector3(position.Value) : null,
                worldPosition = position.HasValue && !isLocal ? ToolHelpers.SerializeVector3(position.Value) : null,
                localRotation = rotation.HasValue && isLocal ? ToolHelpers.SerializeVector3(rotation.Value) : null,
                worldRotation = rotation.HasValue && !isLocal ? ToolHelpers.SerializeVector3(rotation.Value) : null,
                localScale = scale.HasValue ? ToolHelpers.SerializeVector3(scale.Value) : null
            };
        }

        [McpTool("Make a GameObject look at a world position.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static string LookAt(
            Transform transform,
            [McpDescription("Target X")] float x,
            [McpDescription("Target Y")] float y,
            [McpDescription("Target Z")] float z)
        {
            Undo.RecordObject(transform, $"Look at {transform.name}");
            transform.LookAt(new Vector3(x, y, z));
            return $"Now looking at ({x}, {y}, {z})";
        }

        [McpTool("List all direct children of a GameObject with transform info.")]
        public static object GetChildren(Transform transform)
        {
            return Enumerable.Range(0, transform.childCount).Select(i =>
            {
                var child = transform.GetChild(i);
                return new
                {
                    name = child.name,
                    path = ToolHelpers.GameObjectToPath(child.gameObject),
                    localPosition = ToolHelpers.SerializeVector3(child.localPosition),
                    localRotation = ToolHelpers.SerializeQuaternion(child.localRotation),
                    localScale = ToolHelpers.SerializeVector3(child.localScale),
                    active = child.gameObject.activeSelf
                };
            }).ToArray();
        }
    }
}
