// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine.Profiling;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class ProfilerToolsTests : ToolTestBase
    {
        bool _savedProfilerEnabled;

        [SetUp]
        public override void SetUp()
        {
            base.SetUp();
            _savedProfilerEnabled = Profiler.enabled;
        }

        [TearDown]
        public override void TearDown()
        {
            Profiler.enabled = _savedProfilerEnabled;
            // SaveData also arms the binary log, so clear it or a later fixture writes to this path.
            Profiler.enableBinaryLog = false;
            Profiler.logFile = "";
            base.TearDown();
        }

        [Test]
        public void Snapshot_ReturnsExpectedKeys()
        {
            var info = ParseJson(ProfilerTools.Snapshot());
            Assert.IsNotNull(info["isPlaying"]);
            Assert.IsNotNull(info["memory"]);
            Assert.IsNotNull(info["rendering"]);
            Assert.IsNotNull(info["audio"]);
        }

        [Test]
        public void SetEnabled_TogglesProfiler()
        {
            AssertSuccess(ProfilerTools.SetEnabled(true));
            Assert.IsTrue(Profiler.enabled);

            AssertSuccess(ProfilerTools.SetEnabled(false));
            Assert.IsFalse(Profiler.enabled);
        }

        // Recording and saving

        [Test]
        public async System.Threading.Tasks.Task RecordMarkers_NoMarkers_ReturnsInvalidArgument()
        {
            var result = await ProfilerTools.RecordMarkers(new string[0], 1);
            AssertError(result, "InvalidArgument");
        }

        [Test]
        public async System.Threading.Tasks.Task RecordMarkers_NullMarkers_ReturnsInvalidArgument()
        {
            var result = await ProfilerTools.RecordMarkers(null, 1);
            AssertError(result, "InvalidArgument");
        }

        [Test]
        public async System.Threading.Tasks.Task RecordMarkers_EditMode_ReturnsWrongMode()
        {
            if (UnityEditor.EditorApplication.isPlaying)
                Assert.Ignore("test only meaningful in Edit mode");
            var result = await ProfilerTools.RecordMarkers(new[] { "PlayerLoop" }, 1);
            AssertError(result, "WrongMode");
        }

        // ToolTestBase.Normalize does not unwrap tasks, so an unawaited call serializes the Task as a success.
        [Test]
        public async System.Threading.Tasks.Task SaveData_EmptyPath_ReturnsInvalidArgument()
        {
            AssertError(await ProfilerTools.SaveData(""), "InvalidArgument");
        }

        // The dispatcher enforces the range, but this parameter drives a wait loop, so the tool checks it too.
        [Test]
        public async System.Threading.Tasks.Task SaveData_RecordSecondsAboveMax_ReturnsInvalidArgument()
        {
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "maxymum-profiler-range.raw");
            AssertError(await ProfilerTools.SaveData(path, ProfilerTools.MaxRecordSeconds + 1), "InvalidArgument");
            AssertError(await ProfilerTools.SaveData(path, -1), "InvalidArgument");
        }

        // Cancellation can interrupt the recording. Leaving the profiler enabled would keep
        // writing to the file after the call is gone.
        [Test]
        public void SaveData_Cancelled_LeavesProfilerDisabledAndLogClosed()
        {
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "maxymum-profiler-cancel.raw");
            using var cts = new System.Threading.CancellationTokenSource();
            cts.Cancel();

            // recordSeconds above 0 lets the loop see the cancel.
            // The exception is TaskCanceledException, which ThrowsAsync rejects as not exact.
            Assert.CatchAsync<System.OperationCanceledException>(
                async () => await ProfilerTools.SaveData(path, 2, cts.Token));

            Assert.IsFalse(Profiler.enabled, "the finally must disable the profiler on cancel");
            Assert.AreEqual("", Profiler.logFile, "the finally must close the binary log on cancel");
            Assert.IsFalse(Profiler.enableBinaryLog);

            try { if (System.IO.File.Exists(path)) System.IO.File.Delete(path); } catch { }
        }

        // A real one second recording proves the wait waits and the duration is measured.
        [Test]
        public async System.Threading.Tasks.Task SaveData_ShortRecording_ReportsMeasuredDurationAndStops()
        {
            if (UnityEditor.EditorApplication.isPlaying)
                Assert.Ignore("recording is only meaningful outside a play-mode transition");

            // Outside Assets so nothing is imported and no .meta is made.
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "maxymum-profiler-short.raw");
            try
            {
                var info = ParseJson(await ProfilerTools.SaveData(path, 1));

                Assert.AreEqual(1, info["requestedSeconds"].Value<int>());
                // Tied to the editor tick, so it can overshoot.
                Assert.GreaterOrEqual(info["recordedSeconds"].Value<double>(), 0.9);
                Assert.IsFalse(Profiler.enabled, "the recording must be stopped when it returns");
                Assert.AreEqual("", Profiler.logFile);
            }
            finally
            {
                try { if (System.IO.File.Exists(path)) System.IO.File.Delete(path); } catch { }
            }
        }

        // Memory census

        [Test]
        public void MemoryTopObjects_Census_IncludesTexture2D()
        {
            var info = ParseJson(ProfilerTools.MemoryTopObjects(topTypes: 200));
            Assert.Greater(info["totalObjects"].Value<int>(), 0);
            Assert.Greater(info["totalBytes"].Value<long>(), 0);

            // The editor always has Texture2D objects loaded, such as its icons.
            var foundTexture = false;
            foreach (var row in (JArray)info["types"])
            {
                if (row["type"].Value<string>() != "Texture2D") continue;
                foundTexture = true;
                Assert.Greater(row["count"].Value<int>(), 0);
                Assert.Greater(row["bytes"].Value<long>(), 0);
            }
            Assert.IsTrue(foundTexture, "expected a Texture2D row in the census");
        }

        [Test]
        public void MemoryTopObjects_TypeFilter_ReturnsInstancesSortedBySize()
        {
            var info = ParseJson(ProfilerTools.MemoryTopObjects(typeFilter: "Texture2D", topInstances: 5));
            Assert.AreEqual("Texture2D", info["type"].Value<string>());

            var instances = (JArray)info["instances"];
            Assert.Greater(instances.Count, 0);
            long previous = long.MaxValue;
            foreach (var instance in instances)
            {
                var bytes = instance["bytes"].Value<long>();
                Assert.LessOrEqual(bytes, previous, "instances must be sorted by size desc");
                previous = bytes;
            }
        }

        [Test]
        public void MemoryTopObjects_DiffWithoutBaseline_ReturnsWrongMode()
        {
            UnityEditor.SessionState.EraseString("MaxymumMcp.MemoryBaseline");
            AssertError(ProfilerTools.MemoryTopObjects(diff: true), "WrongMode");
        }

        [Test]
        public void MemoryBaseline_ThenLeak_DiffShowsTextureGrowth()
        {
            var leaked = new System.Collections.Generic.List<UnityEngine.Texture2D>();
            try
            {
                AssertSuccess(ProfilerTools.MemorySetBaseline());

                for (var i = 0; i < 20; i++)
                    leaked.Add(new UnityEngine.Texture2D(64, 64));

                var info = ParseJson(ProfilerTools.MemoryTopObjects(diff: true, topTypes: 200));
                JToken textureDelta = null;
                foreach (var delta in (JArray)info["deltas"])
                    if (delta["type"].Value<string>() == "Texture2D") { textureDelta = delta; break; }

                Assert.IsNotNull(textureDelta, "Texture2D should appear in the diff");
                Assert.GreaterOrEqual(textureDelta["countDelta"].Value<int>(), 20,
                    "the 20 leaked textures must show up as count growth");
            }
            finally
            {
                foreach (var texture in leaked) UnityEngine.Object.DestroyImmediate(texture);
                UnityEditor.SessionState.EraseString("MaxymumMcp.MemoryBaseline");
            }
        }
    }
}
