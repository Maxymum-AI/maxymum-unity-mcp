// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class EventToolsTests : ToolTestBase
    {
        Button MakeButton(string name)
        {
            var go = Spawn(name, _root.transform);
            return go.AddComponent<Button>();
        }

        // Dynamic listeners
        // Toggle, Slider and InputField events usually pass their own value to the target.

        static System.Threading.Tasks.Task<McpToolResult> Wire(JObject args) =>
            InvokeAsync(typeof(EventTools).GetMethod(nameof(EventTools.AddListener)), args);

        [Test]
        public async System.Threading.Tasks.Task AddListener_Dynamic_PassesTheEventsValueThrough()
        {
            var toggle = Spawn("Toggle", _root.transform).AddComponent<Toggle>();
            var target = Spawn("Target", _root.transform);

            AssertSuccess(await Wire(new JObject
            {
                ["sourceGameObjectPath"] = PathOf(toggle.gameObject), ["sourceComponentType"] = "Toggle", ["eventFieldName"] = "onValueChanged",
                ["targetGameObjectPath"] = PathOf(target), ["targetComponentType"] = "GameObject", ["targetMethod"] = "SetActive",
                ["dynamic"] = true,
            }));

            toggle.onValueChanged.SetPersistentListenerState(0, UnityEngine.Events.UnityEventCallState.EditorAndRuntime);
            toggle.onValueChanged.Invoke(false);
            Assert.IsFalse(target.activeSelf, "the event's value did not reach SetActive");
            toggle.onValueChanged.Invoke(true);
            Assert.IsTrue(target.activeSelf, "the event's value did not reach SetActive");
        }

        [Test]
        public async System.Threading.Tasks.Task AddListener_Dynamic_IsRefusedWhereTheEventPassesNoMatchingValue()
        {
            var toggle = Spawn("Toggle", _root.transform).AddComponent<Toggle>();
            var btn = MakeButton("Btn");
            var target = Spawn("Target", _root.transform);

            // A Button's onClick passes nothing.
            AssertError(await Wire(new JObject
            {
                ["sourceGameObjectPath"] = PathOf(btn.gameObject), ["sourceComponentType"] = "Button", ["eventFieldName"] = "onClick",
                ["targetGameObjectPath"] = PathOf(target), ["targetComponentType"] = "GameObject", ["targetMethod"] = "SetActive",
                ["dynamic"] = true,
            }), "InvalidArgument");
            // A toggle passes a bool and SetSiblingIndex takes an int.
            AssertError(await Wire(new JObject
            {
                ["sourceGameObjectPath"] = PathOf(toggle.gameObject), ["sourceComponentType"] = "Toggle", ["eventFieldName"] = "onValueChanged",
                ["targetGameObjectPath"] = PathOf(target), ["targetComponentType"] = "Transform", ["targetMethod"] = "SetSiblingIndex",
                ["dynamic"] = true,
            }), "InvalidArgument");
            Assert.AreEqual(0, toggle.onValueChanged.GetPersistentEventCount());
        }

        [Test]
        public void AddListener_WiresButtonOnClickToSetActive()
        {
            var btn = MakeButton("Btn");
            var target = Spawn("Target", _root.transform);

            AssertSuccess(EventTools.AddListener(
                PathOf(btn.gameObject), "Button", "onClick",
                PathOf(target), "GameObject", "SetActive",
                staticArgument: JToken.FromObject(false)));

            Assert.AreEqual(1, btn.onClick.GetPersistentEventCount());
            Assert.AreEqual(target, btn.onClick.GetPersistentTarget(0));
            Assert.AreEqual("SetActive", btn.onClick.GetPersistentMethodName(0));
        }

        [Test]
        public void AddListener_NoArgMethod_Wires()
        {
            var btn = MakeButton("Btn");
            var target = Spawn("Target", _root.transform);

            // A test MonoBehaviour cannot be used, since Unity refuses to add an editor script to a GameObject.
            AssertSuccess(EventTools.AddListener(
                PathOf(btn.gameObject), "Button", "onClick",
                PathOf(target), "Transform", "DetachChildren"));

            Assert.AreEqual(1, btn.onClick.GetPersistentEventCount());
            Assert.AreEqual("DetachChildren", btn.onClick.GetPersistentMethodName(0));
        }

        [Test]
        public void AddListener_IntArgMethod_Wires()
        {
            var btn = MakeButton("Btn");
            var target = Spawn("Target", _root.transform);

            AssertSuccess(EventTools.AddListener(
                PathOf(btn.gameObject), "Button", "onClick",
                PathOf(target), "Transform", "SetSiblingIndex",
                staticArgument: JToken.FromObject(0)));

            Assert.AreEqual("SetSiblingIndex", btn.onClick.GetPersistentMethodName(0));
        }

        [Test]
        public void AddListener_SingleParamMethodWithoutArg_ReturnsInvalidArgument()
        {
            var btn = MakeButton("Btn");
            var target = Spawn("Target", _root.transform);

            // SetSiblingIndex has one overload, which needs staticArgument.
            AssertError(EventTools.AddListener(
                PathOf(btn.gameObject), "Button", "onClick",
                PathOf(target), "Transform", "SetSiblingIndex"), "InvalidArgument");
        }

        [Test]
        public void AddListener_UnknownEventField_ReturnsNotFound()
        {
            var btn = MakeButton("Btn");
            var target = Spawn("Target", _root.transform);

            AssertError(EventTools.AddListener(
                PathOf(btn.gameObject), "Button", "noSuchEvent",
                PathOf(target), "GameObject", "SetActive",
                staticArgument: JToken.FromObject(true)), "NotFound");
        }

        [Test]
        public void AddListener_UnknownTargetMethod_ReturnsNotFound()
        {
            var btn = MakeButton("Btn");
            var target = Spawn("Target", _root.transform);

            AssertError(EventTools.AddListener(
                PathOf(btn.gameObject), "Button", "onClick",
                PathOf(target), "Transform", "NoSuchMethod"), "NotFound");
        }

        [Test]
        public void ListListeners_ReturnsWiredListener()
        {
            var btn = MakeButton("Btn");
            var target = Spawn("Target", _root.transform);
            AssertSuccess(EventTools.AddListener(PathOf(btn.gameObject), "Button", "onClick",
                PathOf(target), "GameObject", "SetActive", staticArgument: JToken.FromObject(true)));

            var info = ParseJson(EventTools.ListListeners(PathOf(btn.gameObject), "Button", "onClick"));
            Assert.AreEqual(1, info["count"].Value<int>());
        }

        [Test]
        public void RemoveListener_RemovesIt()
        {
            var btn = MakeButton("Btn");
            var target = Spawn("Target", _root.transform);
            AssertSuccess(EventTools.AddListener(PathOf(btn.gameObject), "Button", "onClick",
                PathOf(target), "GameObject", "SetActive", staticArgument: JToken.FromObject(true)));

            AssertSuccess(EventTools.RemoveListener(PathOf(btn.gameObject), "Button", "onClick", 0));
            Assert.AreEqual(0, btn.onClick.GetPersistentEventCount());
        }

        [Test]
        public void SetListenerState_ChangesState()
        {
            var btn = MakeButton("Btn");
            var target = Spawn("Target", _root.transform);
            AssertSuccess(EventTools.AddListener(PathOf(btn.gameObject), "Button", "onClick",
                PathOf(target), "GameObject", "SetActive", staticArgument: JToken.FromObject(true)));

            AssertSuccess(EventTools.SetListenerState(PathOf(btn.gameObject), "Button", "onClick", 0, "Off"));
            Assert.AreEqual(UnityEventCallState.Off, btn.onClick.GetPersistentListenerState(0));
        }

        [Test]
        public void SetListenerState_BadState_ReturnsInvalidArgument()
        {
            var btn = MakeButton("Btn");
            AssertError(EventTools.SetListenerState(PathOf(btn.gameObject), "Button", "onClick", 0, "Nope"),
                "InvalidArgument");
        }
    }
}
