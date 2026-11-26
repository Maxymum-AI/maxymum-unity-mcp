// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using Maxymum.Mcp.Core.Server;
using Maxymum.Mcp.Core.Types;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.TestTools;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks play_verify resumes a paused editor after a stepped tap and watches the game run. EditorApplication.Step() pauses again on every call, so only a real play session shows the resume holds.
    /// A PlayerLoop system raises a Transform by 1 every Update frame, so its y counts game frames. It is created during play, so the scene is never dirtied.
    /// The tap goes through an isolated server holding the real play_tap_key, so enabled tool groups do not matter.
    /// </summary>
    [TestFixture]
    [Category(TestCategories.EntersPlayMode)]
    public class PlayVerifyObservationTests
    {
        private struct Climber { }

        private Transform _target;
        private JObject _result;
        private McpServer _server;
        private Func<McpServer> _savedResolver;
        private McpServer _savedNotifyServer, _savedElicitationServer;
        private bool? _savedRunInBackground;

        [UnitySetUp]
        public IEnumerator EnterPlayModeWithAClimber()
        {
            if (!EditorApplication.isPlaying) yield return new EnterPlayMode();
            EditorApplication.isPaused = false;
            // Without this an unfocused editor runs no play mode frames, and a terminal run is unfocused.
            _savedRunInBackground = Application.runInBackground;
            Application.runInBackground = true;
            InputDeliveryProbe.Edit(list => list.Append(new PlayerLoopSystem { type = typeof(Climber), updateDelegate = Climb }).ToArray());

            // Disposing even an unstarted server clears McpNotify and McpElicitation, so save them.
            _savedNotifyServer = McpNotify.Server;
            _savedElicitationServer = McpElicitation.Server;
            _savedResolver = BatchTools.ServerResolver;
            _server = new McpServer(new McpServerConfig());
            _server.RegisterTool("play_tap_key", "the real tap", new JObject(),
                (args, ct) => Task.FromResult(ToolTestBase.Normalize(PlayInputTools.TapKey(
                    args["key"]?.Value<string>() ?? "Space", args["holdFrames"]?.Value<int>() ?? 1))),
                requiresApproval: true);
            BatchTools.ServerResolver = () => _server;
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator LeavePlayMode()
        {
            if (_server != null)
            {
                BatchTools.ServerResolver = _savedResolver;
                _server.Dispose();
                _server = null;
                McpNotify.Server = _savedNotifyServer;
                McpElicitation.Server = _savedElicitationServer;
            }
            InputDeliveryProbe.Edit(list => list.Where(s => s.type != typeof(Climber)).ToArray());
            _target = null;
            if (_savedRunInBackground.HasValue) Application.runInBackground = _savedRunInBackground.Value;
            _savedRunInBackground = null;
            if (EditorApplication.isPlaying) yield return new ExitPlayMode();
        }

        private void Climb()
        {
            if (_target != null) _target.position += Vector3.up;
        }

        private static IEnumerator EditorTicks(int n)
        {
            for (var i = 0; i < n; i++) yield return null;
        }

        /// <summary>Tap once with holdFrames 1 and watch the climber into <see cref="_result"/>. Only frames after the tap's own 2 push its max past 5.</summary>
        private IEnumerator VerifyATap(float durationSeconds)
        {
            var go = new GameObject("__PlayVerifyObservationTarget");
            _target = go.transform;
            var task = PlayVerifyTools.Verify(
                steps: new JArray { new JObject { ["tool"] = "play_tap_key", ["arguments"] = new JObject { ["key"] = "Space", ["holdFrames"] = 1 } } },
                watches: new JArray { new JObject { ["gameObjectPath"] = go.name, ["componentType"] = "Transform", ["memberPath"] = "position.y" } },
                expect: new JArray { new JObject { ["watch"] = 0, ["op"] = ">", ["value"] = 5, ["of"] = "max" } },
                durationSeconds: durationSeconds);
            var deadline = EditorApplication.timeSinceStartup + durationSeconds + 10;
            while (!task.IsCompleted && EditorApplication.timeSinceStartup < deadline) yield return null;
            Assert.IsTrue(task.IsCompleted, "play_verify never finished");
            _result = JObject.FromObject(task.Result);
            // A pause that came back after the call returned would show by now.
            yield return EditorTicks(2);
        }

        private int FramesAdvanced => (int)_result["framesAdvanced"];

        private void AssertTheResultMatchesTheEditor() =>
            Assert.AreEqual(EditorApplication.isPaused, (bool)_result["editorPaused"],
                "the result's editorPaused contradicts the editor, and editor_pause toggles, so a model acting on it "
                + "gets the opposite. " + _result);

        [UnityTest]
        public IEnumerator AfterATapFromARunningEditor_TheWindowWatchesTheGameRun_AndLeavesItRunning()
        {
            yield return VerifyATap(durationSeconds: 1f);

            Assert.Greater(FramesAdvanced, 2,
                "no game frame ran after the tap's own 2: the window watched a frozen game. " + _result);
            Assert.IsTrue((bool)_result["expectations"][0]["passed"],
                "the climber never passed 5, so the game did not run after the tap. " + _result);
            Assert.IsTrue((bool)_result["passed"], _result.ToString());
            Assert.IsFalse(EditorApplication.isPaused, "the editor was running before the call and is paused after it");
            AssertTheResultMatchesTheEditor();
            StringAssert.Contains("editor_pause", (string)_result["note"] ?? "",
                "nothing says the tap's own \"PAUSED now … editor_pause to resume\" is out of date. " + _result);
        }

        [UnityTest]
        public IEnumerator AfterATapFromAPausedEditor_TheWindowWatchesTheGameRun_AndPausesItAgain()
        {
            EditorApplication.isPaused = true;
            yield return EditorTicks(2);

            yield return VerifyATap(durationSeconds: 1f);

            Assert.Greater(FramesAdvanced, 2,
                "no game frame ran after the tap's own 2: the window watched a frozen game. " + _result);
            Assert.IsTrue((bool)_result["expectations"][0]["passed"], _result.ToString());
            Assert.IsTrue(EditorApplication.isPaused, "the editor was paused before the call and is running after it");
            AssertTheResultMatchesTheEditor();
        }

        [UnityTest]
        public IEnumerator WithNoWindowLeft_ATapFromARunningEditor_LeavesItRunning()
        {
            yield return VerifyATap(durationSeconds: 0f);

            Assert.AreEqual(2, FramesAdvanced, "durationSeconds 0 observes the tap's own frames and no others. " + _result);
            Assert.IsFalse(EditorApplication.isPaused, "the tap paused a running editor and play_verify left it paused");
            AssertTheResultMatchesTheEditor();
        }

        /// <summary>From a paused editor, durationSeconds 0 runs no frame beyond the steps' own and leaves the editor paused.</summary>
        [UnityTest]
        public IEnumerator WithNoWindowLeft_ATapFromAPausedEditor_StaysFrameExact()
        {
            EditorApplication.isPaused = true;
            yield return EditorTicks(2);

            yield return VerifyATap(durationSeconds: 0f);

            Assert.AreEqual(2, FramesAdvanced, "a paused, frame-by-frame run got frames it did not step. " + _result);
            Assert.IsTrue(EditorApplication.isPaused, "a paused editor came back running");
            AssertTheResultMatchesTheEditor();
        }
    }
}
