// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Read, author and play Unity Timelines through reflection, since com.unity.timeline is optional.</summary>
    [McpToolGroup("Timeline")]
    internal static class TimelineTools
    {
        // Tools

        [McpTool("List all PlayableDirector components in the loaded scenes with assigned Timeline asset, play state, time.")]
        public static object ListDirectors()
        {
            var directorType = ToolHelpers.FindType("UnityEngine.Playables.PlayableDirector");
            if (directorType == null)
                return ToolError.MissingPackage("com.unity.timeline",
                    hint: "Install Timeline via Package Manager.");

            var directors = ObjectFindCompat.All(directorType)
                .Select(component =>
                {
                    var go = (component as Component)?.gameObject;
                    if (go == null) return null;
                    var t = component.GetType();
                    var asset = t.GetProperty("playableAsset")?.GetValue(component) as Object;
                    return (object)new
                    {
                        gameObjectPath = ToolHelpers.GameObjectToPath(go),
                        assetPath = asset != null ? AssetDatabase.GetAssetPath(asset) : null,
                        assetName = asset?.name,
                        state = t.GetProperty("state")?.GetValue(component)?.ToString(),
                        time = t.GetProperty("time")?.GetValue(component) as double?,
                        duration = t.GetProperty("duration")?.GetValue(component) as double?
                    };
                })
                .Where(d => d != null)
                .ToArray();

            return new
            {
                count = directors.Length,
                directors = directors
            };
        }

        [McpTool("Return track/clip structure of a Timeline asset (.playable). Each track lists name, type, mute, clips with start/duration.")]
        public static object GetStructure(
            [McpDescription("Timeline asset path (.playable)")] string path)
        {
            var timelineType = ToolHelpers.FindType("UnityEngine.Timeline.TimelineAsset");
            if (timelineType == null)
                return ToolError.MissingPackage("com.unity.timeline");

            var asset = AssetDatabase.LoadMainAssetAtPath(path);
            if (asset == null)
                return ToolError.NotFound("Timeline asset", path,
                    hint: $"Call {ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find))} with filter 't:TimelineAsset' for the Timeline assets in the project.");

            var rootTracks = asset.GetType().GetMethod("GetRootTracks")?.Invoke(asset, null) as IEnumerable;
            if (rootTracks == null)
                return ToolError.UnityRefused("Could not enumerate tracks on the asset");

            var tracksOut = new System.Collections.Generic.List<object>();
            int totalTracks = 0;
            foreach (var track in rootTracks)
            {
                if (track == null) continue;
                tracksOut.Add(SerializeTrack(track, ref totalTracks));
            }

            return new
            {
                assetPath = path,
                name = asset.name,
                duration = asset.GetType().GetProperty("duration")?.GetValue(asset) as double?,
                trackCount = totalTracks,
                rootTracks = tracksOut
            };
        }

        [McpTool("Play the PlayableDirector on a GameObject. Requires play mode for game-affecting effects.",
                 RequiresApproval = true)]
        public static object Play(
            [McpDescription("GameObject path with a PlayableDirector")] string gameObjectPath)
        {
            if (!TryFindDirector(gameObjectPath, out var director, out var err)) return err;

            var play = director.GetType().GetMethod("Play", Type.EmptyTypes);
            play?.Invoke(director, null);
            return $"Started PlayableDirector on '{gameObjectPath}'";
        }

        [McpTool("Create empty Timeline asset (.playable). Add tracks with timeline_add_track.",
                 RequiresApproval = true,
            Effect = McpToolEffect.MutatesAdditively)]
        public static object Create(
            [McpDescription("Destination asset path, e.g. 'Assets/Cutscenes/Intro.playable'. '.playable' appended if missing.")] string path)
        {
            var timelineType = ToolHelpers.FindType("UnityEngine.Timeline.TimelineAsset");
            if (timelineType == null)
                return ToolError.MissingPackage("com.unity.timeline");

            if (string.IsNullOrEmpty(path))
                return ToolError.InvalidArgument("path", path);
            if (!path.EndsWith(".playable", StringComparison.OrdinalIgnoreCase))
                path += ".playable";

            var folder = System.IO.Path.GetDirectoryName(path)?.Replace('\\', '/');
            // A missing folder is created below, so only a path with no folder is refused.
            if (string.IsNullOrEmpty(folder))
                return ToolError.InvalidArgument("path", path,
                    hint: "Pass a path under Assets/, e.g. 'Assets/Cutscenes/Intro.playable'.");
            if (AssetDatabase.LoadMainAssetAtPath(path) != null)
                return ToolError.Conflict($"Asset already exists at '{path}'",
                    hint: "Pick a different path or delete the existing asset first.");

            var asset = ScriptableObject.CreateInstance(timelineType);
            asset.name = System.IO.Path.GetFileNameWithoutExtension(path);
            var missingFolder = AssetFolders.EnsureParentFolder(path);
            if (missingFolder != null) return missingFolder;
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssets();
            return new { assetPath = path };
        }

        [McpTool("Add track to a Timeline asset. Types: Animation, Audio, Activation, or any TrackAsset subclass name.",
                 RequiresApproval = true,
            Effect = McpToolEffect.MutatesAdditively)]
        public static object AddTrack(
            [McpDescription("Timeline asset path (.playable)")] string path,
            [McpDescription("'Animation' | 'Audio' | 'Activation' | full/short TrackAsset subclass name (e.g. 'ControlTrack')")] string trackType,
            [McpDescription("New track name")] string trackName)
        {
            if (!TryLoadTimelineAsset(path, out var asset, out var err)) return err;

            var trackAssetType = ToolHelpers.FindType("UnityEngine.Timeline.TrackAsset");
            var resolved = ResolveTrackType(trackType);
            if (resolved == null || trackAssetType == null || !trackAssetType.IsAssignableFrom(resolved) || resolved.IsAbstract)
                return ToolError.InvalidArgument("trackType", trackType,
                    allowed: new[] { "Animation", "Audio", "Activation" },
                    hint: "Also accepts any concrete TrackAsset subclass name, e.g. 'ControlTrack' or 'UnityEngine.Timeline.SignalTrack'.");

            var createTrack = asset.GetType().GetMethod("CreateTrack",
                new[] { typeof(Type), trackAssetType, typeof(string) });
            if (createTrack == null)
                return ToolError.UnsupportedVersion("Timeline", "TimelineAsset.CreateTrack(Type, TrackAsset, string) not found in this Timeline version");

            var track = createTrack.Invoke(asset, new object[] { resolved, null, trackName });
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();

            return new
            {
                trackName = (track as Object)?.name ?? trackName,
                trackType = resolved.Name,
                trackCount = GetAllTracks(asset)?.Count ?? 0
            };
        }

        [McpTool("Add clip to a Timeline track. Animation tracks accept an AnimationClip asset (natural duration); other tracks get their default clip.",
                 RequiresApproval = true,
            Effect = McpToolEffect.MutatesAdditively)]
        public static object AddClip(
            [McpDescription("Timeline asset path (.playable)")] string path,
            [McpDescription("Track name on the timeline")] string trackName,
            [McpDescription("AnimationClip asset to place (Animation tracks only). Omit for the track's default clip.")] AnimationClip animationClip = null,
            [McpDescription("Clip display name. Omit for default.")] string clipName = null,
            [McpDescription("Clip start time, seconds")] double startTime = 0,
            [McpDescription("Duration override, seconds. Omit to keep default (AnimationClip clips use the clip's natural length).")] double? duration = null)
        {
            if (!TryLoadTimelineAsset(path, out var asset, out var err)) return err;
            if (!TryFindTrack(asset, trackName, out var track, out err)) return err;

            object clip;
            if (animationClip != null)
            {
                // Only animation tracks have CreateClip(AnimationClip).
                var createClip = track.GetType().GetMethod("CreateClip", new[] { typeof(AnimationClip) });
                if (createClip == null)
                    return ToolError.InvalidArgument(
                        $"Track '{trackName}' ({track.GetType().Name}) does not accept an AnimationClip",
                        hint: "Omit animationClipPath for non-Animation tracks; their default clip is created instead.");
                clip = createClip.Invoke(track, new object[] { animationClip });
            }
            else
            {
                var createDefault = track.GetType().GetMethod("CreateDefaultClip", Type.EmptyTypes);
                if (createDefault == null)
                    return ToolError.UnsupportedVersion("Timeline", $"TrackAsset.CreateDefaultClip not found on {track.GetType().Name}");
                clip = createDefault.Invoke(track, null);
            }
            if (clip == null)
                return ToolError.Conflict($"Track '{trackName}' did not produce a clip",
                    hint: "Some track types have no default clip; pass an AnimationClip or use a different track type.");

            var clipType = clip.GetType();
            clipType.GetProperty("start")?.SetValue(clip, startTime);
            if (clipName != null)
                clipType.GetProperty("displayName")?.SetValue(clip, clipName);
            if (duration.HasValue)
                clipType.GetProperty("duration")?.SetValue(clip, duration.Value);

            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();

            return new
            {
                trackName,
                displayName = clipType.GetProperty("displayName")?.GetValue(clip) as string,
                start = clipType.GetProperty("start")?.GetValue(clip) as double?,
                duration = clipType.GetProperty("duration")?.GetValue(clip) as double?
            };
        }

        // Removing and moving

        [McpTool("Remove a track, with its clips, from a Timeline asset.", RequiresApproval = true)]
        public static object RemoveTrack(
            [McpDescription("Timeline asset path (.playable)")] string path,
            [McpDescription("Track name on the timeline")] string trackName)
        {
            if (!TryLoadTimelineAsset(path, out var asset, out var err)) return err;
            if (!TryFindTrack(asset, trackName, out var track, out err)) return err;
            var trackAssetType = ToolHelpers.FindType("UnityEngine.Timeline.TrackAsset");
            var delete = trackAssetType == null ? null : asset.GetType().GetMethod("DeleteTrack", new[] { trackAssetType });
            if (delete == null) return ToolError.UnsupportedVersion("Timeline", "TimelineAsset.DeleteTrack(TrackAsset) not found in this Timeline version");
            if (!(bool)delete.Invoke(asset, new[] { track }))
                return ToolError.UnityRefused($"Timeline did not remove the track '{trackName}'.");
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
            return new { path, removedTrack = trackName, trackCount = GetAllTracks(asset)?.Count ?? 0 };
        }

        [McpTool("Remove one clip from a track of a Timeline asset, by its index in timeline_get_structure's list.", RequiresApproval = true)]
        public static object RemoveClip(
            [McpDescription("Timeline asset path (.playable)")] string path,
            [McpDescription("Track name on the timeline")] string trackName,
            [McpDescription("0-based index of the clip on the track")] int clipIndex)
        {
            if (!TryFindClip(path, trackName, clipIndex, out var asset, out var clip, out var err)) return err;
            var delete = asset.GetType().GetMethod("DeleteClip", new[] { clip.GetType() });
            if (delete == null) return ToolError.UnsupportedVersion("Timeline", "TimelineAsset.DeleteClip(TimelineClip) not found in this Timeline version");
            if (!(bool)delete.Invoke(asset, new[] { clip }))
                return ToolError.UnityRefused($"Timeline did not remove clip {clipIndex} of the track '{trackName}'.");
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
            return new { path, trackName, removedClip = clipIndex };
        }

        [McpTool("Move or resize one clip on a Timeline track: start, duration, clipIn (where in its source it begins) or display name, each left as it is when omitted.",
            RequiresApproval = true)]
        public static object SetClip(
            [McpDescription("Timeline asset path (.playable)")] string path,
            [McpDescription("Track name on the timeline")] string trackName,
            [McpDescription("0-based index of the clip on the track")] int clipIndex,
            [McpDescription("Start time, seconds")] [McpRange(0, double.MaxValue)] double? start = null,
            [McpDescription("Duration, seconds")] [McpRange(0.0001, double.MaxValue)] double? duration = null,
            [McpDescription("Seconds into the clip's source where it starts playing")] [McpRange(0, double.MaxValue)] double? clipIn = null,
            [McpDescription("Display name")] string displayName = null)
        {
            if (start == null && duration == null && clipIn == null && displayName == null)
                return ToolError.InvalidArgument("start", null, hint: "Pass at least one of start, duration, clipIn or displayName.");
            if (!TryFindClip(path, trackName, clipIndex, out var asset, out var clip, out var err)) return err;
            var t = clip.GetType();
            if (start.HasValue) t.GetProperty("start")?.SetValue(clip, start.Value);
            if (duration.HasValue) t.GetProperty("duration")?.SetValue(clip, duration.Value);
            if (clipIn.HasValue) t.GetProperty("clipIn")?.SetValue(clip, clipIn.Value);
            if (displayName != null) t.GetProperty("displayName")?.SetValue(clip, displayName);
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
            return new
            {
                path,
                trackName,
                clipIndex,
                displayName = t.GetProperty("displayName")?.GetValue(clip) as string,
                start = t.GetProperty("start")?.GetValue(clip) as double?,
                duration = t.GetProperty("duration")?.GetValue(clip) as double?,
                clipIn = t.GetProperty("clipIn")?.GetValue(clip) as double?,
            };
        }

        static bool TryFindClip(string path, string trackName, int clipIndex, out Object asset, out object clip, out McpToolResult err)
        {
            clip = null;
            if (!TryLoadTimelineAsset(path, out asset, out err)) return false;
            if (!TryFindTrack(asset, trackName, out var track, out err)) return false;
            var clips = (track.GetType().GetMethod("GetClips")?.Invoke(track, null) as System.Collections.IEnumerable)?.Cast<object>().ToList()
                        ?? new System.Collections.Generic.List<object>();
            if (clipIndex < 0 || clipIndex >= clips.Count)
            {
                err = ToolError.InvalidArgument("clipIndex", clipIndex,
                    hint: $"The track '{trackName}' has {clips.Count} clip(s); {ToolName.Of(typeof(TimelineTools), nameof(GetStructure))} lists them.");
                return false;
            }
            clip = clips[clipIndex];
            return true;
        }

        [McpTool("Bind a Timeline track on a PlayableDirector to a scene object. Animation tracks bind the Animator (auto-added), Audio tracks the AudioSource (auto-added), others the GameObject.",
                 RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetBinding(
            [McpDescription("GameObject path with the PlayableDirector")] string gameObjectPath,
            [McpDescription("Track name on the director's Timeline asset")] string trackName,
            GameObject boundObject)
        {
            if (!TryFindDirector(gameObjectPath, out var director, out var err)) return err;

            var playableAsset = director.GetType().GetProperty("playableAsset")?.GetValue(director) as Object;
            if (playableAsset == null)
                return ToolError.Conflict("PlayableDirector has no Timeline asset assigned",
                    hint: "Assign one first (component_set_property 'playableAsset' with a .playable asset).");
            if (!TryFindTrack(playableAsset, trackName, out var track, out err)) return err;

            string componentAdded = null;
            Object bindValue;
            if (IsTrackOfTypeName(track, "AnimationTrack"))
            {
                var animator = boundObject.GetComponent<Animator>();
                if (animator == null)
                {
                    animator = Undo.AddComponent<Animator>(boundObject);
                    componentAdded = "Animator";
                }
                bindValue = animator;
            }
            else if (IsTrackOfTypeName(track, "AudioTrack"))
            {
                var source = boundObject.GetComponent<AudioSource>();
                if (source == null)
                {
                    source = Undo.AddComponent<AudioSource>(boundObject);
                    componentAdded = "AudioSource";
                }
                bindValue = source;
            }
            else
            {
                bindValue = boundObject;
            }

            Undo.RecordObject(director, "Set Timeline binding");
            var setBinding = director.GetType().GetMethod("SetGenericBinding");
            if (setBinding == null)
                return ToolError.UnsupportedVersion("Timeline", "PlayableDirector.SetGenericBinding not found");
            setBinding.Invoke(director, new object[] { track, bindValue });
            EditorUtility.SetDirty(director);

            return new
            {
                trackName,
                boundTo = $"{bindValue.GetType().Name} on '{ToolHelpers.GameObjectToPath(boundObject)}'",
                componentAdded
            };
        }

        [McpTool("Scrub PlayableDirector to a time and evaluate. Edit-mode evaluation poses the scene at that frame — combine with screenshot tools for frame-accurate verification.",
                 RequiresApproval = true)]
        public static object Scrub(
            [McpDescription("GameObject path with the PlayableDirector")] string gameObjectPath,
            [McpDescription("Time, seconds. Clamped to [0, duration].")] double time)
        {
            if (!TryFindDirector(gameObjectPath, out var director, out var err)) return err;

            var t = director.GetType();
            var playableAsset = t.GetProperty("playableAsset")?.GetValue(director) as Object;
            if (playableAsset == null)
                return ToolError.Conflict("PlayableDirector has no Timeline asset assigned",
                    hint: "Assign one first (component_set_property 'playableAsset' with a .playable asset).");

            var duration = t.GetProperty("duration")?.GetValue(director) as double? ?? 0;
            var clamped = Math.Max(0, Math.Min(time, duration));
            t.GetProperty("time")?.SetValue(director, clamped);
            // Rebuild to pick up changed bindings and tracks, then evaluate to pose the scene.
            t.GetMethod("RebuildGraph", Type.EmptyTypes)?.Invoke(director, null);
            t.GetMethod("Evaluate", Type.EmptyTypes)?.Invoke(director, null);

            return new { time = clamped, duration };
        }

        [McpTool("Pause the PlayableDirector, keeping current time.", RequiresApproval = true)]
        public static object Pause(
            [McpDescription("GameObject path with a PlayableDirector")] string gameObjectPath)
        {
            if (!TryFindDirector(gameObjectPath, out var director, out var err)) return err;
            director.GetType().GetMethod("Pause", Type.EmptyTypes)?.Invoke(director, null);
            return DirectorState(director);
        }

        [McpTool("Stop the PlayableDirector — resets time to 0 and releases the playable graph.",
                 RequiresApproval = true)]
        public static object Stop(
            [McpDescription("GameObject path with a PlayableDirector")] string gameObjectPath)
        {
            if (!TryFindDirector(gameObjectPath, out var director, out var err)) return err;
            director.GetType().GetMethod("Stop", Type.EmptyTypes)?.Invoke(director, null);
            return DirectorState(director);
        }

        // Helpers

        private static bool TryFindDirector(string gameObjectPath, out Component director, out McpToolResult err)
        {
            director = null;
            err = null;
            var directorType = ToolHelpers.FindType("UnityEngine.Playables.PlayableDirector");
            if (directorType == null)
            {
                err = ToolError.MissingPackage("com.unity.timeline");
                return false;
            }
            var go = ToolHelpers.FindGameObjectByPath(gameObjectPath);
            if (go == null)
            {
                err = ToolError.NotFound("GameObject", gameObjectPath, suggestion: ToolName.Of(typeof(GameObjectTools), nameof(GameObjectTools.Find)));
                return false;
            }
            director = go.GetComponent(directorType);
            if (director == null)
            {
                err = ToolError.MissingComponent("PlayableDirector", gameObjectPath);
                return false;
            }
            return true;
        }

        private static bool TryLoadTimelineAsset(string assetPath, out Object asset, out McpToolResult err)
        {
            asset = null;
            err = null;
            var timelineType = ToolHelpers.FindType("UnityEngine.Timeline.TimelineAsset");
            if (timelineType == null)
            {
                err = ToolError.MissingPackage("com.unity.timeline");
                return false;
            }
            asset = AssetDatabase.LoadMainAssetAtPath(assetPath);
            if (asset == null)
            {
                err = ToolError.NotFound("Timeline asset", assetPath,
                    hint: $"Call {ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find))} with filter 't:TimelineAsset' for the Timeline assets in the project.");
                return false;
            }
            if (!timelineType.IsInstanceOfType(asset))
            {
                err = ToolError.InvalidArgument(
                    $"Asset at '{assetPath}' is a {asset.GetType().Name}, not a TimelineAsset");
                asset = null;
                return false;
            }
            return true;
        }

        private static List<object> GetAllTracks(object timelineAsset)
        {
            var roots = timelineAsset.GetType().GetMethod("GetRootTracks")?.Invoke(timelineAsset, null) as IEnumerable;
            if (roots == null) return null;

            var result = new List<object>();
            void Walk(IEnumerable tracks)
            {
                foreach (var track in tracks)
                {
                    if (track == null) continue;
                    result.Add(track);
                    if (track.GetType().GetMethod("GetChildTracks")?.Invoke(track, null) is IEnumerable children)
                        Walk(children);
                }
            }
            Walk(roots);
            return result;
        }

        private static bool TryFindTrack(object timelineAsset, string trackName, out object track, out McpToolResult err)
        {
            track = null;
            err = null;
            var tracks = GetAllTracks(timelineAsset);
            if (tracks == null)
            {
                err = ToolError.UnityRefused("Could not enumerate tracks on the asset");
                return false;
            }
            track = tracks.FirstOrDefault(t => (t as Object)?.name == trackName);
            if (track == null)
            {
                var names = tracks.Select(t => (t as Object)?.name).Where(n => !string.IsNullOrEmpty(n)).ToArray();
                err = ToolError.NotFound("Track", trackName,
                    hint: names.Length > 0
                        ? "Available tracks: " + string.Join(", ", names)
                        : "Timeline has no tracks yet — add one with timeline_add_track.");
                return false;
            }
            return true;
        }

        private static Type ResolveTrackType(string trackType)
        {
            switch (trackType)
            {
                case "Animation": return ToolHelpers.FindType("UnityEngine.Timeline.AnimationTrack");
                case "Audio": return ToolHelpers.FindType("UnityEngine.Timeline.AudioTrack");
                case "Activation": return ToolHelpers.FindType("UnityEngine.Timeline.ActivationTrack");
                default: return ToolHelpers.FindType(trackType);
            }
        }

        // Walks the inheritance chain by type name so reflection-only code can ask
        // "is this an AnimationTrack (or subclass)?" without referencing Timeline types.
        private static bool IsTrackOfTypeName(object track, string typeName)
        {
            for (var t = track.GetType(); t != null; t = t.BaseType)
                if (t.Name == typeName) return true;
            return false;
        }

        private static object DirectorState(Component director)
        {
            var t = director.GetType();
            return new
            {
                state = t.GetProperty("state")?.GetValue(director)?.ToString(),
                time = t.GetProperty("time")?.GetValue(director) as double?
            };
        }

        private static object SerializeTrack(object track, ref int totalCount)
        {
            totalCount++;
            var t = track.GetType();
            // The clips property is internal, so use the public GetClips().
            var clips = t.GetMethod("GetClips")?.Invoke(track, null) as System.Collections.IEnumerable;
            var clipsOut = new System.Collections.Generic.List<object>();
            if (clips != null)
            {
                foreach (var clip in clips)
                {
                    if (clip == null) continue;
                    var ct = clip.GetType();
                    clipsOut.Add(new
                    {
                        displayName = ct.GetProperty("displayName")?.GetValue(clip) as string,
                        start = ct.GetProperty("start")?.GetValue(clip) as double?,
                        duration = ct.GetProperty("duration")?.GetValue(clip) as double?,
                        end = ct.GetProperty("end")?.GetValue(clip) as double?
                    });
                }
            }

            var childTracks = t.GetMethod("GetChildTracks")?.Invoke(track, null) as System.Collections.IEnumerable;
            var childrenOut = new System.Collections.Generic.List<object>();
            if (childTracks != null)
                foreach (var child in childTracks)
                    if (child != null) childrenOut.Add(SerializeTrack(child, ref totalCount));

            return new
            {
                name = t.GetProperty("name")?.GetValue(track) as string ?? (track as Object)?.name,
                typeName = t.Name,
                muted = t.GetProperty("muted")?.GetValue(track) as bool? ?? false,
                clipCount = clipsOut.Count,
                clips = clipsOut,
                children = childrenOut
            };
        }
    }
}
