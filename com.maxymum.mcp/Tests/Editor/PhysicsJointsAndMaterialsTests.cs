// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Reflection;
using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Adding a joint, creating a physics material and putting one on a collider, in 3D and 2D.
    /// </summary>
    [TestFixture]
    public class PhysicsJointsAndMaterialsTests : ToolTestBase
    {
        const string Fixture = "PhysicsJointsAndMaterials";
        string _folder;

        [SetUp]
        public void MakeFolder() => _folder = EnsureScratchFolder(Fixture);

        [TearDown]
        public void RemoveFolder() => DeleteScratchFolder(Fixture);

        static Task<McpToolResult> Call(System.Type type, string method, JObject args)
        {
            var info = type.GetMethod(method, BindingFlags.Public | BindingFlags.Static);
            Assert.IsNotNull(info, $"there is no {type.Name}.{method}");
            return InvokeAsync(info, args);
        }

        [Test]
        public async Task A3DJointConnectsTwoBodies_AndNeedsARigidbodyOnTheOther()
        {
            var a = Spawn("JointA", _root.transform);
            var b = Spawn("JointB", _root.transform);
            var bare = Spawn("JointBare", _root.transform);
            b.AddComponent<Rigidbody>();

            AssertSuccess(await Call(typeof(PhysicsTools), "AddJoint", new JObject
            {
                ["gameObjectPath"] = PathOf(a), ["jointType"] = "Hinge", ["connectedBodyPath"] = PathOf(b), ["breakForce"] = 500,
            }));
            var hinge = a.GetComponent<HingeJoint>();
            Assert.IsNotNull(hinge, "no HingeJoint was added");
            Assert.AreEqual(b.GetComponent<Rigidbody>(), hinge.connectedBody);
            Assert.AreEqual(500f, hinge.breakForce);

            AssertError(await Call(typeof(PhysicsTools), "AddJoint", new JObject
            {
                ["gameObjectPath"] = PathOf(b), ["jointType"] = "Fixed", ["connectedBodyPath"] = PathOf(bare),
            }), "InvalidArgument");
            Assert.IsNull(b.GetComponent<FixedJoint>(), "a refused joint was added");
            AssertError(await Call(typeof(PhysicsTools), "AddJoint", new JObject
            {
                ["gameObjectPath"] = PathOf(b), ["jointType"] = "Rope",
            }), "InvalidArgument");
        }

        [Test]
        public async Task A3DPhysicsMaterialIsCreated_AndPutOnColliders()
        {
            var go = Spawn("MaterialTarget", _root.transform);
            var box = go.AddComponent<BoxCollider>();
            var sphere = go.AddComponent<SphereCollider>();
            var path = _folder + "/Ice.physicMaterial";

            AssertSuccess(await Call(typeof(PhysicsTools), "CreateMaterial", new JObject
            {
                ["path"] = path, ["dynamicFriction"] = 0.05, ["bounciness"] = 0.3, ["frictionCombine"] = "Minimum",
            }));
            var material = AssetDatabase.LoadAssetAtPath<PhysicsMaterial>(path);
            Assert.IsNotNull(material, "no PhysicsMaterial at " + path);
            Assert.AreEqual(0.05f, material.dynamicFriction, 1e-5);
            Assert.AreEqual(PhysicsMaterialCombine.Minimum, material.frictionCombine);
            AssertError(await Call(typeof(PhysicsTools), "CreateMaterial", new JObject { ["path"] = path }), "Conflict");

            AssertSuccess(await Call(typeof(PhysicsTools), "SetColliderMaterial", new JObject
            {
                ["gameObjectPath"] = PathOf(go), ["materialPath"] = path, ["colliderIndex"] = 1,
            }));
            Assert.IsNull(box.sharedMaterial, "the index picked the wrong collider");
            Assert.AreEqual(material, sphere.sharedMaterial);
        }

        [Test]
        public async Task A2DJointAndMaterial_WorkTheSameWay()
        {
            var a = Spawn("Joint2DA", _root.transform);
            var b = Spawn("Joint2DB", _root.transform);
            b.AddComponent<Rigidbody2D>();
            var collider = a.AddComponent<BoxCollider2D>();

            AssertSuccess(await Call(typeof(Physics2DTools), "AddJoint", new JObject
            {
                ["gameObjectPath"] = PathOf(a), ["jointType"] = "Distance", ["connectedBodyPath"] = PathOf(b), ["enableCollision"] = true,
            }));
            var joint = a.GetComponent<DistanceJoint2D>();
            Assert.IsNotNull(joint, "no DistanceJoint2D was added");
            Assert.AreEqual(b.GetComponent<Rigidbody2D>(), joint.connectedBody);
            Assert.IsTrue(joint.enableCollision);

            var path = _folder + "/Bouncy.physicsMaterial2D";
            AssertSuccess(await Call(typeof(Physics2DTools), "CreateMaterial", new JObject { ["path"] = path, ["bounciness"] = 0.9 }));
            var material = AssetDatabase.LoadAssetAtPath<PhysicsMaterial2D>(path);
            Assert.IsNotNull(material, "no PhysicsMaterial2D at " + path);
            Assert.AreEqual(0.9f, material.bounciness, 1e-5);

            AssertSuccess(await Call(typeof(Physics2DTools), "SetColliderMaterial", new JObject
            {
                ["gameObjectPath"] = PathOf(a), ["materialPath"] = path,
            }));
            Assert.AreEqual(material, collider.sharedMaterial);
        }
    }
}
