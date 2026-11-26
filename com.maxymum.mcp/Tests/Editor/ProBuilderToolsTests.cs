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
    // ProBuilder is optional, so these tests are ignored without it. Each creating tool returns the new GameObject path, and the test destroys it in a finally.
    [TestFixture]
    public class ProBuilderToolsTests : ToolTestBase
    {
        static bool PackageAvailable() =>
            ToolHelpers.FindType("UnityEngine.ProBuilder.ProBuilderMesh") != null;

        static void DestroyByPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            var go = ToolHelpers.FindGameObjectByPath(path);
            if (go != null) Object.DestroyImmediate(go);
        }

        static string CreateCube()
        {
            var json = ParseJson(ProBuilderTools.CreateShape("cube"));
            return json["path"]?.Value<string>();
        }

        // probuilder_create_shape

        [Test]
        public void CreateShape_Cube_HasPositiveCounts()
        {
            if (!PackageAvailable()) Assert.Ignore("ProBuilder not installed");
            string path = null;
            try
            {
                var json = ParseJson(ProBuilderTools.CreateShape("cube"));
                path = json["path"]?.Value<string>();
                Assert.IsNotNull(path, "created shape should report a path");
                Assert.IsTrue(json["isProBuilderMesh"].Value<bool>(), "created object should be a ProBuilderMesh");
                Assert.Greater(json["faceCount"].Value<int>(), 0, "a cube should have faces");
                Assert.Greater(json["vertexCount"].Value<int>(), 0, "a cube should have vertices");
                Assert.Greater(json["edgeCount"].Value<int>(), 0, "a cube should have edges");

                var go = ToolHelpers.FindGameObjectByPath(path);
                Assert.IsNotNull(go, "the created GameObject should be findable by path");
                Assert.IsNotNull(go.GetComponent(ToolHelpers.FindType("UnityEngine.ProBuilder.ProBuilderMesh")),
                    "the created GameObject should carry a ProBuilderMesh");
            }
            finally { DestroyByPath(path); }
        }

        [Test]
        public void CreateShape_CustomName_IsApplied()
        {
            if (!PackageAvailable()) Assert.Ignore("ProBuilder not installed");
            string path = null;
            try
            {
                var json = ParseJson(ProBuilderTools.CreateShape("stair", name: "MyStairs"));
                path = json["path"]?.Value<string>();
                Assert.AreEqual("MyStairs", path);
            }
            finally { DestroyByPath(path); }
        }

        [Test]
        public void CreateShape_InvalidShape_ReturnsInvalidArgument()
        {
            if (!PackageAvailable()) Assert.Ignore("ProBuilder not installed");
            AssertError(ProBuilderTools.CreateShape("not_a_real_shape"), "InvalidArgument");
        }

        // probuilder_get_info

        [Test]
        public void GetInfo_OnProBuilderMesh_ReportsCounts()
        {
            if (!PackageAvailable()) Assert.Ignore("ProBuilder not installed");
            string path = null;
            try
            {
                path = CreateCube();
                var json = ParseJson(ProBuilderTools.GetInfo(path));
                Assert.IsTrue(json["isProBuilderMesh"].Value<bool>());
                Assert.Greater(json["faceCount"].Value<int>(), 0);
                Assert.Greater(json["triangleCount"].Value<int>(), 0);
            }
            finally { DestroyByPath(path); }
        }

        [Test]
        public void GetInfo_OnPlainGameObject_ReportsNotProBuilder()
        {
            if (!PackageAvailable()) Assert.Ignore("ProBuilder not installed");
            var go = Spawn("PlainObject", _root.transform);
            var json = ParseJson(ProBuilderTools.GetInfo(PathOf(go)));
            Assert.IsFalse(json["isProBuilderMesh"].Value<bool>(),
                "a GameObject without a ProBuilderMesh should report isProBuilderMesh=false");
        }

        [Test]
        public void GetInfo_MissingGameObject_ReturnsNotFound()
        {
            if (!PackageAvailable()) Assert.Ignore("ProBuilder not installed");
            AssertError(ProBuilderTools.GetInfo("no/such/object"), "NotFound");
        }

        // probuilder_subdivide

        [Test]
        public void Subdivide_IncreasesFaceAndVertexCounts()
        {
            if (!PackageAvailable()) Assert.Ignore("ProBuilder not installed");
            string path = null;
            try
            {
                path = CreateCube();
                var before = ParseJson(ProBuilderTools.GetInfo(path));
                int faceBefore = before["faceCount"].Value<int>();
                int vertBefore = before["vertexCount"].Value<int>();

                var after = ParseJson(ProBuilderTools.Subdivide(path));
                Assert.Greater(after["faceCount"].Value<int>(), faceBefore,
                    "subdivide should increase the face count");
                Assert.Greater(after["vertexCount"].Value<int>(), vertBefore,
                    "subdivide should increase the vertex count");
            }
            finally { DestroyByPath(path); }
        }

        // probuilder_extrude

        [Test]
        public void Extrude_ChangesCounts()
        {
            if (!PackageAvailable()) Assert.Ignore("ProBuilder not installed");
            string path = null;
            try
            {
                path = CreateCube();
                var before = ParseJson(ProBuilderTools.GetInfo(path));
                int faceBefore = before["faceCount"].Value<int>();

                var after = ParseJson(ProBuilderTools.Extrude(path, distance: 0.5f));
                Assert.Greater(after["faceCount"].Value<int>(), faceBefore,
                    "extruding every face should add new side faces");
                Assert.AreEqual(faceBefore, after["facesOperatedOn"].Value<int>(),
                    "facesOperatedOn should equal the original face count when no subset is given");
            }
            finally { DestroyByPath(path); }
        }

        [Test]
        public void Extrude_OutOfRangeFaceIndex_ReturnsInvalidArgument()
        {
            if (!PackageAvailable()) Assert.Ignore("ProBuilder not installed");
            string path = null;
            try
            {
                path = CreateCube();
                AssertError(ProBuilderTools.Extrude(path, 0.5f, new[] { 9999 }), "InvalidArgument");
            }
            finally { DestroyByPath(path); }
        }

        [Test]
        public void Extrude_MissingGameObject_ReturnsNotFound()
        {
            if (!PackageAvailable()) Assert.Ignore("ProBuilder not installed");
            AssertError(ProBuilderTools.Extrude("no/such/object", 0.5f), "NotFound");
        }

        [Test]
        public void Op_OnNonProBuilderObject_ReturnsNotFound()
        {
            if (!PackageAvailable()) Assert.Ignore("ProBuilder not installed");
            var go = Spawn("PlainObject", _root.transform);
            AssertError(ProBuilderTools.Subdivide(PathOf(go)), "NotFound");
        }

        // probuilder_merge_faces

        [Test]
        public void MergeFaces_TooFewIndices_ReturnsInvalidArgument()
        {
            if (!PackageAvailable()) Assert.Ignore("ProBuilder not installed");
            string path = null;
            try
            {
                path = CreateCube();
                AssertError(ProBuilderTools.MergeFaces(path, new[] { 0 }), "InvalidArgument");
            }
            finally { DestroyByPath(path); }
        }
    }
}
