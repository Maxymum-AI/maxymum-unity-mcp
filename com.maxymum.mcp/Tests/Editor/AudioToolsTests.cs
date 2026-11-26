// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class AudioToolsTests : ToolTestBase
    {
        const string FixtureFolder = "AudioToolsTests";
        string _scratchFolder;
        string _wavPath;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            _scratchFolder = EnsureScratchFolder(FixtureFolder);
            _wavPath = _scratchFolder + "/test.wav";
            System.IO.File.WriteAllBytes(_wavPath, BuildWav());
            UnityEditor.AssetDatabase.ImportAsset(_wavPath, UnityEditor.ImportAssetOptions.ForceSynchronousImport);
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            DeleteScratchFolder(FixtureFolder);
        }

        // Build a 16 bit mono PCM WAV that AudioImporter accepts.
        static byte[] BuildWav(int sampleCount = 1000, int sampleRate = 44100)
        {
            const short channels = 1;
            const short bitsPerSample = 16;
            var blockAlign = (short)(channels * bitsPerSample / 8);
            var dataSize = sampleCount * blockAlign;

            using var stream = new System.IO.MemoryStream();
            using var writer = new System.IO.BinaryWriter(stream);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + dataSize);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));
            writer.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
            writer.Write(16);
            writer.Write((short)1); // PCM
            writer.Write(channels);
            writer.Write(sampleRate);
            writer.Write(sampleRate * blockAlign);
            writer.Write(blockAlign);
            writer.Write(bitsPerSample);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));
            writer.Write(dataSize);
            for (var i = 0; i < sampleCount; i++)
                writer.Write((short)(Mathf.Sin(i * 0.05f) * short.MaxValue * 0.5f));
            writer.Flush();
            return stream.ToArray();
        }

        [Test]
        public void ListClips_ReturnsPaginatedEnvelope()
        {
            // The project may hold few clips, so this checks only the envelope shape and page sizes.
            var info = ParseJson(AudioTools.ListClips("Assets"));
            Assert.IsNotNull(info["totalCount"]);
            Assert.IsNotNull(info["offset"]);
            Assert.IsNotNull(info["returned"]);
            Assert.IsNotNull(info["truncated"]);
            Assert.IsNotNull(info["items"]);

            var returned = info["returned"].Value<int>();
            var totalCount = info["totalCount"].Value<int>();
            Assert.LessOrEqual(returned, 200, "returned must not exceed the page limit");
            Assert.GreaterOrEqual(totalCount, returned, "totalCount must be at least the returned page size");
            // The fixture WAV imports under Assets/, so at least one clip must be discoverable.
            Assert.GreaterOrEqual(totalCount, 1, "fixture clip should be counted");
            Assert.AreEqual(returned, ((JArray)info["items"]).Count, "returned must match items length");
        }

        [Test]
        public void ListClips_LimitOne_ReturnsAtMostOneButFullTotal()
        {
            // totalCount counts every clip even on a one item page, so the agent knows more exist.
            var info = ParseJson(AudioTools.ListClips("Assets", offset: 0, limit: 1));
            Assert.LessOrEqual(info["returned"].Value<int>(), 1);
            Assert.GreaterOrEqual(info["totalCount"].Value<int>(), info["returned"].Value<int>());
        }

        // Import settings

        [Test]
        public void GetImportSettings_MissingAsset_ReturnsNotFound()
        {
            AssertError(AudioTools.GetImportSettings("Assets/no_such_clip_xyz.wav"), "NotFound");
        }

        [Test]
        public void GetImportSettings_HappyPath_ReturnsExpectedShape()
        {
            var json = ParseJson(AudioTools.GetImportSettings(_wavPath));
            Assert.AreEqual(_wavPath, json["assetPath"]?.Value<string>());
            Assert.IsNotNull(json["forceToMono"]);
            Assert.IsNotNull(json["loadInBackground"]);
            Assert.IsNotNull(json["defaultSampleSettings"]);
            Assert.IsNotNull(json["defaultSampleSettings"]["loadType"]);
            Assert.IsNotNull(json["platformOverrides"]);
        }

        [Test]
        public void SetImportSettings_InvalidLoadType_ReturnsInvalidArgument()
        {
            AssertError(AudioTools.SetImportSettings(_wavPath, loadType: "Eventually"), "InvalidArgument");
        }

        [Test]
        public void SetImportSettings_InvalidCompressionFormat_ReturnsInvalidArgument()
        {
            AssertError(AudioTools.SetImportSettings(_wavPath, compressionFormat: "FLAC9000"), "InvalidArgument");
        }

        [Test]
        public void SetImportSettings_InvalidPlatform_ReturnsInvalidArgument()
        {
            AssertError(AudioTools.SetImportSettings(_wavPath, platform: "GameBoy", loadType: "Streaming"),
                "InvalidArgument");
        }

        [Test]
        public void SetImportSettings_DefaultSettings_RoundTrip()
        {
            AssertSuccess(AudioTools.SetImportSettings(_wavPath,
                forceToMono: true, loadType: "Streaming", quality: 0.5f));

            var importer = (UnityEditor.AudioImporter)UnityEditor.AssetImporter.GetAtPath(_wavPath);
            Assert.IsTrue(importer.forceToMono);
            Assert.AreEqual(AudioClipLoadType.Streaming, importer.defaultSampleSettings.loadType);
            Assert.AreEqual(0.5f, importer.defaultSampleSettings.quality, 0.01f);
        }

        [Test]
        public void SetImportSettings_PlatformOverride_CreateAndClear()
        {
            AssertSuccess(AudioTools.SetImportSettings(_wavPath,
                platform: "Android", loadType: "CompressedInMemory"));

            var importer = (UnityEditor.AudioImporter)UnityEditor.AssetImporter.GetAtPath(_wavPath);
            Assert.IsTrue(importer.ContainsSampleSettingsOverride("Android"));
            Assert.AreEqual(AudioClipLoadType.CompressedInMemory,
                importer.GetOverrideSampleSettings("Android").loadType);

            var json = ParseJson(AudioTools.GetImportSettings(_wavPath));
            StringAssert.Contains("Android", json["platformOverrides"].ToString());

            AssertSuccess(AudioTools.SetImportSettings(_wavPath, platform: "Android", overridden: false));
            importer = (UnityEditor.AudioImporter)UnityEditor.AssetImporter.GetAtPath(_wavPath);
            Assert.IsFalse(importer.ContainsSampleSettingsOverride("Android"));
        }

        [Test]
        public async Task GetClipInfo_MissingClip_ReturnsNotFound()
        {
            // Path resolution happens in the dispatcher, so go through the handler.
            var result = await InvokeAsync(
                typeof(AudioTools).GetMethod(nameof(AudioTools.GetClipInfo)),
                new { clipPath = "Assets/no_such_clip_xyz.wav" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void AddSource_NoClip_AddsAudioSource()
        {
            var go = Spawn("audio", _root.transform);
            AssertSuccess(AudioTools.AddSource(go, clip: null, playOnAwake: false, loop: true, volume: 0.5f));

            var src = go.GetComponent<AudioSource>();
            Assert.IsNotNull(src);
            Assert.IsFalse(src.playOnAwake);
            Assert.IsTrue(src.loop);
            Assert.AreEqual(0.5f, src.volume, 0.0001f);
        }

        [Test]
        public async Task AddSource_MissingGameObject_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(AudioTools).GetMethod(nameof(AudioTools.AddSource)),
                new { gameObjectPath = "nope" });
            AssertError(result, "NotFound");
        }

        [Test]
        public async Task AddSource_BadClipPath_ReturnsNotFound()
        {
            var go = Spawn("audio", _root.transform);
            var result = await InvokeAsync(
                typeof(AudioTools).GetMethod(nameof(AudioTools.AddSource)),
                new { gameObjectPath = PathOf(go), clipPath = "Assets/no_such_clip.wav" });
            AssertError(result, "NotFound");
        }

        [Test]
        public async Task GetSourceInfo_NoSource_ReturnsNotFound()
        {
            var go = Spawn("audio", _root.transform);
            var result = await InvokeAsync(
                typeof(AudioTools).GetMethod(nameof(AudioTools.GetSourceInfo)),
                new { gameObjectPath = PathOf(go) });
            AssertError(result, "NotFound");
        }

        [Test]
        public void GetSourceInfo_WithSource_ReturnsExpectedKeys()
        {
            var go = Spawn("audio", _root.transform);
            var source = go.AddComponent<AudioSource>();

            var info = ParseJson(AudioTools.GetSourceInfo(source));
            Assert.IsNotNull(info["volume"]);
            Assert.IsNotNull(info["loop"]);
            Assert.IsNotNull(info["isPlaying"]);
        }

        [Test]
        public async Task SetSourceClip_BadClipPath_ReturnsNotFound()
        {
            var go = Spawn("audio", _root.transform);
            go.AddComponent<AudioSource>();
            var result = await InvokeAsync(
                typeof(AudioTools).GetMethod(nameof(AudioTools.SetSourceClip)),
                new { gameObjectPath = PathOf(go), clipPath = "Assets/no_such_clip.wav" });
            AssertError(result, "NotFound");
        }

        [Test]
        public async Task SetSourceClip_NoAudioSource_ReturnsNotFound()
        {
            var go = Spawn("audio", _root.transform);
            var result = await InvokeAsync(
                typeof(AudioTools).GetMethod(nameof(AudioTools.SetSourceClip)),
                new { gameObjectPath = PathOf(go), clipPath = "Assets/whatever.wav" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void GetSettings_ReturnsExpectedKeys()
        {
            var info = ParseJson(AudioTools.GetSettings());
            Assert.IsNotNull(info["speakerMode"]);
            Assert.IsNotNull(info["sampleRate"]);
        }

        // Dispatcher tests
        // The tests above pass typed Unity objects and skip the resolver, so these cover
        // resolving path strings.

        [Test]
        public async Task AddSource_ViaDispatcher_WithGameObjectPath_AddsAudioSource()
        {
            var go = Spawn("audio", _root.transform);
            var result = await InvokeAsync(
                typeof(AudioTools).GetMethod(nameof(AudioTools.AddSource)),
                new { gameObjectPath = PathOf(go), playOnAwake = false, loop = true, volume = 0.5f });

            AssertSuccess(result);
            var src = go.GetComponent<AudioSource>();
            Assert.IsNotNull(src);
            Assert.IsFalse(src.playOnAwake);
            Assert.IsTrue(src.loop);
            Assert.AreEqual(0.5f, src.volume, 0.0001f);
        }

        [Test]
        public async Task GetSourceInfo_ViaDispatcher_WithSourcePath_ReturnsExpectedKeys()
        {
            var go = Spawn("audio", _root.transform);
            go.AddComponent<AudioSource>();

            var result = await InvokeAsync(
                typeof(AudioTools).GetMethod(nameof(AudioTools.GetSourceInfo)),
                new { gameObjectPath = PathOf(go) });

            var info = ParseJson(result);
            Assert.IsNotNull(info["volume"]);
            Assert.IsNotNull(info["loop"]);
            Assert.IsNotNull(info["isPlaying"]);
        }

        [Test]
        public async Task AddSource_ViaDispatcher_ClipPathLiteralNull_TreatedAsOmitted()
        {
            // Clients sometimes send the string "null" for no value, and it counts as omitted.
            var go = Spawn("audio", _root.transform);
            var result = await InvokeAsync(
                typeof(AudioTools).GetMethod(nameof(AudioTools.AddSource)),
                new { gameObjectPath = PathOf(go), clipPath = "null" });

            AssertSuccess(result);
            var src = go.GetComponent<AudioSource>();
            Assert.IsNotNull(src);
            Assert.IsNull(src.clip);
        }

        [Test]
        public async Task AddSource_ViaDispatcher_PathAsArray_ReturnsInvalidArgument()
        {
            // A path wrapped in a JSON array gets a clear error, not a Newtonsoft cast exception.
            var go = Spawn("audio", _root.transform);
            var args = new JObject { ["gameObjectPath"] = new JArray(PathOf(go)) };

            var result = await InvokeAsync(
                typeof(AudioTools).GetMethod(nameof(AudioTools.AddSource)),
                args);

            AssertError(result, "InvalidArgument");
        }

        // Routing and playback

        [Test]
        public void SetSourceConfig_RoundTrip()
        {
            var go = Spawn("audio", _root.transform);
            var source = go.AddComponent<AudioSource>();

            var json = ParseJson(AudioTools.SetSourceConfig(source,
                pitch: 1.5f, spatialBlend: 0.75f, priority: 32, rolloffMode: "Linear",
                minDistance: 2f, maxDistance: 40f, mute: true, stereoPan: -0.5f));

            Assert.AreEqual(1.5f, json["pitch"].Value<float>(), 0.0001f);
            Assert.AreEqual(0.75f, json["spatialBlend"].Value<float>(), 0.0001f);
            Assert.AreEqual(32, json["priority"].Value<int>());
            // Enum serializes as a name string (StringEnumConverter).
            Assert.AreEqual("Linear", json["rolloffMode"].Value<string>());

            Assert.AreEqual(1.5f, source.pitch, 0.0001f);
            Assert.AreEqual(0.75f, source.spatialBlend, 0.0001f);
            Assert.AreEqual(32, source.priority);
            Assert.AreEqual(AudioRolloffMode.Linear, source.rolloffMode);
            Assert.AreEqual(2f, source.minDistance, 0.0001f);
            Assert.AreEqual(40f, source.maxDistance, 0.0001f);
            Assert.IsTrue(source.mute);
            Assert.AreEqual(-0.5f, source.panStereo, 0.0001f);
        }

        [Test]
        public void SetSourceConfig_OmittedFields_Unchanged()
        {
            var go = Spawn("audio", _root.transform);
            var source = go.AddComponent<AudioSource>();
            source.pitch = 0.8f;

            AssertSuccess(AudioTools.SetSourceConfig(source, priority: 100));
            Assert.AreEqual(0.8f, source.pitch, 0.0001f);
            Assert.AreEqual(100, source.priority);
        }

        [Test]
        public void SetSourceConfig_InvalidRolloff_ReturnsInvalidArgument()
        {
            var go = Spawn("audio", _root.transform);
            var source = go.AddComponent<AudioSource>();
            AssertError(AudioTools.SetSourceConfig(source, rolloffMode: "Bouncy"), "InvalidArgument");
        }

        [Test]
        public async Task SetSourceMixerGroup_MissingMixer_ReturnsNotFound()
        {
            // Tests cannot create a .mixer, so only the NotFound for a bad mixer path is covered.
            var go = Spawn("audio", _root.transform);
            go.AddComponent<AudioSource>();
            var result = await InvokeAsync(
                typeof(AudioTools).GetMethod(nameof(AudioTools.SetSourceMixerGroup)),
                new { gameObjectPath = PathOf(go), mixerPath = "Assets/no_such.mixer", groupName = "Music" });
            AssertError(result, "NotFound");
        }

        // Verification

        [Test]
        public void AnalyzeClip_DecompressOnLoad_ReturnsSaneStats()
        {
            // Set the load type so the test does not depend on import defaults or test order.
            AssertSuccess(AudioTools.SetImportSettings(_wavPath, loadType: "DecompressOnLoad"));
            var clip = UnityEditor.AssetDatabase.LoadAssetAtPath<AudioClip>(_wavPath);
            Assert.IsNotNull(clip, "fixture clip failed to load");

            var json = ParseJson(AudioTools.AnalyzeClip(clip));

            Assert.AreEqual(1, json["channels"].Value<int>());
            Assert.AreEqual(clip.frequency, json["frequency"].Value<int>());
            Assert.Greater(json["samples"].Value<int>(), 0);

            // A sine at half amplitude peaks near minus 6 dBFS. The slack covers quantization.
            var peakDb = json["peakDb"].Value<float>();
            Assert.Less(peakDb, 0f, "peak should be below full scale");
            Assert.Greater(peakDb, -20f, "peak should be well above the noise floor for a 0.5 sine");

            var rmsDb = json["rmsDb"].Value<float>();
            Assert.Less(rmsDb, peakDb, "RMS should sit below peak");

            Assert.AreEqual(0, json["clippedSamples"].Value<int>());

            Assert.Less(Mathf.Abs(json["dcOffset"].Value<float>()), 0.05f);
        }

        [Test]
        public void AnalyzeClip_StreamingClip_ReturnsConflict()
        {
            // The editor cannot read a streaming clip's samples. A separate WAV keeps the fixture's load type.
            var streamingPath = _scratchFolder + "/streaming.wav";
            System.IO.File.WriteAllBytes(streamingPath, BuildWav());
            UnityEditor.AssetDatabase.ImportAsset(streamingPath, UnityEditor.ImportAssetOptions.ForceSynchronousImport);
            AssertSuccess(AudioTools.SetImportSettings(streamingPath, loadType: "Streaming"));

            var clip = UnityEditor.AssetDatabase.LoadAssetAtPath<AudioClip>(streamingPath);
            Assert.IsNotNull(clip);
            AssertError(AudioTools.AnalyzeClip(clip), "Conflict");

            UnityEditor.AssetDatabase.DeleteAsset(streamingPath);
        }

        [Test]
        public void RenderWaveform_ReturnsImageContent()
        {
            AssertSuccess(AudioTools.SetImportSettings(_wavPath, loadType: "DecompressOnLoad"));
            var clip = UnityEditor.AssetDatabase.LoadAssetAtPath<AudioClip>(_wavPath);
            Assert.IsNotNull(clip);

            var result = Normalize(AudioTools.RenderWaveform(clip, width: 128, height: 64));
            AssertSuccess(result);
            Assert.IsTrue(result.Content.Any(c => c.Type == "image"),
                "expected an image content block in the waveform result");
            Assert.IsTrue(result.Content.Any(c => c.Type == "text"),
                "expected a text summary block in the waveform result");
        }

        [Test]
        public void PreviewClip_SucceedsOrUnsupported()
        {
            var clip = UnityEditor.AssetDatabase.LoadAssetAtPath<AudioClip>(_wavPath);
            Assert.IsNotNull(clip);

            // Some Unity versions lack the internal AudioUtil preview API, so Unsupported is accepted.
            var r = Normalize(AudioTools.PreviewClip(clip));
            if (r.IsError)
            {
                var body = JObject.Parse(r.Content[0].Text);
                Assert.AreEqual("Unsupported", body["kind"]?.Value<string>(),
                    "preview should only fail with Unsupported. body: " + r.Content[0].Text);
            }
        }

        // The clip spans several chunks and its loudest sample sits in the last one.

        [Test]
        public void AnalysisOfAClipLongerThanOneChunkIsExact()
        {
            const int frequency = 48000, channels = 2, frames = 3 * 65536 + 1000;
            var clip = AudioClip.Create("chunked", frames, channels, frequency, false);
            try
            {
                if (clip.loadType != AudioClipLoadType.DecompressOnLoad) Assert.Ignore("a created clip is not DecompressOnLoad here");
                var data = new float[frames * channels];
                for (var f = 1000; f < frames - 200; f++)
                    for (var c = 0; c < channels; c++)
                        data[f * channels + c] = 0.25f * Mathf.Sin(f * 0.05f);
                data[(frames - 500) * channels + 1] = 0.9f;
                Assert.IsTrue(clip.SetData(data, 0));

                var json = ParseJson(AudioTools.AnalyzeClip(clip));

                Assert.AreEqual(frames * channels, json["samples"].Value<int>());
                Assert.AreEqual(20f * Mathf.Log10(0.9f), json["peakDb"].Value<float>(), 1e-3);
                Assert.AreEqual(1000f / frequency, json["leadingSilenceSec"].Value<float>(), 1e-6);
                Assert.AreEqual(200f / frequency, json["trailingSilenceSec"].Value<float>(), 1e-6);

                var waveform = Normalize(AudioTools.RenderWaveform(clip, width: 64, height: 32));
                AssertSuccess(waveform);
            }
            finally
            {
                Object.DestroyImmediate(clip);
            }
        }
    }
}
