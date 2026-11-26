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
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// A bake is saved as a NavMesh asset, every agent type is listed, and changed assets can be
    /// saved.
    /// </summary>
    [TestFixture]
    public class NavMeshBakeAndAssetSaveTests : ToolTestBase
    {
        const string Fixture = "NavMeshBakeAndAssetSave";

        [TearDown]
        public void RemoveFolder() => DeleteScratchFolder(Fixture);

        static Task<McpToolResult> Call(System.Type type, string method, JObject args)
        {
            var info = type.GetMethod(method, BindingFlags.Public | BindingFlags.Static);
            Assert.IsNotNull(info, $"there is no {type.Name}.{method}");
            return InvokeAsync(info, args);
        }

        [Test]
        public async Task ABakeIsSavedAsANavMeshAsset()
        {
            var surfaceType = ToolHelpers.FindType("NavMeshSurface");
            if (surfaceType == null) Assert.Ignore("AI Navigation not installed");
            if (Resources.FindObjectsOfTypeAll(surfaceType).OfType<Component>().Any(c => c.gameObject.scene.IsValid()))
                Assert.Ignore("a loaded scene has a NavMeshSurface of its own, which a bake would change");
            var plane = GameObject.CreatePrimitive(PrimitiveType.Plane);
            plane.name = "NavMeshBakeProbe";
            plane.transform.SetParent(_root.transform);
            var surface = plane.AddComponent(surfaceType);
            string asset = null;
            try
            {
                var result = await Call(typeof(NavigationTools), "Bake", new JObject());
                AssertSuccess(result);
                asset = ParseJson(result)["surfaces"]?[0]?["asset"]?.Value<string>();
                Assert.IsFalse(string.IsNullOrEmpty(asset), ParseJson(result).ToString());
                var data = surfaceType.GetProperty("navMeshData").GetValue(surface) as Object;
                Assert.IsNotNull(data, "the surface has no NavMesh after the bake");
                Assert.IsTrue(EditorUtility.IsPersistent(data), "the NavMesh was not saved as an asset");
                Assert.AreEqual(asset, AssetDatabase.GetAssetPath(data));
            }
            finally
            {
                Object.DestroyImmediate(plane);
                if (!string.IsNullOrEmpty(asset)) AssetDatabase.DeleteAsset(asset);
            }
        }

        [Test]
        public void EveryAgentTypeIsListed_WithWhereToChangeIt()
        {
            var body = ParseJson(NavigationTools.GetSettings());
            var types = body["agentTypes"] as JArray;
            Assert.IsNotNull(types, body.ToString());
            Assert.AreEqual(UnityEngine.AI.NavMesh.GetSettingsCount(), types.Count);
            Assert.AreEqual("m_Settings.Array.data[0]", types[0]["settingsPath"]?.Value<string>());
            Assert.IsNotNull(types[0]["agentRadius"], body.ToString());
        }

        [Test]
        public async Task ChangedAssetsAreSaved()
        {
            var folder = EnsureScratchFolder(Fixture);
            var path = folder + "/Unsaved.mat";
            AssetDatabase.CreateAsset(new Material(Shader.Find("Hidden/InternalErrorShader")), path);
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            material.renderQueue = 2100;
            EditorUtility.SetDirty(material);

            var dirty = ParseJson(EditorStateTools.GetDirtyState());
            CollectionAssert.Contains(dirty["dirtyAssets"].Select(a => a["path"]?.Value<string>()).ToList(), path);

            var saved = await Call(typeof(EditorStateTools), "SaveAssets", new JObject { ["paths"] = new JArray(path) });
            AssertSuccess(saved);
            CollectionAssert.Contains(ParseJson(saved)["saved"]?.Values<string>().ToList(), path, ParseJson(saved).ToString());
            Assert.IsFalse(EditorUtility.IsDirty(material), "the material is still unsaved");
            StringAssert.Contains("2100", System.IO.File.ReadAllText(System.IO.Path.GetFullPath(path)), "the change is not in the file");
            AssertError(await Call(typeof(EditorStateTools), "SaveAssets", new JObject { ["paths"] = new JArray(folder + "/Nope.mat") }), "NotFound");
        }
    }
}
