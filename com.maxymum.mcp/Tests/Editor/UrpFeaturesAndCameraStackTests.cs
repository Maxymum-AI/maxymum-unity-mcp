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
    /// Adding, switching off and removing a renderer feature, and stacking overlay cameras. Works
    /// on a pipeline asset of its own in a scratch folder, never the project's.
    /// </summary>
    [TestFixture]
    public class UrpFeaturesAndCameraStackTests : ToolTestBase
    {
        const string Fixture = "UrpFeaturesAndCameraStack";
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

        /// <summary>Make a URP pipeline asset with one renderer through URP's public API.</summary>
        string MakePipeline(out ScriptableObject rendererData)
        {
            var rendererType = ToolHelpers.FindType("UnityEngine.Rendering.Universal.UniversalRendererData");
            var pipelineType = ToolHelpers.FindType("UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset");
            if (rendererType == null || pipelineType == null) Assert.Ignore("Universal RP not installed");
            rendererData = ScriptableObject.CreateInstance(rendererType);
            AssetDatabase.CreateAsset(rendererData, _folder + "/Renderer.asset");
            var create = pipelineType.GetMethod("Create", BindingFlags.Public | BindingFlags.Static, null,
                new[] { ToolHelpers.FindType("UnityEngine.Rendering.Universal.ScriptableRendererData") }, null);
            Assert.IsNotNull(create, "UniversalRenderPipelineAsset.Create(ScriptableRendererData) not found");
            var pipeline = (Object)create.Invoke(null, new object[] { rendererData });
            var path = _folder + "/Pipeline.asset";
            AssetDatabase.CreateAsset(pipeline, path);
            return path;
        }

        static string[] FeatureNames(ScriptableObject rendererData)
        {
            using (var so = new SerializedObject(rendererData))
            {
                var list = so.FindProperty("m_RendererFeatures");
                return Enumerable.Range(0, list.arraySize).Select(i => list.GetArrayElementAtIndex(i).objectReferenceValue?.name).ToArray();
            }
        }

        [Test]
        public async Task ARendererFeatureIsAdded_SwitchedOff_AndRemoved()
        {
            var pipeline = MakePipeline(out var rendererData);
            var t = typeof(RenderPipelineTools);

            AssertSuccess(await Call(t, "AddRendererFeature", new JObject { ["featureType"] = "RenderObjects", ["name"] = "Outline", ["pipelinePath"] = pipeline }));
            CollectionAssert.AreEqual(new[] { "Outline" }, FeatureNames(rendererData));
            AssertError(await Call(t, "AddRendererFeature", new JObject { ["featureType"] = "RenderObjects", ["name"] = "Outline", ["pipelinePath"] = pipeline }), "Conflict");
            AssertError(await Call(t, "AddRendererFeature", new JObject { ["featureType"] = "NoSuchFeature", ["pipelinePath"] = pipeline }), "InvalidArgument");

            AssertSuccess(await Call(t, "SetRendererFeatureEnabled", new JObject { ["name"] = "Outline", ["enabled"] = false, ["pipelinePath"] = pipeline }));
            var listed = ParseJson(await Call(t, "ListRendererFeatures", new JObject { ["pipelinePath"] = pipeline }));
            Assert.AreEqual(false, listed["renderers"]?[0]?["features"]?[0]?["enabled"]?.Value<bool>(), listed.ToString());

            AssertSuccess(await Call(t, "RemoveRendererFeature", new JObject { ["name"] = "Outline", ["pipelinePath"] = pipeline }));
            CollectionAssert.IsEmpty(FeatureNames(rendererData));
            var subAssets = AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GetAssetPath(rendererData)).Where(a => a != null && a != rendererData);
            CollectionAssert.IsEmpty(subAssets.Select(a => a.name), "the removed feature is still a sub-asset");
            AssertError(await Call(t, "RemoveRendererFeature", new JObject { ["name"] = "Outline", ["pipelinePath"] = pipeline }), "NotFound");
        }

        [Test]
        public async Task OverlayCamerasAreStackedOnABaseCamera()
        {
            if (ToolHelpers.FindType("UnityEngine.Rendering.Universal.UniversalAdditionalCameraData") == null) Assert.Ignore("Universal RP not installed");
            var baseCam = Spawn("StackBase", _root.transform).AddComponent<Camera>();
            var hud = Spawn("StackHud", _root.transform).AddComponent<Camera>();
            var other = Spawn("StackOtherBase", _root.transform).AddComponent<Camera>();
            var t = typeof(CameraTools);

            AssertSuccess(await Call(t, "SetRenderType", new JObject { ["gameObjectPath"] = PathOf(hud.gameObject), ["renderType"] = "Overlay" }));
            AssertError(await Call(t, "SetStack", new JObject { ["gameObjectPath"] = PathOf(baseCam.gameObject), ["overlayPaths"] = new JArray(PathOf(other.gameObject)) }), "InvalidArgument");
            AssertError(await Call(t, "SetStack", new JObject { ["gameObjectPath"] = PathOf(hud.gameObject), ["overlayPaths"] = new JArray() }), "InvalidArgument");

            var set = await Call(t, "SetStack", new JObject { ["gameObjectPath"] = PathOf(baseCam.gameObject), ["overlayPaths"] = new JArray(PathOf(hud.gameObject)) });
            AssertSuccess(set);
            var body = ParseJson(set);
            Assert.AreEqual("Base", body["renderType"]?.Value<string>(), body.ToString());
            CollectionAssert.AreEqual(new[] { PathOf(hud.gameObject) }, body["stack"]?.Values<string>().ToArray(), body.ToString());
        }
    }
}
