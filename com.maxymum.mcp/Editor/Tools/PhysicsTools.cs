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
// Collider ids are EntityId on 6000.5 and newer and an int instance id before. Both work with == and as HashSet keys, so the code below is the same.
#if UNITY_6000_5_OR_NEWER
using ColliderId = UnityEngine.EntityId;
#else
using ColliderId = System.Int32;
#endif

namespace Maxymum.Mcp.Tools
{
    [McpToolGroup("Physics3D")]
    internal static partial class PhysicsTools
    {
        [McpTool("Cast ray and return hit info (Physics.Raycast).")]
        public static object Raycast(
            [McpDescription("Origin X")] float originX,
            [McpDescription("Origin Y")] float originY,
            [McpDescription("Origin Z")] float originZ,
            [McpDescription("Direction X")] float directionX,
            [McpDescription("Direction Y")] float directionY,
            [McpDescription("Direction Z")] float directionZ,
            [McpDescription("Max distance")] float maxDistance = 1000f,
            [McpDescription("Layers to hit, by name or index; omit for Unity's default (all but Ignore Raycast)")] string[] layers = null,
            [McpDescription("Trigger colliders: 'UseGlobal' (the Physics setting), 'Ignore' or 'Collide'")] string triggers = "UseGlobal")
        {
            if (!TryQueryFilter(layers, triggers, out var mask, out var queryTriggers, out var filterError)) return filterError;
            var origin = new Vector3(originX, originY, originZ);
            var dirRaw = new Vector3(directionX, directionY, directionZ);
            if (dirRaw.sqrMagnitude == 0f)
                return ToolError.InvalidArgument("Ray direction cannot be zero",
                    hint: "pass a non-zero direction vector, e.g. (0, -1, 0) for downward.");
            var direction = dirRaw.normalized;

            // Colliders follow transforms only on a step or a sync, and autoSyncTransforms is off by default.
            // Without this sync a query right after a move tests the old pose.
            Physics.SyncTransforms();
            if (Physics.Raycast(origin, direction, out RaycastHit hit, maxDistance, mask, queryTriggers))
            {
                return new
                {
                    hit = true,
                    point = ToolHelpers.SerializeVector3(hit.point),
                    normal = ToolHelpers.SerializeVector3(hit.normal),
                    distance = hit.distance,
                    gameObject = hit.collider.gameObject.name,
                    gameObjectPath = ToolHelpers.GameObjectToPath(hit.collider.gameObject),
                    collider = hit.collider.GetType().Name,
                    tag = hit.collider.tag
                };
            }
            else
            {
                return new { hit = false };
            }
        }

        // The hit shape every ray and shape cast returns.
        static object SerializeHit(RaycastHit hit) => new
        {
            point = ToolHelpers.SerializeVector3(hit.point),
            normal = ToolHelpers.SerializeVector3(hit.normal),
            distance = hit.distance,
            gameObject = hit.collider.gameObject.name,
            gameObjectPath = ToolHelpers.GameObjectToPath(hit.collider.gameObject),
            collider = hit.collider.GetType().Name,
            tag = hit.collider.tag
        };

        static object SerializeHits(RaycastHit[] hits, int maxHits)
        {
            System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            return new
            {
                count = System.Math.Min(hits.Length, maxHits),
                truncated = hits.Length > maxHits,
                hits = hits.Take(maxHits).Select(SerializeHit).ToArray()
            };
        }

        // Every query takes a layer mask and a trigger choice, so a ground check can skip the player's own collider or a trigger volume.
        static bool TryQueryFilter(string[] layers, string triggers, out int mask, out QueryTriggerInteraction queryTriggers, out McpToolResult error)
        {
            mask = Physics.DefaultRaycastLayers;
            queryTriggers = QueryTriggerInteraction.UseGlobal;
            error = null;
            if (layers != null && layers.Length > 0)
            {
                mask = 0;
                foreach (var layer in layers)
                {
                    int index;
                    if (int.TryParse(layer, out index))
                    {
                        if (index < 0 || index > 31)
                        {
                            error = ToolError.InvalidArgument("layers", layer, hint: "A layer index is 0-31.");
                            return false;
                        }
                    }
                    else if ((index = LayerMask.NameToLayer(layer)) < 0)
                    {
                        error = ToolError.NotFound("Layer", layer,
                            hint: $"Call {ToolName.Of(typeof(EditorTools), nameof(EditorTools.GetLayers))} for the layers that exist.");
                        return false;
                    }
                    mask |= 1 << index;
                }
            }
            if (!string.IsNullOrEmpty(triggers))
            {
                var names = new[] { "UseGlobal", "Ignore", "Collide" };
                var known = names.FirstOrDefault(n => string.Equals(n, triggers, System.StringComparison.OrdinalIgnoreCase));
                if (known == null)
                {
                    error = ToolError.InvalidArgument("triggers", triggers, allowed: names);
                    return false;
                }
                queryTriggers = (QueryTriggerInteraction)System.Enum.Parse(typeof(QueryTriggerInteraction), known);
            }
            return true;
        }

        static McpToolResult ValidateDirection(Vector3 direction)
        {
            if (direction.sqrMagnitude == 0f)
                return ToolError.InvalidArgument("Direction cannot be zero",
                    hint: "pass a non-zero direction vector, e.g. (0, -1, 0) for downward.");
            return null;
        }

        [McpTool("Cast ray and return ALL hits sorted by distance (Physics.RaycastAll) — see everything along a line, not just the first thing.")]
        public static object RaycastAll(
            [McpDescription("Origin X")] float originX,
            [McpDescription("Origin Y")] float originY,
            [McpDescription("Origin Z")] float originZ,
            [McpDescription("Direction X")] float directionX,
            [McpDescription("Direction Y")] float directionY,
            [McpDescription("Direction Z")] float directionZ,
            [McpDescription("Max distance")] float maxDistance = 1000f,
            [McpDescription("Max hits returned")] [McpRange(1, 100)] int maxHits = 20,
            [McpDescription("Layers to hit, by name or index; omit for Unity's default (all but Ignore Raycast)")] string[] layers = null,
            [McpDescription("Trigger colliders: 'UseGlobal' (the Physics setting), 'Ignore' or 'Collide'")] string triggers = "UseGlobal")
        {
            if (!TryQueryFilter(layers, triggers, out var mask, out var queryTriggers, out var filterError)) return filterError;
            var direction = new Vector3(directionX, directionY, directionZ);
            var directionError = ValidateDirection(direction);
            if (directionError != null) return directionError;

            Physics.SyncTransforms(); // see the first query in this file
            var hits = Physics.RaycastAll(new Vector3(originX, originY, originZ), direction.normalized, maxDistance, mask, queryTriggers);
            return SerializeHits(hits, maxHits);
        }

        [McpTool("Linecast between two points (Physics.Linecast) — 'is there anything between A and B?'.")]
        public static object Linecast(
            [McpDescription("Start X")] float startX,
            [McpDescription("Start Y")] float startY,
            [McpDescription("Start Z")] float startZ,
            [McpDescription("End X")] float endX,
            [McpDescription("End Y")] float endY,
            [McpDescription("End Z")] float endZ,
            [McpDescription("Layers to hit, by name or index; omit for Unity's default (all but Ignore Raycast)")] string[] layers = null,
            [McpDescription("Trigger colliders: 'UseGlobal' (the Physics setting), 'Ignore' or 'Collide'")] string triggers = "UseGlobal")
        {
            if (!TryQueryFilter(layers, triggers, out var mask, out var queryTriggers, out var filterError)) return filterError;

            var start = new Vector3(startX, startY, startZ);
            var end = new Vector3(endX, endY, endZ);
            if ((end - start).sqrMagnitude == 0f)
                return ToolError.InvalidArgument("Start and end are the same point");

            Physics.SyncTransforms(); // see the first query in this file
            if (Physics.Linecast(start, end, out var hit, mask, queryTriggers))
                return new { hit = true, detail = SerializeHit(hit) };
            return new { hit = false };
        }

        [McpTool("Sphere-shaped cast (Physics.SphereCastAll) — 'what would a moving sphere of this radius hit?'. All hits sorted by distance.")]
        public static object SphereCast(
            [McpDescription("Origin X")] float originX,
            [McpDescription("Origin Y")] float originY,
            [McpDescription("Origin Z")] float originZ,
            [McpDescription("Direction X")] float directionX,
            [McpDescription("Direction Y")] float directionY,
            [McpDescription("Direction Z")] float directionZ,
            [McpDescription("Sphere radius")] float radius,
            [McpDescription("Max distance")] float maxDistance = 1000f,
            [McpDescription("Max hits returned")] [McpRange(1, 100)] int maxHits = 20,
            [McpDescription("Layers to hit, by name or index; omit for Unity's default (all but Ignore Raycast)")] string[] layers = null,
            [McpDescription("Trigger colliders: 'UseGlobal' (the Physics setting), 'Ignore' or 'Collide'")] string triggers = "UseGlobal")
        {
            if (!TryQueryFilter(layers, triggers, out var mask, out var queryTriggers, out var filterError)) return filterError;
            if (radius <= 0f)
                return ToolError.InvalidArgument("radius", radius, hint: "must be > 0");
            var direction = new Vector3(directionX, directionY, directionZ);
            var directionError = ValidateDirection(direction);
            if (directionError != null) return directionError;

            Physics.SyncTransforms(); // see the first query in this file
            var hits = Physics.SphereCastAll(new Vector3(originX, originY, originZ), radius, direction.normalized, maxDistance, mask, queryTriggers);
            return SerializeHits(hits, maxHits);
        }

        [McpTool("Box-shaped cast (Physics.BoxCastAll). All hits sorted by distance.")]
        public static object BoxCast(
            [McpDescription("Center X")] float centerX,
            [McpDescription("Center Y")] float centerY,
            [McpDescription("Center Z")] float centerZ,
            [McpDescription("Half extent X")] float halfExtentX,
            [McpDescription("Half extent Y")] float halfExtentY,
            [McpDescription("Half extent Z")] float halfExtentZ,
            [McpDescription("Direction X")] float directionX,
            [McpDescription("Direction Y")] float directionY,
            [McpDescription("Direction Z")] float directionZ,
            [McpDescription("Box rotation euler X")] float eulerX = 0f,
            [McpDescription("Box rotation euler Y")] float eulerY = 0f,
            [McpDescription("Box rotation euler Z")] float eulerZ = 0f,
            [McpDescription("Max distance")] float maxDistance = 1000f,
            [McpDescription("Max hits returned")] [McpRange(1, 100)] int maxHits = 20,
            [McpDescription("Layers to hit, by name or index; omit for Unity's default (all but Ignore Raycast)")] string[] layers = null,
            [McpDescription("Trigger colliders: 'UseGlobal' (the Physics setting), 'Ignore' or 'Collide'")] string triggers = "UseGlobal")
        {
            if (!TryQueryFilter(layers, triggers, out var mask, out var queryTriggers, out var filterError)) return filterError;
            if (halfExtentX <= 0f || halfExtentY <= 0f || halfExtentZ <= 0f)
                return ToolError.InvalidArgument("Half extents must all be > 0");
            var direction = new Vector3(directionX, directionY, directionZ);
            var directionError = ValidateDirection(direction);
            if (directionError != null) return directionError;

            Physics.SyncTransforms(); // see the first query in this file
            var hits = Physics.BoxCastAll(
                new Vector3(centerX, centerY, centerZ),
                new Vector3(halfExtentX, halfExtentY, halfExtentZ),
                direction.normalized,
                Quaternion.Euler(eulerX, eulerY, eulerZ),
                maxDistance, mask, queryTriggers);
            return SerializeHits(hits, maxHits);
        }

        [McpTool("Capsule-shaped cast (Physics.CapsuleCastAll) — the character-controller-shaped 'where would I get stuck?'. All hits sorted by distance.")]
        public static object CapsuleCast(
            [McpDescription("Capsule sphere-1 center X")] float point1X,
            [McpDescription("Capsule sphere-1 center Y")] float point1Y,
            [McpDescription("Capsule sphere-1 center Z")] float point1Z,
            [McpDescription("Capsule sphere-2 center X")] float point2X,
            [McpDescription("Capsule sphere-2 center Y")] float point2Y,
            [McpDescription("Capsule sphere-2 center Z")] float point2Z,
            [McpDescription("Capsule radius")] float radius,
            [McpDescription("Direction X")] float directionX,
            [McpDescription("Direction Y")] float directionY,
            [McpDescription("Direction Z")] float directionZ,
            [McpDescription("Max distance")] float maxDistance = 1000f,
            [McpDescription("Max hits returned")] [McpRange(1, 100)] int maxHits = 20,
            [McpDescription("Layers to hit, by name or index; omit for Unity's default (all but Ignore Raycast)")] string[] layers = null,
            [McpDescription("Trigger colliders: 'UseGlobal' (the Physics setting), 'Ignore' or 'Collide'")] string triggers = "UseGlobal")
        {
            if (!TryQueryFilter(layers, triggers, out var mask, out var queryTriggers, out var filterError)) return filterError;
            if (radius <= 0f)
                return ToolError.InvalidArgument("radius", radius, hint: "must be > 0");
            var direction = new Vector3(directionX, directionY, directionZ);
            var directionError = ValidateDirection(direction);
            if (directionError != null) return directionError;

            Physics.SyncTransforms(); // see the first query in this file
            var hits = Physics.CapsuleCastAll(
                new Vector3(point1X, point1Y, point1Z),
                new Vector3(point2X, point2Y, point2Z),
                radius,
                direction.normalized,
                maxDistance, mask, queryTriggers);
            return SerializeHits(hits, maxHits);
        }

        [McpTool("Find all colliders within a sphere (Physics.OverlapSphere).")]
        public static object OverlapSphere(
            [McpDescription("Center X")] float x,
            [McpDescription("Center Y")] float y,
            [McpDescription("Center Z")] float z,
            [McpDescription("Radius")] float radius,
            [McpDescription("Layers to hit, by name or index; omit for Unity's default (all but Ignore Raycast)")] string[] layers = null,
            [McpDescription("Trigger colliders: 'UseGlobal' (the Physics setting), 'Ignore' or 'Collide'")] string triggers = "UseGlobal")
        {
            if (!TryQueryFilter(layers, triggers, out var mask, out var queryTriggers, out var filterError)) return filterError;

            Physics.SyncTransforms(); // see the first query in this file
            return Physics.OverlapSphere(new Vector3(x, y, z), radius, mask, queryTriggers)
                .Select(col => new
                {
                    gameObject = col.gameObject.name,
                    path = ToolHelpers.GameObjectToPath(col.gameObject),
                    colliderType = col.GetType().Name,
                    tag = col.tag
                })
                .ToArray();
        }

        [McpTool("Find all colliders within a box (Physics.OverlapBox).")]
        public static object OverlapBox(
            [McpDescription("Center X")] float centerX,
            [McpDescription("Center Y")] float centerY,
            [McpDescription("Center Z")] float centerZ,
            [McpDescription("Half extent X")] float halfExtentX,
            [McpDescription("Half extent Y")] float halfExtentY,
            [McpDescription("Half extent Z")] float halfExtentZ,
            [McpDescription("Layers to hit, by name or index; omit for Unity's default (all but Ignore Raycast)")] string[] layers = null,
            [McpDescription("Trigger colliders: 'UseGlobal' (the Physics setting), 'Ignore' or 'Collide'")] string triggers = "UseGlobal")
        {
            if (!TryQueryFilter(layers, triggers, out var mask, out var queryTriggers, out var filterError)) return filterError;
            Physics.SyncTransforms(); // see the first query in this file
            return Physics.OverlapBox(
                    new Vector3(centerX, centerY, centerZ),
                    new Vector3(halfExtentX, halfExtentY, halfExtentZ),
                    Quaternion.identity, mask, queryTriggers)
                .Select(col => new
                {
                    gameObject = col.gameObject.name,
                    path = ToolHelpers.GameObjectToPath(col.gameObject),
                    colliderType = col.GetType().Name,
                    tag = col.tag
                })
                .ToArray();
        }

        [McpTool("Get Physics project settings (gravity, defaults, etc.)")]
        public static object GetSettings()
        {
            return new
            {
                gravity = ToolHelpers.SerializeVector3(Physics.gravity),
                defaultSolverIterations = Physics.defaultSolverIterations,
                defaultSolverVelocityIterations = Physics.defaultSolverVelocityIterations,
                bounceThreshold = Physics.bounceThreshold,
                defaultContactOffset = Physics.defaultContactOffset,
                sleepThreshold = Physics.sleepThreshold,
                queriesHitTriggers = Physics.queriesHitTriggers,
                queriesHitBackfaces = Physics.queriesHitBackfaces,
                autoSimulation = Physics.simulationMode
            };
        }

        [McpTool("Set physics gravity vector.", RequiresApproval = true)]
        public static string SetGravity(
            [McpDescription("Gravity X")] float x,
            [McpDescription("Gravity Y (default -9.81)")] float y,
            [McpDescription("Gravity Z")] float z)
        {
            // Physics.gravity has no Undo support.
            Physics.gravity = new Vector3(x, y, z);
            return $"Set gravity to ({x}, {y}, {z})";
        }

        [McpTool("Add Rigidbody to GameObject with config.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object AddRigidbody(
            GameObject gameObject,
            [McpDescription("Mass")] float mass = 1f,
            [McpDescription("Gravity affects this body")] bool useGravity = true,
            [McpDescription("Kinematic")] bool isKinematic = false)
        {
            // AddComponent returns null for a second Rigidbody.
            if (gameObject.GetComponent<Rigidbody>() != null)
                return ToolError.Conflict($"'{gameObject.name}' already has a Rigidbody.",
                    hint: "change it with component_set_property (m_Mass, m_UseGravity, m_IsKinematic). Nothing was added.");
            var rb = Undo.AddComponent<Rigidbody>(gameObject);
            rb.mass = mass;
            rb.useGravity = useGravity;
            rb.isKinematic = isKinematic;
            return $"Added Rigidbody (mass={mass}, gravity={useGravity}, kinematic={isKinematic})";
        }

        [McpTool("Add collider to GameObject (Box, Sphere, Capsule, or Mesh).", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object AddCollider(
            GameObject gameObject,
            [McpDescription("'Box', 'Sphere', 'Capsule', or 'Mesh'")] string colliderType,
            [McpDescription("Make it a trigger")] bool isTrigger = false)
        {
            Collider collider;
            switch (colliderType.ToLower())
            {
                case "box":
                    collider = Undo.AddComponent<BoxCollider>(gameObject);
                    break;
                case "sphere":
                    collider = Undo.AddComponent<SphereCollider>(gameObject);
                    break;
                case "capsule":
                    collider = Undo.AddComponent<CapsuleCollider>(gameObject);
                    break;
                case "mesh":
                    collider = Undo.AddComponent<MeshCollider>(gameObject);
                    break;
                default:
                    return ToolError.InvalidArgument("colliderType", colliderType,
                        allowed: new[] { "Box", "Sphere", "Capsule", "Mesh" });
            }

            collider.isTrigger = isTrigger;
            return $"Added {colliderType}Collider (trigger={isTrigger})";
        }

        // Layer collision matrix

        [McpTool("Set whether two layers collide in 3D physics. Layers accept a name or index.", RequiresApproval = true)]
        public static object SetLayerCollision(
            [McpDescription("Layer A (name or 0-31 index)")] string layerA,
            [McpDescription("Layer B (name or 0-31 index)")] string layerB,
            [McpDescription("Whether the two layers should collide")] bool shouldCollide)
        {
            if (!TryResolveLayer(layerA, out int a, out var ea)) return ea;
            if (!TryResolveLayer(layerB, out int b, out var eb)) return eb;
            // The collision matrix has no Undo support.
            Physics.IgnoreLayerCollision(a, b, !shouldCollide);
            return new { layerA = LayerMask.LayerToName(a), layerB = LayerMask.LayerToName(b), shouldCollide };
        }

        [McpTool("Get the 3D physics layer collision matrix as the list of colliding layer-name pairs.")]
        public static object GetLayerCollisionMatrix()
        {
            var pairs = new System.Collections.Generic.List<object>();
            for (int i = 0; i < 32; i++)
            {
                if (string.IsNullOrEmpty(LayerMask.LayerToName(i))) continue;
                for (int j = i; j < 32; j++)
                {
                    if (string.IsNullOrEmpty(LayerMask.LayerToName(j))) continue;
                    if (!Physics.GetIgnoreLayerCollision(i, j))
                        pairs.Add(new { a = LayerMask.LayerToName(i), b = LayerMask.LayerToName(j) });
                }
            }
            return new { collidingPairs = pairs };
        }

        // Contact recorder

        [McpTool("Record physics contacts (Physics.ContactEvent) for N seconds during play mode, aggregated per collider pair: points, normals, max impulse, enter/stay/exit tallies. For 'falls through floor' / 'hits the wrong thing' debugging.")]
        public static async System.Threading.Tasks.Task<object> RecordContacts(
            [McpDescription("Seconds to record")] [McpRange(1f, 30f)] float durationSeconds = 5f,
            [McpDescription("Only contact pairs involving this GameObject (or its children). Omit for all.")] GameObject filter = null,
            System.Threading.CancellationToken cancellationToken = default)
        {
            if (!EditorApplication.isPlaying)
                return ToolError.WrongMode("play mode", "edit mode",
                    hint: "contacts only exist while the simulation runs — enter play mode first via editor_play");

            // Unity makes contact points only where one collider has providesContacts. Turn it on, restore it in finally.
            var instrumented = new System.Collections.Generic.List<(Collider collider, bool previous)>();
            var collidersToInstrument = filter != null
                ? filter.GetComponentsInChildren<Collider>(true)
                : ObjectFindCompat.All<Collider>(FindObjectsInactive.Exclude);
            foreach (var collider in collidersToInstrument)
            {
                if (collider.providesContacts) continue;
                instrumented.Add((collider, false));
                collider.providesContacts = true;
            }

            var filterIds = new System.Collections.Generic.HashSet<ColliderId>();
            if (filter != null)
                foreach (var collider in filter.GetComponentsInChildren<Collider>(true))
#if UNITY_6000_5_OR_NEWER
                    filterIds.Add(collider.GetEntityId());
#else
                    filterIds.Add(collider.GetInstanceID());
#endif

            var pairs = new System.Collections.Generic.Dictionary<(ColliderId, ColliderId), ContactPairRecord>();
            var droppedPairs = 0;
            const int maxPairs = 100;

            void OnContacts(PhysicsScene scene, Unity.Collections.NativeArray<ContactPairHeader>.ReadOnly headers)
            {
                // NativeArray contents are transient, so copy everything inside the callback.
                for (var h = 0; h < headers.Length; h++)
                {
                    var header = headers[h];
                    for (var p = 0; p < header.pairCount; p++)
                    {
                        ref readonly var pair = ref header.GetContactPair(p);
#if UNITY_6000_5_OR_NEWER
                        ColliderId idA = pair.colliderEntityId;
                        ColliderId idB = pair.otherColliderEntityId;
#else
                        // The EntityId replacements for these accessors are missing on 6000.0.
#pragma warning disable 618
                        var idA = pair.colliderInstanceID;
                        var idB = pair.otherColliderInstanceID;
#pragma warning restore 618
#endif
                        if (filterIds.Count > 0 && !filterIds.Contains(idA) && !filterIds.Contains(idB))
                            continue;

                        var key = idA < idB ? (idA, idB) : (idB, idA);
                        if (!pairs.TryGetValue(key, out var record))
                        {
                            if (pairs.Count >= maxPairs) { droppedPairs++; continue; }
                            record = new ContactPairRecord
                            {
                                PathA = PathForColliderId(idA),
                                PathB = PathForColliderId(idB),
                                FrameFirstSeen = Time.frameCount
                            };
                            pairs[key] = record;
                        }

                        record.FrameLastSeen = Time.frameCount;
                        if (pair.isCollisionEnter) record.EnterCount++;
                        else if (pair.isCollisionExit) record.ExitCount++;
                        else record.StayCount++;

                        var pointCount = (int)pair.contactCount;
                        record.ContactPointCount += pointCount;
                        for (var c = 0; c < pointCount; c++)
                        {
                            ref readonly var point = ref pair.GetContactPoint(c);
                            if (record.FirstPoint == null)
                            {
                                record.FirstPoint = point.position;
                                record.FirstNormal = point.normal;
                            }
                            var impulse = point.impulse.magnitude;
                            if (impulse > record.MaxImpulse) record.MaxImpulse = impulse;
                        }
                        if (pointCount == 0)
                        {
                            var sum = pair.impulseSum.magnitude;
                            if (sum > record.MaxImpulse) record.MaxImpulse = sum;
                        }
                    }
                }
            }

            var startFrame = Time.frameCount;
            var start = EditorApplication.timeSinceStartup;
            Physics.ContactEvent += OnContacts;
            try
            {
                while (EditorApplication.timeSinceStartup - start < durationSeconds
                       && EditorApplication.isPlaying)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await System.Threading.Tasks.Task.Yield();
                }
            }
            finally
            {
                Physics.ContactEvent -= OnContacts;
                foreach (var (collider, previous) in instrumented)
                    if (collider != null) collider.providesContacts = previous;
            }

            return new
            {
                durationSeconds,
                framesObserved = Time.frameCount - startFrame,
                simulationMode = Physics.simulationMode,
                simulationWarning = Physics.simulationMode == SimulationMode.Script
                    ? "Physics.simulationMode is Script — no automatic simulation steps, so contact events likely never fired."
                    : null,
                collidersInstrumented = instrumented.Count,
                pairCount = pairs.Count,
                droppedPairs,
                pairs = pairs.Values.Select(record => new
                {
                    bodyA = record.PathA,
                    bodyB = record.PathB,
                    contactPointCount = record.ContactPointCount,
                    firstPoint = record.FirstPoint.HasValue ? ToolHelpers.SerializeVector3(record.FirstPoint.Value) : null,
                    firstNormal = record.FirstNormal.HasValue ? ToolHelpers.SerializeVector3(record.FirstNormal.Value) : null,
                    maxImpulse = record.MaxImpulse,
                    frameFirstSeen = record.FrameFirstSeen,
                    frameLastSeen = record.FrameLastSeen,
                    enterCount = record.EnterCount,
                    stayCount = record.StayCount,
                    exitCount = record.ExitCount
                }).ToList()
            };
        }

        sealed class ContactPairRecord
        {
            public string PathA;
            public string PathB;
            public int ContactPointCount;
            public Vector3? FirstPoint;
            public Vector3? FirstNormal;
            public float MaxImpulse;
            public int FrameFirstSeen;
            public int FrameLastSeen;
            public int EnterCount;
            public int StayCount;
            public int ExitCount;
        }

        static string PathForColliderId(ColliderId id)
        {
#if UNITY_6000_5_OR_NEWER
            var obj = EditorUtility.EntityIdToObject(id);
#else
            // The EntityId replacement for InstanceIDToObject is missing on 6000.0.
#pragma warning disable 618
            var obj = EditorUtility.InstanceIDToObject(id);
#pragma warning restore 618
#endif
            return obj is Collider collider ? ToolHelpers.GameObjectToPath(collider.gameObject) : $"<collider {id}>";
        }

        // Resolves a layer name or numeric index string to a 0-31 index.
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
    }
}
