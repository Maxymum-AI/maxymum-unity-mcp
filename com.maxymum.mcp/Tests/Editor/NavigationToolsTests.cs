// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine.AI;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class NavigationToolsTests : ToolTestBase
    {
        [Test]
        public void GetSettings_ReturnsExpectedKeys()
        {
            var info = ParseJson(NavigationTools.GetSettings())["agentTypes"]?[0];
            Assert.IsNotNull(info?["agentRadius"]);
            Assert.IsNotNull(info?["agentHeight"]);
            Assert.IsNotNull(info?["agentSlope"]);
        }

        [Test]
        public void AddAgent_AddsNavMeshAgentWithSettings()
        {
            var go = Spawn("agent", _root.transform);
            AssertSuccess(NavigationTools.AddAgent(go, speed: 5f, radius: 0.6f, height: 1.8f));

            var agent = go.GetComponent<NavMeshAgent>();
            Assert.IsNotNull(agent);
            Assert.AreEqual(5f, agent.speed, 0.001f);
            Assert.AreEqual(0.6f, agent.radius, 0.001f);
            Assert.AreEqual(1.8f, agent.height, 0.001f);
        }

        [Test]
        public async Task AddAgent_MissingGameObject_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(NavigationTools).GetMethod(nameof(NavigationTools.AddAgent)),
                new { gameObjectPath = "nope" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void AddObstacle_AddsNavMeshObstacleWithCarving()
        {
            var go = Spawn("obstacle", _root.transform);
            AssertSuccess(NavigationTools.AddObstacle(go, carve: true));

            var obs = go.GetComponent<NavMeshObstacle>();
            Assert.IsNotNull(obs);
            Assert.IsTrue(obs.carving);
        }

        [Test]
        public async Task AddObstacle_MissingGameObject_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(NavigationTools).GetMethod(nameof(NavigationTools.AddObstacle)),
                new { gameObjectPath = "nope" });
            AssertError(result, "NotFound");
        }

        // Queries

        [Test]
        public void CalculatePath_FarFromAnyNavMesh_ReturnsPathInvalid()
        {
            // Far from anything the project could have baked, so the miss is certain.
            var info = ParseJson(NavigationTools.CalculatePath(
                new UnityEngine.Vector3(90000, 90000, 90000),
                new UnityEngine.Vector3(90010, 90000, 90000)));

            Assert.AreEqual("PathInvalid", info["status"].Value<string>());
            Assert.AreEqual(0, info["cornerCount"].Value<int>());
        }

        [Test]
        public void SamplePosition_FarFromAnyNavMesh_ReturnsNotFound()
        {
            var info = ParseJson(NavigationTools.SamplePosition(
                new UnityEngine.Vector3(90000, 90000, 90000), maxDistance: 5f));
            Assert.IsFalse(info["found"].Value<bool>());
        }

        [Test]
        public void Raycast_StartOffNavMesh_ReportsNotOnNavMesh()
        {
            var info = ParseJson(NavigationTools.Raycast(
                new UnityEngine.Vector3(90000, 90000, 90000),
                new UnityEngine.Vector3(90010, 90000, 90000)));
            Assert.IsTrue(info["notOnNavMesh"].Value<bool>());
        }

        [Test]
        public void GetCoverage_ReturnsShape()
        {
            var info = ParseJson(NavigationTools.GetCoverage());
            Assert.IsNotNull(info["vertexCount"]);
            Assert.IsNotNull(info["triangleCount"]);
            Assert.IsNotNull(info["areas"]);
        }

        [Test]
        public void CalculatePath_OnTemporaryBakedPlane_ReturnsCompletePath()
        {
            // Bake over a temporary plane so the test does not depend on project state.
            var plane = UnityEngine.GameObject.CreatePrimitive(UnityEngine.PrimitiveType.Plane);
            plane.transform.position = new UnityEngine.Vector3(70000, 0, 70000);
            plane.transform.localScale = new UnityEngine.Vector3(2, 1, 2); // 20x20 units

            NavMeshDataInstance instance = default;
            try
            {
                var sources = new System.Collections.Generic.List<NavMeshBuildSource>
                {
                    new NavMeshBuildSource
                    {
                        shape = NavMeshBuildSourceShape.Mesh,
                        sourceObject = plane.GetComponent<UnityEngine.MeshFilter>().sharedMesh,
                        transform = plane.transform.localToWorldMatrix,
                        area = 0
                    }
                };
                // BuildNavMeshData bounds are local to the given position, so a world center would miss the plane.
                var bounds = new UnityEngine.Bounds(UnityEngine.Vector3.zero, new UnityEngine.Vector3(40, 10, 40));
                var data = NavMeshBuilder.BuildNavMeshData(
                    NavMesh.GetSettingsByID(0), sources, bounds,
                    plane.transform.position, UnityEngine.Quaternion.identity);
                instance = NavMesh.AddNavMeshData(data);

                var start = plane.transform.position + new UnityEngine.Vector3(-5, 0, 0);
                var end = plane.transform.position + new UnityEngine.Vector3(5, 0, 0);
                var info = ParseJson(NavigationTools.CalculatePath(start, end));

                Assert.AreEqual("PathComplete", info["status"].Value<string>());
                Assert.Greater(info["lengthMeters"].Value<float>(), 0f);

                var sample = ParseJson(NavigationTools.SamplePosition(start, maxDistance: 2f));
                Assert.IsTrue(sample["found"].Value<bool>());
            }
            finally
            {
                instance.Remove();
                UnityEngine.Object.DestroyImmediate(plane);
            }
        }

        // These go through the dispatcher, as a client call does.

        [Test]
        public async Task AddAgent_ViaDispatcher_WithGameObjectPath_AddsAgentWithSettings()
        {
            var go = Spawn("agent", _root.transform);

            var result = await InvokeAsync(
                typeof(NavigationTools).GetMethod(nameof(NavigationTools.AddAgent)),
                new { gameObjectPath = PathOf(go), speed = 5f, radius = 0.6f, height = 1.8f });

            AssertSuccess(result);
            var agent = go.GetComponent<NavMeshAgent>();
            Assert.IsNotNull(agent);
            Assert.AreEqual(5f, agent.speed, 0.001f);
            Assert.AreEqual(0.6f, agent.radius, 0.001f);
            Assert.AreEqual(1.8f, agent.height, 0.001f);
        }

        [Test]
        public async Task AddObstacle_ViaDispatcher_WithGameObjectPath_AddsObstacleWithCarving()
        {
            var go = Spawn("obstacle", _root.transform);

            var result = await InvokeAsync(
                typeof(NavigationTools).GetMethod(nameof(NavigationTools.AddObstacle)),
                new { gameObjectPath = PathOf(go), carve = true });

            AssertSuccess(result);
            var obs = go.GetComponent<NavMeshObstacle>();
            Assert.IsNotNull(obs);
            Assert.IsTrue(obs.carving);
        }
    }
}
