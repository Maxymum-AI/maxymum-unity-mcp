// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class AnimationToolsTests : ToolTestBase
    {
        const string FixtureFolder = "AnimationToolsTests";
        string _scratchFolder;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            _scratchFolder = EnsureScratchFolder(FixtureFolder);
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            DeleteScratchFolder(FixtureFolder);
        }

        string ControllerPath() => _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + ".controller";

        AnimatorController CreateAndLoadController()
        {
            var path = ControllerPath();
            AssertSuccess(AnimationTools.CreateController(path));
            return AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
        }

        [Test]
        public void ListControllers_ReturnsAPage()
        {
            Assert.IsInstanceOf<JArray>(ParseJson(AnimationTools.ListControllers("Assets"))["controllers"]);
        }

        [Test]
        public async Task GetControllerInfo_MissingController_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(AnimationTools).GetMethod(nameof(AnimationTools.GetControllerInfo)),
                new { controllerPath = "Assets/__no_such_controller__.controller" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void CreateController_PersistsAsset()
        {
            var path = ControllerPath();
            AssertSuccess(AnimationTools.CreateController(path));
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<AnimatorController>(path));
        }

        [Test]
        public void CreateController_AlreadyExists_ReturnsConflict()
        {
            var path = ControllerPath();
            AssertSuccess(AnimationTools.CreateController(path));

            var result = AnimationTools.CreateController(path);
            AssertError(result, "Conflict");
            var body = JObject.Parse(Normalize(result).Content[0].Text);
            StringAssert.Contains("already exists", body["message"].Value<string>());
        }

        [Test]
        public void CreateAvatarMask_AlreadyExists_ReturnsConflict()
        {
            var path = _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + ".mask";
            AssertSuccess(AnimationTools.CreateAvatarMask(path));

            var result = AnimationTools.CreateAvatarMask(path);
            AssertError(result, "Conflict");
            var body = JObject.Parse(Normalize(result).Content[0].Text);
            StringAssert.Contains("already exists", body["message"].Value<string>());
        }

        [Test]
        public void GetControllerInfo_OnNewController_ReturnsExpectedShape()
        {
            var controller = CreateAndLoadController();

            var info = ParseJson(AnimationTools.GetControllerInfo(controller));
            Assert.IsNotNull(info["parameters"]);
            Assert.IsNotNull(info["layers"]);
        }

        [Test]
        public void AddParameter_FloatParam_AppearsInController()
        {
            var controller = CreateAndLoadController();

            AssertSuccess(AnimationTools.AddParameter(controller, "Speed", "Float"));

            bool found = false;
            foreach (var p in controller.parameters)
                if (p.name == "Speed" && p.type == AnimatorControllerParameterType.Float) { found = true; break; }
            Assert.IsTrue(found);
        }

        [Test]
        public void AddParameter_BadType_ReturnsInvalidArgument()
        {
            var controller = CreateAndLoadController();
            AssertError(AnimationTools.AddParameter(controller, "X", "NotARealType"), "InvalidArgument");
        }

        [Test]
        public async Task AddParameter_MissingController_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(AnimationTools).GetMethod(nameof(AnimationTools.AddParameter)),
                new { controllerPath = "Assets/__no_such__.controller", paramName = "X", paramType = "Float" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void RemoveParameter_AfterAdd_RemovesIt()
        {
            var controller = CreateAndLoadController();
            AssertSuccess(AnimationTools.AddParameter(controller, "ToRemove", "Bool"));

            AssertSuccess(AnimationTools.RemoveParameter(controller, "ToRemove"));

            foreach (var p in controller.parameters)
                Assert.AreNotEqual("ToRemove", p.name);
        }

        [Test]
        public void RemoveParameter_UnknownName_ReturnsNotFound()
        {
            var controller = CreateAndLoadController();
            AssertError(AnimationTools.RemoveParameter(controller, "no_such_param"), "NotFound");
        }

        [Test]
        public void ListClips_ReturnsAPage()
        {
            Assert.IsInstanceOf<JArray>(ParseJson(AnimationTools.ListClips("Assets"))["clips"]);
        }

        [Test]
        public async Task GetClipInfo_MissingClip_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(AnimationTools).GetMethod(nameof(AnimationTools.GetClipInfo)),
                new { clipPath = "Assets/__no_such_clip__.anim" });
            AssertError(result, "NotFound");
        }

        [Test]
        public async Task SetAnimatorProperty_NoAnimator_ReturnsNotFound()
        {
            var go = Spawn("noAnim", _root.transform);
            var result = await InvokeAsync(
                typeof(AnimationTools).GetMethod(nameof(AnimationTools.SetAnimatorProperty)),
                new { gameObjectPath = PathOf(go), paramName = "Speed", value = "1" });
            AssertError(result, "NotFound");
        }

        [Test]
        public async Task SetAnimatorProperty_MissingGameObject_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(AnimationTools).GetMethod(nameof(AnimationTools.SetAnimatorProperty)),
                new { gameObjectPath = "nope", paramName = "Speed", value = "1" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void PlayClip_InEditMode_ReturnsWrongMode()
        {
            if (EditorApplication.isPlaying) Assert.Ignore("test only meaningful in Edit mode");
            var go = Spawn("anim", _root.transform);
            var animator = go.AddComponent<Animator>();

            AssertError(AnimationTools.PlayClip(animator, "Idle"), "WrongMode");
        }

        // State machine editing

        [Test]
        public async Task AddState_UnknownController_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(AnimationTools).GetMethod(nameof(AnimationTools.AddState)),
                new { controllerPath = "Assets/__no_controller__.controller", stateName = "Idle" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void AddState_BadLayerIndex_ReturnsInvalidArgument()
        {
            var controller = CreateAndLoadController();
            AssertError(AnimationTools.AddState(controller, "Idle", layerIndex: 99), "InvalidArgument");
        }

        [Test]
        public void AddState_HappyPath_AppearsInController()
        {
            var controller = CreateAndLoadController();
            AssertSuccess(AnimationTools.AddState(controller, "Idle"));

            var states = controller.layers[0].stateMachine.states;
            bool found = false;
            foreach (var s in states) if (s.state.name == "Idle") { found = true; break; }
            Assert.IsTrue(found);
        }

        [Test]
        public void AddState_DuplicateName_ReturnsConflict()
        {
            var controller = CreateAndLoadController();
            AssertSuccess(AnimationTools.AddState(controller, "Idle"));
            AssertError(AnimationTools.AddState(controller, "Idle"), "Conflict");
        }

        [Test]
        public void AddTransition_UnknownDestState_ReturnsNotFound()
        {
            var controller = CreateAndLoadController();
            AssertSuccess(AnimationTools.AddState(controller, "Idle"));
            AssertError(
                AnimationTools.AddTransition(controller, "Idle", "DoesNotExist"),
                "NotFound");
        }

        [Test]
        public void AddTransition_HappyPath_BetweenTwoStates_Succeeds()
        {
            var controller = CreateAndLoadController();
            AssertSuccess(AnimationTools.AddState(controller, "Idle"));
            AssertSuccess(AnimationTools.AddState(controller, "Run"));
            AssertSuccess(AnimationTools.AddTransition(controller, "Idle", "Run"));

            var sm = controller.layers[0].stateMachine;
            AnimatorState idleState = default;
            foreach (var s in sm.states) if (s.state.name == "Idle") { idleState = s.state; break; }
            Assert.IsNotNull(idleState);
            Assert.GreaterOrEqual(idleState.transitions.Length, 1);
        }

        [Test]
        public void AddTransition_FromAnyState_Succeeds()
        {
            var controller = CreateAndLoadController();
            AssertSuccess(AnimationTools.AddState(controller, "Idle"));
            AssertSuccess(AnimationTools.AddTransition(controller, "AnyState", "Idle"));

            var sm = controller.layers[0].stateMachine;
            Assert.GreaterOrEqual(sm.anyStateTransitions.Length, 1);
        }

        [Test]
        public void AddTransition_BadConditionMode_ReturnsInvalidArgument()
        {
            var controller = CreateAndLoadController();
            AssertSuccess(AnimationTools.AddState(controller, "Idle"));
            AssertSuccess(AnimationTools.AddState(controller, "Run"));
            AssertSuccess(AnimationTools.AddParameter(controller, "Speed", "Float"));
            AssertError(
                AnimationTools.AddTransition(controller, "Idle", "Run",
                    conditionParam: "Speed", conditionMode: "NotARealMode"),
                "InvalidArgument");
        }

        [Test]
        public void CreateAvatarMask_BadExtension_ReturnsInvalidArgument()
        {
            AssertError(
                AnimationTools.CreateAvatarMask(_scratchFolder + "/nope.notamask"),
                "InvalidArgument");
        }

        [Test]
        public void CreateAvatarMask_HappyPath_PersistsAsset()
        {
            var path = _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + ".mask";
            AssertSuccess(AnimationTools.CreateAvatarMask(path));
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<AvatarMask>(path));
        }

        // These go through the dispatcher, so they cover resolving a path string to a Unity object, which direct calls skip.

        [Test]
        public async Task GetControllerInfo_ViaDispatcher_WithControllerPath_ReturnsExpectedShape()
        {
            var path = ControllerPath();
            AssertSuccess(AnimationTools.CreateController(path));

            var result = await InvokeAsync(
                typeof(AnimationTools).GetMethod(nameof(AnimationTools.GetControllerInfo)),
                new { controllerPath = path });

            var info = ParseJson(result);
            Assert.IsNotNull(info["parameters"]);
            Assert.IsNotNull(info["layers"]);
        }

        [Test]
        public async Task AddParameter_ViaDispatcher_WithControllerPath_AddsParameter()
        {
            var path = ControllerPath();
            AssertSuccess(AnimationTools.CreateController(path));

            var result = await InvokeAsync(
                typeof(AnimationTools).GetMethod(nameof(AnimationTools.AddParameter)),
                new { controllerPath = path, paramName = "Speed", paramType = "Float" });

            AssertSuccess(result);
            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
            bool found = false;
            foreach (var p in controller.parameters)
                if (p.name == "Speed" && p.type == AnimatorControllerParameterType.Float) { found = true; break; }
            Assert.IsTrue(found);
        }

        [Test]
        public async Task RemoveParameter_ViaDispatcher_WithControllerPath_RemovesParameter()
        {
            var path = ControllerPath();
            var controller = CreateAndLoadController();
            AssertSuccess(AnimationTools.AddParameter(controller, "Doomed", "Bool"));

            var result = await InvokeAsync(
                typeof(AnimationTools).GetMethod(nameof(AnimationTools.RemoveParameter)),
                new { controllerPath = path, paramName = "Doomed" });

            AssertSuccess(result);
            var reloaded = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
            foreach (var p in reloaded.parameters)
                Assert.AreNotEqual("Doomed", p.name);
        }

        [Test]
        public async Task SetAnimatorProperty_ViaDispatcher_WithAnimatorPath_SetsFloatParameter()
        {
            var path = ControllerPath();
            var controller = CreateAndLoadController();
            AssertSuccess(AnimationTools.AddParameter(controller, "Speed", "Float"));

            var go = Spawn("anim", _root.transform);
            var animator = go.AddComponent<Animator>();
            animator.runtimeAnimatorController = controller;

            var result = await InvokeAsync(
                typeof(AnimationTools).GetMethod(nameof(AnimationTools.SetAnimatorProperty)),
                new { gameObjectPath = PathOf(go), paramName = "Speed", value = "1.5" });

            AssertSuccess(result);
            Assert.AreEqual(1.5f, animator.GetFloat("Speed"), 0.0001f);
        }

        [Test]
        public async Task AddState_ViaDispatcher_WithControllerPath_AddsState()
        {
            var path = ControllerPath();
            AssertSuccess(AnimationTools.CreateController(path));

            var result = await InvokeAsync(
                typeof(AnimationTools).GetMethod(nameof(AnimationTools.AddState)),
                new { controllerPath = path, stateName = "Idle" });

            AssertSuccess(result);
            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
            bool found = false;
            foreach (var s in controller.layers[0].stateMachine.states)
                if (s.state.name == "Idle") { found = true; break; }
            Assert.IsTrue(found);
        }

        [Test]
        public async Task AddTransition_ViaDispatcher_WithControllerPath_AddsTransition()
        {
            var path = ControllerPath();
            var controller = CreateAndLoadController();
            AssertSuccess(AnimationTools.AddState(controller, "Idle"));
            AssertSuccess(AnimationTools.AddState(controller, "Run"));

            var result = await InvokeAsync(
                typeof(AnimationTools).GetMethod(nameof(AnimationTools.AddTransition)),
                new { controllerPath = path, fromState = "Idle", toState = "Run" });

            AssertSuccess(result);
            var reloaded = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
            AnimatorState idleState = default;
            foreach (var s in reloaded.layers[0].stateMachine.states)
                if (s.state.name == "Idle") { idleState = s.state; break; }
            Assert.IsNotNull(idleState);
            Assert.GreaterOrEqual(idleState.transitions.Length, 1);
        }

        // Keyframe authoring

        string ClipPath() => _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + ".anim";

        AnimationClip CreateAndLoadClip()
        {
            var path = ClipPath();
            AssertSuccess(AnimationTools.CreateClip(path, 30f, loop: true));
            return AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
        }

        [Test]
        public void CreateClip_PersistsAsset()
        {
            var clip = CreateAndLoadClip();
            Assert.IsNotNull(clip);
            Assert.AreEqual(30f, clip.frameRate, 0.001f);
            Assert.IsTrue(clip.isLooping);
        }

        [Test]
        public void CreateClip_BadExtension_ReturnsInvalidArgument()
        {
            AssertError(AnimationTools.CreateClip(_scratchFolder + "/nope.txt"), "InvalidArgument");
        }

        [Test]
        public void CreateClip_AlreadyExists_ReturnsConflict()
        {
            var path = ClipPath();
            AssertSuccess(AnimationTools.CreateClip(path));
            AssertError(AnimationTools.CreateClip(path), "Conflict");
        }

        [Test]
        public void SetCurve_AuthorsFloatCurve()
        {
            var clip = CreateAndLoadClip();
            var curve = new JObject
            {
                ["keys"] = new JArray
                {
                    new JObject { ["time"] = 0f, ["value"] = 0f },
                    new JObject { ["time"] = 1f, ["value"] = 5f }
                }
            };
            AssertSuccess(AnimationTools.SetCurve(clip, "", "Transform", "m_LocalPosition.x", curve));

            bool found = false;
            foreach (var b in AnimationUtility.GetCurveBindings(clip))
                if (b.propertyName == "m_LocalPosition.x") { found = true; break; }
            Assert.IsTrue(found, "expected an m_LocalPosition.x binding on the clip");
        }

        [Test]
        public void SetCurve_NullCurve_RemovesBinding()
        {
            var clip = CreateAndLoadClip();
            var curve = new JObject
            {
                ["keys"] = new JArray
                {
                    new JObject { ["time"] = 0f, ["value"] = 0f },
                    new JObject { ["time"] = 1f, ["value"] = 1f }
                }
            };
            AssertSuccess(AnimationTools.SetCurve(clip, "", "Transform", "m_LocalScale.x", curve));
            AssertSuccess(AnimationTools.SetCurve(clip, "", "Transform", "m_LocalScale.x", null));

            foreach (var b in AnimationUtility.GetCurveBindings(clip))
                Assert.AreNotEqual("m_LocalScale.x", b.propertyName);
        }

        [Test]
        public void SetCurve_UnknownComponentType_ReturnsNotFound()
        {
            var clip = CreateAndLoadClip();
            var curve = new JObject { ["keys"] = new JArray { new JObject { ["time"] = 0f, ["value"] = 0f } } };
            AssertError(AnimationTools.SetCurve(clip, "", "NoSuchComponentType", "m_X", curve), "NotFound");
        }

        [Test]
        public void SetObjectCurve_AuthorsObjectCurve()
        {
            var clip = CreateAndLoadClip();
            // Unity stores an object keyframe without checking its type, so a Material avoids sprite import setup.
            var matPath = _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + ".mat";
            AssertSuccess(MaterialTools.Create(matPath, "Standard"));

            var kfs = new JArray { new JObject { ["time"] = 0f, ["asset"] = matPath } };
            AssertSuccess(AnimationTools.SetObjectCurve(clip, "", "SpriteRenderer", "m_Sprite", kfs));
            Assert.GreaterOrEqual(AnimationUtility.GetObjectReferenceCurveBindings(clip).Length, 1);
        }

        [Test]
        public void SetObjectCurve_MissingAsset_ReturnsNotFound()
        {
            var clip = CreateAndLoadClip();
            var kfs = new JArray { new JObject { ["time"] = 0f, ["asset"] = "Assets/__no_obj_asset__.mat" } };
            AssertError(AnimationTools.SetObjectCurve(clip, "", "SpriteRenderer", "m_Sprite", kfs), "NotFound");
        }

        [Test]
        public void AddEvent_AddsToClip()
        {
            var clip = CreateAndLoadClip();
            AssertSuccess(AnimationTools.AddEvent(clip, 0.5f, "OnFootstep"));
            var events = AnimationUtility.GetAnimationEvents(clip);
            Assert.AreEqual(1, events.Length);
            Assert.AreEqual("OnFootstep", events[0].functionName);
        }

        // Controller info read back

        [Test]
        public void GetControllerInfo_ShowsTransitionsAndDefaultState()
        {
            var controller = CreateAndLoadController();
            AssertSuccess(AnimationTools.AddState(controller, "Idle"));
            AssertSuccess(AnimationTools.AddState(controller, "Run"));
            AssertSuccess(AnimationTools.AddParameter(controller, "Speed", "Float"));
            AssertSuccess(AnimationTools.AddTransition(controller, "Idle", "Run",
                conditionParam: "Speed", conditionMode: "Greater", conditionThreshold: 0.5f));

            var info = ParseJson(AnimationTools.GetControllerInfo(controller));
            var layer = info["layers"][0];

            // First state added becomes the layer's default state.
            Assert.AreEqual("Idle", layer["defaultState"].Value<string>());

            JToken idle = null;
            foreach (var s in (JArray)layer["states"])
                if (s["name"].Value<string>() == "Idle") { idle = s; break; }
            Assert.IsNotNull(idle, "expected an 'Idle' state in the info payload");

            var transitions = (JArray)idle["transitions"];
            Assert.AreEqual(1, transitions.Count);
            Assert.AreEqual("Run", transitions[0]["destinationState"].Value<string>());
            Assert.IsFalse(transitions[0]["hasExitTime"].Value<bool>());

            var conditions = (JArray)transitions[0]["conditions"];
            Assert.AreEqual(1, conditions.Count);
            Assert.AreEqual("Speed", conditions[0]["parameter"].Value<string>());
            Assert.AreEqual("Greater", conditions[0]["mode"].Value<string>());
            Assert.AreEqual(0.5f, conditions[0]["threshold"].Value<float>(), 0.0001f);

            Assert.IsNotNull(layer["anyStateTransitions"], "expected anyStateTransitions in the layer payload");
        }

        // Blend trees

        [Test]
        public void AddBlendTree_1DWithTwoClips_CreatesStateAndAutoParameter()
        {
            var controller = CreateAndLoadController();
            var pathA = _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + "_A.anim";
            var pathB = _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + "_B.anim";
            AssertSuccess(AnimationTools.CreateClip(pathA));
            AssertSuccess(AnimationTools.CreateClip(pathB));

            var children = new JArray
            {
                new JObject { ["motion"] = pathA, ["threshold"] = 0f },
                new JObject { ["motion"] = pathB, ["threshold"] = 1f }
            };
            var result = ParseJson(AnimationTools.AddBlendTree(controller, "Locomotion",
                blendType: "Simple1D", blendParameter: "Speed", children: children));

            Assert.AreEqual(2, result["childCount"].Value<int>());
            var created = (JArray)result["createdParameters"];
            Assert.AreEqual(1, created.Count, "missing 'Speed' parameter should have been auto-created");
            Assert.AreEqual("Speed", created[0].Value<string>());

            bool hasSpeed = false;
            foreach (var p in controller.parameters)
                if (p.name == "Speed" && p.type == AnimatorControllerParameterType.Float) { hasSpeed = true; break; }
            Assert.IsTrue(hasSpeed, "expected auto-created Float parameter 'Speed' on the controller");

            // GetControllerInfo marks the state as a blend tree.
            var info = ParseJson(AnimationTools.GetControllerInfo(controller));
            JToken locomotion = null;
            foreach (var s in (JArray)info["layers"][0]["states"])
                if (s["name"].Value<string>() == "Locomotion") { locomotion = s; break; }
            Assert.IsNotNull(locomotion, "expected a 'Locomotion' state");
            Assert.AreEqual(JTokenType.Object, locomotion["blendTree"].Type, "expected blendTree info on the state");
            Assert.AreEqual("Simple1D", locomotion["blendTree"]["blendType"].Value<string>());
            Assert.AreEqual("Speed", locomotion["blendTree"]["parameter"].Value<string>());
            Assert.AreEqual(2, locomotion["blendTree"]["childCount"].Value<int>());
        }

        [Test]
        public void AddBlendTree_BadBlendType_ReturnsInvalidArgument()
        {
            var controller = CreateAndLoadController();
            AssertError(AnimationTools.AddBlendTree(controller, "X", blendType: "NotARealType"), "InvalidArgument");
        }

        // Layer management

        [Test]
        public void AddLayer_WithMask_AppearsAndStateMachineSurvivesReload()
        {
            var path = ControllerPath();
            var controller = CreateAndLoadController();
            var maskPath = _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + ".mask";
            AssertSuccess(AnimationTools.CreateAvatarMask(maskPath, "LeftArm,RightArm"));
            var mask = AssetDatabase.LoadAssetAtPath<AvatarMask>(maskPath);

            AssertSuccess(AnimationTools.AddLayer(controller, "UpperBody",
                weight: 0.5f, avatarMask: mask, blendingMode: "Additive"));

            Assert.AreEqual(2, controller.layers.Length);
            var layer = controller.layers[1];
            Assert.AreEqual("UpperBody", layer.name);
            Assert.AreEqual(0.5f, layer.defaultWeight, 0.0001f);
            Assert.AreEqual(mask, layer.avatarMask);
            Assert.AreEqual(AnimatorLayerBlendingMode.Additive, layer.blendingMode);

            // A layer state machine not added with AddObjectToAsset is lost on reload.
            AssetDatabase.SaveAssets();
            var reloaded = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
            Assert.IsNotNull(reloaded.layers[1].stateMachine,
                "layer state machine lost on reload — it was not persisted as a sub-asset of the controller");
        }

        [Test]
        public void RemoveLayer_ByName_RemovesIt()
        {
            var controller = CreateAndLoadController();
            AssertSuccess(AnimationTools.AddLayer(controller, "Extra"));
            Assert.AreEqual(2, controller.layers.Length);

            AssertSuccess(AnimationTools.RemoveLayer(controller, layerName: "Extra"));
            Assert.AreEqual(1, controller.layers.Length);
        }

        [Test]
        public void RemoveLayer_NeitherIndexNorName_ReturnsInvalidArgument()
        {
            var controller = CreateAndLoadController();
            AssertError(AnimationTools.RemoveLayer(controller), "InvalidArgument");
        }

        [Test]
        public void SetLayerProperties_WeightRoundtrip()
        {
            var controller = CreateAndLoadController();
            AssertSuccess(AnimationTools.AddLayer(controller, "Overlay"));

            AssertSuccess(AnimationTools.SetLayerProperties(controller, layerName: "Overlay", weight: 0.25f));
            Assert.AreEqual(0.25f, controller.layers[1].defaultWeight, 0.0001f);
        }

        // State machine CRUD

        [Test]
        public void RemoveState_AfterAdd_RemovesIt()
        {
            var controller = CreateAndLoadController();
            AssertSuccess(AnimationTools.AddState(controller, "Doomed"));

            AssertSuccess(AnimationTools.RemoveState(controller, "Doomed"));
            foreach (var s in controller.layers[0].stateMachine.states)
                Assert.AreNotEqual("Doomed", s.state.name);
        }

        [Test]
        public void RemoveState_Unknown_ReturnsNotFound()
        {
            var controller = CreateAndLoadController();
            AssertError(AnimationTools.RemoveState(controller, "no_such_state"), "NotFound");
        }

        [Test]
        public void RemoveTransition_ByDestination_RemovesAllMatching()
        {
            var controller = CreateAndLoadController();
            AssertSuccess(AnimationTools.AddState(controller, "Idle"));
            AssertSuccess(AnimationTools.AddState(controller, "Run"));
            AssertSuccess(AnimationTools.AddTransition(controller, "Idle", "Run"));
            AssertSuccess(AnimationTools.AddTransition(controller, "Idle", "Run", hasExitTime: true));

            var result = ParseJson(AnimationTools.RemoveTransition(controller, "Idle", destinationState: "Run"));
            Assert.AreEqual(2, result["removed"].Value<int>());

            AnimatorState idleState = default;
            foreach (var s in controller.layers[0].stateMachine.states)
                if (s.state.name == "Idle") { idleState = s.state; break; }
            Assert.IsNotNull(idleState);
            Assert.AreEqual(0, idleState.transitions.Length);
        }

        [Test]
        public void RemoveTransition_NeitherDestNorIndex_ReturnsInvalidArgument()
        {
            var controller = CreateAndLoadController();
            AssertSuccess(AnimationTools.AddState(controller, "Idle"));
            AssertError(AnimationTools.RemoveTransition(controller, "Idle"), "InvalidArgument");
        }

        [Test]
        public void SetDefaultState_ChangesDefault()
        {
            var controller = CreateAndLoadController();
            AssertSuccess(AnimationTools.AddState(controller, "Idle"));
            AssertSuccess(AnimationTools.AddState(controller, "Run"));

            AssertSuccess(AnimationTools.SetDefaultState(controller, "Run"));
            Assert.AreEqual("Run", controller.layers[0].stateMachine.defaultState.name);
        }

        [Test]
        public void AddSubStateMachine_AppearsInController()
        {
            var controller = CreateAndLoadController();
            AssertSuccess(AnimationTools.AddSubStateMachine(controller, "Combat"));

            bool found = false;
            foreach (var child in controller.layers[0].stateMachine.stateMachines)
                if (child.stateMachine.name == "Combat") { found = true; break; }
            Assert.IsTrue(found, "expected a 'Combat' sub-state machine");
        }

        // Curve read back

        [Test]
        public void GetClipCurves_AfterSetCurve_ListsBinding()
        {
            var clip = CreateClipWithPositionXCurve();

            var info = ParseJson(AnimationTools.GetClipCurves(clip));
            JToken binding = null;
            foreach (var b in (JArray)info["floatCurves"])
                if (b["propertyName"].Value<string>() == "m_LocalPosition.x") { binding = b; break; }
            Assert.IsNotNull(binding, "expected an m_LocalPosition.x float-curve binding");
            Assert.AreEqual("Transform", binding["type"].Value<string>());
            Assert.AreEqual(2, binding["keyCount"].Value<int>());
        }

        [Test]
        public void GetCurve_Roundtrip_ReturnsAuthoredKeys()
        {
            var clip = CreateClipWithPositionXCurve();

            var info = ParseJson(AnimationTools.GetCurve(clip, "", "Transform", "m_LocalPosition.x"));
            var keys = (JArray)info["keys"];
            Assert.AreEqual(2, keys.Count);
            Assert.AreEqual(0f, keys[0]["time"].Value<float>(), 0.0001f);
            Assert.AreEqual(0f, keys[0]["value"].Value<float>(), 0.0001f);
            Assert.AreEqual(1f, keys[1]["time"].Value<float>(), 0.0001f);
            Assert.AreEqual(5f, keys[1]["value"].Value<float>(), 0.0001f);
        }

        [Test]
        public void GetCurve_MissingBinding_ReturnsNotFound()
        {
            var clip = CreateAndLoadClip();
            AssertError(AnimationTools.GetCurve(clip, "", "Transform", "m_LocalPosition.x"), "NotFound");
        }

        // Clip settings

        [Test]
        public void SetClipSettings_LoopTimeRoundtrip()
        {
            var clip = CreateAndLoadClip(); // created with loop: true
            Assert.IsTrue(AnimationUtility.GetAnimationClipSettings(clip).loopTime);

            AssertSuccess(AnimationTools.SetClipSettings(clip, loopTime: false));
            Assert.IsFalse(AnimationUtility.GetAnimationClipSettings(clip).loopTime);

            AssertSuccess(AnimationTools.SetClipSettings(clip, loopTime: true));
            Assert.IsTrue(AnimationUtility.GetAnimationClipSettings(clip).loopTime);
        }

        // Event removal

        [Test]
        public void RemoveEvent_ByFunctionName_RemovesAllMatching()
        {
            var clip = CreateAndLoadClip();
            AssertSuccess(AnimationTools.AddEvent(clip, 0.25f, "OnFootstep"));
            AssertSuccess(AnimationTools.AddEvent(clip, 0.75f, "OnFootstep"));
            AssertSuccess(AnimationTools.AddEvent(clip, 0.5f, "OnJump"));

            var result = ParseJson(AnimationTools.RemoveEvent(clip, functionName: "OnFootstep"));
            Assert.AreEqual(2, result["removed"].Value<int>());

            var events = AnimationUtility.GetAnimationEvents(clip);
            Assert.AreEqual(1, events.Length);
            Assert.AreEqual("OnJump", events[0].functionName);
        }

        [Test]
        public void RemoveEvent_NeitherNameNorIndex_ReturnsInvalidArgument()
        {
            var clip = CreateAndLoadClip();
            AssertError(AnimationTools.RemoveEvent(clip), "InvalidArgument");
        }

        // Pose sampling
        // The play mode refusal is not tested here, because these tests run in edit mode.

        AnimationClip CreateClipWithPositionXCurve()
        {
            var clip = CreateAndLoadClip();
            var curve = new JObject
            {
                ["keys"] = new JArray
                {
                    new JObject { ["time"] = 0f, ["value"] = 0f },
                    new JObject { ["time"] = 1f, ["value"] = 5f }
                }
            };
            AssertSuccess(AnimationTools.SetCurve(clip, "", "Transform", "m_LocalPosition.x", curve));
            return clip;
        }

        [Test]
        public void SamplePose_TwoTimes_ReturnsImageAndRestoresPose()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("Graphics device unavailable (-nographics)");
            if (Application.isPlaying)
                Assert.Ignore("SamplePose is edit-mode only; skipped while playing");
            if (AnimationMode.InAnimationMode())
                Assert.Ignore("Animation preview mode already active — sampling would stomp it");

            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.SetParent(_root.transform, worldPositionStays: false);
            var clip = CreateClipWithPositionXCurve();
            var positionBefore = cube.transform.localPosition;

            var result = Normalize(AnimationTools.SamplePose(cube, clip, times: "0,0.5"));

            Assert.IsFalse(result.IsError, "expected success: " + result.Content[0].Text);
            var hasImage = false;
            foreach (var content in result.Content)
                if (content.Type == "image") hasImage = true;
            Assert.IsTrue(hasImage, "expected an image content block with the pose grid");

            // Sampling is a preview, so the original pose must come back.
            Assert.AreEqual(positionBefore.x, cube.transform.localPosition.x, 0.0001f, "position.x restored");
            Assert.AreEqual(positionBefore.y, cube.transform.localPosition.y, 0.0001f, "position.y restored");
            Assert.AreEqual(positionBefore.z, cube.transform.localPosition.z, 0.0001f, "position.z restored");
        }

        [Test]
        public void SamplePose_UnparsableTimes_ReturnsInvalidArgument()
        {
            if (Application.isPlaying)
                Assert.Ignore("SamplePose is edit-mode only; skipped while playing");
            if (AnimationMode.InAnimationMode())
                Assert.Ignore("Animation preview mode already active");

            // Parsing fails before any rendering, so no graphics device is needed here.
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.SetParent(_root.transform, worldPositionStays: false);
            var clip = CreateAndLoadClip();

            AssertError(AnimationTools.SamplePose(cube, clip, times: "a,b"), "InvalidArgument");
        }
    }
}
