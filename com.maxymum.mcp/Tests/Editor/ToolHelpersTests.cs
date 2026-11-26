// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class ToolHelpersTests : ToolTestBase
    {
        // FindGameObjectByPath

        [Test]
        public void FindGameObjectByPath_NullOrEmpty_ReturnsNull()
        {
            Assert.IsNull(ToolHelpers.FindGameObjectByPath(null));
            Assert.IsNull(ToolHelpers.FindGameObjectByPath(""));
        }

        [Test]
        public void FindGameObjectByPath_RootMatch_ReturnsRoot()
        {
            var found = ToolHelpers.FindGameObjectByPath(_root.name);
            Assert.AreSame(_root, found);
        }

        [Test]
        public void FindGameObjectByPath_NestedMatch_TraversesHierarchy()
        {
            var child = Spawn("child", _root.transform);
            var grandchild = Spawn("grand", child.transform);

            var found = ToolHelpers.FindGameObjectByPath($"{_root.name}/child/grand");

            Assert.AreSame(grandchild, found);
        }

        [Test]
        public void FindGameObjectByPath_UnknownRoot_ReturnsNull()
        {
            Assert.IsNull(ToolHelpers.FindGameObjectByPath("does-not-exist"));
        }

        [Test]
        public void FindGameObjectByPath_UnknownIntermediate_ReturnsNull()
        {
            Spawn("child", _root.transform);
            Assert.IsNull(ToolHelpers.FindGameObjectByPath($"{_root.name}/missing/something"));
        }

        // GameObjectToPath

        [Test]
        public void GameObjectToPath_Null_ReturnsNull()
        {
            Assert.IsNull(ToolHelpers.GameObjectToPath(null));
        }

        [Test]
        public void GameObjectToPath_Root_ReturnsName()
        {
            Assert.AreEqual(_root.name, ToolHelpers.GameObjectToPath(_root));
        }

        [Test]
        public void GameObjectToPath_Nested_BuildsSlashSeparatedPath()
        {
            var child = Spawn("child", _root.transform);
            var grand = Spawn("grand", child.transform);

            Assert.AreEqual($"{_root.name}/child/grand", ToolHelpers.GameObjectToPath(grand));
        }

        [Test]
        public void GameObjectToPath_RoundTripsWithFindGameObjectByPath()
        {
            var child = Spawn("c", _root.transform);
            var grand = Spawn("g", child.transform);

            var path = ToolHelpers.GameObjectToPath(grand);
            var found = ToolHelpers.FindGameObjectByPath(path);

            Assert.AreSame(grand, found);
        }

        // FindType

        [Test]
        public void FindType_NullOrEmpty_ReturnsNull()
        {
            Assert.IsNull(ToolHelpers.FindType(null));
            Assert.IsNull(ToolHelpers.FindType(""));
        }

        [Test]
        public void FindType_FullyQualifiedUnityType_Resolves()
        {
            Assert.AreEqual(typeof(Transform), ToolHelpers.FindType("UnityEngine.Transform"));
        }

        [Test]
        public void FindType_ShortNameInUnityNamespace_Resolves()
        {
            Assert.AreEqual(typeof(Transform), ToolHelpers.FindType("Transform"));
            Assert.AreEqual(typeof(Camera), ToolHelpers.FindType("Camera"));
        }

        [Test]
        public void FindType_UnknownName_ReturnsNull()
        {
            Assert.IsNull(ToolHelpers.FindType("Definitely.Not.A.Real.Type"));
        }

        // SerializeGameObjectInfo

        [Test]
        public void SerializeGameObjectInfo_HasExpectedFields()
        {
            var go = Spawn("info-target", _root.transform);
            go.AddComponent<BoxCollider>();

            var json = ToolHelpers.SerializeGameObjectInfo(go);

            Assert.AreEqual("info-target", json["name"]?.Value<string>());
            Assert.AreEqual(ToolHelpers.GameObjectToPath(go), json["path"]?.Value<string>());
            Assert.IsNotNull(json["tag"]);
            Assert.IsNotNull(json["layer"]);
            Assert.IsNotNull(json["activeSelf"]);
            Assert.IsNotNull(json["activeInHierarchy"]);
            Assert.IsNotNull(json["isStatic"]);
            Assert.AreEqual(0, json["childCount"]?.Value<int>());

            var components = json["components"] as JArray;
            Assert.IsNotNull(components);
            CollectionAssert.Contains(
                components.Values<string>().ToArray(),
                "Transform");
            CollectionAssert.Contains(
                components.Values<string>().ToArray(),
                "BoxCollider");
        }

        // Vector, Quaternion and Color serializers

        [Test]
        public void SerializeVector3_HasXyz()
        {
            var json = ToolHelpers.SerializeVector3(new Vector3(1.5f, -2f, 3.25f));
            Assert.AreEqual(1.5f, json["x"]?.Value<float>());
            Assert.AreEqual(-2f, json["y"]?.Value<float>());
            Assert.AreEqual(3.25f, json["z"]?.Value<float>());
        }

        [Test]
        public void SerializeQuaternion_ReturnsEulerAngles()
        {
            var json = ToolHelpers.SerializeQuaternion(Quaternion.Euler(45, 90, 0));
            Assert.IsNotNull(json["x"]);
            Assert.IsNotNull(json["y"]);
            Assert.IsNotNull(json["z"]);
            Assert.IsNull(json["w"], "SerializeQuaternion stores Euler angles, not raw quaternion components");
        }

        [Test]
        public void SerializeColor_HasRgba()
        {
            var json = ToolHelpers.SerializeColor(new Color(0.1f, 0.2f, 0.3f, 0.4f));
            Assert.AreEqual(0.1f, json["r"]?.Value<float>());
            Assert.AreEqual(0.2f, json["g"]?.Value<float>());
            Assert.AreEqual(0.3f, json["b"]?.Value<float>());
            Assert.AreEqual(0.4f, json["a"]?.Value<float>());
        }

        // BuildHierarchy

        [Test]
        public void BuildHierarchy_ReturnsImmediateChildren()
        {
            Spawn("a", _root.transform);
            Spawn("b", _root.transform);

            var array = new JArray();
            ToolHelpers.BuildHierarchy(_root.transform, array, currentDepth: 0, maxDepth: 5, new GameObjectPath.Cache());

            Assert.AreEqual(2, array.Count);
        }

        [Test]
        public void BuildHierarchy_RespectsMaxDepth()
        {
            var a = Spawn("a", _root.transform);
            Spawn("a-child", a.transform);

            var array = new JArray();
            ToolHelpers.BuildHierarchy(_root.transform, array, currentDepth: 0, maxDepth: 0, new GameObjectPath.Cache());

            Assert.AreEqual(1, array.Count);
            // maxDepth 0 includes the immediate child but not its children.
            Assert.IsNull(array[0]["children"]);
        }

        [Test]
        public void ToJson_FormatsIndented()
        {
            var token = JObject.Parse("{\"a\":1}");
            var pretty = ToolHelpers.ToJson(token);
            StringAssert.Contains("\n", pretty);
            StringAssert.Contains("\"a\"", pretty);
        }

        // FormatTypeName

        [Test]
        public void FormatTypeName_Null_ReturnsNull()
        {
            Assert.IsNull(ToolHelpers.FormatTypeName(null));
        }

        [Test]
        public void FormatTypeName_NonGeneric_ReturnsFullName()
        {
            Assert.AreEqual("UnityEngine.Transform", ToolHelpers.FormatTypeName(typeof(UnityEngine.Transform)));
        }

        [Test]
        public void FormatTypeName_GenericClosed_ReturnsConstructedForm()
        {
            // Type arguments use their short name, as in List<Int32>.
            var formatted = ToolHelpers.FormatTypeName(typeof(System.Collections.Generic.List<int>));
            StringAssert.StartsWith("System.Collections.Generic.List<", formatted);
            StringAssert.EndsWith(">", formatted);
            StringAssert.Contains("Int32", formatted);
        }

        // ShouldSkipAssembly

        [Test]
        public void ShouldSkipAssembly_SystemAssembly_ReturnsTrue()
        {
            // System.Linq's assembly name starts with System. on every runtime.
            var sysAsm = typeof(System.Linq.Enumerable).Assembly;
            // baseType is outside System, so the same assembly exception does not apply.
            Assert.IsTrue(ToolHelpers.ShouldSkipAssembly(sysAsm, typeof(UnityEngine.Transform)));
        }

        [Test]
        public void ShouldSkipAssembly_NonSystemAssembly_ReturnsFalse()
        {
            // The skip list holds only BCL assemblies.
            var unityAsm = typeof(UnityEngine.Transform).Assembly;
            Assert.IsFalse(ToolHelpers.ShouldSkipAssembly(unityAsm, typeof(UnityEngine.GameObject)));
        }

        [Test]
        public void ShouldSkipAssembly_SameAsBaseType_ReturnsFalse()
        {
            // The base type's own assembly is never skipped, so Attribute subclasses in mscorlib stay findable.
            var sysAsm = typeof(System.Linq.Enumerable).Assembly;
            var sysSibling = typeof(System.Linq.Enumerable);
            Assert.IsFalse(ToolHelpers.ShouldSkipAssembly(sysAsm, sysSibling));
        }
    }
}
