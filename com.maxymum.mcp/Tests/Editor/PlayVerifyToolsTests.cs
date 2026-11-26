// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Tests play_verify's rules without play mode, covering which steps it runs, that it refuses edit mode, and how expectations are judged. PlayVerifyObservationTests measures the window after a stepped tap.</summary>
    [TestFixture]
    public class PlayVerifyToolsTests : ToolTestBase
    {
        [TestCase("play_tap_key", true)]
        [TestCase("play_click_mouse", true)]
        [TestCase("editor_step", true)]
        [TestCase("play_verify", false)]
        [TestCase("play_watch_values", false)]
        [TestCase("gameobject_destroy", false)]
        [TestCase("script_create", false)]
        [TestCase(null, false)]
        public void OnlyInputAndFrameTools_AreAllowedAsSteps(string tool, bool allowed)
        {
            Assert.AreEqual(allowed, PlayVerifyTools.IsAllowedStep(tool));
        }

        [Test]
        public void EveryStepItRuns_NeverAsksOnItsOwn()
        {
            // play_verify runs its steps past the approval gate, so no step may ask on its own.
            // The list comes from the registry, so a step admitted later is checked too.
            var tools = new Maxymum.Mcp.Editor.Unity.Discovery.MethodRegistry().ScanAll();
            var steps = new List<string>();
            var asking = new List<string>();
            foreach (var t in tools)
            {
                if (!PlayVerifyTools.IsAllowedStep(t.Name)) continue;
                steps.Add(t.Name);
                if (t.RequiresApproval && !Maxymum.Mcp.Editor.Unity.ToolApprovalPolicy.IsApprovalFree(t.Name))
                    asking.Add(t.Name);
            }

            CollectionAssert.Contains(steps, "editor_step", "precondition: the registry was read and still names the frame step");
            CollectionAssert.IsEmpty(asking, "steps that ask on their own, which play_verify would run unasked");
        }

        [Test]
        public void EditMode_IsRefused()
        {
            var task = PlayVerifyTools.Verify();
            Assert.IsTrue(task.IsCompleted, "the refusal must come before any await");
            AssertError(task.Result, "WrongMode");
        }

        List<RuntimeTools.WatchState> SampledHeight(params float[] heights)
        {
            var go = Spawn("mover", _root.transform);
            var watch = RuntimeTools.ResolveWatch(JObject.Parse(
                "{\"gameObjectPath\":\"" + ToolHelpers.GameObjectToPath(go) + "\",\"componentType\":\"Transform\",\"memberPath\":\"position.y\"}"));
            Assert.IsNull(watch.Error, watch.Error);
            for (var i = 0; i < heights.Length; i++)
            {
                go.transform.position = new Vector3(0, heights[i], 0);
                watch.Sample(i, 100);
            }
            return new List<RuntimeTools.WatchState> { watch };
        }

        static PlayVerifyTools.Outcome Check(List<RuntimeTools.WatchState> w, string json)
            => PlayVerifyTools.Evaluate(JObject.Parse(json), w);

        [Test]
        public void NumericExpectations_UseTheRequestedSample()
        {
            var w = SampledHeight(0f, 2f, 1f);

            Assert.IsTrue(Check(w, "{\"watch\":0,\"op\":\"==\",\"value\":1}").Passed, "last is 1");
            Assert.IsTrue(Check(w, "{\"watch\":0,\"op\":\">=\",\"value\":2,\"of\":\"max\"}").Passed, "max is 2");
            Assert.IsTrue(Check(w, "{\"watch\":0,\"op\":\"==\",\"value\":0,\"of\":\"first\"}").Passed, "first is 0");
            Assert.IsFalse(Check(w, "{\"watch\":0,\"op\":\">\",\"value\":1}").Passed, "last is not above 1");
        }

        [Test]
        public void ChangedAndUnchanged_LookAtTheWholeSeries()
        {
            Assert.IsTrue(Check(SampledHeight(0f, 1f, 0f), "{\"watch\":0,\"op\":\"changed\"}").Passed,
                "it moved and came back: changed, although first == last");
            Assert.IsTrue(Check(SampledHeight(3f, 3f), "{\"watch\":0,\"op\":\"unchanged\"}").Passed);
        }

        [Test]
        public void BadExpectations_FailWithAReason()
        {
            var w = SampledHeight(1f);
            var outOfRange = Check(w, "{\"watch\":3,\"op\":\"==\",\"value\":1}");
            Assert.IsFalse(outOfRange.Passed);
            Assert.IsNotNull(outOfRange.Error);

            var unknownOp = Check(w, "{\"watch\":0,\"op\":\"~=\",\"value\":1}");
            Assert.IsFalse(unknownOp.Passed);
            StringAssert.Contains("unknown op", unknownOp.Error);
        }

        static RuntimeTools.WatchState TransformWatch(GameObject go, string memberPath)
        {
            var watch = RuntimeTools.ResolveWatch(JObject.Parse(
                "{\"gameObjectPath\":\"" + ToolHelpers.GameObjectToPath(go) + "\",\"componentType\":\"Transform\",\"memberPath\":\"" + memberPath + "\"}"));
            Assert.IsNull(watch.Error, watch.Error);
            return watch;
        }

        [Test]
        public void FractionalValues_AreReadTheSame_UnderADecimalCommaCulture()
        {
            // JValue.ToString() uses the current culture, so 0.5 reads back from text as "0,5" on nl-NL.
            var w = SampledHeight(0f, 0.75f, 0.25f);
            var thread = System.Threading.Thread.CurrentThread;
            var original = thread.CurrentCulture;
            try
            {
                thread.CurrentCulture = new System.Globalization.CultureInfo("nl-NL");
                Assert.AreEqual(",", thread.CurrentCulture.NumberFormat.NumberDecimalSeparator,
                    "this test needs a decimal-comma culture, or it proves nothing");

                var above = Check(w, "{\"watch\":0,\"op\":\">\",\"value\":0.5,\"of\":\"max\"}");
                Assert.IsNull(above.Error, above.Error);
                Assert.IsTrue(above.Passed, "max 0.75 > 0.5");
                var below = Check(w, "{\"watch\":0,\"op\":\"<\",\"value\":0.5}");
                Assert.IsNull(below.Error, below.Error);
                Assert.IsTrue(below.Passed, "last 0.25 < 0.5");
                Assert.IsTrue(Check(w, "{\"watch\":0,\"op\":\">\",\"value\":\"0.5\",\"of\":\"max\"}").Passed,
                    "a numeric string is still read, invariantly");
                Assert.IsFalse(Check(w, "{\"watch\":0,\"op\":\"==\",\"value\":true}").Passed,
                    "a boolean is not a number, although it converts to 1");
            }
            finally
            {
                thread.CurrentCulture = original;
            }
        }

        [Test]
        public void AWindowThatSawNoGameFrame_IsWaitedOnBriefly_ThenNamed()
        {
            // A window that saw no game frame watched a frozen game, so the run fails.
            // A short window can miss a frame by chance, so the loop first waits briefly past durationSeconds.
            Assert.IsTrue(PlayVerifyTools.KeepObserving(0.5, 1f, windowLeft: true, frameRanSinceSteps: true), "inside the window");
            Assert.IsTrue(PlayVerifyTools.KeepObserving(1.2, 1f, windowLeft: true, frameRanSinceSteps: false),
                "no game frame since the steps yet: wait a little longer for one");
            Assert.IsFalse(PlayVerifyTools.KeepObserving(1.2, 1f, windowLeft: true, frameRanSinceSteps: true),
                "a frame ran: the window is over");
            Assert.IsFalse(PlayVerifyTools.KeepObserving(1.2, 1f, windowLeft: false, frameRanSinceSteps: false),
                "no window was left (durationSeconds 0, or the steps used it up): nothing to wait for");
            Assert.IsFalse(PlayVerifyTools.KeepObserving(1.0 + PlayVerifyTools.FirstFrameGraceSeconds, 1f,
                windowLeft: true, frameRanSinceSteps: false), "…and the wait is bounded");

            StringAssert.Contains("FROZEN", PlayVerifyTools.ObservationNote(framesAdvanced: 2, sawPaused: true,
                windowLeft: true, framesObserved: 0, pausedAfterSteps: true, pausedNow: true) ?? "",
                "a window that saw no game frame is not named");
            StringAssert.Contains("editor_pause", PlayVerifyTools.ObservationNote(framesAdvanced: 60, sawPaused: true,
                windowLeft: true, framesObserved: 58, pausedAfterSteps: true, pausedNow: false) ?? "",
                "nothing says a step's \"PAUSED now … editor_pause to resume\" is out of date");
            Assert.IsNull(PlayVerifyTools.ObservationNote(framesAdvanced: 60, sawPaused: false,
                windowLeft: true, framesObserved: 58, pausedAfterSteps: false, pausedNow: false),
                "a run that watched the game and changed no pause state needs no note");
        }

        [Test]
        public void TheWholeRunIsJudged_PastTheTimelineCap()
        {
            // An unfocused game passes the 2000 sample cap in seconds.
            // The cap bounds only the timeline, or last, min and max would freeze there.
            var go = Spawn("faller", _root.transform);
            var watch = TransformWatch(go, "position.y");
            for (var i = 0; i < 2500; i++)
            {
                go.transform.position = new Vector3(0, i < 2200 ? 1f : -1f, 0);
                watch.Sample(i, 2000);
            }
            var w = new List<RuntimeTools.WatchState> { watch };

            Assert.AreEqual(2500, watch.SampleCount, "every frame is a sample, not only the first 2000");
            Assert.AreEqual(-1.0, watch.LastNumeric.Value, 1e-6, "last is the final frame");
            Assert.IsTrue(Check(w, "{\"watch\":0,\"op\":\"<\",\"value\":0}").Passed, "it did fall");
            Assert.IsTrue(Check(w, "{\"watch\":0,\"op\":\"changed\"}").Passed, "it changed at frame 2200");
            var timeline = watch.NumericTimeline;
            Assert.LessOrEqual(timeline.Count, 2000, "only the timeline is bounded");
            Assert.AreEqual(0.0, timeline[0].t, 1e-9, "…and it still starts at the first frame");
            Assert.AreEqual(2499.0, timeline[timeline.Count - 1].t, 1e-9, "…and ends at the last, so it spans the run");
        }

        [Test]
        public void ANullReference_EqualsJsonNull()
        {
            // A null member records as JSON null, not the string "null", so == null and != null both work.
            var child = Spawn("child", _root.transform);
            var rootParent = TransformWatch(_root, "parent");     // a scene root has no parent
            var childParent = TransformWatch(child, "parent");    // _root's Transform
            rootParent.Sample(0, 100);
            childParent.Sample(0, 100);
            var w = new List<RuntimeTools.WatchState> { rootParent, childParent };

            Assert.IsTrue(Check(w, "{\"watch\":0,\"op\":\"==\",\"value\":null}").Passed, "a root object's parent is null");
            Assert.IsFalse(Check(w, "{\"watch\":0,\"op\":\"!=\",\"value\":null}").Passed, "!= null must not pass on a null reference");
            Assert.IsFalse(Check(w, "{\"watch\":1,\"op\":\"==\",\"value\":null}").Passed, "a real reference is not null");
            Assert.IsTrue(Check(w, "{\"watch\":1,\"op\":\"!=\",\"value\":null}").Passed, "…and != null holds for it");
        }

        [Test]
        public void ADestroyedReference_IsNull_AndTheWordNullIsNot()
        {
            var mesh = new Mesh();
            UnityEngine.Object.DestroyImmediate(mesh);
            Assert.AreEqual("null", RuntimeTools.WatchState.SampleText(mesh),
                "a destroyed Unity object is null by Unity's ==, so it must compare equal to null");
            Assert.AreEqual("null", RuntimeTools.WatchState.SampleText(null));
            Assert.AreEqual("\"null\"", RuntimeTools.WatchState.SampleText("null"),
                "a string member holding the word stays a string");
        }
    }
}
