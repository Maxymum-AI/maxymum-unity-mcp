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
    /// Any particle module is read and set, including velocity, noise, collision, trails,
    /// texture sheet and the renderer's material.
    /// </summary>
    [TestFixture]
    public class ParticleModuleTests : ToolTestBase
    {
        const string Fixture = "ParticleModules";

        [TearDown]
        public void RemoveFolder() => DeleteScratchFolder(Fixture);

        static Task<McpToolResult> Call(string method, JObject args)
        {
            var info = typeof(ParticleSystemTools).GetMethod(method, BindingFlags.Public | BindingFlags.Static);
            Assert.IsNotNull(info, $"there is no ParticleSystemTools.{method}");
            return InvokeAsync(info, args);
        }

        [Test]
        public async Task AnyModuleIsReadAndSet_AndABadValueChangesNothing()
        {
            var go = Spawn("ModuleProbe", _root.transform);
            var ps = go.AddComponent<ParticleSystem>();
            var path = PathOf(go);

            var read = await Call("GetModule", new JObject { ["gameObjectPath"] = path, ["module"] = "noise" });
            AssertSuccess(read);
            var names = ParseJson(read)["properties"]?.Select(p => p["path"]?.Value<string>()).ToList();
            CollectionAssert.Contains(names, "enabled", ParseJson(read).ToString());

            AssertSuccess(await Call("SetModule", new JObject
            {
                ["gameObjectPath"] = path, ["module"] = "noise",
                ["properties"] = new JObject { ["enabled"] = true, ["strength.scalar"] = 0.5 },
            }));
            Assert.IsTrue(ps.noise.enabled, "noise was not enabled");
            Assert.AreEqual(0.5f, ps.noise.strength.constant, 1e-5);

            AssertError(await Call("SetModule", new JObject
            {
                ["gameObjectPath"] = path, ["module"] = "trails",
                ["properties"] = new JObject { ["enabled"] = true, ["noSuchSetting"] = 1 },
            }), "InvalidArgument");
            Assert.IsFalse(ps.trails.enabled, "a refused call changed a setting");
            AssertError(await Call("GetModule", new JObject { ["gameObjectPath"] = path, ["module"] = "sparkles" }), "InvalidArgument");
        }

        [Test]
        public async Task TheRenderersMaterialAndModeAreSet()
        {
            var go = Spawn("RendererProbe", _root.transform);
            go.AddComponent<ParticleSystem>();
            var folder = EnsureScratchFolder(Fixture);
            var matPath = folder + "/Spark.mat";
            AssetDatabase.CreateAsset(new Material(Shader.Find("Hidden/InternalErrorShader")), matPath);

            AssertSuccess(await Call("SetRenderer", new JObject
            {
                ["gameObjectPath"] = PathOf(go), ["materialPath"] = matPath, ["renderMode"] = "Stretch",
            }));
            var renderer = go.GetComponent<ParticleSystemRenderer>();
            Assert.AreEqual(matPath, AssetDatabase.GetAssetPath(renderer.sharedMaterial));
            Assert.AreEqual(ParticleSystemRenderMode.Stretch, renderer.renderMode);
            AssertError(await Call("SetRenderer", new JObject { ["gameObjectPath"] = PathOf(go), ["renderMode"] = "Sideways" }), "InvalidArgument");
        }
    }
}
