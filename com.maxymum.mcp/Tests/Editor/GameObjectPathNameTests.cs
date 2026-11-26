// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using Maxymum.Mcp.Core.Registration;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// The GameObject a tool acts on is gameObjectPath, whatever component it must carry. A
    /// GameObject in another role keeps its own name (parentPath, prefabPath), and so does a second
    /// component parameter.
    /// </summary>
    [TestFixture]
    public class GameObjectPathNameTests : ToolTestBase
    {
        static JObject Props(System.Type type, string method) =>
            (JObject)JsonSchemaGenerator.GenerateToolSchema(type.GetMethod(method).GetParameters())["properties"];

        [Test]
        public void TheComponentATakesActsOn_IsCalledGameObjectPath()
        {
            var props = Props(typeof(CameraTools), nameof(CameraTools.GetInfo));
            Assert.IsNotNull(props["gameObjectPath"], "camera_get_info has no gameObjectPath: " + props);
            Assert.IsNull(props["cameraPath"]);
            // The description says what the GameObject must carry.
            StringAssert.Contains("Camera", props["gameObjectPath"]["description"]?.Value<string>() ?? "");
        }

        [Test]
        public void AGameObjectInAnotherRole_KeepsItsName()
        {
            var props = Props(typeof(GameObjectTools), nameof(GameObjectTools.Create));
            Assert.IsNotNull(props["parentPath"]);
            Assert.IsNull(props["gameObjectPath"], "a parent was renamed as if it were the tool's subject");
        }

        [Test]
        public void AToolWhoseGameObjectPathIsTaken_KeepsTheComponentsName()
        {
            var props = Props(typeof(AnimationTools), nameof(AnimationTools.SamplePose));
            Assert.IsNotNull(props["gameObjectPath"]);
            Assert.IsNotNull(props["cameraPath"], "two parameters would have shared one name");
        }

        [Test]
        public async Task ACallWithGameObjectPath_ReachesTheComponent()
        {
            var go = new GameObject("__CameraProbe", typeof(Camera));
            go.transform.SetParent(_root.transform);
            var result = await InvokeAsync(typeof(CameraTools).GetMethod(nameof(CameraTools.GetInfo)),
                new JObject { ["gameObjectPath"] = PathOf(go) });
            AssertSuccess(result);
        }

        [Test]
        public async Task TheOldNameIsAnsweredWithTheNewOne()
        {
            var go = new GameObject("__CameraProbe", typeof(Camera));
            go.transform.SetParent(_root.transform);
            var result = await InvokeAsync(typeof(CameraTools).GetMethod(nameof(CameraTools.GetInfo)),
                new JObject { ["cameraPath"] = PathOf(go) });

            var body = JObject.Parse(result.Content[0].Text);
            StringAssert.Contains("gameObjectPath", body["message"] + " " + body["hint"], "the caller is not told the new name");
        }

        [Test]
        public async Task AnotherToolsOldName_IsNotCalledARename()
        {
            // lightPath was never a camera_get_info parameter, so the error must not call it renamed.
            var result = await InvokeAsync(typeof(CameraTools).GetMethod(nameof(CameraTools.GetInfo)),
                new JObject { ["lightPath"] = "Anything" });

            StringAssert.DoesNotContain("renamed", JObject.Parse(result.Content[0].Text)["message"]?.Value<string>() ?? "");
        }
    }
}
