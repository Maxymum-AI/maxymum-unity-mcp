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
    [McpToolGroup("Animation")]
    internal static partial class AnimationTools
    {
        [McpTool("List AnimatorController assets under a folder, sorted by path. Paged: totalCount/truncated say whether more exist; offset/limit walk them.")]
        public static object ListControllers(
            [McpDescription("Folder to search")] string folder = "Assets",
            [McpDescription("Controllers to skip, for paging")] [McpRange(0, int.MaxValue)] int offset = 0,
            [McpDescription("Controllers to return")] [McpRange(1, 1000)] int limit = 200)
        {
            var folderError = ToolError.ValidateSearchFolder(ref folder);
            if (folderError != null) return folderError;

            var paths = AssetDatabase.FindAssets("t:AnimatorController", new[] { folder })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Distinct()
                .OrderBy(p => p, StringComparer.Ordinal)
                .ToList();
            var page = ToolPaging.Page(paths, offset, limit);
            return new
            {
                totalCount = page.TotalCount,
                returned = page.Returned,
                offset = page.Offset,
                truncated = page.Truncated,
                controllers = page.Items.Select(path => new { path, name = System.IO.Path.GetFileNameWithoutExtension(path) }).ToArray(),
            };
        }

        [McpTool("Get states, parameters, and layers of an AnimatorController.")]
        public static object GetControllerInfo(AnimatorController controller)
        {
            var parameters = controller.parameters.Select(param => new
            {
                name = param.name,
                type = param.type,
                defaultFloat = param.defaultFloat,
                defaultInt = param.defaultInt,
                defaultBool = param.defaultBool
            }).ToList();

            var layers = controller.layers.Select(layer => new
            {
                name = layer.name,
                blendingMode = layer.blendingMode,
                defaultWeight = layer.defaultWeight,
                avatarMask = layer.avatarMask == null ? null : new
                {
                    name = layer.avatarMask.name,
                    path = AssetDatabase.GetAssetPath(layer.avatarMask)
                },
                defaultState = layer.stateMachine != null && layer.stateMachine.defaultState != null
                    ? layer.stateMachine.defaultState.name
                    : null,
                states = layer.stateMachine == null
                    ? new List<object>()
                    : AllStates(layer.stateMachine).Select(at => (object)new
                    {
                        // Every state tool takes this path through nested state machines.
                        path = at.Path,
                        name = at.State.name,
                        speed = at.State.speed,
                        tag = at.State.tag,
                        motion = at.State.motion != null ? at.State.motion.name : null,
                        blendTree = at.State.motion is BlendTree bt
                            ? (object)new
                            {
                                blendType = bt.blendType,
                                parameter = bt.blendParameter,
                                childCount = bt.children.Length,
                                // Unity can overwrite the thresholds a blend tree was given, so report them.
                                automaticThresholds = bt.useAutomaticThresholds,
                                children = bt.children.Select(c => (object)new
                                {
                                    motion = c.motion != null ? c.motion.name : null,
                                    threshold = c.threshold,
                                    position = new { x = c.position.x, y = c.position.y }
                                }).ToList()
                            }
                            : null,
                        transitions = at.State.transitions.Select(DescribeTransition).ToList()
                    }).ToList(),
                subStateMachines = layer.stateMachine == null ? new List<string>() : AllMachinePaths(layer.stateMachine).ToList(),
                anyStateTransitions = layer.stateMachine == null
                    ? new List<object>()
                    : layer.stateMachine.anyStateTransitions.Select(DescribeTransition).ToList()
            }).ToList();

            return new
            {
                name = controller.name,
                parameters,
                layers
            };
        }

        static object DescribeTransition(AnimatorStateTransition transition) => new
        {
            destinationState = transition.destinationState != null ? transition.destinationState.name
                : transition.destinationStateMachine != null ? transition.destinationStateMachine.name
                : null,
            conditions = transition.conditions.Select(c => new
            {
                parameter = c.parameter,
                mode = c.mode,
                threshold = c.threshold
            }).ToList(),
            hasExitTime = transition.hasExitTime,
            exitTime = transition.exitTime,
            duration = transition.duration,
            isExit = transition.isExit
        };

        [McpTool("Add a parameter to an AnimatorController.", RequiresApproval = true,
            Effect = McpToolEffect.MutatesAdditively)]
        public static object AddParameter(
            AnimatorController controller,
            [McpDescription("Parameter name")] string paramName,
            [McpDescription("'Float', 'Int', 'Bool', or 'Trigger'")] string paramType)
        {
            if (!Enum.TryParse<AnimatorControllerParameterType>(paramType, true, out var type))
                return ToolError.InvalidArgument("paramType", paramType,
                    allowed: new[] { "Float", "Int", "Bool", "Trigger" });

            // AddParameter makes a taken name unique ("Speed 0"), so a taken name is refused here.
            var existing = controller.parameters.FirstOrDefault(p => p.name == paramName);
            if (existing != null)
                return ToolError.Conflict($"The controller already has a parameter '{paramName}' ({existing.type}).",
                    hint: "use it as it is, remove it first (animation_remove_parameter), or pick another name. Nothing was added.");

            controller.AddParameter(paramName, type);
            EditorUtility.SetDirty(controller);
            return $"Added parameter '{paramName}' ({paramType}) to {AssetDatabase.GetAssetPath(controller)}";
        }

        [McpTool("Remove a parameter from an AnimatorController.", RequiresApproval = true)]
        public static object RemoveParameter(
            AnimatorController controller,
            [McpDescription("Parameter name")] string paramName)
        {
            var param = controller.parameters.FirstOrDefault(p => p.name == paramName);
            if (param == null)
                return ToolError.NotFound("Parameter", paramName, suggestion: ToolName.Of(typeof(AnimationTools), nameof(AnimationTools.GetControllerInfo)));

            controller.RemoveParameter(param);
            EditorUtility.SetDirty(controller);
            return $"Removed parameter '{paramName}' from {AssetDatabase.GetAssetPath(controller)}";
        }

        [McpTool("Create a new empty AnimatorController asset.", RequiresApproval = true, Precheck = nameof(CreateControllerPrecheck),
            Effect = McpToolEffect.MutatesAdditively)]
        public static object CreateController(
            [McpDescription("Asset path, e.g. 'Assets/Animations/NewController.controller'")] string path)
        {
            var precheck = CreateControllerPrecheck(path);
            if (precheck != null) return precheck;

            var missingFolder = AssetFolders.EnsureParentFolder(path);
            if (missingFolder != null) return missingFolder;
            var controller = AnimatorController.CreateAnimatorControllerAtPath(path);
            return $"Created AnimatorController: '{path}'";
        }

        private static McpToolResult CreateControllerPrecheck(string path)
        {
            if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path) != null)
                return ToolError.Conflict($"Cannot create AnimatorController '{path}' — an asset already exists at that path.",
                    hint: "Pick a different path, or asset_delete the existing asset first.");
            return null;
        }

        [McpTool("List AnimationClips under a folder, sorted by path, including each clip inside a model file. Paged: totalCount/truncated say whether more exist; offset/limit walk them.")]
        public static object ListClips(
            [McpDescription("Folder to search")] string folder = "Assets",
            [McpDescription("Clips to skip, for paging")] [McpRange(0, int.MaxValue)] int offset = 0,
            [McpDescription("Clips to return")] [McpRange(1, 1000)] int limit = 200)
        {
            var folderError = ToolError.ValidateSearchFolder(ref folder);
            if (folderError != null) return folderError;

            // List every clip in a model file, not just the first. Unity's hidden __preview__ clips are skipped.
            var clips = AssetDatabase.FindAssets("t:AnimationClip", new[] { folder })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Distinct()
                .OrderBy(p => p, StringComparer.Ordinal)
                .SelectMany(path => AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>()
                    .Where(c => !c.name.StartsWith("__preview__", StringComparison.Ordinal))
                    .OrderBy(c => c.name, StringComparer.Ordinal)
                    .Select(c => (path, clip: c)))
                .ToList();
            var page = ToolPaging.Page(clips, offset, limit);
            return new
            {
                totalCount = page.TotalCount,
                returned = page.Returned,
                offset = page.Offset,
                truncated = page.Truncated,
                clips = page.Items.Select(x => new
                {
                    x.path,
                    name = x.clip.name,
                    length = x.clip.length,
                    frameRate = x.clip.frameRate,
                    isLooping = x.clip.isLooping
                }).ToArray(),
            };
        }

        [McpTool("Get detailed information about an AnimationClip.")]
        public static object GetClipInfo(AnimationClip clip,
            [McpDescription("Curve bindings to skip, for paging")] [McpRange(0, int.MaxValue)] int bindingOffset = 0,
            [McpDescription("Curve bindings to return")] [McpRange(1, 1000)] int bindingLimit = 100)
        {
            // Object reference curves, such as sprite swaps, are only counted here.
            var allBindings = AnimationUtility.GetCurveBindings(clip);
            var bindingPage = ToolPaging.Page(allBindings, bindingOffset, bindingLimit);
            var curveBindings = bindingPage.Items
                .Select(binding => new
                {
                    path = binding.path,
                    propertyName = binding.propertyName,
                    type = binding.type.Name
                })
                .ToList();

            var events = AnimationUtility.GetAnimationEvents(clip)
                .Select(evt => new
                {
                    time = evt.time,
                    functionName = evt.functionName,
                    stringParameter = evt.stringParameter,
                    intParameter = evt.intParameter,
                    floatParameter = evt.floatParameter
                })
                .ToList();

            return new
            {
                name = clip.name,
                length = clip.length,
                frameRate = clip.frameRate,
                isLooping = clip.isLooping,
                isHumanMotion = clip.isHumanMotion,
                legacy = clip.legacy,
                wrapMode = clip.wrapMode,
                curveBindingCount = bindingPage.TotalCount,
                curveBindingOffset = bindingPage.Offset,
                curveBindingsTruncated = bindingPage.Truncated,
                curveBindings,
                objectReferenceCurveCount = AnimationUtility.GetObjectReferenceCurveBindings(clip).Length,
                events
            };
        }

        [McpTool("Set a parameter on a scene Animator (it needs a controller). The value lives in the Animator's runtime state: it is not saved, and entering Play mode resets it; a controller's defaults are not changed.", RequiresApproval = true)]
        public static object SetAnimatorProperty(
            [McpDescription("GameObject with Animator")] Animator animator,
            [McpDescription("Parameter name")] string paramName,
            [McpDescription("Value, parsed per parameter type: a number for Float/Int (a '.' decimal), true/false or 1/0 for Bool; ignored for Trigger")] string value)
        {
            // Without a controller there are no parameters, so say that, not that the name is unknown.
            if (animator.runtimeAnimatorController == null)
                return ToolError.InvalidArgument($"The Animator on '{animator.gameObject.name}' has no controller, so it has no parameters",
                    hint: "assign one first (component_set_property m_Controller).");

            foreach (var param in animator.parameters)
            {
                if (param.name != paramName) continue;

                switch (param.type)
                {
                    case AnimatorControllerParameterType.Float:
                        // Invariant culture, because a comma locale reads "0.5" as 5.
                        if (!float.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f))
                            return ToolError.InvalidArgument("value", value, hint: $"'{paramName}' is a Float: pass a number such as 0.5.");
                        animator.SetFloat(paramName, f);
                        break;
                    case AnimatorControllerParameterType.Int:
                        if (!int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var n))
                            return ToolError.InvalidArgument("value", value, hint: $"'{paramName}' is an Int: pass a whole number.");
                        animator.SetInteger(paramName, n);
                        break;
                    case AnimatorControllerParameterType.Bool:
                        var on = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || value == "1";
                        if (!on && !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase) && value != "0")
                            return ToolError.InvalidArgument("value", value, hint: $"'{paramName}' is a Bool: pass true/false or 1/0.");
                        animator.SetBool(paramName, on);
                        break;
                    case AnimatorControllerParameterType.Trigger:
                        animator.SetTrigger(paramName);
                        break;
                }
                return $"Set {paramName} = {value}";
            }

            return ToolError.NotFound("Animator parameter", paramName,
                hint: $"Call {ToolName.Of(typeof(AnimationTools), nameof(AnimationTools.GetControllerInfo))} on the controller asset for its parameter names.");
        }

        [McpTool("Play an animation state on a scene Animator. Requires Play mode.", RequiresApproval = true)]
        public static object PlayClip(
            [McpDescription("GameObject with Animator")] Animator animator,
            [McpDescription("State name ('Idle') or full path ('Base Layer.Idle')")] string stateName,
            [McpDescription("Layer index. Omit (-1) for the first layer that has the state.")] int layer = -1)
        {
            if (!EditorApplication.isPlaying)
                return ToolError.WrongMode("Play mode", "Edit mode",
                    hint: "call editor_play to enter play mode first.");

            // Animator.Play on a missing state only logs a warning, so check the state first.
            var hash = Animator.StringToHash(stateName);
            if (layer >= animator.layerCount)
                return ToolError.InvalidArgument("layer", layer, hint: $"the Animator has {animator.layerCount} layer(s).");
            var found = layer >= 0
                ? (animator.HasState(layer, hash) ? layer : -1)
                : Enumerable.Range(0, animator.layerCount).Where(l => animator.HasState(l, hash)).DefaultIfEmpty(-1).First();
            if (found < 0)
                return ToolError.NotFound("Animator state", stateName,
                    hint: "animation_get_controller_info on the controller asset lists its states (a state inside a sub-state machine needs its full path).");

            animator.Play(hash, found);
            return $"Playing state: {stateName} (layer {found})";
        }
    }
}
