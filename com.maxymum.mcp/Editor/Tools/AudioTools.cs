// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Linq;
using System.Reflection;
using Maxymum.Mcp.Editor.Unity.Discovery;
using UnityEditor;
using UnityEngine;
using UnityEngine.Audio;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    [McpToolGroup("Audio")]
    [NoAutoStaticsCleanup]
    internal static partial class AudioTools
    {
        [McpTool("List all AudioClip assets in the project. Paginate large projects with offset/limit; totalCount/truncated reveal whether more clips exist.")]
        public static object ListClips(
            [McpDescription("Folder to search. Default 'Assets'.")] string folder = "Assets",
            [McpDescription("Matching clips to skip (pagination)")] int offset = 0,
            [McpDescription("Max clips to return")] int limit = 200)
        {
            var folderError = ToolError.ValidateSearchFolder(ref folder);
            if (folderError != null) return folderError;

            // Drop clips that fail to load before paging, so totalCount is right.
            var allClips = AssetDatabase.FindAssets("t:AudioClip", new[] { folder })
                .Select(guid =>
                {
                    var path = AssetDatabase.GUIDToAssetPath(guid);
                    var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(path);
                    return clip == null ? null : new
                    {
                        path,
                        clip.name,
                        clip.length,
                        clip.channels,
                        clip.frequency,
                        clip.samples
                    };
                })
                .Where(x => x != null)
                .ToList();

            var items = allClips.Skip(offset).Take(limit).ToList();
            return new
            {
                totalCount = allClips.Count,
                offset,
                returned = items.Count,
                truncated = offset + items.Count < allClips.Count,
                items
            };
        }

        [McpTool("Get detailed information about an AudioClip.")]
        public static object GetClipInfo(AudioClip clip)
        {
            return new
            {
                clip.name,
                clip.length,
                clip.channels,
                clip.frequency,
                clip.samples,
                clip.loadType,
                clip.ambisonic,
                clip.loadInBackground,
                clip.preloadAudioData
            };
        }

        [McpTool("Add an AudioSource component to a GameObject with configuration.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static string AddSource(
            GameObject gameObject,
            AudioClip clip = null,
            [McpDescription("Play on awake")] bool playOnAwake = false,
            [McpDescription("Loop the audio")] bool loop = false,
            [McpDescription("Volume 0-1")] [McpRange(0f, 1f)] float volume = 1f)
        {
            var source = Undo.AddComponent<AudioSource>(gameObject);
            source.playOnAwake = playOnAwake;
            source.loop = loop;
            source.volume = volume;
            if (clip != null) source.clip = clip;

            return $"Added AudioSource to {gameObject.name}";
        }

        [McpTool("Get AudioSource properties from a GameObject.")]
        public static object GetSourceInfo(AudioSource source)
        {
            return new
            {
                clip = source.clip != null ? source.clip.name : "null",
                clipPath = source.clip != null ? AssetDatabase.GetAssetPath(source.clip) : null,
                volume = source.volume,
                pitch = source.pitch,
                loop = source.loop,
                playOnAwake = source.playOnAwake,
                mute = source.mute,
                spatialBlend = source.spatialBlend,
                minDistance = source.minDistance,
                maxDistance = source.maxDistance,
                isPlaying = source.isPlaying
            };
        }

        [McpTool("Set the AudioClip on an AudioSource.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static string SetSourceClip(AudioSource source, AudioClip clip)
        {
            Undo.RecordObject(source, "Set audio clip");
            source.clip = clip;
            return $"Set clip to {clip.name}";
        }

        // Routing and playback configuration

        static readonly string[] s_rolloffModes = { "Logarithmic", "Linear", "Custom" };

        [McpTool("Update AudioSource playback config. Omit a field to leave unchanged. Covers 2D/3D mixing (spatialBlend), distance attenuation (min/maxDistance, rolloffMode), pitch, doppler, priority, mute, stereo placement.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetSourceConfig(
            AudioSource source,
            [McpDescription("Playback pitch multiplier (1 = normal)")] float? pitch = null,
            [McpDescription("0 = fully 2D, 1 = fully 3D")] [McpRange(0f, 1f)] float? spatialBlend = null,
            [McpDescription("Distance at which attenuation begins (3D)")] float? minDistance = null,
            [McpDescription("Distance at which the sound is fully attenuated (3D)")] float? maxDistance = null,
            [McpDescription("Volume rolloff curve: 'Logarithmic', 'Linear', or 'Custom'")] string rolloffMode = null,
            [McpDescription("Doppler effect amount (0 = off)")] float? dopplerLevel = null,
            [McpDescription("Voice priority 0 (highest) - 256 (lowest)")] [McpRange(0, 256)] int? priority = null,
            [McpDescription("Volume 0-1")] [McpRange(0f, 1f)] float? volume = null,
            [McpDescription("Loop the audio")] bool? loop = null,
            [McpDescription("Play on awake")] bool? playOnAwake = null,
            [McpDescription("Mute the source")] bool? mute = null,
            [McpDescription("Stereo/3D spread angle in degrees (0-360)")] [McpRange(0f, 360f)] float? spread = null,
            [McpDescription("Stereo pan -1 (left) .. 1 (right) for 2D playback")] [McpRange(-1f, 1f)] float? stereoPan = null)
        {
            AudioRolloffMode parsedRolloff = default;
            if (rolloffMode != null &&
                !Enum.TryParse(rolloffMode, ignoreCase: true, result: out parsedRolloff))
                return ToolError.InvalidArgument("rolloffMode", rolloffMode, allowed: s_rolloffModes);

            Undo.RecordObject(source, "Configure audio source");

            if (pitch.HasValue) source.pitch = pitch.Value;
            if (spatialBlend.HasValue) source.spatialBlend = spatialBlend.Value;
            if (minDistance.HasValue) source.minDistance = minDistance.Value;
            if (maxDistance.HasValue) source.maxDistance = maxDistance.Value;
            if (rolloffMode != null) source.rolloffMode = parsedRolloff;
            if (dopplerLevel.HasValue) source.dopplerLevel = dopplerLevel.Value;
            if (priority.HasValue) source.priority = priority.Value;
            if (volume.HasValue) source.volume = volume.Value;
            if (loop.HasValue) source.loop = loop.Value;
            if (playOnAwake.HasValue) source.playOnAwake = playOnAwake.Value;
            if (mute.HasValue) source.mute = mute.Value;
            if (spread.HasValue) source.spread = spread.Value;
            if (stereoPan.HasValue) source.panStereo = stereoPan.Value;

            EditorUtility.SetDirty(source);
            return new
            {
                gameObject = ToolHelpers.GameObjectToPath(source.gameObject),
                pitch = source.pitch,
                spatialBlend = source.spatialBlend,
                minDistance = source.minDistance,
                maxDistance = source.maxDistance,
                rolloffMode = source.rolloffMode,
                dopplerLevel = source.dopplerLevel,
                priority = source.priority,
                volume = source.volume,
                loop = source.loop,
                playOnAwake = source.playOnAwake,
                mute = source.mute,
                spread = source.spread,
                stereoPan = source.panStereo
            };
        }

        [McpTool("Route an AudioSource output to a named AudioMixerGroup in a mixer. The group is matched by exact name (a mixer's groups are sub-assets that can't be referenced by path). Set groupName empty to clear routing to the default output.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetSourceMixerGroup(
            AudioSource source,
            AudioMixer mixer,
            [McpDescription("Exact AudioMixerGroup name within the mixer. Empty to clear routing.")] string groupName)
        {
            Undo.RecordObject(source, "Set audio mixer group");

            if (string.IsNullOrEmpty(groupName))
            {
                source.outputAudioMixerGroup = null;
                EditorUtility.SetDirty(source);
                return new
                {
                    gameObject = ToolHelpers.GameObjectToPath(source.gameObject),
                    mixer = mixer.name,
                    group = (string)null
                };
            }

            // FindMatchingGroups matches substrings, so "Music" also finds "MusicLowpass".
            var groups = mixer.FindMatchingGroups(groupName);
            var group = groups.FirstOrDefault(g => g != null && g.name == groupName);
            if (group == null)
            {
                var available = mixer.FindMatchingGroups(string.Empty)
                    .Where(g => g != null)
                    .Select(g => g.name)
                    .Distinct()
                    .ToArray();
                return ToolError.NotFound("AudioMixerGroup", groupName,
                    hint: available.Length > 0
                        ? "Available groups: " + string.Join(", ", available)
                        : "Mixer has no groups; add one with audiomixer_add_group.");
            }

            source.outputAudioMixerGroup = group;
            EditorUtility.SetDirty(source);
            return new
            {
                gameObject = ToolHelpers.GameObjectToPath(source.gameObject),
                mixer = mixer.name,
                group = group.name
            };
        }

        // Import settings

        static readonly string[] s_audioPlatforms = { "Standalone", "iOS", "Android", "WebGL" };

        [McpTool("Return AudioImporter settings for an audio asset: forceToMono, loadInBackground, ambisonic, default sample settings (loadType, compressionFormat, quality, sampleRate, preload), and per-platform overrides.")]
        public static object GetImportSettings(
            [McpDescription("Audio asset path, e.g. 'Assets/Audio/Music.ogg'")] string path)
        {
            var importer = AssetImporter.GetAtPath(path) as AudioImporter;
            if (importer == null)
                return ToolError.WrongAssetType(path, "an audio clip",
                    hint: $"Pass the path of an audio clip; call {ToolName.Of(typeof(AudioTools), nameof(AudioTools.ListClips))} for the ones in the project.");

            var overrides = new System.Collections.Generic.List<object>();
            foreach (var platform in s_audioPlatforms)
            {
                if (!importer.ContainsSampleSettingsOverride(platform)) continue;
                overrides.Add(SerializeSampleSettings(platform, importer.GetOverrideSampleSettings(platform)));
            }

            return new
            {
                assetPath = path,
                importer.forceToMono,
                importer.loadInBackground,
                importer.ambisonic,
                defaultSampleSettings = SerializeSampleSettings(null, importer.defaultSampleSettings),
                platformOverrides = overrides
            };
        }

        [McpTool("Update AudioImporter settings. Omit field to leave unchanged. With platform set, edits that platform's override sample settings (creating it); platform + overridden=false clears the override. Streaming for long music, DecompressOnLoad for short SFX, forceToMono for 3D-positioned sources.",
            RequiresApproval = true)]
        public static object SetImportSettings(
            [McpDescription("Audio asset path")] string path,
            [McpDescription("Platform override to edit: 'Standalone', 'iOS', 'Android', 'WebGL'. Omit for default settings.")] string platform = null,
            [McpDescription("Mix down to mono on import")] bool? forceToMono = null,
            [McpDescription("Load clip in background without blocking")] bool? loadInBackground = null,
            [McpDescription("Mark as ambisonic audio")] bool? ambisonic = null,
            [McpDescription("'DecompressOnLoad', 'CompressedInMemory', 'Streaming'")] string loadType = null,
            [McpDescription("'PCM', 'Vorbis', 'ADPCM', 'MP3', 'AAC'")] string compressionFormat = null,
            [McpDescription("Compression quality 0-1 (Vorbis/AAC; inspector shows 1-100)")] [McpRange(0f, 1f)] float? quality = null,
            [McpDescription("'PreserveSampleRate', 'OptimizeSampleRate', 'OverrideSampleRate'")] string sampleRateSetting = null,
            [McpDescription("Sample rate in Hz when sampleRateSetting='OverrideSampleRate', e.g. 22050")] int? overrideSampleRate = null,
            [McpDescription("Preload audio data at scene load")] bool? preloadAudioData = null,
            [McpDescription("Set false (with platform) to remove that platform's override")] bool? overridden = null)
        {
            // A negative rate wraps through the uint cast. The enum also holds console formats Unity refuses.
            if (overrideSampleRate.HasValue && overrideSampleRate.Value <= 0)
                return ToolError.InvalidArgument("overrideSampleRate", overrideSampleRate.Value, hint: "a sample rate in Hz, above 0, e.g. 22050.");
            var formats = new[] { "PCM", "Vorbis", "ADPCM", "MP3", "AAC" };
            if (compressionFormat != null && !formats.Any(f => string.Equals(f, compressionFormat, System.StringComparison.OrdinalIgnoreCase)))
                return ToolError.InvalidArgument("compressionFormat", compressionFormat, allowed: formats);

            var importer = AssetImporter.GetAtPath(path) as AudioImporter;
            if (importer == null)
                return ToolError.WrongAssetType(path, "an audio clip",
                    hint: $"Pass the path of an audio clip; call {ToolName.Of(typeof(AudioTools), nameof(AudioTools.ListClips))} for the ones in the project.");

            if (platform != null)
            {
                var matched = false;
                foreach (var known in s_audioPlatforms)
                {
                    if (known.Equals(platform, System.StringComparison.OrdinalIgnoreCase))
                    {
                        platform = known;
                        matched = true;
                        break;
                    }
                }
                if (!matched)
                    return ToolError.InvalidArgument("platform", platform, allowed: s_audioPlatforms);
            }

            // These flags belong to the importer, so platform does not affect them.
            if (forceToMono.HasValue) importer.forceToMono = forceToMono.Value;
            if (loadInBackground.HasValue) importer.loadInBackground = loadInBackground.Value;
            if (ambisonic.HasValue) importer.ambisonic = ambisonic.Value;

            if (platform != null && overridden == false)
            {
                importer.ClearSampleSettingOverride(platform);
            }
            else if (loadType != null || compressionFormat != null || quality.HasValue ||
                     sampleRateSetting != null || overrideSampleRate.HasValue || preloadAudioData.HasValue)
            {
                var settings = platform == null
                    ? importer.defaultSampleSettings
                    : importer.GetOverrideSampleSettings(platform);

                if (loadType != null)
                {
                    if (!System.Enum.TryParse<AudioClipLoadType>(loadType, ignoreCase: true, result: out var lt))
                        return ToolError.InvalidArgument("loadType", loadType,
                            allowed: System.Enum.GetNames(typeof(AudioClipLoadType)));
                    settings.loadType = lt;
                }
                if (compressionFormat != null)
                {
                    if (!System.Enum.TryParse<AudioCompressionFormat>(compressionFormat, ignoreCase: true, result: out var cf))
                        return ToolError.InvalidArgument("compressionFormat", compressionFormat,
                            allowed: new[] { "PCM", "Vorbis", "ADPCM", "MP3", "AAC" });
                    settings.compressionFormat = cf;
                }
                if (quality.HasValue) settings.quality = quality.Value;
                if (sampleRateSetting != null)
                {
                    if (!System.Enum.TryParse<AudioSampleRateSetting>(sampleRateSetting, ignoreCase: true, result: out var srs))
                        return ToolError.InvalidArgument("sampleRateSetting", sampleRateSetting,
                            allowed: System.Enum.GetNames(typeof(AudioSampleRateSetting)));
                    settings.sampleRateSetting = srs;
                }
                if (overrideSampleRate.HasValue) settings.sampleRateOverride = (uint)overrideSampleRate.Value;
                if (preloadAudioData.HasValue) settings.preloadAudioData = preloadAudioData.Value;

                if (platform == null)
                {
                    importer.defaultSampleSettings = settings;
                }
                else if (!importer.SetOverrideSampleSettings(platform, settings))
                {
                    return ToolError.UnityRefused($"Unity rejected the sample-settings override for platform '{platform}'.");
                }
            }

            importer.SaveAndReimport();
            return $"Updated audio import settings on '{path}'{(platform != null ? $" ({platform})" : "")}";
        }

        static object SerializeSampleSettings(string platform, AudioImporterSampleSettings settings)
        {
            return new
            {
                platform,
                loadType = settings.loadType,
                compressionFormat = settings.compressionFormat,
                quality = settings.quality,
                sampleRateSetting = settings.sampleRateSetting,
                sampleRateOverride = settings.sampleRateOverride,
                preloadAudioData = settings.preloadAudioData
            };
        }

        [McpTool("Get the AudioManager project settings.")]
        public static object GetSettings()
        {
            return new
            {
                speakerMode = AudioSettings.speakerMode,
                sampleRate = AudioSettings.outputSampleRate,
                dspBufferSize = AudioSettings.GetConfiguration().dspBufferSize,
                numRealVoices = AudioSettings.GetConfiguration().numRealVoices,
                numVirtualVoices = AudioSettings.GetConfiguration().numVirtualVoices
            };
        }

        // Verification

        // Linear amplitude for -60 dBFS. A frame at or below it counts as silence.
        const float k_silenceThresholdLinear = 0.001f;
        // Just below full scale, so peaks a limiter held near 1.0 also count as clipped.
        const float k_clipThreshold = 0.999f;

        [McpTool("Analyze an AudioClip's samples: peak/RMS levels (dBFS), leading/trailing silence, clipped-sample count, DC offset. Reading samples requires DecompressOnLoad load type.")]
        public static object AnalyzeClip(AudioClip clip)
        {
            if (!TryOpenSamples(clip, out var reader, out var readError))
                return readError;

            var channels = reader.Channels;
            var frameCount = reader.Frames;
            var sampleCount = reader.Samples;

            float peak = 0f;
            double sumSquares = 0.0;
            double sum = 0.0;
            var clipped = 0;
            // A frame is loud when any channel exceeds the silence threshold.
            long firstLoud = -1, lastLoud = -1;
            try
            {
                for (long f = 0; f < frameCount; f++)
                {
                    var framePeak = 0f;
                    for (var c = 0; c < channels; c++)
                    {
                        var s = reader.Get(f, c);
                        var abs = Mathf.Abs(s);
                        if (abs > peak) peak = abs;
                        if (abs > framePeak) framePeak = abs;
                        if (abs >= k_clipThreshold) clipped++;
                        sumSquares += (double)s * s;
                        sum += s;
                    }
                    if (framePeak > k_silenceThresholdLinear)
                    {
                        if (firstLoud < 0) firstLoud = f;
                        lastLoud = f;
                    }
                }
            }
            catch (SampleReader.ReadFailedException)
            {
                return DecompressConflict(clip);
            }

            var rms = sampleCount > 0 ? (float)Math.Sqrt(sumSquares / sampleCount) : 0f;
            var dcOffset = sampleCount > 0 ? (float)(sum / sampleCount) : 0f;

            // A silent clip reports its full length as both leading and trailing silence.
            var leadingSilenceFrames = firstLoud < 0 ? frameCount : firstLoud;
            var trailingSilenceFrames = firstLoud < 0 ? frameCount : frameCount - 1 - lastLoud;

            var freq = clip.frequency;
            return new
            {
                name = clip.name,
                channels,
                frequency = freq,
                lengthSeconds = clip.length,
                samples = sampleCount,
                peakDb = LinearToDb(peak),
                rmsDb = LinearToDb(rms),
                leadingSilenceSec = freq > 0 ? (float)leadingSilenceFrames / freq : 0f,
                trailingSilenceSec = freq > 0 ? (float)trailingSilenceFrames / freq : 0f,
                clippedSamples = clipped,
                dcOffset
            };
        }

        [McpTool("Render an AudioClip waveform as a PNG (min/max envelope per column). Lets the agent 'see' the sound. Requires DecompressOnLoad load type.")]
        public static object RenderWaveform(
            AudioClip clip,
            [McpDescription("Image width in pixels (one envelope column per pixel)")] [McpRange(16, 4096)] int width = 512,
            [McpDescription("Image height in pixels")] [McpRange(16, 1024)] int height = 128)
        {
            if (!TryOpenSamples(clip, out var reader, out var readError))
                return readError;

            var channels = reader.Channels;
            var frameCount = reader.Frames;

            var pixels = new Color32[width * height];
            var bg = new Color32(0, 0, 0, 0);
            for (var i = 0; i < pixels.Length; i++) pixels[i] = bg;

            var waveform = new Color32(255, 255, 255, 255);
            var mid = (height - 1) * 0.5f;

            try
            {
            for (var x = 0; x < width; x++)
            {
                var startFrame = (long)x * frameCount / width;
                var endFrame = (long)(x + 1) * frameCount / width;
                if (endFrame <= startFrame) endFrame = startFrame + 1;

                var min = 1f;
                var max = -1f;
                for (var f = startFrame; f < endFrame && f < frameCount; f++)
                {
                    var acc = 0f;
                    for (var c = 0; c < channels; c++)
                        acc += reader.Get(f, c);
                    var v = acc / channels;
                    if (v < min) min = v;
                    if (v > max) max = v;
                }
                if (max < min) { min = 0f; max = 0f; }

                var yMin = Mathf.Clamp(Mathf.RoundToInt(mid - max * mid), 0, height - 1);
                var yMax = Mathf.Clamp(Mathf.RoundToInt(mid - min * mid), 0, height - 1);
                for (var y = yMin; y <= yMax; y++)
                    pixels[y * width + x] = waveform;
            }
            }
            catch (SampleReader.ReadFailedException)
            {
                return DecompressConflict(clip);
            }

            var tex = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: false);
            try
            {
                tex.SetPixels32(pixels);
                tex.Apply(updateMipmaps: false);
                var png = tex.EncodeToPNG();

                var result = new McpToolResult { IsError = false };
                result.Content.Add(McpContent.TextContent(
                    $"Waveform of '{clip.name}' — {width}x{height}, {clip.channels}ch, {clip.length:F2}s, {clip.frequency}Hz"));
                result.Content.Add(McpContent.ImageContent(png, "image/png"));
                return result;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tex);
            }
        }

        [McpTool("Audition an AudioClip through the editor's preview player so a human can hear it. Uses the internal AudioUtil preview API via reflection.",
            RequiresApproval = true)]
        public static object PreviewClip(AudioClip clip)
        {
            var audioUtil = typeof(AudioImporter).Assembly.GetType("UnityEditor.AudioUtil");
            if (audioUtil == null)
                return ToolError.Unsupported("UnityEditor.AudioUtil not found in this Unity version",
                    hint: "Press play on the clip in the Inspector to audition it.");

            // Newer Unity has PlayPreviewClip and older PlayClip, with varying parameters after the clip.
            var candidates = new[] { "PlayPreviewClip", "PlayClip" };
            foreach (var name in candidates)
            {
                foreach (var method in audioUtil.GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if (method.Name != name) continue;
                    var ps = method.GetParameters();
                    if (ps.Length == 0 || ps[0].ParameterType != typeof(AudioClip)) continue;

                    var args = new object[ps.Length];
                    args[0] = clip;
                    for (var i = 1; i < ps.Length; i++)
                        args[i] = ps[i].ParameterType.IsValueType
                            ? Activator.CreateInstance(ps[i].ParameterType)
                            : null;

                    method.Invoke(null, args);
                    return $"Previewing '{clip.name}' ({method.Name})";
                }
            }

            return ToolError.Unsupported("No AudioUtil preview-play method found in this Unity version",
                hint: "Press play on the clip in the Inspector to audition it.");
        }

        // Verification helpers

        static bool TryOpenSamples(AudioClip clip, out SampleReader reader, out McpToolResult error)
        {
            reader = null;
            error = null;

            if (clip.samples <= 0 || clip.channels <= 0)
            {
                error = ToolError.Conflict($"AudioClip '{clip.name}' has no readable samples.",
                    hint: "The clip may be empty or failed to import.");
                return false;
            }

            // GetData logs an error on Streaming and CompressedInMemory clips, so refuse them first.
            if (clip.loadType != AudioClipLoadType.DecompressOnLoad)
            {
                error = DecompressConflict(clip);
                return false;
            }

            // Read the first chunk so an unreadable clip fails early. Some Unity versions throw here.
            reader = new SampleReader(clip);
            try
            {
                reader.Get(0, 0);
            }
            catch (Exception)
            {
                reader = null;
                error = DecompressConflict(clip);
                return false;
            }
            return true;
        }

        /// <summary>Reads a clip's samples one chunk at a time, so a long clip never sits in one managed array.</summary>
        internal sealed class SampleReader
        {
            internal const int FramesPerChunk = 65536;

            internal sealed class ReadFailedException : Exception { }

            readonly AudioClip _clip;
            float[] _buffer;
            long _start = -1;
            int _length;

            internal SampleReader(AudioClip clip)
            {
                _clip = clip;
                Channels = Math.Max(1, clip.channels);
                Frames = clip.samples;
            }

            internal int Channels { get; }
            internal long Frames { get; }
            internal long Samples => Frames * Channels;

            // GetData wraps past the end of a clip, so the last chunk reads only what remains.
            internal float Get(long frame, int channel)
            {
                if (frame < _start || frame >= _start + _length)
                {
                    var length = (int)Math.Min(FramesPerChunk, Frames - frame);
                    if (_buffer == null || _buffer.Length != length * Channels) _buffer = new float[length * Channels];
                    if (!_clip.GetData(_buffer, (int)frame)) throw new ReadFailedException();
                    _start = frame;
                    _length = length;
                }
                return _buffer[(frame - _start) * Channels + channel];
            }
        }

        static McpToolResult DecompressConflict(AudioClip clip)
        {
            return ToolError.Conflict(
                $"Cannot read samples from '{clip.name}' (loadType={clip.loadType}).",
                hint: "Set load type to DecompressOnLoad via audio_set_import_settings, then retry.");
        }

        static float LinearToDb(float linear)
        {
            // JSON has no -inf, so near silent levels report -120 dB.
            if (linear <= k_silenceThresholdLinear * 0.001f) return -120f;
            return 20f * Mathf.Log10(linear);
        }
    }
}
