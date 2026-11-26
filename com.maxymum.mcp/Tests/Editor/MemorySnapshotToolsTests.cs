// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections;
using System.IO;
using System.Linq;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine.TestTools;
using View = Maxymum.Mcp.Tools.ProfilerTools.MemorySnapshotView;
using Sort = Maxymum.Mcp.Tools.ProfilerTools.MemorySnapshotSort;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Tests the memory snapshot tools. Row logic runs on hand built tables, and the file path on a real capture without the managed heap, which is smaller and faster.</summary>
    public class MemorySnapshotToolsTests : ToolTestBase
    {
        static string Dir => McpPaths.Temp("MaxymumMcp", "test-snapshots");
        static string SnapPath => Path.Combine(Dir, "native.snap");

        [OneTimeSetUp]
        public void Capture()
        {
            Directory.CreateDirectory(Dir);
            bool? ok = null;
            global::Unity.Profiling.Memory.MemoryProfiler.TakeSnapshot(SnapPath, (_, success) => ok = success,
                global::Unity.Profiling.Memory.CaptureFlags.NativeObjects | global::Unity.Profiling.Memory.CaptureFlags.NativeAllocations);
            // The callback fires before TakeSnapshot returns.
            Assert.AreEqual(true, ok, "the fixture's capture did not report success synchronously");
        }

        [OneTimeTearDown]
        public void DeleteCaptures()
        {
            try { Directory.Delete(Dir, recursive: true); } catch (IOException) { }
        }

        // Rows

        static ProfilerTools.SnapshotTables Tables() => new ProfilerTools.SnapshotTables
        {
            TypeNames = new[] { "Texture2D", "Mesh", "Shader" },
            ObjectNames = new[] { "Grass", "Rock", "Hero", "", "Lit" },
            ObjectBytes = new long[] { 400, 100, 300, 50, 200 },
            ObjectTypes = new[] { 0, 0, 1, 7, 2 },
            ObjectIsAsset = new[] { true, true, false, false, true },
            RootAreas = new[] { "Managers", "Objects", "Managers" },
            RootOwners = new[] { "GfxDevice", "Grass", "AudioManager" },
            RootBytes = new long[] { 1000, 400, 10 },
        };

        static JObject PageOf(object page) => JObject.FromObject(page);

        [Test]
        public void Types_AreGroupedAndSummed_AndAnUnknownIndexIsNamedNotDropped()
        {
            var rows = ProfilerTools.TypeRows(Tables()).ToDictionary(r => r.type);
            Assert.AreEqual(2, rows["Texture2D"].count);
            Assert.AreEqual(500, rows["Texture2D"].bytes);
            Assert.AreEqual(50, rows["(unknown type)"].bytes, "an out-of-range type index must still be counted");
            Assert.AreEqual(1050, rows.Values.Sum(r => r.bytes), "every object's bytes land in some row");
        }

        [Test]
        public void APage_SaysHowManyRowsMatchAndWhetherMoreExist()
        {
            var page = PageOf(ProfilerTools.Page(ProfilerTools.TypeRows(Tables()), r => r.type, null, Sort.Bytes, 0, 2));
            Assert.AreEqual(4, page["totalCount"].Value<int>());
            Assert.AreEqual(2, page["returned"].Value<int>());
            Assert.IsTrue(page["truncated"].Value<bool>());
            Assert.AreEqual(new[] { "Texture2D", "Mesh" }, page["items"].Select(i => i["type"].Value<string>()).ToArray(),
                "sorted by bytes, biggest first");

            var last = PageOf(ProfilerTools.Page(ProfilerTools.TypeRows(Tables()), r => r.type, null, Sort.Bytes, 2, 2));
            Assert.AreEqual(new[] { "Shader", "(unknown type)" }, last["items"].Select(i => i["type"].Value<string>()).ToArray());
            Assert.IsFalse(last["truncated"].Value<bool>());
        }

        [Test]
        public void Search_IsACaseInsensitiveSubstring_AndCountsOnlyWhatMatches()
        {
            var page = PageOf(ProfilerTools.Page(ProfilerTools.ObjectRows(Tables(), null), r => r.name, "R", Sort.Name, 0, 50));
            Assert.AreEqual(new[] { "Grass", "Hero", "Rock" }, page["items"].Select(i => i["name"].Value<string>()).ToArray());
            Assert.AreEqual(3, page["totalCount"].Value<int>());
        }

        [Test]
        public void Objects_NarrowToOneType_AndAnUnknownTypeIsNotAnEmptyPage()
        {
            var textures = ProfilerTools.ObjectRows(Tables(), "texture2d");
            Assert.AreEqual(new[] { "Grass", "Rock" }, textures.Select(r => r.name).ToArray());
            Assert.IsTrue(textures.All(r => r.asset));
            Assert.IsNull(ProfilerTools.ObjectRows(Tables(), "Nope"), "no such type ⇒ null, so the tool can say NotFound");
        }

        [Test]
        public void Deltas_ListOnlyWhatChanged_IncludingWhatAppearedAndWhatWentAway()
        {
            var before = Tables();
            var after = Tables();
            after.ObjectBytes = new long[] { 400, 100, 900, 50, 200 };   // Hero (Mesh) grew
            after.ObjectTypes = new[] { 0, 0, 1, 7, 1 };                  // Lit becomes a Mesh, so Shader vanishes
            var rows = ProfilerTools.Deltas(ProfilerTools.TypeTotals(before), ProfilerTools.TypeTotals(after))
                .ToDictionary(r => r.name);
            CollectionAssert.AreEquivalent(new[] { "Mesh", "Shader" }, rows.Keys, "unchanged types are left out");
            Assert.AreEqual(800, rows["Mesh"].bytesDelta);
            Assert.AreEqual(1, rows["Mesh"].countDelta);
            Assert.AreEqual(0, rows["Shader"].countAfter);
            Assert.AreEqual(-200, rows["Shader"].bytesDelta);
        }

        [Test]
        public void ComparedRows_AreNamedLikeTheirView()
        {
            var before = Tables();
            var after = Tables();
            after.ObjectBytes = new long[] { 400, 100, 900, 50, 200 };
            after.RootBytes = new long[] { 1000, 400, 99 };
            var types = PageOf(ProfilerTools.Page(ProfilerTools.Deltas(ProfilerTools.TypeTotals(before), ProfilerTools.TypeTotals(after)),
                r => r.name, null, Sort.Bytes, 0, 50, ProfilerTools.TypeDelta));
            Assert.AreEqual("Mesh", types["items"][0]["type"]?.Value<string>(), "keyed type, as view=types is: " + types);
            Assert.IsNull(types["items"][0]["name"]);
            var areas = PageOf(ProfilerTools.Page(ProfilerTools.Deltas(ProfilerTools.AreaTotals(before), ProfilerTools.AreaTotals(after)),
                r => r.name, null, Sort.Bytes, 0, 50, ProfilerTools.AreaDelta));
            Assert.AreEqual("Managers", areas["items"][0]["area"]?.Value<string>(), areas.ToString());
            Assert.AreEqual(0, areas["items"][0]["ownersDelta"].Value<long>());
            Assert.AreEqual(89, areas["items"][0]["bytesDelta"].Value<long>());
        }

        [Test]
        public void Areas_SumTheOwnersBelowThem()
        {
            var rows = ProfilerTools.AreaRows(Tables()).ToDictionary(r => r.area);
            Assert.AreEqual(1010, rows["Managers"].bytes);
            Assert.AreEqual(2, rows["Managers"].owners);
        }

        // A real capture

        [Test]
        public void TheSummaryOfARealCaptureCountsItsObjects_AndReturnsNoRows()
        {
            var summary = ParseJson(ProfilerTools.ReadMemorySnapshot(SnapPath));
            Assert.Greater(summary["nativeObjects"]["count"].Value<int>(), 0);
            Assert.Greater(summary["nativeObjects"]["bytes"].Value<long>(), 0);
            Assert.LessOrEqual(((JArray)summary["biggestTypes"]).Count, 5, "a summary is totals, not a listing");
            var types = ParseJson(ProfilerTools.ReadMemorySnapshot(SnapPath, View.Types, limit: 1));
            Assert.AreEqual(types["totalCount"].Value<int>(), summary["nativeObjects"]["types"].Value<int>(),
                "the summary's type count is the number of rows view=types pages through");
        }

        [Test]
        public void ARealCapturePagesItsTypes()
        {
            var page = ParseJson(ProfilerTools.ReadMemorySnapshot(SnapPath, View.Types, limit: 3));
            Assert.AreEqual(3, page["returned"].Value<int>());
            Assert.IsTrue(page["truncated"].Value<bool>(), "an editor has far more than three native types");
            var bytes = page["items"].Select(i => i["bytes"].Value<long>()).ToArray();
            CollectionAssert.AreEqual(bytes.OrderByDescending(b => b).ToArray(), bytes);
        }

        [Test]
        public void ARealCaptureListsTheObjectsOfOneType()
        {
            var page = ParseJson(ProfilerTools.ReadMemorySnapshot(SnapPath, View.Objects, type: "Shader", limit: 20));
            Assert.Greater(page["totalCount"].Value<int>(), 0, "a running editor has shaders loaded");
            Assert.IsTrue(page["items"].All(i => i["type"].Value<string>() == "Shader"));
        }

        [Test]
        public void ACaptureComparedWithItselfChangedNothing()
        {
            var page = ParseJson(ProfilerTools.ReadMemorySnapshot(SnapPath, View.Types, comparePath: SnapPath));
            Assert.AreEqual(0, page["totalCount"].Value<int>());
        }

        [Test]
        public void WhatCannotBeAnswered_IsRefusedNotGuessed()
        {
            AssertError(ProfilerTools.ReadMemorySnapshot(SnapPath, View.Objects, comparePath: SnapPath), "InvalidArgument");
            AssertError(ProfilerTools.ReadMemorySnapshot(SnapPath, View.Types, type: "Shader"), "InvalidArgument");
            AssertError(ProfilerTools.ReadMemorySnapshot(SnapPath, View.Objects, type: "NoSuchNativeType"), "NotFound");
            AssertError(ProfilerTools.ReadMemorySnapshot(SnapPath, offset: -1), "InvalidArgument");
            AssertError(ProfilerTools.ReadMemorySnapshot(Path.Combine(Dir, "missing.snap")), "FileNotFound");
        }

        [Test]
        public void AFileThatIsNotASnapshotIsReportedAsSuch()
        {
            var garbage = Path.Combine(Dir, "garbage.snap");
            File.WriteAllText(garbage, "not a snapshot");
            AssertError(ProfilerTools.ReadMemorySnapshot(garbage), "LoadFailed");
        }

        // Capturing

        [Test]
        public void ACaptureInMemoryCaptures_IsListedByTheWindow_WhicheverSlashesItsPathUses()
        {
            // The caller's path usually has forward slashes while the captures folder resolves to backslashes on Windows.
            var root = McpPaths.ProjectRoot;
            var forward = root.Replace('\\', '/');
            Assert.IsTrue(ProfilerTools.ListedByMemoryProfilerWindow(Path.Combine(root, "MemoryCaptures", "a.snap"), root));
            Assert.IsTrue(ProfilerTools.ListedByMemoryProfilerWindow(forward + "/MemoryCaptures/before.snap", root),
                "a forward-slashed path inside MemoryCaptures/ was reported as outside it, so the note sent the user to Import it");
            Assert.IsFalse(ProfilerTools.ListedByMemoryProfilerWindow(forward + "/MemoryCapturesOld/a.snap", root),
                "a sibling whose name starts the same way is not the captures folder");
            Assert.IsFalse(ProfilerTools.ListedByMemoryProfilerWindow(Path.Combine(root, "Temp", "a.snap"), root));
        }

        [UnityTest]
        public IEnumerator TheCaptureToolWritesASnapshotItCanRead()
        {
            var path = Path.Combine(Dir, "by-tool.snap");
            var call = ProfilerTools.TakeMemorySnapshot(path, managedObjects: false);
            while (!call.IsCompleted) yield return null;
            var result = ParseJson(call.Result);
            Assert.AreEqual(path, result["path"].Value<string>());
            Assert.Greater(result["sizeBytes"].Value<long>(), 0);
            Assert.IsFalse(result["managedObjects"].Value<bool>());
            Assert.Greater(ParseJson(ProfilerTools.ReadMemorySnapshot(path))["nativeObjects"]["count"].Value<int>(), 0);
        }
    }
}
