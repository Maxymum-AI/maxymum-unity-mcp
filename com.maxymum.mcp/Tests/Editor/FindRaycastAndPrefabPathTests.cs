// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Finding by part of a name, layer masks and triggers on 3D queries, and editing an open
    /// prefab by path.
    /// </summary>
    [TestFixture]
    public class FindRaycastAndPrefabPathTests : ToolTestBase
    {
        const string Fixture = "SceneQuery";

        [TearDown]
        public void LeavePrefabMode()
        {
            if (PrefabStageUtility.GetCurrentPrefabStage() != null) StageUtility.GoToMainStage();
            DeleteScratchFolder(Fixture);
        }

        static Task<McpToolResult> Call(System.Type type, string method, JObject args) =>
            InvokeAsync(type.GetMethod(method, BindingFlags.Public | BindingFlags.Static), args);

        // Find by part of a name and read past the first page

        [Test]
        public async Task FindMatchesPartOfANameAndPages()
        {
            Spawn("FindProbeAlpha", _root.transform);
            Spawn("FindProbeBeta", _root.transform);
            Spawn("Unrelated", _root.transform);

            var result = await Call(typeof(GameObjectTools), nameof(GameObjectTools.Find),
                new JObject { ["nameContains"] = "findprobe", ["limit"] = 1 });
            AssertSuccess(result);
            var body = ParseJson(result);
            Assert.AreEqual(2, body["totalCount"]?.Value<int>(), body.ToString());
            Assert.AreEqual(1, (body["gameObjects"] as JArray)?.Count, body.ToString());
            Assert.AreEqual(true, body["truncated"]?.Value<bool>(), body.ToString());
        }

        [Test]
        public async Task AQueryWithExactlyLimitMatchesIsNotTruncated_AndPages()
        {
            var parent = Spawn("QueryParent", _root.transform);
            Spawn("A", parent.transform); Spawn("B", parent.transform); Spawn("C", parent.transform);
            var glob = PathOf(parent) + "/*";

            var all = ParseJson(await Call(typeof(GameObjectQueryTools), nameof(GameObjectQueryTools.Query),
                new JObject { ["pathGlob"] = glob, ["limit"] = 3 }));
            Assert.AreEqual(false, all["truncated"]?.Value<bool>(), "three matches and a limit of three is the whole set: " + all);

            var page = ParseJson(await Call(typeof(GameObjectQueryTools), nameof(GameObjectQueryTools.Query),
                new JObject { ["pathGlob"] = glob, ["offset"] = 1, ["limit"] = 1 }));
            Assert.AreEqual(3, page["totalCount"]?.Value<int>(), page.ToString());
            Assert.AreEqual("B", page["results"]?[0]?["name"]?.Value<string>(), page.ToString());
        }

        // Layer mask and triggers on 3D queries

        static GameObject Box(string name, Transform parent, float z, int layer, bool trigger)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent);
            go.transform.position = new Vector3(5000, 0, z);
            go.layer = layer;
            go.GetComponent<BoxCollider>().isTrigger = trigger;
            return go;
        }

        [Test]
        public async Task ARaycastCanSkipALayerAndChooseAboutTriggers()
        {
            var water = LayerMask.NameToLayer("Water");
            Box("RayNearWater", _root.transform, 2, water, trigger: false);
            Box("RayTrigger", _root.transform, 4, 0, trigger: true);
            Box("RayFar", _root.transform, 6, 0, trigger: false);
            var ray = new JObject { ["originX"] = 5000, ["originY"] = 0, ["originZ"] = 0, ["directionX"] = 0, ["directionY"] = 0, ["directionZ"] = 1 };

            var defaultOnly = (JObject)ray.DeepClone();
            defaultOnly["layers"] = new JArray("Default");
            defaultOnly["triggers"] = "Ignore";
            var skip = await Call(typeof(PhysicsTools), nameof(PhysicsTools.Raycast), defaultOnly);
            AssertSuccess(skip);
            Assert.AreEqual("RayFar", ParseJson(skip)["gameObject"]?.Value<string>(), "the water layer or the trigger was not skipped");

            defaultOnly["triggers"] = "Collide";
            Assert.AreEqual("RayTrigger", ParseJson(await Call(typeof(PhysicsTools), nameof(PhysicsTools.Raycast), defaultOnly))["gameObject"]?.Value<string>());

            var bad = (JObject)ray.DeepClone();
            bad["layers"] = new JArray("__NoSuchLayer__");
            AssertError(await Call(typeof(PhysicsTools), nameof(PhysicsTools.Raycast), bad));
        }

        [Test]
        public async Task ObjectsInAnOpenPrefabAreEditedByPath_AndSaved()
        {
            var folder = EnsureScratchFolder(Fixture);
            var source = new GameObject("ProbePrefabRoot");
            new GameObject("ProbePrefabChild").transform.SetParent(source.transform);
            var path = folder + "/ProbePrefab.prefab";
            PrefabUtility.SaveAsPrefabAsset(source, path);
            Object.DestroyImmediate(source);

            PrefabTools.Open(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            Assert.IsNotNull(PrefabStageUtility.GetCurrentPrefabStage(), "the prefab did not open");

            var set = await Call(typeof(TransformTools), nameof(TransformTools.Set), new JObject
            {
                ["gameObjectPath"] = "ProbePrefab/ProbePrefabChild",   // a saved prefab's root takes the file's name
                ["position"] = new JObject { ["x"] = 1, ["y"] = 2, ["z"] = 3 },
            });
            AssertSuccess(set);

            var found = ParseJson(await Call(typeof(GameObjectTools), nameof(GameObjectTools.Find), new JObject { ["name"] = "ProbePrefabChild" }));
            Assert.AreEqual(1, found["totalCount"]?.Value<int>(), "gameobject_find does not see the open prefab: " + found);

            AssertSuccess(PrefabTools.Close(save: true));
            var child = AssetDatabase.LoadAssetAtPath<GameObject>(path).transform.Find("ProbePrefabChild");
            Assert.AreEqual(new Vector3(1, 2, 3), child.localPosition, "the edit did not reach the saved prefab");
        }
    }
}
