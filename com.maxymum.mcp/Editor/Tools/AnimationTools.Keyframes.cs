// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using System;
using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Newtonsoft.Json.Linq;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Clip creation, settings, curves and events.</summary>
    internal static partial class AnimationTools
    {
        // Keyframe authoring

        [McpTool("Create a new empty AnimationClip asset.", RequiresApproval = true, Precheck = nameof(CreateClipPrecheck),
            Effect = McpToolEffect.MutatesAdditively)]
        public static object CreateClip(
            [McpDescription("Asset path, e.g. 'Assets/Animations/Walk.anim'")] string path,
            [McpDescription("Frame rate (samples/sec)")] float frameRate = 60f,
            [McpDescription("Make the clip loop")] bool loop = false)
        {
            var precheck = CreateClipPrecheck(path, frameRate, loop);
            if (precheck != null) return precheck;

            var clip = new AnimationClip { frameRate = frameRate };
            var settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.loopTime = loop;
            AnimationUtility.SetAnimationClipSettings(clip, settings);
            var missingFolder = AssetFolders.EnsureParentFolder(path);
            if (missingFolder != null) return missingFolder;
            AssetDatabase.CreateAsset(clip, path);
            AssetDatabase.SaveAssets();
            return new { path, frameRate, loop };
        }

        private static McpToolResult CreateClipPrecheck(string path, float frameRate, bool loop)
        {
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase))
                return ToolError.InvalidArgument("path", path, hint: "must end with '.anim'");
            if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path) != null)
                return ToolError.Conflict($"Cannot create AnimationClip '{path}' — an asset already exists at that path.",
                    hint: "Pick a different path, or asset_delete the existing asset first.");
            return null;
        }

        [McpTool("Update loop settings of an existing AnimationClip. Omitted params are left unchanged.",
            RequiresApproval = true)]
        public static object SetClipSettings(
            AnimationClip clip,
            [McpDescription("Loop the clip (loop time). Omit to leave unchanged.")] bool? loopTime = null,
            [McpDescription("Blend start/end root pose for seamless looping. Omit to leave unchanged.")] bool? loopPose = null,
            [McpDescription("Cycle offset for looped playback (0..1). Omit to leave unchanged.")] float? cycleOffset = null)
        {
            // A clip inside a model is a read only sub-asset that the next reimport overwrites.
            if (AssetDatabase.IsSubAsset(clip)
                && AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(clip)) is ModelImporter)
                return ToolError.Conflict($"'{clip.name}' is a clip imported from a model — settings written here don't persist.",
                    hint: "imported clips are read-only — edit via the model's clip animations instead.");

            var settings = AnimationUtility.GetAnimationClipSettings(clip);
            if (loopTime != null) settings.loopTime = loopTime.Value;
            // The Inspector's "Loop Pose" checkbox is backed by AnimationClipSettings.loopBlend.
            if (loopPose != null) settings.loopBlend = loopPose.Value;
            if (cycleOffset != null) settings.cycleOffset = cycleOffset.Value;
            AnimationUtility.SetAnimationClipSettings(clip, settings);

            EditorUtility.SetDirty(clip);
            AssetDatabase.SaveAssets();

            return new
            {
                clip = clip.name,
                loopTime = settings.loopTime,
                loopPose = settings.loopBlend,
                cycleOffset = settings.cycleOffset
            };
        }

        [McpTool("Author a float animation curve on a clip. Binds (relativePath, componentType, propertyName) → AnimationCurve. Null curve REMOVES the binding.",
            RequiresApproval = true)]
        public static object SetCurve(
            [McpDescription("Target AnimationClip asset path")] AnimationClip clip,
            [McpDescription("Path from the Animator root to the animated object. '' = root (e.g. 'Body/LeftArm'). NOT a scene path.")] string relativePath,
            [McpDescription("Component type whose property is animated: 'Transform', 'SpriteRenderer', 'GameObject' (for m_IsActive), etc.")] string componentType,
            [McpDescription("Serialized property. Position: 'm_LocalPosition.x/.y/.z'; scale: 'm_LocalScale.x/.y/.z'; euler rotation: 'localEulerAnglesRaw.x/.y/.z'; active: 'm_IsActive'.")] string propertyName,
            [McpDescription("AnimationCurve JSON {keys:[{time,value,inTangent?,outTangent?}],preWrapMode?,postWrapMode?}. Omit/null to REMOVE the curve.")] JObject curve = null)
        {
            var type = ToolHelpers.FindType(componentType);
            if (type == null) return ToolError.NotFound("Type", componentType, suggestion: ToolName.Of(typeof(ReflectionTools), nameof(ReflectionTools.ListTypes)));

            var binding = EditorCurveBinding.FloatCurve(relativePath ?? "", type, propertyName);
            if (curve == null)
            {
                AnimationUtility.SetEditorCurve(clip, binding, null);
                EditorUtility.SetDirty(clip);
                AssetDatabase.SaveAssets();
                return $"Removed curve '{propertyName}' on {clip.name}";
            }

            var ac = SerializedPropertyHelpers.BuildAnimationCurve(curve, out var cerr);
            if (cerr != null) return ToolError.InvalidArgument(cerr);

            AnimationUtility.SetEditorCurve(clip, binding, ac);
            EditorUtility.SetDirty(clip);
            AssetDatabase.SaveAssets();
            // A misspelt property gives a curve that silently animates nothing.
            var warning = IsAnimatableFloat(type, propertyName) == false
                ? $"'{propertyName}' is not an animatable float property of {type.Name}, so this curve animates nothing. animation_get_clip_curves and the Animation window show valid names."
                : null;
            if (warning != null)
                return new { clip = clip.name, relativePath = relativePath ?? "", componentType = type.Name, propertyName, keys = ac.length, warning };
            return new { clip = clip.name, relativePath = relativePath ?? "", componentType = type.Name, propertyName, keys = ac.length };
        }

        // Asks a hidden scratch object whether Unity offers this float binding. Null means it cannot tell.
        private static bool? IsAnimatableFloat(Type componentType, string propertyName)
        {
            if (componentType != typeof(GameObject) && !typeof(Component).IsAssignableFrom(componentType)) return null;
            var probe = new GameObject("__AnimatableBindingsProbe__") { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                if (componentType != typeof(GameObject) && componentType != typeof(Transform)
                    && probe.AddComponent(componentType) == null)
                    return null;
                return AnimationUtility.GetAnimatableBindings(probe, probe)
                    .Any(b => b.type == componentType && !b.isPPtrCurve && b.propertyName == propertyName);
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(probe);
            }
        }

        [McpTool("Author an object-reference animation curve, e.g. sprite-swap on SpriteRenderer.m_Sprite.",
            RequiresApproval = true)]
        public static object SetObjectCurve(
            [McpDescription("Target AnimationClip asset path")] AnimationClip clip,
            [McpDescription("Path from the Animator root. '' = root.")] string relativePath,
            [McpDescription("Component type, e.g. 'SpriteRenderer'")] string componentType,
            [McpDescription("Object-ref property, e.g. 'm_Sprite'")] string propertyName,
            [McpDescription("Keyframes [{time, asset:'<asset path>'}], each resolved via AssetDatabase")] JArray keyframes)
        {
            var type = ToolHelpers.FindType(componentType);
            if (type == null) return ToolError.NotFound("Type", componentType, suggestion: ToolName.Of(typeof(ReflectionTools), nameof(ReflectionTools.ListTypes)));
            if (keyframes == null || keyframes.Count == 0)
                return ToolError.InvalidArgument("keyframes", "empty", hint: "pass [{time, asset}] with >= 1 entry.");

            var kfs = new ObjectReferenceKeyframe[keyframes.Count];
            for (int i = 0; i < keyframes.Count; i++)
            {
                if (!(keyframes[i] is JObject o))
                    return ToolError.InvalidArgument($"keyframes[{i}] must be {{time, asset}}");
                // A key without a time is refused rather than stacked at 0.
                if (o["time"] == null || o["time"].Type == JTokenType.Null)
                    return ToolError.InvalidArgument($"keyframes[{i}] has no time", hint: "every keyframe is {time (seconds), asset}; nothing was written.");
                var assetPath = o["asset"]?.Value<string>();
                var obj = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(assetPath);
                if (obj == null) return ToolError.NotFound("Asset", assetPath ?? "<null>", hint: $"keyframes[{i}].asset did not resolve.");
                kfs[i] = new ObjectReferenceKeyframe { time = o["time"].Value<float>(), value = obj };
            }
            System.Array.Sort(kfs, (x, y) => x.time.CompareTo(y.time));

            var binding = EditorCurveBinding.PPtrCurve(relativePath ?? "", type, propertyName);
            AnimationUtility.SetObjectReferenceCurve(clip, binding, kfs);
            EditorUtility.SetDirty(clip);
            AssetDatabase.SaveAssets();
            return new { clip = clip.name, propertyName, keys = kfs.Length };
        }

        [McpTool("List all curve bindings on an AnimationClip — float curves and object-reference curves, with key counts.")]
        public static object GetClipCurves(AnimationClip clip)
        {
            var floatCurves = AnimationUtility.GetCurveBindings(clip)
                .Select(binding => new
                {
                    path = binding.path,
                    type = binding.type.Name,
                    propertyName = binding.propertyName,
                    keyCount = AnimationUtility.GetEditorCurve(clip, binding)?.length ?? 0
                })
                .ToList();

            var objectReferenceCurves = AnimationUtility.GetObjectReferenceCurveBindings(clip)
                .Select(binding => new
                {
                    path = binding.path,
                    type = binding.type.Name,
                    propertyName = binding.propertyName,
                    keyCount = AnimationUtility.GetObjectReferenceCurve(clip, binding)?.Length ?? 0
                })
                .ToList();

            return new { clip = clip.name, floatCurves, objectReferenceCurves };
        }

        [McpTool("Read back a float curve's keyframes from an AnimationClip binding (relativePath, componentType, propertyName).")]
        public static object GetCurve(
            AnimationClip clip,
            [McpDescription("Path from the Animator root to the animated object. '' = root.")] string relativePath,
            [McpDescription("Component type whose property is animated, e.g. 'Transform'")] string componentType,
            [McpDescription("Serialized property, e.g. 'm_LocalPosition.x'")] string propertyName)
        {
            var type = ToolHelpers.FindType(componentType);
            if (type == null) return ToolError.NotFound("Type", componentType, suggestion: ToolName.Of(typeof(ReflectionTools), nameof(ReflectionTools.ListTypes)));

            var binding = EditorCurveBinding.FloatCurve(relativePath ?? "", type, propertyName);
            var curve = AnimationUtility.GetEditorCurve(clip, binding);
            if (curve == null)
                return ToolError.NotFound("Curve binding", $"{relativePath ?? ""}/{type.Name}.{propertyName}",
                    hint: "use animation_get_clip_curves to list the clip's bindings.");

            return new
            {
                clip = clip.name,
                relativePath = relativePath ?? "",
                componentType = type.Name,
                propertyName,
                preWrapMode = curve.preWrapMode,
                postWrapMode = curve.postWrapMode,
                keys = curve.keys.Select(key => new
                {
                    time = key.time,
                    value = key.value,
                    inTangent = key.inTangent,
                    outTangent = key.outTangent
                }).ToList()
            };
        }

        [McpTool("Add an AnimationEvent to a clip — calls a method by name at a given time during playback.",
            RequiresApproval = true,
            Effect = McpToolEffect.MutatesAdditively)]
        public static object AddEvent(
            [McpDescription("Target AnimationClip asset path")] AnimationClip clip,
            [McpDescription("Time in seconds")] float time,
            [McpDescription("Method name to invoke (on a component of the animated GameObject)")] string functionName,
            [McpDescription("Optional string parameter")] string stringParameter = null,
            [McpDescription("Optional float parameter")] float floatParameter = 0f,
            [McpDescription("Optional int parameter")] int intParameter = 0)
        {
            var events = new System.Collections.Generic.List<AnimationEvent>(AnimationUtility.GetAnimationEvents(clip))
            {
                new AnimationEvent
                {
                    time = time,
                    functionName = functionName,
                    stringParameter = stringParameter ?? "",
                    floatParameter = floatParameter,
                    intParameter = intParameter
                }
            };
            AnimationUtility.SetAnimationEvents(clip, events.ToArray());
            EditorUtility.SetDirty(clip);
            AssetDatabase.SaveAssets();
            return new { clip = clip.name, time, functionName, eventCount = events.Count };
        }

        [McpTool("Remove AnimationEvent(s) from a clip — by function name (removes ALL matching) or by index (removes exactly one). Pass exactly one.",
            RequiresApproval = true)]
        public static object RemoveEvent(
            AnimationClip clip,
            [McpDescription("Remove ALL events with this function name")] string functionName = null,
            [McpDescription("Remove exactly the event at this index (animation_get_clip_info order)")] int? index = null)
        {
            if (functionName == null && index == null)
                return ToolError.InvalidArgument("functionName", "<null>",
                    hint: "pass functionName (removes all matching) or index (removes exactly one).");
            if (functionName != null && index != null)
                return ToolError.InvalidArgument("index", index,
                    hint: "pass functionName OR index, not both.");

            var events = AnimationUtility.GetAnimationEvents(clip);
            List<AnimationEvent> remaining;
            int removed;
            if (index != null)
            {
                if (index.Value < 0 || index.Value >= events.Length)
                    return ToolError.InvalidArgument("index", index.Value,
                        hint: $"clip has {events.Length} event(s).");
                remaining = events.ToList();
                remaining.RemoveAt(index.Value);
                removed = 1;
            }
            else
            {
                remaining = events.Where(e => e.functionName != functionName).ToList();
                removed = events.Length - remaining.Count;
                if (removed == 0)
                    return ToolError.NotFound("AnimationEvent", functionName, suggestion: ToolName.Of(typeof(AnimationTools), nameof(AnimationTools.GetClipInfo)));
            }

            AnimationUtility.SetAnimationEvents(clip, remaining.ToArray());
            EditorUtility.SetDirty(clip);
            AssetDatabase.SaveAssets();
            return new { clip = clip.name, removed, remainingEvents = remaining.Count };
        }
    }
}
