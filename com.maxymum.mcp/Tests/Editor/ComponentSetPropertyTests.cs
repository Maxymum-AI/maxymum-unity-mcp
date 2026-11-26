// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// <c>component_set_property</c> accepts a [Flags] enum by name, since Unity serializes one as a
    /// plain Integer. It also resolves a Component field that points at a prefab asset or a child
    /// inside one.
    /// </summary>
    [TestFixture]
    public class ComponentSetPropertyTests : ToolTestBase
    {
        private const string FixtureFolder = "ComponentSetPropertyTests";
        private string _scratch;

        [SetUp]
        public override void SetUp()
        {
            base.SetUp();
            _scratch = EnsureScratchFolder(FixtureFolder);
        }

        [TearDown]
        public override void TearDown()
        {
            DeleteScratchFolder(FixtureFolder);
            base.TearDown();
        }

        private Rigidbody Body()
        {
            var go = Spawn("body", _root.transform);
            return go.AddComponent<Rigidbody>();
        }

        private object SetConstraints(Rigidbody rb, JToken value) =>
            ComponentTools.SetProperty(PathOf(rb.gameObject), "Rigidbody", "m_Constraints", value);

        // Flag enums

        [Test]
        public void AFlagEnumAcceptsTheNameTheDescriptionGivesAsItsExample()
        {
            var rb = Body();
            AssertSuccess(SetConstraints(rb, "FreezeAll"));
            Assert.AreEqual(RigidbodyConstraints.FreezeAll, rb.constraints,
                "the documented example 'FreezeAll' did not set the value");
        }

        [Test]
        public void SeveralFlagNamesCombineWithCommaOrPipe()
        {
            var rb = Body();
            var expected = RigidbodyConstraints.FreezePositionX | RigidbodyConstraints.FreezeRotationZ;

            AssertSuccess(SetConstraints(rb, "FreezePositionX, FreezeRotationZ"));
            Assert.AreEqual(expected, rb.constraints);

            rb.constraints = RigidbodyConstraints.None;
            AssertSuccess(SetConstraints(rb, "freezepositionx|FREEZEROTATIONZ"));
            Assert.AreEqual(expected, rb.constraints, "names are matched case-insensitively");
        }

        [Test]
        public void AnUnknownNameIsRefusedAndChangesNothing()
        {
            var rb = Body();
            rb.constraints = RigidbodyConstraints.FreezeRotation;

            AssertError(SetConstraints(rb, "NotAValue"), "InvalidArgument");
            Assert.AreEqual(RigidbodyConstraints.FreezeRotation, rb.constraints, "a refused value still changed the property");
        }

        [Test]
        public void IntegersStillWork()
        {
            var rb = Body();
            AssertSuccess(SetConstraints(rb, 126));
            Assert.AreEqual(RigidbodyConstraints.FreezeAll, rb.constraints);
            AssertSuccess(SetConstraints(rb, "0"));
            Assert.AreEqual(RigidbodyConstraints.None, rb.constraints, "a numeric string stopped parsing as a number");
        }

        // A component on a prefab asset

        private string MakePrefab()
        {
            var temp = new GameObject("Bullet");
            temp.AddComponent<Rigidbody>();
            var muzzle = new GameObject("Muzzle");
            muzzle.transform.SetParent(temp.transform);
            muzzle.AddComponent<Rigidbody>();
            var path = _scratch + "/Bullet.prefab";
            PrefabUtility.SaveAsPrefabAsset(temp, path);
            Object.DestroyImmediate(temp);
            return path;
        }

        private FixedJoint Joint()
        {
            var go = Body().gameObject;
            return go.AddComponent<FixedJoint>();
        }

        private object SetConnected(FixedJoint joint, string value) =>
            ComponentTools.SetProperty(PathOf(joint.gameObject), "FixedJoint", "m_ConnectedBody", value);

        [Test]
        public void AComponentFieldCanPointAtAPrefabAssetsRoot()
        {
            var prefab = MakePrefab();
            var joint = Joint();

            AssertSuccess(SetConnected(joint, prefab));
            Assert.IsNotNull(joint.connectedBody, "the reference was not set");
            Assert.AreEqual(prefab, AssetDatabase.GetAssetPath(joint.connectedBody),
                "the reference does not point into the prefab asset");
            Assert.AreEqual("Bullet", joint.connectedBody.gameObject.name);
        }

        [Test]
        public void AComponentFieldCanPointAtAChildInsideAPrefabAsset()
        {
            var prefab = MakePrefab();
            var joint = Joint();

            AssertSuccess(SetConnected(joint, prefab + "/Muzzle"));
            Assert.AreEqual("Muzzle", joint.connectedBody?.gameObject.name, "the child path did not resolve inside the prefab");
            Assert.AreEqual(prefab, AssetDatabase.GetAssetPath(joint.connectedBody));
        }

        [Test]
        public void AChildNameTwoSiblingsShareInsideAPrefabIsCalledAmbiguousNotMissing()
        {
            var temp = new GameObject("Bullet");
            for (int i = 0; i < 2; i++)
            {
                var muzzle = new GameObject("Muzzle");
                muzzle.transform.SetParent(temp.transform);
                muzzle.AddComponent<Rigidbody>();
            }
            var prefab = _scratch + "/TwinMuzzle.prefab";
            PrefabUtility.SaveAsPrefabAsset(temp, prefab);
            Object.DestroyImmediate(temp);
            var joint = Joint();

            var result = SetConnected(joint, prefab + "/Muzzle");
            AssertError(result, "InvalidArgument");
            var text = Normalize(result).Content[0].Text;
            StringAssert.Contains("ambiguous", text);
            StringAssert.Contains("'Muzzle[1]'", text);
            StringAssert.DoesNotContain("has no child", text);

            AssertSuccess(SetConnected(joint, prefab + "/Muzzle[1]"));
            Assert.AreEqual(AssetDatabase.LoadAssetAtPath<GameObject>(prefab).transform.GetChild(1).GetComponent<Rigidbody>(),
                joint.connectedBody, "the indexed spelling did not reach the second Muzzle");
        }

        [Test]
        public void AMissingChildInsideAPrefabNamesThePrefab()
        {
            var prefab = MakePrefab();
            var joint = Joint();

            var result = SetConnected(joint, prefab + "/Nope");
            AssertError(result, "InvalidArgument");
            StringAssert.Contains("has no child 'Nope'", Normalize(result).Content[0].Text);
        }
    }
}
