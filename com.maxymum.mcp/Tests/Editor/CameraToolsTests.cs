// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class CameraToolsTests : ToolTestBase
    {
        [Test]
        public void List_ReturnsAtLeastOneCameraWhenSceneHasOne()
        {
            var go = Spawn("TestCam", _root.transform);
            go.AddComponent<Camera>();

            var info = ParseJson(CameraTools.List());
            Assert.GreaterOrEqual(info["count"].Value<int>(), 1);
            Assert.IsNotNull(info["cameras"]);
        }

        [Test]
        public async Task GetInfo_UnknownObject_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(CameraTools).GetMethod(nameof(CameraTools.GetInfo)),
                new { gameObjectPath = "__no_such_path__" });
            AssertError(result, "NotFound");
        }

        [Test]
        public async Task GetInfo_NoCameraComponent_ReturnsNotFound()
        {
            var go = Spawn("Empty", _root.transform);
            var result = await InvokeAsync(
                typeof(CameraTools).GetMethod(nameof(CameraTools.GetInfo)),
                new { gameObjectPath = PathOf(go) });
            AssertError(result, "NotFound");
        }

        [Test]
        public void GetInfo_HappyPath_ReturnsExpectedKeys()
        {
            var go = Spawn("TestCam", _root.transform);
            var cam = go.AddComponent<Camera>();
            var info = ParseJson(CameraTools.GetInfo(cam));
            Assert.IsNotNull(info["fieldOfView"]);
            Assert.IsNotNull(info["nearClipPlane"]);
            Assert.IsNotNull(info["clearFlags"]);
            Assert.IsNotNull(info["cullingMask"]);
            Assert.IsNotNull(info["viewportRect"]);
        }

        [Test]
        public void SetProperties_NaNAndNullSkipFields()
        {
            var go = Spawn("TestCam", _root.transform);
            var cam = go.AddComponent<Camera>();
            cam.fieldOfView = 60f;
            cam.nearClipPlane = 0.3f;
            cam.orthographic = false;

            // With every argument at its skip value, nothing changes.
            AssertSuccess(CameraTools.SetProperties(cam));

            Assert.AreEqual(60f, cam.fieldOfView, 0.001f);
            Assert.AreEqual(0.3f, cam.nearClipPlane, 0.001f);
            Assert.IsFalse(cam.orthographic);
        }

        [Test]
        public void SetProperties_AppliesProvidedFields()
        {
            var go = Spawn("TestCam", _root.transform);
            var cam = go.AddComponent<Camera>();

            AssertSuccess(CameraTools.SetProperties(
                cam,
                fieldOfView: 75f,
                orthographic: true,
                orthographicSize: 5f,
                nearClipPlane: 0.1f,
                farClipPlane: 500f,
                clearFlags: "SolidColor"));

            Assert.AreEqual(75f, cam.fieldOfView, 0.001f);
            Assert.IsTrue(cam.orthographic);
            Assert.AreEqual(5f, cam.orthographicSize, 0.001f);
            Assert.AreEqual(CameraClearFlags.SolidColor, cam.clearFlags);
        }

        [Test]
        public void SetProperties_BadClearFlags_ReturnsInvalidArgument()
        {
            var go = Spawn("TestCam", _root.transform);
            var cam = go.AddComponent<Camera>();

            AssertError(
                CameraTools.SetProperties(cam, clearFlags: "NotARealFlag"),
                "InvalidArgument");
        }

        [Test]
        public void SetMain_TagsCameraAsMainCamera()
        {
            var go = Spawn("CamA", _root.transform);
            var cam = go.AddComponent<Camera>();
            go.tag = "Untagged";

            AssertSuccess(CameraTools.SetMain(cam));
            Assert.AreEqual("MainCamera", go.tag);
        }

        [Test]
        public void SetMain_RemovesTagFromOtherMainCamera()
        {
            var goA = Spawn("CamA", _root.transform);
            goA.AddComponent<Camera>();
            goA.tag = "MainCamera";
            var goB = Spawn("CamB", _root.transform);
            var camB = goB.AddComponent<Camera>();
            goB.tag = "Untagged";

            AssertSuccess(CameraTools.SetMain(camB));

            Assert.AreEqual("MainCamera", goB.tag);
            Assert.AreEqual("Untagged", goA.tag);
        }

        [Test]
        public void SetMain_IsUndoable()
        {
            var go = Spawn("CamA", _root.transform);
            var cam = go.AddComponent<Camera>();
            go.tag = "Untagged";

            AssertSuccess(CameraTools.SetMain(cam));
            Assert.AreEqual("MainCamera", go.tag);

            // Flush so the pending Undo record exists before PerformUndo.
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.AreEqual("Untagged", go.tag, "A single Undo should restore the camera's original tag.");
        }

        [Test]
        public async Task SetMain_UnknownObject_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(CameraTools).GetMethod(nameof(CameraTools.SetMain)),
                new { gameObjectPath = "__no_such_path__" });
            AssertError(result, "NotFound");
        }

        [Test]
        public async Task SetMain_NoCameraComponent_ReturnsNotFound()
        {
            var go = Spawn("Empty", _root.transform);
            var result = await InvokeAsync(
                typeof(CameraTools).GetMethod(nameof(CameraTools.SetMain)),
                new { gameObjectPath = PathOf(go) });
            AssertError(result, "NotFound");
        }

        [Test]
        public void SetTargetTexture_EmptyPath_ClearsTexture()
        {
            var go = Spawn("TestCam", _root.transform);
            var cam = go.AddComponent<Camera>();
            cam.targetTexture = new RenderTexture(64, 64, 0);

            AssertSuccess(CameraTools.SetTargetTexture(cam, null));
            Assert.IsNull(cam.targetTexture);

            Object.DestroyImmediate(cam.targetTexture);
        }

        [Test]
        public async Task SetTargetTexture_UnknownAsset_ReturnsNotFound()
        {
            var go = Spawn("TestCam", _root.transform);
            go.AddComponent<Camera>();
            var result = await InvokeAsync(
                typeof(CameraTools).GetMethod(nameof(CameraTools.SetTargetTexture)),
                new { gameObjectPath = PathOf(go), renderTexturePath = "Assets/__no_such_rt__.renderTexture" });
            AssertError(result, "NotFound");
        }

        // GetVisibleObjects

        [Test]
        public void GetVisibleObjects_ListsObjectInFrustum_ExcludesObjectBehindCamera()
        {
            var camGo = Spawn("VisCam", _root.transform);
            var cam = camGo.AddComponent<Camera>();
            camGo.transform.position = Vector3.zero;
            camGo.transform.rotation = Quaternion.identity; // looking down +Z

            var front = GameObject.CreatePrimitive(PrimitiveType.Cube);
            front.name = "__visFront__";
            front.transform.SetParent(_root.transform, false);
            front.transform.position = new Vector3(0, 0, 5);

            var behind = GameObject.CreatePrimitive(PrimitiveType.Cube);
            behind.name = "__visBehind__";
            behind.transform.SetParent(_root.transform, false);
            behind.transform.position = new Vector3(0, 0, -5);

            var info = ParseJson(CameraTools.GetVisibleObjects(cam, nameFilter: "__vis"));
            var objects = (JArray)info["objects"];
            var paths = objects.Select(o => o["path"].Value<string>()).ToList();

            Assert.IsTrue(paths.Any(p => p.EndsWith("__visFront__")), "cube in front must be listed");
            Assert.IsFalse(paths.Any(p => p.EndsWith("__visBehind__")), "cube behind the camera must not be listed");

            var entry = objects.First(o => o["path"].Value<string>().EndsWith("__visFront__"));
            var rect = entry["screenRect"];
            Assert.GreaterOrEqual(rect["x"].Value<float>(), 0f);
            Assert.LessOrEqual(rect["x"].Value<float>() + rect["width"].Value<float>(), 1f);
            Assert.GreaterOrEqual(rect["y"].Value<float>(), 0f);
            Assert.LessOrEqual(rect["y"].Value<float>() + rect["height"].Value<float>(), 1f);
            Assert.Greater(rect["width"].Value<float>(), 0f);
            Assert.Greater(rect["height"].Value<float>(), 0f);
            Assert.AreEqual(5f, entry["distance"].Value<float>(), 0.01f);
        }

        [Test]
        public void GetVisibleObjects_SortsNearestFirstAndHonorsMaxResults()
        {
            var camGo = Spawn("VisCam", _root.transform);
            var cam = camGo.AddComponent<Camera>();
            camGo.transform.position = Vector3.zero;
            camGo.transform.rotation = Quaternion.identity;

            for (int i = 0; i < 3; i++)
            {
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cube.name = $"__visSort{i}__";
                cube.transform.SetParent(_root.transform, false);
                cube.transform.position = new Vector3(0, 0, 10 - i * 2); // z = 10, 8, 6
            }

            var info = ParseJson(CameraTools.GetVisibleObjects(cam, maxResults: 2, nameFilter: "__visSort"));

            Assert.AreEqual(2, info["count"].Value<int>());
            Assert.IsTrue(info["truncated"].Value<bool>());
            var objects = (JArray)info["objects"];
            Assert.AreEqual(2, objects.Count);
            Assert.LessOrEqual(objects[0]["distance"].Value<float>(), objects[1]["distance"].Value<float>());
            StringAssert.EndsWith("__visSort2__", objects[0]["path"].Value<string>());
        }

        // Dispatcher tests

        [Test]
        public async Task GetInfo_ViaDispatcher_WithCameraPath_ReturnsExpectedKeys()
        {
            var go = Spawn("TestCam", _root.transform);
            go.AddComponent<Camera>();

            var result = await InvokeAsync(
                typeof(CameraTools).GetMethod(nameof(CameraTools.GetInfo)),
                new { gameObjectPath = PathOf(go) });

            var info = ParseJson(result);
            Assert.IsNotNull(info["fieldOfView"]);
            Assert.IsNotNull(info["nearClipPlane"]);
            Assert.IsNotNull(info["clearFlags"]);
            Assert.IsNotNull(info["cullingMask"]);
            Assert.IsNotNull(info["viewportRect"]);
        }

        [Test]
        public async Task SetProperties_ViaDispatcher_WithCameraPath_AppliesFields()
        {
            var go = Spawn("TestCam", _root.transform);
            var cam = go.AddComponent<Camera>();

            var result = await InvokeAsync(
                typeof(CameraTools).GetMethod(nameof(CameraTools.SetProperties)),
                new { gameObjectPath = PathOf(go), fieldOfView = 80f, orthographic = false, nearClipPlane = 0.2f });

            AssertSuccess(result);
            Assert.AreEqual(80f, cam.fieldOfView, 0.001f);
            Assert.IsFalse(cam.orthographic);
            Assert.AreEqual(0.2f, cam.nearClipPlane, 0.001f);
        }

        [Test]
        public async Task SetTargetTexture_ViaDispatcher_NoRenderTexture_Succeeds()
        {
            // An omitted Unity Object argument resolves to null. Nographics cannot create a RenderTexture.
            var go = Spawn("TestCam", _root.transform);
            go.AddComponent<Camera>();

            var result = await InvokeAsync(
                typeof(CameraTools).GetMethod(nameof(CameraTools.SetTargetTexture)),
                new { gameObjectPath = PathOf(go) });

            AssertSuccess(result);
        }

        [Test]
        public async Task SetMain_ViaDispatcher_WithCameraPath_TagsCamera()
        {
            var go = Spawn("CamA", _root.transform);
            go.AddComponent<Camera>();
            go.tag = "Untagged";

            var result = await InvokeAsync(
                typeof(CameraTools).GetMethod(nameof(CameraTools.SetMain)),
                new { gameObjectPath = PathOf(go) });

            AssertSuccess(result);
            Assert.AreEqual("MainCamera", go.tag);
        }
    }
}
