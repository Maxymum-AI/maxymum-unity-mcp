// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// play_watch_values on a paused editor gets one sample, and the result says it is not a series.
    /// The watched object is created during play, which Unity discards on exit, so the scene stays clean.
    /// </summary>
    [TestFixture]
    [Category(TestCategories.EntersPlayMode)]
    public class WatchValuesCoverageTests
    {
        private const string Target = "__WatchValuesCoverageTarget";

        [UnitySetUp]
        public IEnumerator EnterPlayModeWithATarget()
        {
            if (!EditorApplication.isPlaying) yield return new EnterPlayMode();
            new GameObject(Target);
            EditorApplication.isPaused = true;
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator LeavePlayMode()
        {
            if (EditorApplication.isPlaying) yield return new ExitPlayMode();
        }

        private static JArray Watch() => new JArray
        {
            new JObject { ["gameObjectPath"] = Target, ["componentType"] = "Transform", ["memberPath"] = "position" },
        };

        [UnityTest]
        public IEnumerator AWatchOnAPausedEditorSaysItIsOneFrameNotASeries()
        {
            var task = RuntimeTools.WatchValues(Watch(), durationSeconds: 1f);
            while (!task.IsCompleted) yield return null;
            var r = JObject.FromObject(task.Result);

            Assert.AreEqual(0, (int)r["framesAdvanced"], r.ToString());
            Assert.IsTrue((bool)r["editorPaused"], r.ToString());
            Assert.IsNotNull((string)r["note"],
                "a paused watch returned one sample with no note at all — it reads as a value that held "
                + "steady for the whole window. " + r);
            StringAssert.Contains("PAUSED", (string)r["note"],
                "a paused watch returned one sample with no warning — it reads as a value that held steady "
                + "for the whole window. " + r);
        }

        /// <summary>Frames that ran are a series, paused or not, so they carry no note.</summary>
        [UnityTest]
        public IEnumerator AWatchOverSteppedFramesIsASeriesWithNoNote()
        {
            var task = RuntimeTools.WatchValues(Watch(), durationSeconds: 1f);
            while (!task.IsCompleted)
            {
                EditorApplication.Step();
                yield return null;
            }
            var r = JObject.FromObject(task.Result);

            Assert.Greater((int)r["framesAdvanced"], 1, r.ToString());
            Assert.AreEqual(JTokenType.Null, r["note"]?.Type ?? JTokenType.Null,
                "frames advanced, yet the result still warns that it is one frame. " + r);
            Assert.Greater((int)r["watches"][0]["sampleCount"], 1, r.ToString());
        }

        [Test]
        public void NoFramesWhileUnpausedIsAlsoCalledOut()
        {
            // An unfocused editor, unpaused, can advance no frames at all.
            var note = RuntimeTools.WatchCoverageNote(0, editorPaused: false);
            Assert.IsNotNull(note, "a watch in which no frame ran, unpaused, carries no note");
            StringAssert.Contains("no frames", note);
            Assert.IsNull(RuntimeTools.WatchCoverageNote(5, editorPaused: true));
            Assert.IsNull(RuntimeTools.WatchCoverageNote(null, editorPaused: false),
                "a watch cut short by play mode ending is reported by stoppedEarly, not by this note");
        }
    }
}
