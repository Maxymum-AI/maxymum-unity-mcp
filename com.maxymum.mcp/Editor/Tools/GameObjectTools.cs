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
using UnityEngine;
using UnityEngine.SceneManagement;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    [McpToolGroup("GameObject")]
    [AutoStaticsCleanup]
    internal static partial class GameObjectTools
    {
        [McpTool("Create a new empty GameObject.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object Create(
            [McpDescription("Name for the new GameObject")] string name,
            [McpDescription("Parent GameObject. Omit for scene root.")] GameObject parent = null)
        {
            var go = new GameObject(name);
            Undo.RegisterCreatedObjectUndo(go, $"Create '{name}'");

            if (parent != null)
                Undo.SetTransformParent(go.transform, parent.transform, $"Parent '{name}'");

            return ToolHelpers.SerializeGameObjectInfo(go);
        }

        [McpTool("Create a primitive GameObject: Cube, Sphere, Capsule, Cylinder, Plane, or Quad.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object CreatePrimitive(
            [McpDescription("Cube, Sphere, Capsule, Cylinder, Plane, or Quad")] string type,
            [McpDescription("Name")] string name = null,
            [McpDescription("Parent. Omit for scene root.")] GameObject parent = null)
        {
            if (!Enum.TryParse<PrimitiveType>(type, true, out var primitiveType))
                return ToolError.InvalidArgument("type", type,
                    allowed: new[] { "Cube", "Sphere", "Capsule", "Cylinder", "Plane", "Quad" });

            var go = GameObject.CreatePrimitive(primitiveType);
            Undo.RegisterCreatedObjectUndo(go, $"Create {type}");

            if (!string.IsNullOrEmpty(name))
                go.name = name;

            if (parent != null)
                Undo.SetTransformParent(go.transform, parent.transform, $"Parent {go.name}");

            return ToolHelpers.SerializeGameObjectInfo(go);
        }

        // Lost: the object and its whole subtree. Effect is set because Undoable alone would mark the call harmless.
        [McpTool("Destroy a GameObject.", RequiresApproval = true, Undoable = true, SceneOnly = true,
                 Effect = McpToolEffect.Mutates)]
        public static object Destroy(
            [McpDescription("GameObject to destroy")] GameObject gameObject)
        {
            var name = gameObject.name;
            Undo.DestroyObjectImmediate(gameObject);
            return new { name };
        }

        [McpTool("Find GameObjects in loaded scenes (and the prefab open in prefab mode). At least one of name/nameContains/tag/layer required. Filters AND. Returns { totalCount, returned, offset, truncated, gameObjects[{name, path, active, scene}] }, paged with offset/limit: totalCount/truncated tell you whether more matched, so never read a full page as the complete set. Each path names exactly one object and can be passed to any tool as-is: a name shared by siblings carries its 0-based index ('Enemy[1]'), and '/', '[' or '\\' inside a name is escaped with a backslash ('Left\\/Right').")]
        public static object Find(
            [McpDescription("Exact name match")] string name = null,
            [McpDescription("Case-insensitive part of the name")] string nameContains = null,
            [McpDescription("Tag filter")] string tag = null,
            [McpDescription("Layer name filter")] string layer = null,
            [McpDescription("Include inactive GameObjects")] bool includeInactive = true,
            [McpDescription("Matches to skip, for paging")] [McpRange(0, int.MaxValue)] int offset = 0,
            [McpDescription("Matches to return")] [McpRange(1, 1000)] int limit = 100)
        {
            if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(nameContains) && string.IsNullOrEmpty(tag) && string.IsNullOrEmpty(layer))
                return ToolError.InvalidArgument("At least one of name, nameContains, tag, or layer must be given",
                    hint: "pass name for an exact match, nameContains for part of a name, or tag/layer to filter");

            int layerIndex = -1;
            if (!string.IsNullOrEmpty(layer))
            {
                layerIndex = LayerMask.NameToLayer(layer);
                if (layerIndex == -1)
                    return ToolError.NotFound("Layer", layer, suggestion: ToolName.Of(typeof(EditorTools), nameof(EditorTools.GetLayers)));
            }

            // Collect every match before paging, so totalCount stays exact.
            var matches = Maxymum.Mcp.Editor.Unity.GameObjectPath.AllRoots()
                .SelectMany(root => WalkSubtree(root))
                .Where(go => (includeInactive || go.activeInHierarchy)
                          && (string.IsNullOrEmpty(name) || go.name == name)
                          && (string.IsNullOrEmpty(nameContains) || go.name.IndexOf(nameContains, StringComparison.OrdinalIgnoreCase) >= 0)
                          && (string.IsNullOrEmpty(tag) || go.CompareTag(tag))
                          && (layerIndex < 0 || go.layer == layerIndex))
                .ToList();

            var page = ToolPaging.Page(matches, offset, limit);
            var gameObjects = page.Items.Select(go => new
            {
                name = go.name,
                path = ToolHelpers.GameObjectToPath(go),
                active = go.activeInHierarchy,
                scene = go.scene.name
            }).ToList();

            return new
            {
                totalCount = page.TotalCount,
                returned = page.Returned,
                offset = page.Offset,
                truncated = page.Truncated,
                gameObjects
            };
        }

        private static IEnumerable<GameObject> WalkSubtree(GameObject root)
        {
            yield return root;
            foreach (Transform child in root.transform)
                foreach (var descendant in WalkSubtree(child.gameObject))
                    yield return descendant;
        }

        [McpTool("Get detailed info about a GameObject: name, tag, layer, components, etc.")]
        public static object GetInfo(GameObject gameObject)
        {
            return ToolHelpers.SerializeGameObjectInfo(gameObject);
        }

        [McpTool("Activate or deactivate a GameObject.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static string SetActive(
            GameObject gameObject,
            [McpDescription("Active state")] bool active)
        {
            Undo.RecordObject(gameObject, $"Set active '{gameObject.name}'");
            gameObject.SetActive(active);
            return $"Set '{gameObject.name}' active = '{active}'";
        }

        [McpTool("Set the tag of a GameObject.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetTag(
            GameObject gameObject,
            [McpDescription("Tag")] string tag)
        {
            // Unity logs or throws for an undefined tag, so check it first.
            var tags = UnityEditorInternal.InternalEditorUtility.tags;
            if (!tags.Contains(tag))
                return ToolError.InvalidArgument("tag", tag, allowed: tags,
                    hint: "create it first with tag_create. Nothing was changed.");
            Undo.RecordObject(gameObject, $"Set tag '{gameObject.name}'");
            gameObject.tag = tag;
            return $"Set '{gameObject.name}' tag = '{tag}'";
        }

        [McpTool("Set the layer of a GameObject. Affects ONLY that object unless includeChildren is set — Unity's own Inspector asks; this does not, so it is stated here and reported in the result.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetLayer(
            GameObject gameObject,
            [McpDescription("Layer name")] string layer,
            [McpDescription("Also set every descendant. Default false.")] bool includeChildren = false)
        {
            int layerIndex = LayerMask.NameToLayer(layer);
            if (layerIndex == -1)
                return ToolError.NotFound("Layer", layer, suggestion: ToolName.Of(typeof(EditorTools), nameof(EditorTools.GetLayers)));

            // Children stay out by default because their layer drives physics and culling.
            var targets = includeChildren
                ? gameObject.GetComponentsInChildren<Transform>(includeInactive: true).Select(t => t.gameObject).ToArray()
                : new[] { gameObject };

            Undo.RecordObjects(targets, $"Set layer '{gameObject.name}'");
            foreach (var go in targets) go.layer = layerIndex;

            return new
            {
                gameObject = gameObject.name,
                layer,
                includeChildren,
                changed = targets.Length,
                note = includeChildren || targets.Length > 1
                    ? null
                    : "Only this object was changed. Pass includeChildren: true to include descendants.",
            };
        }

        [McpTool("Set the static flag of a GameObject.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static string SetStatic(
            GameObject gameObject,
            [McpDescription("Static state")] bool isStatic)
        {
            Undo.RecordObject(gameObject, $"Set static '{gameObject.name}'");
            gameObject.isStatic = isStatic;
            return $"Set '{gameObject.name}' static = '{isStatic}'";
        }

        // SetStaticFlags pairs its parameters with this order.
        // NavigationStatic and OffMeshLinkGeneration are obsolete but still drive legacy navmesh bakes.
#pragma warning disable 618
        private static (string name, StaticEditorFlags bit)[] s_staticFlagBits = BuildStaticFlagBits();

        private static (string name, StaticEditorFlags bit)[] BuildStaticFlagBits() =>
            new (string name, StaticEditorFlags bit)[]
        {
            ("ContributeGI", StaticEditorFlags.ContributeGI),
            ("OccluderStatic", StaticEditorFlags.OccluderStatic),
            ("OccludeeStatic", StaticEditorFlags.OccludeeStatic),
            ("BatchingStatic", StaticEditorFlags.BatchingStatic),
            ("NavigationStatic", StaticEditorFlags.NavigationStatic),
            ("OffMeshLinkGeneration", StaticEditorFlags.OffMeshLinkGeneration),
            ("ReflectionProbeStatic", StaticEditorFlags.ReflectionProbeStatic),
        };
#pragma warning restore 618

        private static string[] StaticFlagNames(StaticEditorFlags flags)
        {
            return s_staticFlagBits.Where(f => (flags & f.bit) != 0).Select(f => f.name).ToArray();
        }

        [McpTool("Read the granular StaticEditorFlags of a GameObject (ContributeGI, OccluderStatic, ...) as flag names. Complements gameobject_set_static's all-or-nothing bool.")]
        public static object GetStaticFlags(GameObject gameObject)
        {
            return new
            {
                path = ToolHelpers.GameObjectToPath(gameObject),
                isStatic = gameObject.isStatic,
                flags = StaticFlagNames(GameObjectUtility.GetStaticEditorFlags(gameObject))
            };
        }

        [McpTool("Set individual static flags (ContributeGI, OccluderStatic, OccludeeStatic, BatchingStatic, NavigationStatic, OffMeshLinkGeneration, ReflectionProbeStatic). Omit a flag to leave it unchanged. Granular alternative to gameobject_set_static.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetStaticFlags(
            GameObject gameObject,
            [McpDescription("Contribute to Global Illumination (lightmaps)")] bool? contributeGI = null,
            [McpDescription("Occluder Static (occlusion culling: can hide others)")] bool? occluderStatic = null,
            [McpDescription("Occludee Static (occlusion culling: can be hidden)")] bool? occludeeStatic = null,
            [McpDescription("Batching Static (static draw-call batching)")] bool? batchingStatic = null,
            [McpDescription("Navigation Static (legacy navmesh baking)")] bool? navigationStatic = null,
            [McpDescription("Off-Mesh Link Generation (legacy navmesh)")] bool? offMeshLinkGeneration = null,
            [McpDescription("Reflection Probe Static")] bool? reflectionProbeStatic = null,
            [McpDescription("Also apply to all descendants (incl. inactive)")] bool includeChildren = false)
        {
            // Same order as s_staticFlagBits.
            var values = new[]
            {
                contributeGI, occluderStatic, occludeeStatic, batchingStatic,
                navigationStatic, offMeshLinkGeneration, reflectionProbeStatic
            };
            if (values.All(v => v == null))
                return ToolError.InvalidArgument("Nothing to set", hint: "pass at least one flag");

            var targets = includeChildren
                ? gameObject.GetComponentsInChildren<Transform>(includeInactive: true)
                    .Select(t => t.gameObject).ToArray()
                : new[] { gameObject };

            foreach (var go in targets)
            {
                Undo.RecordObject(go, $"Set static flags '{gameObject.name}'");
                var flags = GameObjectUtility.GetStaticEditorFlags(go);
                for (int i = 0; i < values.Length; i++)
                {
                    if (values[i] == null) continue;
                    if (values[i].Value) flags |= s_staticFlagBits[i].bit;
                    else flags &= ~s_staticFlagBits[i].bit;
                }
                GameObjectUtility.SetStaticEditorFlags(go, flags);
            }

            return new
            {
                path = ToolHelpers.GameObjectToPath(gameObject),
                flags = StaticFlagNames(GameObjectUtility.GetStaticEditorFlags(gameObject)),
                childrenAffected = targets.Length - 1
            };
        }

        [McpTool("Duplicate a GameObject.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object Duplicate(
            [McpDescription("GameObject to duplicate")] GameObject gameObject)
        {
            // Object.Instantiate drops the prefab link, so duplicate an instance as Edit > Duplicate does.
            if (PrefabUtility.IsPartOfPrefabInstance(gameObject))
            {
                var selectionBefore = Selection.objects;
                try
                {
                    Selection.objects = new UnityEngine.Object[] { gameObject };
                    Unsupported.DuplicateGameObjectsUsingPasteboard();
                    var copy = Selection.activeGameObject;
                    if (copy != null && copy != gameObject)
                        return ToolHelpers.SerializeGameObjectInfo(copy);
                }
                finally
                {
                    Selection.objects = selectionBefore;
                }
            }

            var duplicate = UnityEngine.Object.Instantiate(gameObject, gameObject.transform.parent);
            duplicate.name = GameObjectUtility.GetUniqueNameForSibling(gameObject.transform.parent, gameObject.name);
            Undo.RegisterCreatedObjectUndo(duplicate, $"Duplicate '{gameObject.name}'");
            return ToolHelpers.SerializeGameObjectInfo(duplicate);
        }

        [McpTool("Change the parent of a GameObject. Omit newParent to move to scene root. Optional siblingIndex orders it among the new siblings.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static string Reparent(
            [McpDescription("GameObject to reparent")] GameObject gameObject,
            [McpDescription("New parent. Omit for scene root.")] GameObject newParent = null,
            [McpDescription("Sibling index under the new parent (0-based; -1 = last; clamped). Omit to keep the default placement.")] int? siblingIndex = null)
        {
            var newParentTransform = newParent != null ? newParent.transform : null;
            Undo.SetTransformParent(gameObject.transform, newParentTransform, $"Reparent '{gameObject.name}'");

            if (siblingIndex.HasValue)
            {
                var siblingCount = newParentTransform != null ? newParentTransform.childCount : gameObject.scene.rootCount;
                var target = siblingIndex.Value == -1
                    ? siblingCount - 1
                    : Mathf.Clamp(siblingIndex.Value, 0, siblingCount - 1);
                // Unity records child order only under a parent. At the root, undo restores it as best it can.
                if (newParentTransform != null)
                    Undo.RegisterChildrenOrderUndo(newParentTransform, $"Reparent '{gameObject.name}'");
                gameObject.transform.SetSiblingIndex(target);
            }

            var suffix = siblingIndex.HasValue ? $" at sibling index {gameObject.transform.GetSiblingIndex()}" : "";
            return $"Reparented '{gameObject.name}' to '{(newParent != null ? newParent.name : "root")}'{suffix}";
        }

        // The component family a world bounds query used.
        public enum BoundsSource { Renderer, Collider }

        [McpTool("Get the world-space bounds of a GameObject: union over active child Renderers, falling back to Colliders. Returns center/size/min/max, which source was used, and the pivot (transform position) relative to the bounds — a model whose pivot is not at its base needs pivotAboveBottom added when placing it on a surface.")]
        public static object GetBounds(GameObject gameObject)
        {
            if (!ToolHelpers.TryGetWorldBounds(gameObject, out var bounds, out var source))
                return ToolError.Conflict($"'{gameObject.name}' has no renderers or colliders to derive bounds from",
                    hint: "world bounds come from Renderer or Collider components on the object or its active children.");

            return new
            {
                center = ToolHelpers.SerializeVector3(bounds.center),
                size = ToolHelpers.SerializeVector3(bounds.size),
                min = ToolHelpers.SerializeVector3(bounds.min),
                max = ToolHelpers.SerializeVector3(bounds.max),
                source,
                pivot = ToolHelpers.SerializeVector3(gameObject.transform.position),
                pivotOffsetFromCenter = ToolHelpers.SerializeVector3(gameObject.transform.position - bounds.center),
                // How high the pivot sits above a surface the object rests on.
                pivotAboveBottom = gameObject.transform.position.y - bounds.min.y
            };
        }

        /// <summary>An axis whose half extent is at most this counts as flat (0.1 mm).</summary>
        internal const float FlatExtent = 1e-4f;

        [McpTool("Check whether a GameObject would fit at a position/rotation without overlapping colliders. Tests a box the size of the object's bounds (not its exact shape) against the scene's 3D and 2D colliders, ignoring the object itself. Surfaces the object merely rests on count as overlaps; pass a small negative padding (e.g. -0.01) to ignore them — except under a flat object (a plane, decal or sprite), which is tested as a hair-thin box, so the surface it lies on still counts. Objects with no collider are not detected.")]
        public static object CheckFit(
            GameObject gameObject,
            [McpDescription("World position to test. Omit to test where the object is now.")] Vector3? position = null,
            [McpDescription("World rotation (euler degrees) to test. Omit to keep the current rotation.")] Vector3? rotation = null,
            [McpDescription("Grow (positive) or shrink (negative) the tested box on every side, in world units.")] float padding = 0f,
            [McpDescription("Also count trigger colliders as overlaps.")] bool includeTriggers = false)
        {
            if (!ToolHelpers.TryGetWorldBounds(gameObject, out var bounds, out var source))
                return ToolError.Conflict($"'{gameObject.name}' has no renderers or colliders to derive bounds from",
                    hint: "world bounds come from Renderer or Collider components on the object or its active children.");

            var t = gameObject.transform;
            var targetPosition = position ?? t.position;
            var targetRotation = rotation.HasValue ? Quaternion.Euler(rotation.Value) : t.rotation;
            // Move the bounds to the candidate pose, turning their pivot offset by the rotation change.
            var delta = targetRotation * Quaternion.Inverse(t.rotation);
            var center = targetPosition + delta * (bounds.center - t.position);
            var halfExtents = bounds.extents + Vector3.one * padding;
            // A flat axis keeps a hair of depth under negative padding. A Plane is flat along Y, a sprite along Z.
            for (int axis = 0; axis < 3; axis++)
                if (bounds.extents[axis] <= FlatExtent) halfExtents[axis] = Mathf.Max(halfExtents[axis], 0.001f);
            if (halfExtents.x <= 0f || halfExtents.y <= 0f || halfExtents.z <= 0f)
                return ToolError.InvalidArgument($"padding {padding} shrinks the box to nothing",
                    hint: "use a padding smaller in magnitude than half the object's smallest size.");

            Physics.SyncTransforms();
            var hits = Physics.OverlapBox(center, halfExtents, delta, Physics.AllLayers,
                includeTriggers ? QueryTriggerInteraction.Collide : QueryTriggerInteraction.Ignore);
            // 2D colliders live in a separate physics world. Test the same box seen along Z.
            Physics2D.SyncTransforms();
            var hits2D = new List<Collider2D>();
            var filter2D = new ContactFilter2D { useTriggers = includeTriggers };
            Physics2D.OverlapBox(center, new Vector2(halfExtents.x, halfExtents.y) * 2f, delta.eulerAngles.z, filter2D, hits2D);
            var overlapping = hits.Where(c => c != null && !c.transform.IsChildOf(t)).Select(c => c.gameObject)
                .Concat(hits2D.Where(c => c != null && !c.transform.IsChildOf(t)).Select(c => c.gameObject))
                .Select(ToolHelpers.GameObjectToPath)
                .Distinct()
                .ToList();

            return new
            {
                fits = overlapping.Count == 0,
                overlapping,
                testedBox = new
                {
                    center = ToolHelpers.SerializeVector3(center),
                    halfExtents = ToolHelpers.SerializeVector3(halfExtents),
                    rotation = ToolHelpers.SerializeVector3(delta.eulerAngles)
                },
                boundsSource = source
            };
        }

        [McpTool("Rename a GameObject.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static string Rename(
            GameObject gameObject,
            [McpDescription("New name")] string newName)
        {
            Undo.RecordObject(gameObject, $"Rename '{gameObject.name}'");
            gameObject.name = newName;
            return $"Renamed to: '{newName}'";
        }

    }
}
