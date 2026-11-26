// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor.Animations;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Every state tool reaches a state inside a sub-state machine. A new transition takes exit
    /// time and offset, an existing one can be edited, and a condition mode must suit its
    /// parameter's type.
    /// </summary>
    [TestFixture]
    public class AnimatorSubMachineAndTransitionTests : ToolTestBase
    {
        const string Fixture = "AnimatorSubMachine";
        string _path;
        AnimatorController _controller;

        [SetUp]
        public void MakeController()
        {
            _path = EnsureScratchFolder(Fixture) + "/SubMachine.controller";
            _controller = AnimatorController.CreateAnimatorControllerAtPath(_path);
            var root = _controller.layers[0].stateMachine;
            root.AddState("Idle");
            root.AddStateMachine("Locomotion");
            _controller.AddParameter("Speed", AnimatorControllerParameterType.Float);
            _controller.AddParameter("Grounded", AnimatorControllerParameterType.Bool);
        }

        [TearDown]
        public void RemoveController() => DeleteScratchFolder(Fixture);

        Task<McpToolResult> Call(string method, JObject args)
        {
            args["controllerPath"] = _path;
            return InvokeAsync(typeof(AnimationTools).GetMethod(method, BindingFlags.Public | BindingFlags.Static), args);
        }

        AnimatorStateMachine Locomotion => _controller.layers[0].stateMachine.stateMachines.Single().stateMachine;

        // Sub state machines

        [Test]
        public async Task AStateIsAddedIntoASubMachine_AndListedByItsPath()
        {
            AssertSuccess(await Call(nameof(AnimationTools.AddState), new JObject { ["stateName"] = "Run", ["stateMachinePath"] = "Locomotion" }));
            Assert.AreEqual("Run", Locomotion.states.Single().state.name);

            var info = ParseJson(await Call(nameof(AnimationTools.GetControllerInfo), new JObject()));
            var paths = info["layers"][0]["states"].Select(s => s["path"]?.Value<string>()).ToList();
            CollectionAssert.Contains(paths, "Locomotion/Run", info["layers"][0].ToString());
        }

        [Test]
        public async Task EveryStateToolReachesAStateInASubMachine()
        {
            Locomotion.AddState("Run");

            AssertSuccess(await Call(nameof(AnimationTools.AddTransition), new JObject { ["fromState"] = "Idle", ["toState"] = "Locomotion/Run" }));
            AssertSuccess(await Call(nameof(AnimationTools.SetDefaultState), new JObject { ["stateName"] = "Locomotion/Run" }));
            Assert.AreEqual("Run", Locomotion.defaultState?.name, "the sub-machine's entry state was not set");
            AssertSuccess(await Call(nameof(AnimationTools.RemoveState), new JObject { ["stateName"] = "Run" }));   // a bare name that is unique
            Assert.AreEqual(0, Locomotion.states.Length);
        }

        [Test]
        public async Task ANameInTwoMachinesIsRefusedWithTheirPaths()
        {
            _controller.layers[0].stateMachine.AddState("Run");
            Locomotion.AddState("Run");

            var result = await Call(nameof(AnimationTools.AddTransition), new JObject { ["fromState"] = "Idle", ["toState"] = "Run" });
            AssertError(result, "InvalidArgument");
            StringAssert.Contains("Locomotion/Run", result.Content[0].Text);
        }

        // Transitions

        [Test]
        public async Task ANewTransitionTakesExitTimeAndOffset()
        {
            _controller.layers[0].stateMachine.AddState("Jump");
            AssertSuccess(await Call(nameof(AnimationTools.AddTransition), new JObject
            {
                ["fromState"] = "Idle", ["toState"] = "Jump", ["hasExitTime"] = true, ["exitTime"] = 0.8, ["offset"] = 0.1,
            }));
            var t = _controller.layers[0].stateMachine.states.First(s => s.state.name == "Idle").state.transitions.Single();
            Assert.AreEqual(0.8f, t.exitTime, 1e-5f);
            Assert.AreEqual(0.1f, t.offset, 1e-5f);
        }

        [Test]
        public async Task AConditionModeMustSuitItsParameter()
        {
            _controller.layers[0].stateMachine.AddState("Jump");
            var result = await Call(nameof(AnimationTools.AddTransition), new JObject
            {
                ["fromState"] = "Idle", ["toState"] = "Jump", ["conditionParam"] = "Speed", ["conditionMode"] = "Equals",
            });
            AssertError(result, "InvalidArgument");
            Assert.AreEqual(0, _controller.layers[0].stateMachine.states.First(s => s.state.name == "Idle").state.transitions.Length,
                "the transition was added before the check");
        }

        [Test]
        public async Task AnExistingTransitionIsEdited()
        {
            var jump = _controller.layers[0].stateMachine.AddState("Jump");
            var idle = _controller.layers[0].stateMachine.states.First(s => s.state.name == "Idle").state;
            idle.AddTransition(jump).AddCondition(AnimatorConditionMode.If, 0, "Grounded");

            AssertSuccess(await Call("SetTransition", new JObject
            {
                ["fromState"] = "Idle", ["toState"] = "Jump", ["duration"] = 0.5,
                ["conditions"] = new JArray(new JObject { ["parameter"] = "Speed", ["mode"] = "Greater", ["threshold"] = 2 }),
            }));
            var t = idle.transitions.Single();
            Assert.AreEqual(0.5f, t.duration, 1e-5f);
            Assert.AreEqual("Speed", t.conditions.Single().parameter, "the conditions were not replaced");
            Assert.AreEqual(AnimatorConditionMode.Greater, t.conditions.Single().mode);
        }
    }
}
