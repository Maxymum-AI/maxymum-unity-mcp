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
    public class MeshToolsTests : ToolTestBase
    {
        const string FixtureName = "MeshToolsTests";
        string _scratch;

        [SetUp]
        public override void SetUp()
        {
            base.SetUp();
            _scratch = EnsureScratchFolder(FixtureName);
        }

        [TearDown]
        public override void TearDown()
        {
            DeleteScratchFolder(FixtureName);
            base.TearDown();
        }

        [Test]
        public void CreateQuad_WritesAssetWithExpectedShape()
        {
            var path = $"{_scratch}/Quad.asset";
            var info = ParseJson(MeshTools.CreateQuad(path, 2f, 3f));

            Assert.AreEqual(path, info["assetPath"].Value<string>());
            Assert.AreEqual(false, info["replaced"].Value<bool>());

            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            Assert.IsNotNull(mesh);
            Assert.AreEqual(4, mesh.vertexCount);
            Assert.AreEqual(2, mesh.triangles.Length / 3);
            Assert.AreEqual(2f, mesh.bounds.size.x, 0.001f);
            Assert.AreEqual(3f, mesh.bounds.size.y, 0.001f);
        }

        [Test]
        public void CreateQuad_BadExtension_ReturnsInvalidArgument()
        {
            AssertError(MeshTools.CreateQuad($"{_scratch}/Quad.notanasset"), "InvalidArgument");
        }

        [Test]
        public void CreateQuad_SecondCall_ReplacesAssetInPlace()
        {
            var path = $"{_scratch}/Quad.asset";
            ParseJson(MeshTools.CreateQuad(path, 1f, 1f));
            var info = ParseJson(MeshTools.CreateQuad(path, 5f, 5f));
            Assert.AreEqual(true, info["replaced"].Value<bool>());

            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            Assert.AreEqual(5f, mesh.bounds.size.x, 0.001f);
        }

        [Test]
        public void CreateFromArrays_HappyPath_BuildsTriangle()
        {
            var path = $"{_scratch}/Tri.asset";
            var verts = new[] { 0f, 0f, 0f,   1f, 0f, 0f,   0f, 1f, 0f }; // 3 vertices
            var tris = new[] { 0, 1, 2 };
            var uvs = new[] { 0f, 0f,  1f, 0f,  0f, 1f };

            var info = ParseJson(MeshTools.CreateFromArrays(path, verts, tris, uvs));
            Assert.AreEqual(3, info["vertexCount"].Value<int>());
            Assert.AreEqual(1, info["triangleCount"].Value<int>());

            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            Assert.IsNotNull(mesh);
            Assert.AreEqual(3, mesh.vertexCount);
            Assert.AreEqual(3, mesh.uv.Length);
        }

        [Test]
        public void CreateFromArrays_VertexLengthNotMultipleOfThree_Errors()
        {
            AssertError(MeshTools.CreateFromArrays(
                $"{_scratch}/Bad.asset",
                vertices: new[] { 0f, 0f },
                triangles: new[] { 0, 1, 2 }),
                "InvalidArgument");
        }

        [Test]
        public void CreateFromArrays_TriangleIndexOutOfRange_Errors()
        {
            AssertError(MeshTools.CreateFromArrays(
                $"{_scratch}/Bad.asset",
                vertices: new[] { 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 0f },
                triangles: new[] { 0, 1, 7 }),  // index 7 is out of range
                "InvalidArgument");
        }

        [Test]
        public void CreateFromArrays_UvLengthMismatch_Errors()
        {
            AssertError(MeshTools.CreateFromArrays(
                $"{_scratch}/Bad.asset",
                vertices: new[] { 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 0f },
                triangles: new[] { 0, 1, 2 },
                uvs: new[] { 0f, 0f }),  // expected 6 floats for 3 verts
                "InvalidArgument");
        }

        [Test]
        public void CreateFromArrays_EmptyTriangles_Errors()
        {
            AssertError(MeshTools.CreateFromArrays(
                $"{_scratch}/Bad.asset",
                vertices: new[] { 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 0f },
                triangles: new int[0]),
                "InvalidArgument");
        }

        [Test]
        public void GetInfo_ExistingMesh_ReturnsExpectedKeys()
        {
            var path = $"{_scratch}/Quad.asset";
            ParseJson(MeshTools.CreateQuad(path));
            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            var info = ParseJson(MeshTools.GetInfo(mesh));
            Assert.AreEqual(4, info["vertexCount"].Value<int>());
            Assert.AreEqual(2, info["triangleCount"].Value<int>());
            Assert.IsNotNull(info["bounds"]);
        }

        [Test]
        public async Task GetInfo_UnknownAsset_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(MeshTools).GetMethod(nameof(MeshTools.GetInfo)),
                new { meshPath = "Assets/__no_such_mesh__.asset" });
            AssertError(result, "NotFound");
        }

        // These go through the dispatcher, as a client call does.

        [Test]
        public async Task GetInfo_ViaDispatcher_WithMeshPath_ReturnsExpectedKeys()
        {
            var path = $"{_scratch}/Quad.asset";
            ParseJson(MeshTools.CreateQuad(path));

            var result = await InvokeAsync(
                typeof(MeshTools).GetMethod(nameof(MeshTools.GetInfo)),
                new { meshPath = path });

            var info = ParseJson(result);
            Assert.AreEqual(4, info["vertexCount"].Value<int>());
            Assert.AreEqual(2, info["triangleCount"].Value<int>());
            Assert.IsNotNull(info["bounds"]);
        }
    }
}
