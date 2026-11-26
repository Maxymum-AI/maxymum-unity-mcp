// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections;
using System.Linq;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class TimelineToolsTests : ToolTestBase
    {
        const string FixtureFolder = "TimelineToolsTests";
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

        // PlayableDirector ships with Unity but TimelineAsset needs com.unity.timeline, so each is probed alone.
        static bool DirectorAvailable() =>
            ToolHelpers.FindType("UnityEngine.Playables.PlayableDirector") != null;

        static bool TimelineAssetAvailable() =>
            ToolHelpers.FindType("UnityEngine.Timeline.TimelineAsset") != null;

        string TimelinePath() =>
            _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + ".playable";

        string CreateTimeline()
        {
            var path = TimelinePath();
            AssertSuccess(TimelineTools.Create(path));
            return path;
        }

        AnimationClip CreateClipAsset(float length = 1f)
        {
            var clip = new AnimationClip();
            clip.SetCurve("", typeof(Transform), "localPosition.x", AnimationCurve.Linear(0f, 0f, length, 1f));
            var path = _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + ".anim";
            AssetDatabase.CreateAsset(clip, path);
            AssetDatabase.SaveAssets();
            return clip;
        }

        Component AddDirector(GameObject go, string timelinePath = null)
        {
            var directorType = ToolHelpers.FindType("UnityEngine.Playables.PlayableDirector");
            var director = go.AddComponent(directorType);
            if (timelinePath != null)
            {
                var asset = AssetDatabase.LoadMainAssetAtPath(timelinePath);
                directorType.GetProperty("playableAsset").SetValue(director, asset);
            }
            return director;
        }

        // Read only tools

        [Test]
        public void ListDirectors_WithDirector_ReturnsArray()
        {
            if (!DirectorAvailable()) Assert.Ignore("PlayableDirector not available");
            var json = ParseJson(TimelineTools.ListDirectors());
            Assert.IsNotNull(json["count"]);
            Assert.IsNotNull(json["directors"] as JArray);
        }

        [Test]
        public void GetStructure_WithTimeline_MissingAsset_ReturnsNotFound()
        {
            if (!TimelineAssetAvailable()) Assert.Ignore("Timeline not installed");
            AssertError(TimelineTools.GetStructure("Assets/__no_such__.playable"), "NotFound");
        }

        [Test]
        public void Play_MissingGameObject_ReturnsNotFound()
        {
            if (!DirectorAvailable()) Assert.Ignore("PlayableDirector not available");
            AssertError(TimelineTools.Play("nope_no_director"), "NotFound");
        }

        [Test]
        public void Play_GameObjectWithoutDirector_ReturnsNotFound()
        {
            if (!DirectorAvailable()) Assert.Ignore("PlayableDirector not available");
            var go = Spawn("plain", _root.transform);
            AssertError(TimelineTools.Play(PathOf(go)), "NotFound");
        }

        // timeline_create

        [Test]
        public void Create_PersistsAsset_AndConflictsOnDuplicate()
        {
            if (!TimelineAssetAvailable()) Assert.Ignore("Timeline not installed");
            var path = TimelinePath();
            var json = ParseJson(TimelineTools.Create(path));
            Assert.AreEqual(path, json["assetPath"]?.Value<string>());
            Assert.IsNotNull(AssetDatabase.LoadMainAssetAtPath(path), "asset should exist on disk");

            AssertError(TimelineTools.Create(path), "Conflict");
        }

        [Test]
        public void Create_AppendsPlayableExtension()
        {
            if (!TimelineAssetAvailable()) Assert.Ignore("Timeline not installed");
            var bare = _scratchFolder + "/NoExtension";
            var json = ParseJson(TimelineTools.Create(bare));
            Assert.AreEqual(bare + ".playable", json["assetPath"]?.Value<string>());
            Assert.IsNotNull(AssetDatabase.LoadMainAssetAtPath(bare + ".playable"));
        }

        [Test]
        public void Create_MissingFolder_CreatesIt()
        {
            if (!TimelineAssetAvailable()) Assert.Ignore("Timeline not installed");
            var path = _scratchFolder + "/no_such_folder/deeper/x.playable";
            AssertSuccess(TimelineTools.Create(path));
            Assert.IsNotNull(AssetDatabase.LoadMainAssetAtPath(path), "the timeline was not created in the new folder");
        }

        // timeline_add_track

        [Test]
        public void AddTrack_Animation_ShowsUpInStructure()
        {
            if (!TimelineAssetAvailable()) Assert.Ignore("Timeline not installed");
            var path = CreateTimeline();

            var json = ParseJson(TimelineTools.AddTrack(path, "Animation", "MainAnim"));
            Assert.AreEqual("MainAnim", json["trackName"]?.Value<string>());
            Assert.AreEqual("AnimationTrack", json["trackType"]?.Value<string>());
            Assert.AreEqual(1, json["trackCount"]?.Value<int>());

            var structure = ParseJson(TimelineTools.GetStructure(path));
            Assert.AreEqual(1, structure["trackCount"]?.Value<int>());
            var track = (structure["rootTracks"] as JArray)?.FirstOrDefault();
            Assert.AreEqual("MainAnim", track?["name"]?.Value<string>());
        }

        [Test]
        public void AddTrack_InvalidType_ReturnsInvalidArgument()
        {
            if (!TimelineAssetAvailable()) Assert.Ignore("Timeline not installed");
            var path = CreateTimeline();
            AssertError(TimelineTools.AddTrack(path, "__BogusTrackType__", "X"), "InvalidArgument");
        }

        [Test]
        public void AddTrack_MissingAsset_ReturnsNotFound()
        {
            if (!TimelineAssetAvailable()) Assert.Ignore("Timeline not installed");
            AssertError(TimelineTools.AddTrack("Assets/__no_such__.playable", "Animation", "X"), "NotFound");
        }

        // timeline_add_clip

        [Test]
        public void AddClip_AnimationClip_SetsNameStartAndNaturalDuration()
        {
            if (!TimelineAssetAvailable()) Assert.Ignore("Timeline not installed");
            var path = CreateTimeline();
            AssertSuccess(TimelineTools.AddTrack(path, "Animation", "MainAnim"));
            var clip = CreateClipAsset(length: 1f);

            var json = ParseJson(TimelineTools.AddClip(path, "MainAnim",
                animationClip: clip, clipName: "Walk", startTime: 0.5));
            Assert.AreEqual("Walk", json["displayName"]?.Value<string>());
            Assert.AreEqual(0.5, json["start"]?.Value<double>() ?? -1, 0.0001);
            Assert.AreEqual(1.0, json["duration"]?.Value<double>() ?? -1, 0.05,
                "AnimationClip clips should get the clip's natural length");

            var structure = ParseJson(TimelineTools.GetStructure(path));
            var track = (structure["rootTracks"] as JArray)?.FirstOrDefault();
            Assert.AreEqual(1, track?["clipCount"]?.Value<int>());
        }

        [Test]
        public void AddClip_ActivationTrack_DefaultClipWithDurationOverride()
        {
            if (!TimelineAssetAvailable()) Assert.Ignore("Timeline not installed");
            var path = CreateTimeline();
            AssertSuccess(TimelineTools.AddTrack(path, "Activation", "Active"));

            var json = ParseJson(TimelineTools.AddClip(path, "Active", startTime: 0.25, duration: 2.0));
            Assert.AreEqual(0.25, json["start"]?.Value<double>() ?? -1, 0.0001);
            Assert.AreEqual(2.0, json["duration"]?.Value<double>() ?? -1, 0.0001);
        }

        [Test]
        public void AddClip_UnknownTrack_ReturnsNotFound()
        {
            if (!TimelineAssetAvailable()) Assert.Ignore("Timeline not installed");
            var path = CreateTimeline();
            AssertSuccess(TimelineTools.AddTrack(path, "Activation", "Active"));
            AssertError(TimelineTools.AddClip(path, "__no_such_track__"), "NotFound");
        }

        [Test]
        public void AddClip_AnimationClipOnActivationTrack_ReturnsInvalidArgument()
        {
            if (!TimelineAssetAvailable()) Assert.Ignore("Timeline not installed");
            var path = CreateTimeline();
            AssertSuccess(TimelineTools.AddTrack(path, "Activation", "Active"));
            var clip = CreateClipAsset();
            AssertError(TimelineTools.AddClip(path, "Active", animationClip: clip), "InvalidArgument");
        }

        // timeline_set_binding

        [Test]
        public void SetBinding_AnimationTrack_AutoAddsAnimatorAndBinds()
        {
            if (!DirectorAvailable() || !TimelineAssetAvailable()) Assert.Ignore("Timeline not installed");
            var path = CreateTimeline();
            AssertSuccess(TimelineTools.AddTrack(path, "Animation", "Anim"));

            var host = Spawn("DirectorHost", _root.transform);
            var director = AddDirector(host, path);
            var target = Spawn("BindTarget", _root.transform);

            var json = ParseJson(TimelineTools.SetBinding(PathOf(host), "Anim", target));
            Assert.AreEqual("Animator", json["componentAdded"]?.Value<string>());
            var animator = target.GetComponent<Animator>();
            Assert.IsNotNull(animator, "Animator should have been auto-added to the bound GameObject");

            var directorType = director.GetType();
            var asset = directorType.GetProperty("playableAsset").GetValue(director);
            var track = (asset.GetType().GetMethod("GetRootTracks").Invoke(asset, null) as IEnumerable)
                .Cast<object>().First();
            var binding = directorType.GetMethod("GetGenericBinding").Invoke(director, new[] { track });
            Assert.AreSame(animator, binding, "track should be bound to the auto-added Animator");
        }

        [Test]
        public void SetBinding_UnknownTrack_ReturnsNotFound()
        {
            if (!DirectorAvailable() || !TimelineAssetAvailable()) Assert.Ignore("Timeline not installed");
            var path = CreateTimeline();
            var host = Spawn("DirectorHost", _root.transform);
            AddDirector(host, path);
            var target = Spawn("BindTarget", _root.transform);
            AssertError(TimelineTools.SetBinding(PathOf(host), "__no_such_track__", target), "NotFound");
        }

        [Test]
        public void SetBinding_NoTimelineAssigned_ReturnsConflict()
        {
            if (!DirectorAvailable()) Assert.Ignore("PlayableDirector not available");
            var host = Spawn("DirectorHost", _root.transform);
            AddDirector(host);
            var target = Spawn("BindTarget", _root.transform);
            AssertError(TimelineTools.SetBinding(PathOf(host), "Anim", target), "Conflict");
        }

        // timeline_scrub, pause and stop

        [Test]
        public void Scrub_SetsDirectorTime_AndClampsToDuration()
        {
            if (!DirectorAvailable() || !TimelineAssetAvailable()) Assert.Ignore("Timeline not installed");
            var path = CreateTimeline();
            AssertSuccess(TimelineTools.AddTrack(path, "Activation", "Active"));
            AssertSuccess(TimelineTools.AddClip(path, "Active", duration: 2.0));

            var host = Spawn("DirectorHost", _root.transform);
            var director = AddDirector(host, path);

            var json = ParseJson(TimelineTools.Scrub(PathOf(host), 1.0));
            Assert.AreEqual(1.0, json["time"]?.Value<double>() ?? -1, 0.0001);
            var directorTime = director.GetType().GetProperty("time").GetValue(director) as double?;
            Assert.AreEqual(1.0, directorTime ?? -1, 0.0001, "director.time should be scrubbed");

            // A time past the end clamps to the duration.
            var clamped = ParseJson(TimelineTools.Scrub(PathOf(host), 99.0));
            var duration = clamped["duration"]?.Value<double>() ?? -1;
            Assert.AreEqual(duration, clamped["time"]?.Value<double>() ?? -2, 0.0001);
        }

        [Test]
        public void Scrub_NoTimelineAssigned_ReturnsConflict()
        {
            if (!DirectorAvailable()) Assert.Ignore("PlayableDirector not available");
            var host = Spawn("DirectorHost", _root.transform);
            AddDirector(host);
            AssertError(TimelineTools.Scrub(PathOf(host), 1.0), "Conflict");
        }

        [Test]
        public void PauseAndStop_ReportState()
        {
            if (!DirectorAvailable() || !TimelineAssetAvailable()) Assert.Ignore("Timeline not installed");
            var path = CreateTimeline();
            var host = Spawn("DirectorHost", _root.transform);
            AddDirector(host, path);

            var paused = ParseJson(TimelineTools.Pause(PathOf(host)));
            Assert.IsNotNull(paused["state"]?.Value<string>());
            Assert.IsNotNull(paused["time"]);

            var stopped = ParseJson(TimelineTools.Stop(PathOf(host)));
            Assert.IsNotNull(stopped["state"]?.Value<string>());
            Assert.AreEqual(0.0, stopped["time"]?.Value<double>() ?? -1, 0.0001,
                "Stop should reset director time to 0");
        }
    }
}
