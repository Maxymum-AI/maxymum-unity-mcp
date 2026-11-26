// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// A post-processing override is read back and removed, and a timeline clip is moved and
    /// removed, as is a track.
    /// </summary>
    [TestFixture]
    public class VolumeOverrideAndTimelineEditTests : ToolTestBase
    {
        const string Fixture = "VolumeTimelineEdit";
        string _folder;

        [SetUp]
        public void MakeFolder() => _folder = EnsureScratchFolder(Fixture);

        [TearDown]
        public void RemoveFolder() => DeleteScratchFolder(Fixture);

        static Task<McpToolResult> Call(System.Type type, string method, JObject args)
        {
            var info = type.GetMethod(method, BindingFlags.Public | BindingFlags.Static);
            Assert.IsNotNull(info, $"there is no {type.Name}.{method}");
            return InvokeAsync(info, args);
        }

        // Volume

        [Test]
        public async Task AnOverridesValuesAreReadBack_AndItCanBeRemoved()
        {
            if (ToolHelpers.FindType("UnityEngine.Rendering.VolumeProfile") == null) Assert.Ignore("this project has no render-pipeline core (VolumeProfile)");
            var profile = _folder + "/Probe.asset";
            AssertSuccess(VolumeTools.CreateProfile(profile));
            AssertSuccess(VolumeTools.AddOverride(profile, "Bloom"));
            AssertSuccess(VolumeTools.SetOverrideProperty(profile, "Bloom", "intensity", new JValue(2.5)));

            var listed = ParseJson(VolumeTools.ListOverrides(profile));
            var intensity = listed["overrides"]?[0]?["parameters"]?.FirstOrDefault(p => p["name"]?.Value<string>() == "intensity");
            Assert.IsNotNull(intensity, listed.ToString());
            Assert.AreEqual(2.5, intensity["value"]?.Value<double>() ?? -1, 1e-5, "the value is not read back: " + intensity);

            AssertSuccess(await Call(typeof(VolumeTools), "RemoveOverride", new JObject { ["profilePath"] = profile, ["overrideType"] = "Bloom" }));
            Assert.AreEqual(0, ParseJson(VolumeTools.ListOverrides(profile))["count"]?.Value<int>());
            Assert.IsFalse(AssetDatabase.LoadAllAssetsAtPath(profile).Any(o => o != null && o.GetType().Name == "Bloom"),
                "the override was dropped from the list but left inside the asset");
        }

        // Timeline

        [Test]
        public async Task AClipIsMovedAndRemoved_AndATrackRemoved()
        {
            if (ToolHelpers.FindType("UnityEngine.Timeline.TimelineAsset") == null) Assert.Ignore("Timeline not installed");
            var path = _folder + "/Probe.playable";
            AssertSuccess(TimelineTools.Create(path));
            AssertSuccess(TimelineTools.AddTrack(path, "Activation", "Act"));
            AssertSuccess(TimelineTools.AddClip(path, "Act"));
            AssertSuccess(TimelineTools.AddClip(path, "Act", startTime: 10));

            AssertSuccess(await Call(typeof(TimelineTools), "SetClip", new JObject
            {
                ["path"] = path, ["trackName"] = "Act", ["clipIndex"] = 1, ["start"] = 5, ["duration"] = 2,
            }));
            var clips = ParseJson(TimelineTools.GetStructure(path))["rootTracks"][0]["clips"];
            Assert.AreEqual(5, clips[1]["start"].Value<double>(), 1e-6, clips.ToString());
            Assert.AreEqual(2, clips[1]["duration"].Value<double>(), 1e-6, clips.ToString());

            AssertSuccess(await Call(typeof(TimelineTools), "RemoveClip", new JObject { ["path"] = path, ["trackName"] = "Act", ["clipIndex"] = 0 }));
            clips = ParseJson(TimelineTools.GetStructure(path))["rootTracks"][0]["clips"];
            Assert.AreEqual(1, clips.Count(), clips.ToString());
            Assert.AreEqual(5, clips[0]["start"].Value<double>(), 1e-6, "the wrong clip was removed");

            AssertSuccess(await Call(typeof(TimelineTools), "RemoveTrack", new JObject { ["path"] = path, ["trackName"] = "Act" }));
            Assert.AreEqual(0, (ParseJson(TimelineTools.GetStructure(path))["rootTracks"] as JArray)?.Count);
        }
    }
}
