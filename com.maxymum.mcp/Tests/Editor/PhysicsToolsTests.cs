// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class PhysicsToolsTests : ToolTestBase
    {
        Vector3 _savedGravity;

        [SetUp]
        public override void SetUp()
        {
            base.SetUp();
            _savedGravity = Physics.gravity;
        }

        [TearDown]
        public override void TearDown()
        {
            Physics.gravity = _savedGravity;
            base.TearDown();
        }

        [Test]
        public void Raycast_HitsCubeBelowOrigin()
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.SetParent(_root.transform, worldPositionStays: false);
            cube.transform.position = new Vector3(0, 0, 0);

            var info = ParseJson(PhysicsTools.Raycast(0, 5, 0, 0, -1, 0, 100));

            Assert.IsTrue(info["hit"].Value<bool>(), "expected hit, got: " + info.ToString());
            Assert.AreEqual(cube.name, info["gameObject"].Value<string>());
        }

        [Test]
        public void Raycast_NoHit_ReturnsHitFalse()
        {
            var info = ParseJson(PhysicsTools.Raycast(99999, 99999, 99999, 1, 0, 0, 1));
            Assert.IsFalse(info["hit"].Value<bool>());
        }

        [Test]
        public void Raycast_ZeroDirection_ReturnsInvalidArgument()
        {
            AssertError(PhysicsTools.Raycast(0, 0, 0, 0, 0, 0), "InvalidArgument");
        }

        [Test]
        public void OverlapSphere_FindsCubeAtOrigin()
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.SetParent(_root.transform, worldPositionStays: false);
            cube.transform.position = Vector3.zero;

            var arr = ParseJsonArray(PhysicsTools.OverlapSphere(0, 0, 0, 5f));
            Assert.GreaterOrEqual(arr.Count, 1);
        }

        [Test]
        public void OverlapBox_FindsCubeAtOrigin()
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.SetParent(_root.transform, worldPositionStays: false);
            cube.transform.position = Vector3.zero;

            var arr = ParseJsonArray(PhysicsTools.OverlapBox(0, 0, 0, 2, 2, 2));
            Assert.GreaterOrEqual(arr.Count, 1);
        }

        [Test]
        public void GetSettings_ReturnsExpectedKeys()
        {
            var info = ParseJson(PhysicsTools.GetSettings());
            Assert.IsNotNull(info["gravity"]);
            Assert.IsNotNull(info["defaultSolverIterations"]);
        }

        [Test]
        public void SetGravity_AppliesNewVector()
        {
            AssertSuccess(PhysicsTools.SetGravity(0, -5, 0));
            Assert.AreEqual(new Vector3(0, -5, 0), Physics.gravity);
        }

        [Test]
        public void AddRigidbody_WithMass_AppliesMass()
        {
            var go = Spawn("rb", _root.transform);

            AssertSuccess(PhysicsTools.AddRigidbody(go, mass: 4f, useGravity: false, isKinematic: true));

            var rb = go.GetComponent<Rigidbody>();
            Assert.IsNotNull(rb);
            Assert.AreEqual(4f, rb.mass, 0.0001f);
            Assert.IsFalse(rb.useGravity);
            Assert.IsTrue(rb.isKinematic);
        }

        [Test]
        public async Task AddRigidbody_MissingGameObject_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(PhysicsTools).GetMethod(nameof(PhysicsTools.AddRigidbody)),
                new { gameObjectPath = "nope" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void AddCollider_Box_AddsBoxCollider()
        {
            var go = Spawn("c", _root.transform);
            AssertSuccess(PhysicsTools.AddCollider(go, "Box"));
            Assert.IsNotNull(go.GetComponent<BoxCollider>());
        }

        [Test]
        public void AddCollider_Trigger_SetsTrigger()
        {
            var go = Spawn("c", _root.transform);
            AssertSuccess(PhysicsTools.AddCollider(go, "Sphere", isTrigger: true));
            Assert.IsTrue(go.GetComponent<SphereCollider>().isTrigger);
        }

        [Test]
        public void AddCollider_BadType_ReturnsInvalidArgument()
        {
            var go = Spawn("c", _root.transform);
            AssertError(PhysicsTools.AddCollider(go, "Pyramid"), "InvalidArgument");
        }

        [Test]
        public async Task AddCollider_MissingGameObject_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(PhysicsTools).GetMethod(nameof(PhysicsTools.AddCollider)),
                new { gameObjectPath = "nope", colliderType = "Box" });
            AssertError(result, "NotFound");
        }

        // Dispatcher round trip

        [Test]
        public async Task AddRigidbody_ViaDispatcher_WithGameObjectPath_AppliesMass()
        {
            var go = Spawn("rb", _root.transform);

            var result = await InvokeAsync(
                typeof(PhysicsTools).GetMethod(nameof(PhysicsTools.AddRigidbody)),
                new { gameObjectPath = PathOf(go), mass = 4f, useGravity = false, isKinematic = true });

            AssertSuccess(result);
            var rb = go.GetComponent<Rigidbody>();
            Assert.IsNotNull(rb);
            Assert.AreEqual(4f, rb.mass, 0.0001f);
            Assert.IsFalse(rb.useGravity);
            Assert.IsTrue(rb.isKinematic);
        }

        [Test]
        public async Task AddCollider_ViaDispatcher_WithGameObjectPath_AddsBoxCollider()
        {
            var go = Spawn("c", _root.transform);

            var result = await InvokeAsync(
                typeof(PhysicsTools).GetMethod(nameof(PhysicsTools.AddCollider)),
                new { gameObjectPath = PathOf(go), colliderType = "Box" });

            AssertSuccess(result);
            Assert.IsNotNull(go.GetComponent<BoxCollider>());
        }

        // Layer collision matrix

        [Test]
        public void SetLayerCollision_TogglesPair()
        {
            bool saved = Physics.GetIgnoreLayerCollision(0, 1);
            try
            {
                AssertSuccess(PhysicsTools.SetLayerCollision("0", "1", shouldCollide: false));
                Assert.IsTrue(Physics.GetIgnoreLayerCollision(0, 1));

                AssertSuccess(PhysicsTools.SetLayerCollision("0", "1", shouldCollide: true));
                Assert.IsFalse(Physics.GetIgnoreLayerCollision(0, 1));
            }
            finally { Physics.IgnoreLayerCollision(0, 1, saved); }
        }

        [Test]
        public void SetLayerCollision_ByName_Works()
        {
            bool saved = Physics.GetIgnoreLayerCollision(0, 1);
            try
            {
                AssertSuccess(PhysicsTools.SetLayerCollision("Default", "TransparentFX", shouldCollide: false));
                Assert.IsTrue(Physics.GetIgnoreLayerCollision(0, 1));
            }
            finally { Physics.IgnoreLayerCollision(0, 1, saved); }
        }

        [Test]
        public void SetLayerCollision_UnknownLayer_ReturnsNotFound()
        {
            AssertError(PhysicsTools.SetLayerCollision("__no_such_layer__", "Default", true), "NotFound");
        }

        [Test]
        public void SetLayerCollision_BadIndex_ReturnsInvalidArgument()
        {
            AssertError(PhysicsTools.SetLayerCollision("99", "0", true), "InvalidArgument");
        }

        [Test]
        public void GetLayerCollisionMatrix_ReturnsShape()
        {
            var info = ParseJson(PhysicsTools.GetLayerCollisionMatrix());
            Assert.IsNotNull(info["collidingPairs"]);
        }

        // Shape casts
        // Fixtures sit near y 5000, away from scene colliders, and call Physics.SyncTransforms() so edit mode queries see them.

        GameObject SpawnCube(string name, Vector3 position)
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = name;
            cube.transform.SetParent(_root.transform, worldPositionStays: false);
            cube.transform.position = position;
            return cube;
        }

        [Test]
        public void RaycastAll_TwoCubesInLine_ReturnsBothSortedByDistance()
        {
            var near = SpawnCube("CastNear", new Vector3(0, 5000, 0));
            var far = SpawnCube("CastFar", new Vector3(0, 5000, 4));
            Physics.SyncTransforms();

            var info = ParseJson(PhysicsTools.RaycastAll(0, 5000, -10, 0, 0, 1, 100));

            Assert.AreEqual(2, info["count"].Value<int>(), "expected exactly two hits: " + info);
            Assert.IsFalse(info["truncated"].Value<bool>());
            var hits = (JArray)info["hits"];
            Assert.AreEqual(near.name, hits[0]["gameObject"].Value<string>(), "nearest hit first");
            Assert.AreEqual(far.name, hits[1]["gameObject"].Value<string>());
            Assert.LessOrEqual(hits[0]["distance"].Value<float>(), hits[1]["distance"].Value<float>());
        }

        [Test]
        public void RaycastAll_MaxHits_TruncatesResult()
        {
            SpawnCube("CastA", new Vector3(0, 5000, 0));
            SpawnCube("CastB", new Vector3(0, 5000, 4));
            SpawnCube("CastC", new Vector3(0, 5000, 8));
            Physics.SyncTransforms();

            var info = ParseJson(PhysicsTools.RaycastAll(0, 5000, -10, 0, 0, 1, 100, maxHits: 2));

            Assert.AreEqual(2, info["count"].Value<int>());
            Assert.IsTrue(info["truncated"].Value<bool>());
            Assert.AreEqual(2, ((JArray)info["hits"]).Count);
        }

        [Test]
        public void RaycastAll_ZeroDirection_ReturnsInvalidArgument()
        {
            AssertError(PhysicsTools.RaycastAll(0, 0, 0, 0, 0, 0), "InvalidArgument");
        }

        [Test]
        public void SphereCast_HitsCubeOffsetFromRayLine_WhereRaycastMisses()
        {
            // The cube's nearest face is 0.4 from the ray line, so a thin ray misses it and a radius 1 sphere hits it.
            var cube = SpawnCube("OffsetCube", new Vector3(0.9f, 5000, 5));
            Physics.SyncTransforms();

            var rayInfo = ParseJson(PhysicsTools.RaycastAll(0, 5000, 0, 0, 0, 1, 100));
            Assert.AreEqual(0, rayInfo["count"].Value<int>(), "thin ray must miss the offset cube");

            var sphereInfo = ParseJson(PhysicsTools.SphereCast(0, 5000, 0, 0, 0, 1, radius: 1f, maxDistance: 100));
            Assert.GreaterOrEqual(sphereInfo["count"].Value<int>(), 1, "swept sphere must reach the offset cube");
            Assert.AreEqual(cube.name, sphereInfo["hits"][0]["gameObject"].Value<string>());
        }

        [Test]
        public void SphereCast_NonPositiveRadius_ReturnsInvalidArgument()
        {
            AssertError(PhysicsTools.SphereCast(0, 0, 0, 0, 0, 1, radius: 0f), "InvalidArgument");
        }

        [Test]
        public void SphereCast_ZeroDirection_ReturnsInvalidArgument()
        {
            AssertError(PhysicsTools.SphereCast(0, 0, 0, 0, 0, 0, radius: 1f), "InvalidArgument");
        }

        [Test]
        public void BoxCast_HitsCubeInPath()
        {
            var cube = SpawnCube("BoxTarget", new Vector3(0, 5000, 0));
            Physics.SyncTransforms();

            var info = ParseJson(PhysicsTools.BoxCast(0, 5000, -10, 0.5f, 0.5f, 0.5f, 0, 0, 1));

            Assert.GreaterOrEqual(info["count"].Value<int>(), 1);
            Assert.AreEqual(cube.name, info["hits"][0]["gameObject"].Value<string>());
        }

        [Test]
        public void BoxCast_NonPositiveHalfExtent_ReturnsInvalidArgument()
        {
            AssertError(PhysicsTools.BoxCast(0, 0, 0, 0f, 0.5f, 0.5f, 0, 0, 1), "InvalidArgument");
        }

        [Test]
        public void BoxCast_ZeroDirection_ReturnsInvalidArgument()
        {
            AssertError(PhysicsTools.BoxCast(0, 0, 0, 0.5f, 0.5f, 0.5f, 0, 0, 0), "InvalidArgument");
        }

        [Test]
        public void CapsuleCast_HitsCubeInPath()
        {
            var cube = SpawnCube("CapsuleTarget", new Vector3(0, 5000, 0));
            Physics.SyncTransforms();

            var info = ParseJson(PhysicsTools.CapsuleCast(
                0, 4999.5f, -10, 0, 5000.5f, -10, radius: 0.5f, directionX: 0, directionY: 0, directionZ: 1));

            Assert.GreaterOrEqual(info["count"].Value<int>(), 1);
            Assert.AreEqual(cube.name, info["hits"][0]["gameObject"].Value<string>());
        }

        [Test]
        public void CapsuleCast_NonPositiveRadius_ReturnsInvalidArgument()
        {
            AssertError(PhysicsTools.CapsuleCast(
                0, 0, 0, 0, 1, 0, radius: 0f, directionX: 0, directionY: 0, directionZ: 1), "InvalidArgument");
        }

        [Test]
        public void CapsuleCast_ZeroDirection_ReturnsInvalidArgument()
        {
            AssertError(PhysicsTools.CapsuleCast(
                0, 0, 0, 0, 1, 0, radius: 0.5f, directionX: 0, directionY: 0, directionZ: 0), "InvalidArgument");
        }

        [Test]
        public void Linecast_ThroughCube_ReturnsHitWithDetail()
        {
            var cube = SpawnCube("LineTarget", new Vector3(0, 5000, 0));
            Physics.SyncTransforms();

            var info = ParseJson(PhysicsTools.Linecast(0, 5000, -5, 0, 5000, 5));

            Assert.IsTrue(info["hit"].Value<bool>(), "expected hit: " + info);
            Assert.AreEqual(cube.name, info["detail"]["gameObject"].Value<string>());
            Assert.IsNotNull(info["detail"]["point"]);
            Assert.IsNotNull(info["detail"]["distance"]);
        }

        [Test]
        public void Linecast_ClearPath_ReturnsHitFalse()
        {
            var info = ParseJson(PhysicsTools.Linecast(0, 6000, -5, 0, 6000, 5));
            Assert.IsFalse(info["hit"].Value<bool>());
        }

        [Test]
        public void Linecast_SamePoint_ReturnsInvalidArgument()
        {
            AssertError(PhysicsTools.Linecast(1, 2, 3, 1, 2, 3), "InvalidArgument");
        }

        // The contact recorder needs play mode, so edit mode checks the gate.

        [Test]
        public async Task RecordContacts_InEditMode_ReturnsWrongMode()
        {
            if (EditorApplication.isPlaying)
                Assert.Ignore("test asserts the edit-mode gate; skipped while playing");

            AssertError(await PhysicsTools.RecordContacts(), "WrongMode");
        }
    }
}
