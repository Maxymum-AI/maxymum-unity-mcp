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
    public class Physics2DToolsTests : ToolTestBase
    {
        Vector2 _savedGravity;

        [SetUp]
        public override void SetUp()
        {
            base.SetUp();
            _savedGravity = Physics2D.gravity;
        }

        [TearDown]
        public override void TearDown()
        {
            Physics2D.gravity = _savedGravity;
            base.TearDown();
        }

        // Layer collision matrix

        [Test]
        public void SetLayerCollision_TogglesPair()
        {
            bool saved = Physics2D.GetIgnoreLayerCollision(0, 1);
            try
            {
                AssertSuccess(Physics2DTools.SetLayerCollision("0", "1", shouldCollide: false));
                Assert.IsTrue(Physics2D.GetIgnoreLayerCollision(0, 1));
                AssertSuccess(Physics2DTools.SetLayerCollision("0", "1", shouldCollide: true));
                Assert.IsFalse(Physics2D.GetIgnoreLayerCollision(0, 1));
            }
            finally { Physics2D.IgnoreLayerCollision(0, 1, saved); }
        }

        [Test]
        public void SetLayerCollision_UnknownLayer_ReturnsNotFound()
        {
            AssertError(Physics2DTools.SetLayerCollision("__no_such_layer__", "Default", true), "NotFound");
        }

        [Test]
        public void SetLayerCollision_BadIndex_ReturnsInvalidArgument()
        {
            AssertError(Physics2DTools.SetLayerCollision("99", "0", true), "InvalidArgument");
        }

        [Test]
        public void GetLayerCollisionMatrix_ReturnsShape()
        {
            var info = ParseJson(Physics2DTools.GetLayerCollisionMatrix());
            Assert.IsNotNull(info["collidingPairs"]);
        }

        [Test]
        public void GetSettings_ReturnsExpectedKeys()
        {
            var info = ParseJson(Physics2DTools.GetSettings());
            Assert.IsNotNull(info["gravity"]);
            Assert.IsNotNull(info["queriesHitTriggers"]);
            Assert.IsNotNull(info["positionIterations"]);
        }

        [Test]
        public void SetGravity_RoundTrips()
        {
            Physics2DTools.SetGravity(0f, -3f);
            Assert.AreEqual(0f, Physics2D.gravity.x, 0.001f);
            Assert.AreEqual(-3f, Physics2D.gravity.y, 0.001f);

            var info = ParseJson(Physics2DTools.GetSettings());
            Assert.AreEqual(-3f, info["gravity"]["y"].Value<float>(), 0.001f);
        }

        [Test]
        public void Raycast_ZeroDirection_ReturnsInvalidArgument()
        {
            AssertError(Physics2DTools.Raycast(0, 0, 0, 0, 100f), "InvalidArgument");
        }

        [Test]
        public void Raycast_NoColliders_ReturnsHitFalse()
        {
            var info = ParseJson(Physics2DTools.Raycast(0, 0, 0, -1, 100f));
            Assert.AreEqual(false, info["hit"].Value<bool>());
        }

        [Test]
        public void OverlapBox_ZeroSize_ReturnsInvalidArgument()
        {
            AssertError(Physics2DTools.OverlapBox(0, 0, 0, 1f), "InvalidArgument");
            AssertError(Physics2DTools.OverlapBox(0, 0, 1f, 0), "InvalidArgument");
        }

        [Test]
        public void OverlapCircle_ZeroRadius_ReturnsInvalidArgument()
        {
            AssertError(Physics2DTools.OverlapCircle(0, 0, 0f), "InvalidArgument");
        }

        [Test]
        public async Task AddRigidbody_UnknownObject_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(Physics2DTools).GetMethod(nameof(Physics2DTools.AddRigidbody)),
                new { gameObjectPath = "__no_such_path__" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void AddRigidbody_BadBodyType_ReturnsInvalidArgument()
        {
            var go = Spawn("Body", _root.transform);
            AssertError(
                Physics2DTools.AddRigidbody(go, bodyType: "WrongType"),
                "InvalidArgument");
        }

        [Test]
        public void AddRigidbody_HappyPath_AddsComponentWithSettings()
        {
            var go = Spawn("Body", _root.transform);
            var info = ParseJson(Physics2DTools.AddRigidbody(
                go, bodyType: "Kinematic", mass: 5f, gravityScale: 0.5f));

            Assert.AreEqual("Kinematic", info["bodyType"].Value<string>());
            Assert.AreEqual(5f, info["mass"].Value<float>(), 0.001f);
            Assert.AreEqual(0.5f, info["gravityScale"].Value<float>(), 0.001f);

            var rb = go.GetComponent<Rigidbody2D>();
            Assert.IsNotNull(rb);
            Assert.AreEqual(RigidbodyType2D.Kinematic, rb.bodyType);
        }

        [Test]
        public void AddCollider_BadType_ReturnsInvalidArgument()
        {
            var go = Spawn("Body", _root.transform);
            AssertError(
                Physics2DTools.AddCollider(go, "Sausage"),
                "InvalidArgument");
        }

        [Test]
        public void AddCollider_Box_AddsBoxCollider2D()
        {
            var go = Spawn("Body", _root.transform);
            ParseJson(Physics2DTools.AddCollider(go, "Box", isTrigger: true));
            var col = go.GetComponent<BoxCollider2D>();
            Assert.IsNotNull(col);
            Assert.IsTrue(col.isTrigger);
        }

        [Test]
        public void AddCollider_Circle_AddsCircleCollider2D()
        {
            var go = Spawn("Body", _root.transform);
            ParseJson(Physics2DTools.AddCollider(go, "Circle"));
            Assert.IsNotNull(go.GetComponent<CircleCollider2D>());
        }

        // Undoability
        // Undoable tools run without asking, so one PerformUndo must revert each.

        [Test]
        public void AddRigidbody_IsUndoable()
        {
            var go = Spawn("Body", _root.transform);
            Physics2DTools.AddRigidbody(go);
            Assert.IsNotNull(go.GetComponent<Rigidbody2D>(), "Rigidbody2D should be added");

            Undo.PerformUndo();
            Assert.IsNull(go.GetComponent<Rigidbody2D>(),
                "A single Undo should remove the Rigidbody2D the tool added.");
        }

        [Test]
        public void AddCollider_IsUndoable()
        {
            var go = Spawn("Body", _root.transform);
            Physics2DTools.AddCollider(go, "Box");
            Assert.IsNotNull(go.GetComponent<BoxCollider2D>(), "BoxCollider2D should be added");

            Undo.PerformUndo();
            Assert.IsNull(go.GetComponent<BoxCollider2D>(),
                "A single Undo should remove the collider the tool added.");
        }

        // Dispatcher round trip

        [Test]
        public async Task AddRigidbody_ViaDispatcher_WithGameObjectPath_AddsRigidbody2D()
        {
            var go = Spawn("Body", _root.transform);
            var result = await InvokeAsync(
                typeof(Physics2DTools).GetMethod(nameof(Physics2DTools.AddRigidbody)),
                new { gameObjectPath = PathOf(go), bodyType = "Kinematic", mass = 3f, gravityScale = 0.25f });

            var info = ParseJson(result);
            Assert.AreEqual("Kinematic", info["bodyType"].Value<string>());
            Assert.AreEqual(3f, info["mass"].Value<float>(), 0.001f);
            Assert.AreEqual(0.25f, info["gravityScale"].Value<float>(), 0.001f);

            var rb = go.GetComponent<Rigidbody2D>();
            Assert.IsNotNull(rb);
            Assert.AreEqual(RigidbodyType2D.Kinematic, rb.bodyType);
        }

        [Test]
        public async Task AddCollider_ViaDispatcher_WithGameObjectPath_AddsBoxCollider2D()
        {
            var go = Spawn("Body", _root.transform);
            var result = await InvokeAsync(
                typeof(Physics2DTools).GetMethod(nameof(Physics2DTools.AddCollider)),
                new { gameObjectPath = PathOf(go), colliderType = "Box", isTrigger = true });

            AssertSuccess(result);
            var col = go.GetComponent<BoxCollider2D>();
            Assert.IsNotNull(col);
            Assert.IsTrue(col.isTrigger);
        }

        // RaycastAll
        // Fixtures sit near y 5000, away from scene colliders. Physics2D.SyncTransforms() lets edit mode queries see the moved colliders.

        GameObject SpawnBox2D(string name, Vector2 position)
        {
            var go = Spawn(name, _root.transform);
            go.transform.position = new Vector3(position.x, position.y, 0);
            go.AddComponent<BoxCollider2D>();
            return go;
        }

        [Test]
        public void RaycastAll_TwoBoxesInLine_ReturnsBothSortedByDistance()
        {
            var near = SpawnBox2D("Cast2DNear", new Vector2(0, 5000));
            var far = SpawnBox2D("Cast2DFar", new Vector2(4, 5000));
            Physics2D.SyncTransforms();

            var info = ParseJson(Physics2DTools.RaycastAll(-10, 5000, 1, 0, 100));

            Assert.AreEqual(2, info["count"].Value<int>(), "expected exactly two hits: " + info);
            Assert.IsFalse(info["truncated"].Value<bool>());
            var hits = (JArray)info["hits"];
            Assert.AreEqual(near.name, hits[0]["gameObject"].Value<string>(), "nearest hit first");
            Assert.AreEqual(far.name, hits[1]["gameObject"].Value<string>());
            Assert.LessOrEqual(hits[0]["distance"].Value<float>(), hits[1]["distance"].Value<float>());
        }

        [Test]
        public void RaycastAll_ZeroDirection_ReturnsInvalidArgument()
        {
            AssertError(Physics2DTools.RaycastAll(0, 0, 0, 0), "InvalidArgument");
        }

        // GetContacts

        [Test]
        public void GetContacts_InEditMode_ReportsZeroContactsHonestly()
        {
            if (EditorApplication.isPlaying)
                Assert.Ignore("test asserts the edit-mode shape; skipped while playing");

            var go = SpawnBox2D("ContactBody", new Vector2(0, 5000));
            Physics2D.SyncTransforms();

            var info = ParseJson(Physics2DTools.GetContacts(go));

            Assert.IsFalse(info["isPlaying"].Value<bool>());
            Assert.AreEqual(0, info["contactCount"].Value<int>());
            Assert.IsFalse(string.IsNullOrEmpty(info["note"]?.Value<string>()),
                "edit mode must carry the 'contacts only exist in play mode' note");
        }

        [Test]
        public void GetContacts_BadLayerFilter_ReturnsNotFound()
        {
            var go = SpawnBox2D("ContactBody", new Vector2(0, 5000));
            AssertError(Physics2DTools.GetContacts(go, layerFilter: "__no_such_layer__"), "NotFound");
        }

        [Test]
        public async Task GetContacts_ViaDispatcher_MissingGameObject_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(Physics2DTools).GetMethod(nameof(Physics2DTools.GetContacts)),
                new { gameObjectPath = "nope" });
            AssertError(result, "NotFound");
        }
    }
}
