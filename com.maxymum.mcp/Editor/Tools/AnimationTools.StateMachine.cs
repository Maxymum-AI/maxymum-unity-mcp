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
    /// <summary>Editing states, transitions and sub-state machines.</summary>
    internal static partial class AnimationTools
    {
        // State machine editing

        [McpTool("Add a state to an AnimatorController layer's state machine, or into one of its sub-state machines.", RequiresApproval = true,
            Effect = McpToolEffect.MutatesAdditively)]
        public static object AddState(
            AnimatorController controller,
            [McpDescription("State name")] string stateName,
            [McpDescription("Layer index. 0 = base layer.")] int layerIndex = 0,
            [McpDescription("Optional AnimationClip to assign as the state's motion")] AnimationClip motionClip = null,
            [McpDescription("Sub-state machine to add it to ('Locomotion' or 'Locomotion/Ground'); omit for the layer's own")] string stateMachinePath = null)
        {
            if (layerIndex < 0 || layerIndex >= controller.layers.Length)
                return ToolError.InvalidArgument("layerIndex", layerIndex,
                    hint: $"controller has {controller.layers.Length} layer(s).");

            if (!TryFindMachine(controller.layers[layerIndex].stateMachine, stateMachinePath, out var sm, out var machineError)) return machineError;
            if (sm.states.Any(s => s.state.name == stateName))
                return ToolError.Conflict($"State '{stateName}' already exists in {(string.IsNullOrEmpty(stateMachinePath) ? $"layer {layerIndex}" : $"'{stateMachinePath}'")}");

            var state = sm.AddState(stateName);
            if (motionClip != null)
                state.motion = motionClip;

            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();

            return new
            {
                state = string.IsNullOrEmpty(stateMachinePath) ? stateName : stateMachinePath + "/" + stateName,
                layer = layerIndex,
                motion = state.motion != null ? AssetDatabase.GetAssetPath(state.motion) : null
            };
        }

        [McpTool("Add a transition between two states (or AnyState→state) in an AnimatorController layer. Optional parameter-based condition.",
            RequiresApproval = true,
            Effect = McpToolEffect.MutatesAdditively)]
        public static object AddTransition(
            AnimatorController controller,
            [McpDescription("Source state name or path. 'AnyState' for AnyState transition.")] string fromState,
            [McpDescription("State name, or its path through sub-state machines ('Locomotion/Run')")] string toState,
            [McpDescription("Layer index")] int layerIndex = 0,
            [McpDescription("Fire at end of source clip")] bool hasExitTime = false,
            [McpDescription("Transition duration (seconds)")] float duration = 0.25f,
            [McpDescription("Optional condition parameter name")] string conditionParam = null,
            [McpDescription("'If', 'IfNot' (Bool, Trigger), 'Greater', 'Less' (Float, Int), 'Equals', 'NotEqual' (Int)")] string conditionMode = "If",
            [McpDescription("Threshold for Greater/Less/Equals/NotEqual")] float conditionThreshold = 0f,
            [McpDescription("Normalized time of the source state at which it may leave, with hasExitTime (0.75 = three quarters through)")] float? exitTime = null,
            [McpDescription("Normalized start time in the destination state")] float offset = 0f)
        {
            if (layerIndex < 0 || layerIndex >= controller.layers.Length)
                return ToolError.InvalidArgument("layerIndex", layerIndex,
                    hint: $"controller has {controller.layers.Length} layer(s).");

            var sm = controller.layers[layerIndex].stateMachine;
            if (!TryFindState(sm, toState, "Destination state", out var destAt, out var destError)) return destError;
            var dest = destAt.State;

            // Check the condition first, or a bad one leaves an unconditional transition behind.
            AnimatorConditionMode mode = default;
            if (!string.IsNullOrEmpty(conditionParam))
            {
                if (!Enum.TryParse<AnimatorConditionMode>(conditionMode, ignoreCase: true, result: out mode))
                    return ToolError.InvalidArgument("conditionMode", conditionMode,
                        allowed: new[] { "If", "IfNot", "Greater", "Less", "Equals", "NotEqual" });
                var modeError = CheckConditionMode(controller, conditionParam, mode);
                if (modeError != null) return modeError;
            }

            AnimatorState src = null;
            if (!string.Equals(fromState, "AnyState", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryFindState(sm, fromState, "Source state", out var srcAt, out var srcError)) return srcError;
                src = srcAt.State;
            }

            AnimatorStateTransition transition;
            if (src == null)
            {
                transition = sm.AddAnyStateTransition(dest);
            }
            else
            {
                transition = src.AddTransition(dest);
            }

            transition.hasExitTime = hasExitTime;
            if (exitTime.HasValue) transition.exitTime = exitTime.Value;
            transition.duration = duration;
            transition.offset = offset;

            if (!string.IsNullOrEmpty(conditionParam))
                transition.AddCondition(mode, conditionThreshold, conditionParam);

            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();

            return new
            {
                from = fromState,
                to = toState,
                duration,
                condition = conditionParam
            };
        }

        [McpTool("Remove a state from an AnimatorController layer's state machine. Transitions referencing it are removed by Unity.",
            RequiresApproval = true)]
        public static object RemoveState(
            AnimatorController controller,
            [McpDescription("State name, or its path through sub-state machines ('Locomotion/Run')")] string stateName,
            [McpDescription("Layer index. 0 = base layer.")] int layerIndex = 0)
        {
            if (layerIndex < 0 || layerIndex >= controller.layers.Length)
                return ToolError.InvalidArgument("layerIndex", layerIndex,
                    hint: $"controller has {controller.layers.Length} layer(s).");

            if (!TryFindState(controller.layers[layerIndex].stateMachine, stateName, "State", out var at, out var error)) return error;
            at.Owner.RemoveState(at.State);
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            return $"Removed state '{stateName}' from layer {layerIndex} of '{controller.name}'";
        }

        [McpTool("Remove transition(s) from a state (or AnyState) in an AnimatorController layer. Pass destinationState to remove ALL transitions to that state, or transitionIndex to remove exactly one.",
            RequiresApproval = true)]
        public static object RemoveTransition(
            AnimatorController controller,
            [McpDescription("Source state name. 'AnyState' for AnyState transitions.")] string fromState,
            [McpDescription("Layer index")] int layerIndex = 0,
            [McpDescription("Remove ALL transitions from fromState to this destination state")] string destinationState = null,
            [McpDescription("Remove exactly the transition at this index in the source's transition list (animation_get_controller_info order)")] int? transitionIndex = null)
        {
            if (layerIndex < 0 || layerIndex >= controller.layers.Length)
                return ToolError.InvalidArgument("layerIndex", layerIndex,
                    hint: $"controller has {controller.layers.Length} layer(s).");
            if (destinationState == null && transitionIndex == null)
                return ToolError.InvalidArgument("destinationState", "<null>",
                    hint: "pass destinationState (removes all transitions to it) or transitionIndex (removes exactly one).");
            if (destinationState != null && transitionIndex != null)
                return ToolError.InvalidArgument("transitionIndex", transitionIndex,
                    hint: "pass destinationState OR transitionIndex, not both.");

            var sm = controller.layers[layerIndex].stateMachine;
            var isAnyState = string.Equals(fromState, "AnyState", StringComparison.OrdinalIgnoreCase);
            AnimatorState src = null;
            AnimatorStateTransition[] transitions;
            if (isAnyState)
            {
                transitions = sm.anyStateTransitions;
            }
            else
            {
                if (!TryFindState(sm, fromState, "Source state", out var srcAt, out var srcError)) return srcError;
                src = srcAt.State;
                transitions = src.transitions;
            }

            List<AnimatorStateTransition> toRemove;
            if (transitionIndex != null)
            {
                if (transitionIndex.Value < 0 || transitionIndex.Value >= transitions.Length)
                    return ToolError.InvalidArgument("transitionIndex", transitionIndex.Value,
                        hint: $"'{fromState}' has {transitions.Length} transition(s).");
                toRemove = new List<AnimatorStateTransition> { transitions[transitionIndex.Value] };
            }
            else
            {
                AnimatorState destinationByPath = null;
                if (destinationState.Contains("/"))
                {
                    if (!TryFindState(sm, destinationState, "Destination state", out var destAt, out var destError)) return destError;
                    destinationByPath = destAt.State;
                }
                toRemove = transitions
                    .Where(t => t.destinationState != null
                                && (destinationByPath != null ? t.destinationState == destinationByPath : t.destinationState.name == destinationState))
                    .ToList();
                if (toRemove.Count == 0)
                    return ToolError.NotFound("Transition", $"{fromState} -> {destinationState}",
                        hint: "use animation_get_controller_info to list the state's transitions.");
            }

            foreach (var transition in toRemove)
            {
                if (isAnyState) sm.RemoveAnyStateTransition(transition);
                else src.RemoveTransition(transition);
            }

            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            return new { from = fromState, removed = toRemove.Count, layer = layerIndex };
        }

        [McpTool("Edit an existing transition: exit time, duration, offset, and (when given) its conditions, which replace the old ones. Pick it by source and destination; transitionIndex chooses among several between the same two states.",
            RequiresApproval = true)]
        public static object SetTransition(
            AnimatorController controller,
            [McpDescription("Source state name or path. 'AnyState' for an AnyState transition.")] string fromState,
            [McpDescription("Destination state name or path")] string toState,
            [McpDescription("Layer index")] int layerIndex = 0,
            [McpDescription("Which of several transitions between the same two states (0-based)")] int transitionIndex = 0,
            [McpDescription("Fire at the source's exit time")] bool? hasExitTime = null,
            [McpDescription("Normalized exit time of the source state")] float? exitTime = null,
            [McpDescription("Transition duration (seconds)")] float? duration = null,
            [McpDescription("Normalized start time in the destination state")] float? offset = null,
            [McpDescription("Replaces every condition: [{parameter, mode, threshold?}]; [] removes them all; omit to keep them")] JArray conditions = null)
        {
            if (layerIndex < 0 || layerIndex >= controller.layers.Length)
                return ToolError.InvalidArgument("layerIndex", layerIndex,
                    hint: $"controller has {controller.layers.Length} layer(s).");
            var sm = controller.layers[layerIndex].stateMachine;
            if (!TryFindState(sm, toState, "Destination state", out var destAt, out var destError)) return destError;

            AnimatorStateTransition[] candidates;
            if (string.Equals(fromState, "AnyState", StringComparison.OrdinalIgnoreCase))
                candidates = sm.anyStateTransitions;
            else
            {
                if (!TryFindState(sm, fromState, "Source state", out var srcAt, out var srcError)) return srcError;
                candidates = srcAt.State.transitions;
            }
            var between = candidates.Where(t => t.destinationState == destAt.State).ToList();
            if (between.Count == 0)
                return ToolError.NotFound("Transition", $"{fromState} -> {toState}",
                    suggestion: ToolName.Of(typeof(AnimationTools), nameof(AnimationTools.GetControllerInfo)));
            if (transitionIndex < 0 || transitionIndex >= between.Count)
                return ToolError.InvalidArgument("transitionIndex", transitionIndex,
                    hint: $"There are {between.Count} transition(s) from '{fromState}' to '{toState}'.");

            // Every condition is checked before anything changes.
            var parsed = new List<(string parameter, AnimatorConditionMode mode, float threshold)>();
            if (conditions != null)
            {
                foreach (var token in conditions)
                {
                    var parameter = token?["parameter"]?.Value<string>();
                    var modeText = token?["mode"]?.Value<string>();
                    if (string.IsNullOrEmpty(parameter) || !Enum.TryParse<AnimatorConditionMode>(modeText ?? "", true, out var mode))
                        return ToolError.InvalidArgument("conditions", token?.ToString(Newtonsoft.Json.Formatting.None),
                            hint: "Each condition is {parameter, mode, threshold?}; mode is If, IfNot, Greater, Less, Equals or NotEqual.");
                    var modeError = CheckConditionMode(controller, parameter, mode);
                    if (modeError != null) return modeError;
                    parsed.Add((parameter, mode, token["threshold"]?.Value<float>() ?? 0f));
                }
            }

            var transition = between[transitionIndex];
            if (hasExitTime.HasValue) transition.hasExitTime = hasExitTime.Value;
            if (exitTime.HasValue) transition.exitTime = exitTime.Value;
            if (duration.HasValue) transition.duration = duration.Value;
            if (offset.HasValue) transition.offset = offset.Value;
            if (conditions != null)
            {
                foreach (var old in transition.conditions.ToArray()) transition.RemoveCondition(old);
                foreach (var c in parsed) transition.AddCondition(c.mode, c.threshold, c.parameter);
            }

            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            return DescribeTransition(transition);
        }

        [McpTool("Set the default (entry) state of the state machine a state is in: the layer's own, or a sub-state machine's.",
            RequiresApproval = true)]
        public static object SetDefaultState(
            AnimatorController controller,
            [McpDescription("State name, or its path through sub-state machines ('Locomotion/Run')")] string stateName,
            [McpDescription("Layer index. 0 = base layer.")] int layerIndex = 0)
        {
            if (layerIndex < 0 || layerIndex >= controller.layers.Length)
                return ToolError.InvalidArgument("layerIndex", layerIndex,
                    hint: $"controller has {controller.layers.Length} layer(s).");

            if (!TryFindState(controller.layers[layerIndex].stateMachine, stateName, "State", out var at, out var error)) return error;
            at.Owner.defaultState = at.State;
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            return $"Set default state of layer {layerIndex} to '{stateName}'";
        }

        [McpTool("Add an empty sub-state machine to an AnimatorController layer's state machine.",
            RequiresApproval = true,
            Effect = McpToolEffect.MutatesAdditively)]
        public static object AddSubStateMachine(
            AnimatorController controller,
            [McpDescription("Sub-state machine name")] string name,
            [McpDescription("Layer index. 0 = base layer.")] int layerIndex = 0,
            [McpDescription("Sub-state machine to add it inside; omit for the layer's own")] string stateMachinePath = null)
        {
            if (layerIndex < 0 || layerIndex >= controller.layers.Length)
                return ToolError.InvalidArgument("layerIndex", layerIndex,
                    hint: $"controller has {controller.layers.Length} layer(s).");

            if (!TryFindMachine(controller.layers[layerIndex].stateMachine, stateMachinePath, out var sm, out var machineError)) return machineError;
            if (sm.stateMachines.Any(c => c.stateMachine.name == name))
                return ToolError.Conflict($"Sub-state machine '{name}' already exists in layer {layerIndex}");

            // AddStateMachine saves the sub-asset itself on a persisted controller.
            sm.AddStateMachine(name);
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            return new { stateMachine = name, layer = layerIndex };
        }

        [McpTool("Create a blend-tree state in an AnimatorController layer — blends child motions driven by float parameter(s). Missing blend parameters are auto-created as floats.",
            RequiresApproval = true,
            Effect = McpToolEffect.MutatesAdditively)]
        public static object AddBlendTree(
            AnimatorController controller,
            [McpDescription("Name for the blend-tree state")] string stateName,
            [McpDescription("'Simple1D', 'SimpleDirectional2D', 'FreeformDirectional2D', or 'FreeformCartesian2D'")] string blendType = "Simple1D",
            [McpDescription("Float parameter driving the blend (X axis for 2D). Auto-created if missing.")] string blendParameter = "Blend",
            [McpDescription("Second float parameter (Y axis), required for 2D blend types. Auto-created if missing.")] string blendParameterY = null,
            [McpDescription("Child motions [{motion:'<clip asset path>', threshold? (1D), position?:{x,y} (2D), timeScale?}]")] JArray children = null,
            [McpDescription("Layer index. 0 = base layer.")] int layerIndex = 0)
        {
            if (layerIndex < 0 || layerIndex >= controller.layers.Length)
                return ToolError.InvalidArgument("layerIndex", layerIndex,
                    hint: $"controller has {controller.layers.Length} layer(s).");

            if (!Enum.TryParse<BlendTreeType>(blendType, ignoreCase: true, out var type)
                || type == BlendTreeType.Direct)
                return ToolError.InvalidArgument("blendType", blendType,
                    allowed: new[] { "Simple1D", "SimpleDirectional2D", "FreeformDirectional2D", "FreeformCartesian2D" });

            var is2D = type != BlendTreeType.Simple1D;
            if (is2D && string.IsNullOrEmpty(blendParameterY))
                return ToolError.InvalidArgument("blendParameterY", "<null>",
                    hint: $"2D blend type '{type}' needs a Y-axis parameter.");

            var sm = controller.layers[layerIndex].stateMachine;
            if (sm.states.Any(s => s.state.name == stateName))
                return ToolError.Conflict($"State '{stateName}' already exists in layer {layerIndex}");

            // Check every child first, so a bad path leaves no half built blend tree.
            var childMotions = new List<(Motion motion, float threshold, Vector2 position, float? timeScale)>();
            // Whether any threshold was given, since a missing one defaults to its index.
            var explicitThresholds = false;
            if (children != null)
            {
                for (int i = 0; i < children.Count; i++)
                {
                    if (!(children[i] is JObject o))
                        return ToolError.InvalidArgument($"children[{i}] must be {{motion, threshold?/position?, timeScale?}}");
                    var motionPath = o["motion"]?.Value<string>();
                    var motion = AssetDatabase.LoadAssetAtPath<Motion>(motionPath);
                    if (motion == null)
                        return ToolError.NotFound("Motion asset", motionPath ?? "<null>",
                            hint: $"children[{i}].motion did not resolve to an AnimationClip/BlendTree asset path.");
                    if (o["threshold"] != null) explicitThresholds = true;
                    var threshold = o["threshold"]?.Value<float>() ?? i;
                    var position = o["position"] is JObject p
                        ? new Vector2(p["x"]?.Value<float>() ?? 0f, p["y"]?.Value<float>() ?? 0f)
                        : Vector2.zero;
                    childMotions.Add((motion, threshold, position, o["timeScale"]?.Value<float>()));
                }
            }

            var createdParameters = new List<string>();
            EnsureFloatParameter(controller, blendParameter, createdParameters);
            if (is2D) EnsureFloatParameter(controller, blendParameterY, createdParameters);
            var hadDefaultBlendParam = controller.parameters.Any(p => p.name == "Blend");

            // Also adds the BlendTree as a sub-asset of the controller.
            var state = controller.CreateBlendTreeInController(stateName, out var tree, layerIndex);
            tree.blendType = type;
            tree.blendParameter = blendParameter;
            if (is2D) tree.blendParameterY = blendParameterY;

            // CreateBlendTreeInController adds a float parameter named Blend, so drop it when the caller named another.
            if (!hadDefaultBlendParam && blendParameter != "Blend" && blendParameterY != "Blend")
            {
                var stray = controller.parameters.FirstOrDefault(p => p.name == "Blend");
                if (stray != null) controller.RemoveParameter(stray);
            }

            // Must come before AddChild. While useAutomaticThresholds is on, which is the default,
            // Unity spreads every threshold evenly over 0 to 1 after each add.
            if (type == BlendTreeType.Simple1D && explicitThresholds)
                tree.useAutomaticThresholds = false;

            foreach (var child in childMotions)
            {
                if (type == BlendTreeType.Simple1D) tree.AddChild(child.motion, child.threshold);
                else tree.AddChild(child.motion, child.position);
            }

            // AddChild takes no timeScale, so set it on the children array afterwards.
            if (childMotions.Any(c => c.timeScale.HasValue))
            {
                var kids = tree.children;
                for (int i = 0; i < kids.Length && i < childMotions.Count; i++)
                    if (childMotions[i].timeScale.HasValue)
                        kids[i].timeScale = childMotions[i].timeScale.Value;
                tree.children = kids;
            }

            EditorUtility.SetDirty(tree);
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();

            return new
            {
                state = state.name,
                layer = layerIndex,
                blendType = type,
                blendParameter,
                blendParameterY = is2D ? blendParameterY : null,
                childCount = tree.children.Length,
                automaticThresholds = tree.useAutomaticThresholds,
                // Read back from the asset, since Unity can replace a threshold it accepted.
                children = tree.children.Select(c => (object)new
                {
                    motion = c.motion != null ? AssetDatabase.GetAssetPath(c.motion) : null,
                    threshold = c.threshold,
                    position = new { x = c.position.x, y = c.position.y },
                    timeScale = c.timeScale
                }).ToList(),
                createdParameters
            };
        }

        static void EnsureFloatParameter(AnimatorController controller, string name, List<string> created)
        {
            if (controller.parameters.Any(p => p.name == name)) return;
            controller.AddParameter(name, AnimatorControllerParameterType.Float);
            created.Add(name);
        }

        [McpTool("Add a StateMachineBehaviour subclass to a state. Type must exist in user code.",
            RequiresApproval = true,
            Effect = McpToolEffect.MutatesAdditively)]
        public static object AddStateBehaviour(
            AnimatorController controller,
            [McpDescription("State name, or its path through sub-state machines ('Locomotion/Run')")] string stateName,
            [McpDescription("StateMachineBehaviour subclass type name (with namespace)")] string behaviourType,
            [McpDescription("Layer index")] int layerIndex = 0)
        {
            if (layerIndex < 0 || layerIndex >= controller.layers.Length)
                return ToolError.InvalidArgument("layerIndex", layerIndex,
                    hint: $"controller has {controller.layers.Length} layer(s).");

            if (!TryFindState(controller.layers[layerIndex].stateMachine, stateName, "State", out var at, out var stateError)) return stateError;
            var state = at.State;

            var type = ToolHelpers.FindType(behaviourType);
            if (type == null)
                return ToolError.NotFound("Type", behaviourType,
                    hint: $"Call {ToolName.Of(typeof(ReflectionTools), nameof(ReflectionTools.FindSubclasses))} with typeName 'StateMachineBehaviour' for the behaviour types that exist.");
            if (!typeof(StateMachineBehaviour).IsAssignableFrom(type))
                return ToolError.InvalidArgument("behaviourType", behaviourType,
                    hint: "type must inherit from UnityEngine.StateMachineBehaviour");

            state.AddStateMachineBehaviour(type);
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();

            return $"Added {type.Name} to state '{stateName}'";
        }

        [McpTool("Create a new AvatarMask asset. Limits an Animator layer to a subset of body parts.", RequiresApproval = true, Precheck = nameof(CreateAvatarMaskPrecheck),
            Effect = McpToolEffect.MutatesAdditively)]
        public static object CreateAvatarMask(
            [McpDescription("Asset path, e.g. 'Assets/Anim/UpperBody.mask'")] string path,
            [McpDescription("Comma-separated body parts: 'Root', 'Body', 'Head', 'LeftLeg', 'RightLeg', 'LeftArm', 'RightArm', 'LeftFingers', 'RightFingers', 'LeftFootIK', 'RightFootIK', 'LeftHandIK', 'RightHandIK'. Empty = all enabled.")] string enabledBodyParts = null)
        {
            var precheck = CreateAvatarMaskPrecheck(path, enabledBodyParts);
            if (precheck != null) return precheck;

            var mask = new AvatarMask();
            var enabled = new System.Collections.Generic.HashSet<string>(ParseBodyParts(enabledBodyParts, out _));

            for (AvatarMaskBodyPart part = AvatarMaskBodyPart.Root; part < AvatarMaskBodyPart.LastBodyPart; part++)
            {
                var on = enabled.Count == 0 || enabled.Contains(part.ToString());
                mask.SetHumanoidBodyPartActive(part, on);
            }

            var missingFolder = AssetFolders.EnsureParentFolder(path);
            if (missingFolder != null) return missingFolder;
            AssetDatabase.CreateAsset(mask, path);
            AssetDatabase.SaveAssets();

            return new
            {
                assetPath = path,
                enabledParts = enabled.Count == 0 ? "all" : string.Join(",", enabled)
            };
        }

        // Match body part names case insensitively and report unknown ones, which would otherwise stay off silently.
        private static string[] ParseBodyParts(string enabledBodyParts, out string[] unknown)
        {
            var names = Enum.GetNames(typeof(AvatarMaskBodyPart)).Where(n => n != nameof(AvatarMaskBodyPart.LastBodyPart)).ToArray();
            var given = (enabledBodyParts ?? "").Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
            unknown = given.Where(g => !names.Any(n => string.Equals(n, g, StringComparison.OrdinalIgnoreCase))).ToArray();
            return given.Select(g => names.FirstOrDefault(n => string.Equals(n, g, StringComparison.OrdinalIgnoreCase)))
                .Where(n => n != null).Distinct().ToArray();
        }

        private static McpToolResult CreateAvatarMaskPrecheck(string path, string enabledBodyParts)
        {
            ParseBodyParts(enabledBodyParts, out var unknown);
            if (unknown.Length > 0)
                return ToolError.InvalidArgument("enabledBodyParts", string.Join(", ", unknown),
                    allowed: Enum.GetNames(typeof(AvatarMaskBodyPart)).Where(n => n != nameof(AvatarMaskBodyPart.LastBodyPart)),
                    hint: "nothing was created.");
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".mask", StringComparison.OrdinalIgnoreCase))
                return ToolError.InvalidArgument("path", path, hint: "must end with '.mask'");
            if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path) != null)
                return ToolError.Conflict($"Cannot create AvatarMask '{path}' — an asset already exists at that path.",
                    hint: "Pick a different path, or asset_delete the existing asset first.");
            return null;
        }
    }
}
