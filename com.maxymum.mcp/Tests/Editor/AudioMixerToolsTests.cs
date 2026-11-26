// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine.Audio;

namespace Maxymum.Mcp.Editor.Tests
{
    // Unity has no public way to create an AudioMixer, so Create, AddGroup and ExposeParameter
    // may answer Unsupported but must never fail another way. When Create works, its mixer
    // feeds the AddGroup and ExposeParameter happy paths.
    [TestFixture]
    public class AudioMixerToolsTests : ToolTestBase
    {
        [Test]
        public void List_ReturnsCountField()
        {
            var json = ParseJson(AudioMixerTools.List());
            Assert.IsNotNull(json["count"]);
            Assert.IsNotNull(json["mixers"] as JArray);
        }

        [Test]
        public async Task GetInfo_MissingMixer_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(AudioMixerTools).GetMethod(nameof(AudioMixerTools.GetInfo)),
                new { mixerPath = "Assets/no_such.mixer" });
            AssertError(result, "NotFound");
        }

        [Test]
        public async Task SetFloat_MissingMixer_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(AudioMixerTools).GetMethod(nameof(AudioMixerTools.SetFloat)),
                new { mixerPath = "Assets/no_such.mixer", parameterName = "Volume", value = -10f });
            AssertError(result, "NotFound");
        }

        [Test]
        public async Task GetFloat_MissingMixer_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(AudioMixerTools).GetMethod(nameof(AudioMixerTools.GetFloat)),
                new { mixerPath = "Assets/no_such.mixer", parameterName = "Volume" });
            AssertError(result, "NotFound");
        }

        [Test]
        public async Task TransitionSnapshot_MissingMixer_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(AudioMixerTools).GetMethod(nameof(AudioMixerTools.TransitionSnapshot)),
                new { mixerPath = "Assets/no_such.mixer", snapshotName = "Snap" });
            AssertError(result, "NotFound");
        }

        // Authoring

        const string FixtureFolder = "AudioMixerToolsTests";

        // Assert the result is a success or Unsupported, and return whether it succeeded.
        static bool AssertSuccessOrUnsupported(object result)
        {
            var r = Normalize(result);
            if (!r.IsError) return true;
            var body = JObject.Parse(r.Content[0].Text);
            Assert.AreEqual("Unsupported", body["kind"]?.Value<string>(),
                "authoring tool must degrade to Unsupported, not fail. body: " + r.Content[0].Text);
            return false;
        }

        [Test]
        public void Create_InvalidArgs()
        {
            AssertError(AudioMixerTools.Create(""), "InvalidArgument");
        }

        [Test]
        public void Authoring_CreateAddGroupExpose_SucceedsOrUnsupported()
        {
            var scratch = EnsureScratchFolder(FixtureFolder);
            var mixerPath = scratch + "/AuthoringMixer.mixer";
            if (AssetDatabase.LoadAssetAtPath<AudioMixer>(mixerPath) != null)
                AssetDatabase.DeleteAsset(mixerPath);

            try
            {
                var createResult = AudioMixerTools.Create(mixerPath);
                var created = AssertSuccessOrUnsupported(createResult);
                if (!created)
                {
                    Assert.Pass("AudioMixerController.CreateMixerControllerAtPath unavailable; degraded to Unsupported.");
                    return;
                }

                var mixer = AssetDatabase.LoadAssetAtPath<AudioMixer>(mixerPath);
                Assert.IsNotNull(mixer, "Create reported success but no .mixer asset was produced");

                // Without the group, ExposeParameter answers NotFound, which is not the case under test.
                var addedGroup = AssertSuccessOrUnsupported(AudioMixerTools.AddGroup(mixer, "SFX"));
                var groupPresent = mixer.FindMatchingGroups("SFX").Any(g => g != null && g.name == "SFX");
                if (addedGroup && groupPresent)
                {
                    AssertSuccessOrUnsupported(
                        AudioMixerTools.ExposeParameter(mixer, "SFX", "Volume", "SFXVolume"));
                }
            }
            finally
            {
                if (AssetDatabase.LoadAssetAtPath<AudioMixer>(mixerPath) != null)
                    AssetDatabase.DeleteAsset(mixerPath);
                DeleteScratchFolder(FixtureFolder);
            }
        }

        // A wrong name can only be reported when Unity's rename fails, so this test passes
        // wherever the rename succeeds.

        [Test]
        public void TheReportedExposedNameAddressesTheParameter()
        {
            var scratch = EnsureScratchFolder(FixtureFolder);
            var mixerPath = scratch + "/ExposedNameMixer.mixer";
            try
            {
                if (!AssertSuccessOrUnsupported(AudioMixerTools.Create(mixerPath)))
                    Assert.Ignore("AudioMixerController authoring is unavailable on this Unity version");
                var mixer = AssetDatabase.LoadAssetAtPath<AudioMixer>(mixerPath);
                if (!AssertSuccessOrUnsupported(AudioMixerTools.AddGroup(mixer, "SFX"))
                    || !mixer.FindMatchingGroups("SFX").Any(g => g != null && g.name == "SFX"))
                    Assert.Ignore("group authoring is unavailable on this Unity version");

                var result = ParseJson(AudioMixerTools.ExposeParameter(mixer, "SFX", "Volume", "ExposedVolume"));
                var reported = (string)result["exposedName"];

                Assert.IsTrue(mixer.GetFloat(reported, out _), $"the mixer has no exposed parameter named '{reported}': {result}");
            }
            finally
            {
                if (AssetDatabase.LoadAssetAtPath<AudioMixer>(mixerPath) != null) AssetDatabase.DeleteAsset(mixerPath);
                DeleteScratchFolder(FixtureFolder);
            }
        }

        [Test]
        public void ClearFloat_GivesTheParameterBackToTheSnapshot()
        {
            var clear = typeof(AudioMixerTools).GetMethod("ClearFloat");
            Assert.IsNotNull(clear, "there is no audiomixer_clear_float");

            var scratch = EnsureScratchFolder(FixtureFolder);
            var mixerPath = scratch + "/ClearMixer.mixer";
            try
            {
                if (!AssertSuccessOrUnsupported(AudioMixerTools.Create(mixerPath)))
                    Assert.Ignore("AudioMixerController authoring is unavailable on this Unity version");
                var mixer = AssetDatabase.LoadAssetAtPath<AudioMixer>(mixerPath);
                var exposed = AudioMixerTools.ExposeParameter(mixer, "Master", "Volume", "ClearVolume");
                if (!AssertSuccessOrUnsupported(exposed))
                    Assert.Ignore("exposing a parameter is unavailable on this Unity version");
                var name = (string)ParseJson(exposed)["exposedName"];

                // In edit mode AudioMixer.SetFloat changes nothing and returns false, so setting is play mode only.
                var set = Normalize(AudioMixerTools.SetFloat(mixer, name, -20f));
                Assert.IsTrue(set.IsError);
                StringAssert.Contains("\"WrongMode\"", set.Content[0].Text, "an exposed parameter was reported as not found");

                AssertSuccess(clear.Invoke(null, new object[] { mixer, name }));
                AssertError(clear.Invoke(null, new object[] { mixer, "NoSuchParameter" }), "NotFound");
            }
            finally
            {
                if (AssetDatabase.LoadAssetAtPath<AudioMixer>(mixerPath) != null) AssetDatabase.DeleteAsset(mixerPath);
                DeleteScratchFolder(FixtureFolder);
            }
        }

        [Test]
        public void GroupsReportTheirParent()
        {
            var scratch = EnsureScratchFolder(FixtureFolder);
            var mixerPath = scratch + "/GroupParentMixer.mixer";
            try
            {
                if (!AssertSuccessOrUnsupported(AudioMixerTools.Create(mixerPath)))
                    Assert.Ignore("AudioMixerController authoring is unavailable on this Unity version");
                var mixer = AssetDatabase.LoadAssetAtPath<AudioMixer>(mixerPath);
                if (!AssertSuccessOrUnsupported(AudioMixerTools.AddGroup(mixer, "SFX")))
                    Assert.Ignore("group authoring is unavailable on this Unity version");

                var info = ParseJson(AudioMixerTools.GetInfo(mixer));
                var sfx = info["groups"].FirstOrDefault(g => (string)g["name"] == "SFX");
                Assert.IsNotNull(sfx, "no SFX group: " + info);
                Assert.AreEqual("Master", (string)sfx["parent"], "the group hierarchy is not reported: " + sfx);
            }
            finally
            {
                if (AssetDatabase.LoadAssetAtPath<AudioMixer>(mixerPath) != null) AssetDatabase.DeleteAsset(mixerPath);
                DeleteScratchFolder(FixtureFolder);
            }
        }
    }
}
