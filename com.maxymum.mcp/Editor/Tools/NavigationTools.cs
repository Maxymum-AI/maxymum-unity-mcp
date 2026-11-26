// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using System.Linq;
using System.Reflection;
using Maxymum.Mcp;
using UnityEditor;
using UnityEngine;
using UnityEngine.AI;

namespace Maxymum.Mcp.Tools
{
    [McpToolGroup("Navigation")]
    internal static class NavigationTools
    {
        [McpTool("navmesh_bake", "Bake the NavMesh of every NavMeshSurface in the loaded scenes, as the Inspector's Bake button does: each surface's NavMesh is saved as an asset (NavMesh-<object>.asset beside its scene) and the scene is marked changed. Save the scene afterwards, or the scene keeps pointing at its old NavMesh.", RequiresApproval = true)]
        public static async System.Threading.Tasks.Task<object> Bake(
            [McpDescription("Seconds to wait for the bake before giving up")] [McpRange(1, 3600)] int timeoutSeconds = 600)
        {
            // NavMeshSurface lives in the optional Unity.AI.Navigation package, so it is reached by reflection.
            var surfaceType = ToolHelpers.FindType("NavMeshSurface");
            if (surfaceType == null)
                return ToolError.MissingPackage("com.unity.ai.navigation",
                    hint: "Install the AI Navigation package via Package Manager to use NavMeshSurface.");

            var surfaces = ObjectFindCompat.All(surfaceType);
            if (surfaces.Length == 0)
                return ToolError.Conflict("No NavMeshSurface components found in the scene",
                    hint: "Add a NavMeshSurface component to a GameObject first.");

            // BuildNavMesh() saves no NavMeshData asset, so a scene reload loses the bake.
            // NavMeshAssetManager writes and assigns the asset, as the Bake button does.
            var manager = ToolHelpers.FindType("Unity.AI.Navigation.Editor.NavMeshAssetManager")
                ?.GetProperty("instance", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)?.GetValue(null);
            var start = manager?.GetType().GetMethod("StartBakingSurfaces", new[] { typeof(Object[]) });
            var isBaking = manager?.GetType().GetMethod("IsSurfaceBaking", new[] { surfaceType });
            if (start == null || isBaking == null)
                return ToolError.UnsupportedVersion("AI Navigation", "NavMeshAssetManager.StartBakingSurfaces / IsSurfaceBaking");

            using (var progress = Maxymum.Mcp.Editor.Unity.BlockingProgress.ForCurrentCall("Baking the NavMesh"))
            {
                progress.Report($"Baking {surfaces.Length} NavMesh surface(s)");
                start.Invoke(manager, new object[] { surfaces });
                // The manager finishes each bake from EditorApplication.update, so wait for it here.
                var deadline = System.DateTime.UtcNow.AddSeconds(timeoutSeconds);
                while (surfaces.Any(s => s != null && (bool)isBaking.Invoke(manager, new object[] { s })))
                {
                    if (System.DateTime.UtcNow > deadline)
                        return ToolError.UnityRefused($"The NavMesh bake did not finish within {timeoutSeconds} seconds.",
                            hint: $"It goes on in the editor (its progress is in the bottom-right corner). Call {ToolName.Of(typeof(NavigationTools), nameof(GetCoverage))} later to see the result, or retry with a longer timeoutSeconds.", kind: "Timeout");
                    await System.Threading.Tasks.Task.Delay(100);
                }
                progress.Finish("Baked");
            }

            var navMeshDataProp = surfaceType.GetProperty("navMeshData");
            var baked = surfaces.Where(s => s != null).Select(s =>
            {
                var data = navMeshDataProp?.GetValue(s) as Object;
                var go = ((Component)s).gameObject;
                return new { surface = Maxymum.Mcp.Editor.Unity.GameObjectPath.ToPath(go), asset = data != null ? AssetDatabase.GetAssetPath(data) : null, scene = go.scene.path };
            }).ToList();
            return new
            {
                surfaces = baked,
                note = $"The scene is changed (it now points at the new NavMesh) and is not saved yet: save it with {ToolName.Of(typeof(SceneTools), nameof(SceneTools.Save))} to keep the bake.",
            };
        }

        [McpTool("navmesh_get_settings", "List every NavMesh agent type (Humanoid and any added in the Navigation window): radius, height, max slope, step height, voxel and tile size. Change one with projectsettings_set_property on 'navmesh', at the settingsPath it reports plus the field, e.g. 'm_Settings.Array.data[0].agentRadius'.")]
        public static object GetSettings()
        {
            var count = NavMesh.GetSettingsCount();
            var agentTypes = Enumerable.Range(0, count).Select(i =>
            {
                var settings = NavMesh.GetSettingsByIndex(i);
                return new
                {
                    index = i,
                    agentTypeId = settings.agentTypeID,
                    name = NavMesh.GetSettingsNameFromID(settings.agentTypeID),
                    agentRadius = settings.agentRadius,
                    agentHeight = settings.agentHeight,
                    agentSlope = settings.agentSlope,
                    agentClimb = settings.agentClimb,
                    minRegionArea = settings.minRegionArea,
                    overrideVoxelSize = settings.overrideVoxelSize,
                    voxelSize = settings.voxelSize,
                    overrideTileSize = settings.overrideTileSize,
                    tileSize = settings.tileSize,
                    settingsPath = $"m_Settings.Array.data[{i}]",
                };
            }).ToList();
            return new { agentTypeCount = count, agentTypes };
        }

        [McpTool("navmesh_add_agent", "Add NavMeshAgent component to GameObject", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object AddAgent(
            GameObject gameObject,
            [McpDescription("Movement speed")] [McpRange(0.1f, 100f)] float speed = 3.5f,
            [McpDescription("Avoidance radius")] [McpRange(0.01f, 10f)] float radius = 0.5f,
            [McpDescription("Agent height")] [McpRange(0.1f, 10f)] float height = 2f)
        {
            // AddComponent returns null for a second NavMeshAgent.
            if (gameObject.GetComponent<NavMeshAgent>() != null)
                return ToolError.Conflict($"'{gameObject.name}' already has a NavMeshAgent.",
                    hint: "change it with component_set_property (m_Speed, m_Radius, m_Height). Nothing was added.");
            var agent = Undo.AddComponent<NavMeshAgent>(gameObject);
            agent.speed = speed;
            agent.radius = radius;
            agent.height = height;
            return $"Added NavMeshAgent (speed={speed}, radius={radius}, height={height})";
        }

        [McpTool("navmesh_add_obstacle", "Add NavMeshObstacle component to GameObject", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static string AddObstacle(
            GameObject gameObject,
            [McpDescription("Carve the NavMesh")] bool carve = true)
        {
            var obstacle = Undo.AddComponent<NavMeshObstacle>(gameObject);
            obstacle.carving = carve;
            return $"Added NavMeshObstacle (carve={carve})";
        }

        // Queries
        // An unbaked NavMesh gives an empty result, not an error, so these tools work as probes.

        [McpTool("navmesh_calculate_path", "Calculate a NavMesh path between two points: status (PathComplete/PathPartial/PathInvalid), corner waypoints, total length. The reachability check for 'can the enemy actually get there?'")]
        public static object CalculatePath(
            [McpDescription("Start position {x,y,z}")] Vector3 start,
            [McpDescription("End position {x,y,z}")] Vector3 end,
            [McpDescription("Area bitmask. -1 = all areas.")] int areaMask = -1)
        {
            // Snap both ends onto the NavMesh, or a start just above the surface gives PathInvalid.
            const float snapDistance = 2f;
            var snappedStart = NavMesh.SamplePosition(start, out var startHit, snapDistance, areaMask);
            var snappedEnd = NavMesh.SamplePosition(end, out var endHit, snapDistance, areaMask);
            if (snappedStart) start = startHit.position;
            if (snappedEnd) end = endHit.position;
            var path = new NavMeshPath();
            NavMesh.CalculatePath(start, end, areaMask, path);

            var corners = new System.Collections.Generic.List<object>();
            float length = 0;
            for (var i = 0; i < path.corners.Length; i++)
            {
                corners.Add(ToolHelpers.SerializeVector3(path.corners[i]));
                if (i > 0) length += Vector3.Distance(path.corners[i - 1], path.corners[i]);
            }

            return new
            {
                status = path.status,
                cornerCount = path.corners.Length,
                startOnNavMesh = snappedStart,
                endOnNavMesh = snappedEnd,
                corners,
                lengthMeters = System.Math.Round(length, 2)
            };
        }

        [McpTool("navmesh_sample_position", "Find the nearest point on the NavMesh within maxDistance of a position. found=false when nothing is in range (e.g. NavMesh not baked there).")]
        public static object SamplePosition(
            [McpDescription("Query position {x,y,z}")] Vector3 position,
            [McpDescription("Search radius in meters")] [McpRange(0.01f, 1000f)] float maxDistance = 5f,
            [McpDescription("Area bitmask. -1 = all areas.")] int areaMask = -1)
        {
            var found = NavMesh.SamplePosition(position, out var hit, maxDistance, areaMask);
            return new
            {
                found,
                position = found ? ToolHelpers.SerializeVector3(hit.position) : null,
                distance = found ? (object)System.Math.Round(hit.distance, 3) : null,
                areaMask = found ? (object)hit.mask : null
            };
        }

        [McpTool("navmesh_raycast", "Trace along the NavMesh surface from start toward end; reports whether the walk is blocked and where. Start is snapped to the NavMesh first; notOnNavMesh=true when snapping fails.")]
        public static object Raycast(
            [McpDescription("Start position {x,y,z}")] Vector3 start,
            [McpDescription("End position {x,y,z}")] Vector3 end,
            [McpDescription("Area bitmask. -1 = all areas.")] int areaMask = -1)
        {
            if (!NavMesh.SamplePosition(start, out var startHit, 2f, areaMask))
                return new { notOnNavMesh = true, note = "start position is not within 2m of the NavMesh" };

            var blocked = NavMesh.Raycast(startHit.position, end, out var hit, areaMask);
            return new
            {
                notOnNavMesh = false,
                blocked,
                hitPosition = ToolHelpers.SerializeVector3(hit.position),
                hitNormal = ToolHelpers.SerializeVector3(hit.normal),
                distance = System.Math.Round(hit.distance, 3),
                hitAreaMask = hit.mask
            };
        }

        [McpTool("navmesh_get_coverage", "Summary of the baked NavMesh triangulation: vertex/triangle counts, bounds, distinct area indices. Zero counts = nothing baked.")]
        public static object GetCoverage()
        {
            var triangulation = NavMesh.CalculateTriangulation();
            var vertexCount = triangulation.vertices?.Length ?? 0;
            var triangleCount = (triangulation.indices?.Length ?? 0) / 3;

            object bounds = null;
            if (vertexCount > 0)
            {
                var min = triangulation.vertices[0];
                var max = triangulation.vertices[0];
                foreach (var vertex in triangulation.vertices)
                {
                    min = Vector3.Min(min, vertex);
                    max = Vector3.Max(max, vertex);
                }
                bounds = new { min = ToolHelpers.SerializeVector3(min), max = ToolHelpers.SerializeVector3(max) };
            }

            var areas = new System.Collections.Generic.SortedSet<int>();
            if (triangulation.areas != null)
                foreach (var area in triangulation.areas) areas.Add(area);

            return new { vertexCount, triangleCount, bounds, areas };
        }
    }
}
