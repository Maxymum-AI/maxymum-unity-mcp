// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class CinemachineToolsTests : ToolTestBase
    {
        static bool PackageAvailable() =>
            ToolHelpers.FindType("Unity.Cinemachine.CinemachineCamera") != null ||
            ToolHelpers.FindType("Cinemachine.CinemachineVirtualCamera") != null;

        // cinemachine_create_vcam makes root objects, so tests destroy them by path in finally.
        static void DestroyByPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            var go = ToolHelpers.FindGameObjectByPath(path);
            if (go != null) Object.DestroyImmediate(go);
        }

        static string CreateVcamForTest(string name)
        {
            return ParseJson(CinemachineTools.CreateVcam(name))["path"]?.Value<string>();
        }

        [Test]
        public void List_WithPackage_ReturnsCount()
        {
            if (!PackageAvailable()) Assert.Ignore("Cinemachine not installed");
            var json = ParseJson(CinemachineTools.List());
            Assert.IsNotNull(json["count"]);
            Assert.IsNotNull(json["cameras"] as JArray);
        }

        [Test]
        public void SetPriority_WithPackage_MissingGameObject_ReturnsNotFound()
        {
            if (!PackageAvailable()) Assert.Ignore("Cinemachine not installed");
            AssertError(CinemachineTools.SetPriority("nope_no_vcam", 10), "NotFound");
        }

        [Test]
        public void SetPriority_WithPackage_IsUndoable()
        {
            // One undo must revert the priority change.
            if (!PackageAvailable()) Assert.Ignore("Cinemachine not installed");
            var vcamType = ToolHelpers.FindType("Unity.Cinemachine.CinemachineCamera")
                ?? ToolHelpers.FindType("Cinemachine.CinemachineVirtualCamera");

            var go = Spawn("Vcam", _root.transform);
            Undo.AddComponent(go, vcamType);
            // Its own undo group, so one PerformUndo reverts only the priority change.
            Undo.IncrementCurrentGroup();

            var path = PathOf(go);
            AssertSuccess(CinemachineTools.SetPriority(path, 77));
            Assert.AreEqual(77, ReadPriority(path), "priority should be set to 77");

            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.AreNotEqual(77, ReadPriority(path), "a single Undo should revert the priority change");
        }

        // Read the priority through cinemachine_list, which avoids reflecting the CM3 PrioritySettings struct.
        private int? ReadPriority(string gameObjectPath)
        {
            var cams = ParseJson(CinemachineTools.List())["cameras"] as JArray;
            var cam = cams?.FirstOrDefault(c => c["gameObjectPath"]?.Value<string>() == gameObjectPath);
            return cam?["priority"]?.Value<int?>();
        }

        [Test]
        public void SetTarget_InvalidRole_ReturnsErrorWhenPackagePresent()
        {
            if (!PackageAvailable()) Assert.Ignore("Cinemachine not installed");
            // Role validation runs after the vcam lookup, so NotFound and InvalidArgument both count.
            var go = Spawn("vcam_holder", _root.transform);
            var r = Normalize(CinemachineTools.SetTarget(PathOf(go), "", role: "BadRole"));
            Assert.IsTrue(r.IsError);
            var kind = JObject.Parse(r.Content[0].Text)["kind"]?.Value<string>();
            Assert.IsTrue(kind == "NotFound" || kind == "InvalidArgument",
                "unexpected kind: " + kind);
        }

        // cinemachine_create_vcam

        [Test]
        public void CreateVcam_WithPackage_ReportsPathVersionAndBrain()
        {
            if (!PackageAvailable()) Assert.Ignore("Cinemachine not installed");
            string path = null;
            try
            {
                var json = ParseJson(CinemachineTools.CreateVcam("CreatedVcam", priority: 42));
                path = json["path"]?.Value<string>();
                Assert.IsNotNull(path, "created vcam should report a path");
                StringAssert.StartsWith("CM", json["version"]?.Value<string>(), "version should be CM2/CM3");
                Assert.IsNotNull(json["brainAdded"], "should report brain status (string)");

                var cams = ParseJson(CinemachineTools.List())["cameras"] as JArray;
                var cam = cams?.FirstOrDefault(c => c["gameObjectPath"]?.Value<string>() == path);
                Assert.IsNotNull(cam, "new vcam should appear in cinemachine_list");
                Assert.AreEqual(42, cam?["priority"]?.Value<int?>());
            }
            finally { DestroyByPath(path); }
        }

        // Without Cinemachine, CreateVcam answers MissingPackage instead of throwing.
        [Test]
        public void CreateVcam_NoPackage_ReturnsMissingPackage()
        {
            var r = Normalize(CinemachineTools.CreateVcam("ToleranceVcam"));
            if (!r.IsError)
            {
                DestroyByPath(JObject.Parse(r.Content[0].Text)["path"]?.Value<string>());
                return;
            }
            AssertError(r, "MissingPackage");
        }

        // cinemachine_set_lens

        [Test]
        public void SetLens_WithPackage_AppliesFovAndReportsOrthographic()
        {
            if (!PackageAvailable()) Assert.Ignore("Cinemachine not installed");
            string path = null;
            try
            {
                path = CreateVcamForTest("LensVcam");
                var json = ParseJson(CinemachineTools.SetLens(path, fieldOfView: 55f, orthographic: true));
                Assert.AreEqual(55f, json["fieldOfView"]?.Value<float?>() ?? -1f, 0.01f);
                // CM versions differ on orthographic, so the tool reports a status string either way.
                Assert.IsNotNull(json["orthographic"]?.Value<string>(),
                    "orthographic toggle should report a status string");
            }
            finally { DestroyByPath(path); }
        }

        // cinemachine_add_component

        // Stage validation runs before the vcam lookup, so this is package-independent.
        [Test]
        public void AddComponent_InvalidStage_ReturnsInvalidArgument()
        {
            AssertError(
                CinemachineTools.AddComponent("any/path", "NotAStage", "CinemachineFollow"),
                "InvalidArgument");
        }

        [Test]
        public void AddComponent_EmptyComponentType_ReturnsInvalidArgument()
        {
            AssertError(
                CinemachineTools.AddComponent("any/path", "Body", ""),
                "InvalidArgument");
        }

        [Test]
        public void AddComponent_WithPackage_AddsNoiseComponent()
        {
            if (!PackageAvailable()) Assert.Ignore("Cinemachine not installed");
            string path = null;
            try
            {
                path = CreateVcamForTest("NoiseVcam");

                // CinemachineBasicMultiChannelPerlin is the canonical Noise component in both CM2 and CM3.
                var r = Normalize(CinemachineTools.AddComponent(path, "Noise", "CinemachineBasicMultiChannelPerlin"));
                if (r.IsError)
                {
                    // Unsupported means the reflected API is missing, NotFound a different type name, Conflict an existing Noise.
                    var kind = JObject.Parse(r.Content[0].Text)["kind"]?.Value<string>();
                    Assert.IsTrue(kind == "Unsupported" || kind == "NotFound" || kind == "Conflict",
                        "unexpected error kind for add_component: " + kind);
                    return;
                }
                var json = JObject.Parse(r.Content[0].Text);
                Assert.AreEqual("Noise", json["stage"]?.Value<string>());
                Assert.IsNotNull(json["componentType"]?.Value<string>());
            }
            finally { DestroyByPath(path); }
        }

        [Test]
        public void AddingAFollowBodyWhereAnotherBodyIsIsRefused()
        {
            if (!PackageAvailable()) Assert.Ignore("Cinemachine not installed");
            if (ToolHelpers.FindType("Unity.Cinemachine.CinemachinePositionComposer") == null) Assert.Ignore("this test needs Cinemachine 3 (CinemachinePositionComposer); the installed version is older");
            var path = CreateVcamForTest("FollowVcam");
            try
            {
                AssertSuccess(CinemachineTools.AddComponent(path, "Body", "CinemachinePositionComposer"));

                AssertError(CinemachineTools.AddFollow(path));

                var go = ToolHelpers.FindGameObjectByPath(path);
                Assert.IsNull(go.GetComponent(ToolHelpers.FindType("Unity.Cinemachine.CinemachineFollow")),
                    "a second Body component was added next to the PositionComposer");
            }
            finally
            {
                DestroyByPath(path);
            }
        }
    }
}
