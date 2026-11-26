// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    // Gives GetMember and InvokeMethod a known reflection surface.
    public class RuntimeProbe : MonoBehaviour
    {
        public int counter;
#pragma warning disable 0414 // assigned but never used — read via reflection only
        private string secret = "s3cret";
#pragma warning restore 0414
        public GameObject target;

        public void SetCounter(int v) => counter = v;
        public Vector3 Echo(Vector3 v) => v;
        public void Boom() => throw new InvalidOperationException("boom");
    }

    [TestFixture]
    public class RuntimeToolsTests : ToolTestBase
    {
        // The full name avoids short name collisions with other assemblies.
        const string ProbeType = "Maxymum.Mcp.Editor.Tests.RuntimeProbe";

        // GetMember

        [Test]
        public void GetMember_TransformPosition_ReturnsVectorValue()
        {
            var go = Spawn("probe", _root.transform);
            go.transform.position = new Vector3(1f, 2f, 3f);

            var info = ParseJson(RuntimeTools.GetMember(go, "Transform", "position"));

            Assert.IsFalse(info["isNull"].Value<bool>());
            Assert.AreEqual(1f, info["value"]["x"].Value<float>(), 0.0001f);
            Assert.AreEqual(2f, info["value"]["y"].Value<float>(), 0.0001f);
            Assert.AreEqual(3f, info["value"]["z"].Value<float>(), 0.0001f);
        }

        [Test]
        public void GetMember_DottedPathThroughStruct_ReturnsNumericValue()
        {
            var go = Spawn("probe", _root.transform);
            go.transform.position = new Vector3(1f, 2f, 3f);

            var info = ParseJson(RuntimeTools.GetMember(go, "Transform", "position.y"));

            Assert.IsFalse(info["isNull"].Value<bool>());
            Assert.AreEqual(2f, info["value"].Value<float>(), 0.0001f);
        }

        [Test]
        public void GetMember_NonPublicField_ReadsValue()
        {
            var go = Spawn("probe", _root.transform);
            go.AddComponent<RuntimeProbe>();

            var info = ParseJson(RuntimeTools.GetMember(go, ProbeType, "secret"));

            Assert.AreEqual("s3cret", info["value"].Value<string>());
            Assert.IsFalse(info["isNull"].Value<bool>());
        }

        [Test]
        public void GetMember_DestroyedReferenceMidPath_ReportsIsNullWithNullAt()
        {
            var go = Spawn("probe", _root.transform);
            var probe = go.AddComponent<RuntimeProbe>();
            var other = Spawn("other", _root.transform);
            probe.target = other;
            UnityEngine.Object.DestroyImmediate(other);

            var info = ParseJson(RuntimeTools.GetMember(go, ProbeType, "target.name"));

            Assert.IsTrue(info["isNull"].Value<bool>());
            Assert.AreEqual("target", info["nullAt"].Value<string>());
        }

        [Test]
        public void GetMember_NeverAssignedReferenceMidPath_ReportsIsNull()
        {
            var go = Spawn("probe", _root.transform);
            go.AddComponent<RuntimeProbe>();

            var info = ParseJson(RuntimeTools.GetMember(go, ProbeType, "target.name"));

            Assert.IsTrue(info["isNull"].Value<bool>());
        }

        [Test]
        public void GetMember_UnknownMember_ReturnsNotFoundWithCandidates()
        {
            var go = Spawn("probe", _root.transform);
            go.AddComponent<RuntimeProbe>();

            var result = RuntimeTools.GetMember(go, ProbeType, "flibber");

            AssertError(result, "NotFound");
            var body = JObject.Parse(Normalize(result).Content[0].Text);
            StringAssert.Contains("candidates", body["hint"].Value<string>());
        }

        [Test]
        public void GetMember_UnknownComponentType_ReturnsNotFound()
        {
            var go = Spawn("probe", _root.transform);
            AssertError(RuntimeTools.GetMember(go, "__NoSuchComponentType__", "x"), "NotFound");
        }

        // InvokeMethod

        [Test]
        public void InvokeMethod_NoArgs_ReturnsInteger()
        {
            var go = Spawn("probe", _root.transform);

            var info = ParseJson(RuntimeTools.InvokeMethod(go, "Transform", "GetInstanceID"));

            Assert.IsFalse(info["isVoid"].Value<bool>());
            Assert.AreEqual(JTokenType.Integer, info["returned"].Type,
                "GetInstanceID should serialize as an integer, got: " + info["returned"]);
        }

        [Test]
        public void InvokeMethod_IntArg_MutatesComponentState()
        {
            var go = Spawn("probe", _root.transform);
            var probe = go.AddComponent<RuntimeProbe>();

            var info = ParseJson(RuntimeTools.InvokeMethod(go, ProbeType, "SetCounter", new JArray(42)));

            Assert.IsTrue(info["isVoid"].Value<bool>());
            Assert.AreEqual(42, probe.counter);
        }

        [Test]
        public void InvokeMethod_Vector3Arg_CoercesJObjectAndRoundTrips()
        {
            var go = Spawn("probe", _root.transform);
            go.AddComponent<RuntimeProbe>();

            // A JSON object coerced to Vector3, as the dispatcher passes it.
            var args = new JArray { new JObject { ["x"] = 1f, ["y"] = 2f, ["z"] = 3f } };
            var info = ParseJson(RuntimeTools.InvokeMethod(go, ProbeType, "Echo", args));

            Assert.IsFalse(info["isVoid"].Value<bool>());
            Assert.AreEqual(1f, info["returned"]["x"].Value<float>(), 0.0001f);
            Assert.AreEqual(2f, info["returned"]["y"].Value<float>(), 0.0001f);
            Assert.AreEqual(3f, info["returned"]["z"].Value<float>(), 0.0001f);
        }

        [Test]
        public void InvokeMethod_BadArgs_ReturnsInvalidArgumentListingSignatures()
        {
            var go = Spawn("probe", _root.transform);
            go.AddComponent<RuntimeProbe>();

            var result = RuntimeTools.InvokeMethod(go, ProbeType, "SetCounter", new JArray("not-an-int"));

            AssertError(result, "InvalidArgument");
            var body = JObject.Parse(Normalize(result).Content[0].Text);
            StringAssert.Contains("SetCounter", body["hint"].Value<string>());
        }

        [Test]
        public void InvokeMethod_UnknownMethod_ReturnsNotFound()
        {
            var go = Spawn("probe", _root.transform);
            go.AddComponent<RuntimeProbe>();

            AssertError(RuntimeTools.InvokeMethod(go, ProbeType, "NoSuchMethod"), "NotFound");
        }

        [Test]
        public void InvokeMethod_ThrowingMethod_PropagatesUnwrappedException()
        {
            var go = Spawn("probe", _root.transform);
            go.AddComponent<RuntimeProbe>();

            // The tool unwraps TargetInvocationException, so a direct call sees the inner exception.
            var ex = Assert.Throws<InvalidOperationException>(
                () => RuntimeTools.InvokeMethod(go, ProbeType, "Boom"));
            StringAssert.Contains("boom", ex.Message);
        }

        // WatchValues

        [Test]
        public async Task WatchValues_InEditMode_ReturnsWrongMode()
        {
            if (EditorApplication.isPlaying)
                Assert.Ignore("test asserts the edit-mode gate; skipped while playing");

            // The play mode gate fires before watch validation, so an empty list still gives WrongMode.
            var result = await RuntimeTools.WatchValues(new JArray());
            AssertError(result, "WrongMode");
        }

        // Dispatcher round trip

        [Test]
        public async Task GetMember_ViaDispatcher_MissingGameObject_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(RuntimeTools).GetMethod(nameof(RuntimeTools.GetMember)),
                new { gameObjectPath = "nope", componentType = "Transform", memberPath = "position" });
            AssertError(result, "NotFound");
        }
    }
}
