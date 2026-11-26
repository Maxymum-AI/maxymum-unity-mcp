// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Query 2D physics and set up 2D physics components.</summary>
    [McpToolGroup("Physics2D")]
    internal static partial class Physics2DTools
    {
        // Tools

        [McpTool("Cast 2D ray; returns first hit (Physics2D.Raycast).")]
        public static object Raycast(
            [McpDescription("Origin X")] float originX,
            [McpDescription("Origin Y")] float originY,
            [McpDescription("Direction X")] float directionX,
            [McpDescription("Direction Y")] float directionY,
            [McpDescription("Max distance")] float maxDistance = 1000f)
        {
            var origin = new Vector2(originX, originY);
            var dirRaw = new Vector2(directionX, directionY);
            if (dirRaw.sqrMagnitude == 0f)
                return ToolError.InvalidArgument("Ray direction cannot be zero",
                    hint: "pass a non-zero direction vector, e.g. (0, -1) for downward.");
            var direction = dirRaw.normalized;

            // Colliders follow transforms only on a step or a sync, and autoSyncTransforms is off by default.
            // Without this sync a query right after a move tests the old pose.
            Physics2D.SyncTransforms();
            var hit = Physics2D.Raycast(origin, direction, maxDistance);
            if (hit.collider == null)
                return new { hit = false };

            return new
            {
                hit = true,
                point = SerializeVector2(hit.point),
                normal = SerializeVector2(hit.normal),
                distance = hit.distance,
                gameObject = hit.collider.gameObject.name,
                gameObjectPath = ToolHelpers.GameObjectToPath(hit.collider.gameObject),
                collider = hit.collider.GetType().Name,
                tag = hit.collider.tag
            };
        }

        [McpTool("Return all 2D colliders in box (Physics2D.OverlapBoxAll).")]
        public static object OverlapBox(
            [McpDescription("Center X")] float centerX,
            [McpDescription("Center Y")] float centerY,
            [McpDescription("Size X (full width)")] float sizeX,
            [McpDescription("Size Y (full height)")] float sizeY,
            [McpDescription("Rotation in degrees")] float angle = 0f)
        {
            if (sizeX <= 0 || sizeY <= 0)
                return ToolError.InvalidArgument("size", $"({sizeX},{sizeY})", hint: "both sizeX and sizeY must be > 0");

            Physics2D.SyncTransforms(); // see the first query in this file
            var hits = Physics2D.OverlapBoxAll(new Vector2(centerX, centerY), new Vector2(sizeX, sizeY), angle);
            return BuildHitList(hits);
        }

        [McpTool("Return all 2D colliders in circle (Physics2D.OverlapCircleAll).")]
        public static object OverlapCircle(
            [McpDescription("Center X")] float centerX,
            [McpDescription("Center Y")] float centerY,
            [McpDescription("Radius")] float radius)
        {
            if (radius <= 0)
                return ToolError.InvalidArgument("radius", radius, hint: "radius must be > 0");
            Physics2D.SyncTransforms(); // see the first query in this file
            var hits = Physics2D.OverlapCircleAll(new Vector2(centerX, centerY), radius);
            return BuildHitList(hits);
        }

        [McpTool("Add Rigidbody2D to GameObject with optional config.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object AddRigidbody(
            GameObject gameObject,
            [McpDescription("'Dynamic', 'Kinematic', or 'Static'")] string bodyType = "Dynamic",
            [McpDescription("Mass (Dynamic only)")] float mass = 1f,
            [McpDescription("Linear drag")] float drag = 0f,
            [McpDescription("Angular drag")] float angularDrag = 0.05f,
            [McpDescription("Gravity scale (1=full, 0=none)")] float gravityScale = 1f,
            [McpDescription("Freeze rotation around Z")] bool freezeRotation = false)
        {
            // Not ??, which skips Unity's overloaded == and sees a destroyed component as live.
            var rb = gameObject.GetComponent<Rigidbody2D>();
            if (rb == null) rb = Undo.AddComponent<Rigidbody2D>(gameObject);
            else Undo.RecordObject(rb, "Configure Rigidbody2D");

            if (!System.Enum.TryParse<RigidbodyType2D>(bodyType, ignoreCase: true, out var bt))
                return ToolError.InvalidArgument("bodyType", bodyType,
                    allowed: new[] { "Dynamic", "Kinematic", "Static" });
            rb.bodyType = bt;
            rb.mass = mass;
#pragma warning disable CS0618 // drag/angularDrag obsolete in Unity 6 — kept for 2021.3+ compat.
            rb.drag = drag;
            rb.angularDrag = angularDrag;
#pragma warning restore CS0618
            rb.gravityScale = gravityScale;
            rb.freezeRotation = freezeRotation;

            return new
            {
                bodyType = rb.bodyType,
                mass = rb.mass,
                gravityScale = rb.gravityScale
            };
        }

        [McpTool("Add 2D collider (Box/Circle/Capsule/Polygon) to GameObject.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object AddCollider(
            GameObject gameObject,
            [McpDescription("'Box', 'Circle', 'Capsule', 'Polygon'")] string colliderType,
            [McpDescription("Make it a trigger")] bool isTrigger = false)
        {
            Collider2D collider;
            switch (colliderType?.ToLowerInvariant())
            {
                case "box": collider = Undo.AddComponent<BoxCollider2D>(gameObject); break;
                case "circle": collider = Undo.AddComponent<CircleCollider2D>(gameObject); break;
                case "capsule": collider = Undo.AddComponent<CapsuleCollider2D>(gameObject); break;
                case "polygon": collider = Undo.AddComponent<PolygonCollider2D>(gameObject); break;
                default:
                    return ToolError.InvalidArgument("colliderType", colliderType,
                        allowed: new[] { "Box", "Circle", "Capsule", "Polygon" });
            }
            collider.isTrigger = isTrigger;

            return new
            {
                type = collider.GetType().Name,
                isTrigger = collider.isTrigger
            };
        }

        [McpTool("Return Physics2D settings (gravity, default material, queries).")]
        public static object GetSettings()
        {
            return new
            {
                gravity = SerializeVector2(Physics2D.gravity),
                queriesHitTriggers = Physics2D.queriesHitTriggers,
                queriesStartInColliders = Physics2D.queriesStartInColliders,
                positionIterations = Physics2D.positionIterations,
                velocityIterations = Physics2D.velocityIterations,
                defaultContactOffset = Physics2D.defaultContactOffset,
                bounceThreshold = Physics2D.bounceThreshold
            };
        }

        [McpTool("Set 2D physics gravity vector (default (0, -9.81)).", RequiresApproval = true)]
        public static string SetGravity(
            [McpDescription("Gravity X")] float gravityX,
            [McpDescription("Gravity Y")] float gravityY)
        {
            Physics2D.gravity = new Vector2(gravityX, gravityY);
            return $"Set Physics2D gravity to ({gravityX}, {gravityY})";
        }

        // Layer collision matrix

        [McpTool("Set whether two layers collide in 2D physics. Layers accept a name or index.", RequiresApproval = true)]
        public static object SetLayerCollision(
            [McpDescription("Layer A (name or 0-31 index)")] string layerA,
            [McpDescription("Layer B (name or 0-31 index)")] string layerB,
            [McpDescription("Whether the two layers should collide")] bool shouldCollide)
        {
            if (!TryResolveLayer(layerA, out int a, out var ea)) return ea;
            if (!TryResolveLayer(layerB, out int b, out var eb)) return eb;
            // The collision matrix has no Undo support.
            Physics2D.IgnoreLayerCollision(a, b, !shouldCollide);
            return new { layerA = LayerMask.LayerToName(a), layerB = LayerMask.LayerToName(b), shouldCollide };
        }

        [McpTool("Get the 2D physics layer collision matrix as the list of colliding layer-name pairs.")]
        public static object GetLayerCollisionMatrix()
        {
            var pairs = new System.Collections.Generic.List<object>();
            for (int i = 0; i < 32; i++)
            {
                if (string.IsNullOrEmpty(LayerMask.LayerToName(i))) continue;
                for (int j = i; j < 32; j++)
                {
                    if (string.IsNullOrEmpty(LayerMask.LayerToName(j))) continue;
                    if (!Physics2D.GetIgnoreLayerCollision(i, j))
                        pairs.Add(new { a = LayerMask.LayerToName(i), b = LayerMask.LayerToName(j) });
                }
            }
            return new { collidingPairs = pairs };
        }

        // Helpers

        private static bool TryResolveLayer(string layer, out int index, out McpToolResult err)
        {
            err = null;
            if (int.TryParse(layer, out index))
            {
                if (index < 0 || index > 31)
                {
                    err = ToolError.InvalidArgument("layer", layer, hint: "layer index must be 0-31.");
                    return false;
                }
                return true;
            }
            index = LayerMask.NameToLayer(layer);
            if (index < 0)
            {
                err = ToolError.NotFound("Layer", layer,
                    hint: $"Call {ToolName.Of(typeof(EditorTools), nameof(EditorTools.GetLayers))} for the layers that exist, or create one with {ToolName.Of(typeof(LayerTools), nameof(LayerTools.Create))}.");
                return false;
            }
            return true;
        }

        [McpTool("Cast 2D ray and return ALL hits sorted by distance (Physics2D.RaycastAll).")]
        public static object RaycastAll(
            [McpDescription("Origin X")] float originX,
            [McpDescription("Origin Y")] float originY,
            [McpDescription("Direction X")] float directionX,
            [McpDescription("Direction Y")] float directionY,
            [McpDescription("Max distance")] float maxDistance = 1000f,
            [McpDescription("Max hits returned")] [McpRange(1, 100)] int maxHits = 20)
        {
            var direction = new Vector2(directionX, directionY);
            if (direction.sqrMagnitude == 0f)
                return ToolError.InvalidArgument("Ray direction cannot be zero",
                    hint: "pass a non-zero direction vector, e.g. (0, -1) for downward.");

            Physics2D.SyncTransforms(); // see the first query in this file
            var hits = Physics2D.RaycastAll(new Vector2(originX, originY), direction.normalized, maxDistance)
                .Where(h => h.collider != null)
                .OrderBy(h => h.distance)
                .ToArray();

            return new
            {
                count = System.Math.Min(hits.Length, maxHits),
                truncated = hits.Length > maxHits,
                hits = hits.Take(maxHits).Select(h => new
                {
                    point = SerializeVector2(h.point),
                    normal = SerializeVector2(h.normal),
                    distance = h.distance,
                    fraction = h.fraction,
                    gameObject = h.collider.gameObject.name,
                    gameObjectPath = ToolHelpers.GameObjectToPath(h.collider.gameObject),
                    collider = h.collider.GetType().Name,
                    tag = h.collider.tag
                }).ToArray()
            };
        }

        [McpTool("Current 2D physics contacts touching a GameObject's colliders (Rigidbody2D/Collider2D.GetContacts). Contacts only exist while the simulation runs — edit mode honestly reports 0.")]
        public static object GetContacts(
            GameObject gameObject,
            [McpDescription("Only contacts on this layer (name or 0-31 index). Omit for all.")] string layerFilter = null)
        {
            var contactFilter = default(ContactFilter2D);
            contactFilter.useTriggers = false;
            if (layerFilter != null)
            {
                if (!TryResolveLayer(layerFilter, out var layerIndex, out var layerError)) return layerError;
                contactFilter.SetLayerMask(1 << layerIndex);
            }
            else
            {
                contactFilter.ClearLayerMask();
            }

            var contacts = new System.Collections.Generic.List<ContactPoint2D>();
            if (gameObject.TryGetComponent<Rigidbody2D>(out var body))
            {
                body.GetContacts(contactFilter, contacts);
            }
            else
            {
                var buffer = new System.Collections.Generic.List<ContactPoint2D>();
                foreach (var collider in gameObject.GetComponents<Collider2D>())
                {
                    buffer.Clear();
                    collider.GetContacts(contactFilter, buffer);
                    contacts.AddRange(buffer);
                }
            }

            return new
            {
                isPlaying = EditorApplication.isPlaying,
                contactCount = contacts.Count,
                note = EditorApplication.isPlaying
                    ? null
                    : "Contacts only exist while the 2D physics simulation runs (play mode); edit mode reports 0.",
                contacts = contacts.Take(50).Select(contact =>
                {
                    // Query types differ on which side is collider, so other is whichever side is not the queried GameObject.
                    var other = contact.collider != null && contact.collider.gameObject == gameObject
                        ? contact.otherCollider
                        : contact.collider;
                    return new
                    {
                        otherGameObject = other != null ? other.gameObject.name : null,
                        otherGameObjectPath = other != null ? ToolHelpers.GameObjectToPath(other.gameObject) : null,
                        otherCollider = other != null ? other.GetType().Name : null,
                        point = SerializeVector2(contact.point),
                        normal = SerializeVector2(contact.normal),
                        normalImpulse = contact.normalImpulse,
                        tangentImpulse = contact.tangentImpulse,
                        separation = contact.separation,
                        relativeVelocity = SerializeVector2(contact.relativeVelocity)
                    };
                }).ToList()
            };
        }

        private static object SerializeVector2(Vector2 v)
            => new { x = v.x, y = v.y };

        private static object BuildHitList(Collider2D[] hits)
        {
            var colliders = hits
                .Where(c => c != null)
                .Select(c => new
                {
                    gameObject = c.gameObject.name,
                    gameObjectPath = ToolHelpers.GameObjectToPath(c.gameObject),
                    collider = c.GetType().Name,
                    isTrigger = c.isTrigger,
                    tag = c.tag
                })
                .ToList();
            return new
            {
                count = colliders.Count,
                colliders
            };
        }
    }
}
