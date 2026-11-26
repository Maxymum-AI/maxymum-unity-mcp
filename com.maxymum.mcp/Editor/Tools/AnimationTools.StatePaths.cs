// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using UnityEditor.Animations;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Finds states by path through sub-state machines, such as Locomotion/Run. A bare name must match exactly one state in the layer.</summary>
    internal static partial class AnimationTools
    {
        internal struct StateAtPath
        {
            public string Path;
            public AnimatorState State;
            public AnimatorStateMachine Owner;
        }

        internal static IEnumerable<StateAtPath> AllStates(AnimatorStateMachine machine, string prefix = "")
        {
            foreach (var child in machine.states)
                yield return new StateAtPath { Path = prefix + child.state.name, State = child.state, Owner = machine };
            foreach (var sub in machine.stateMachines)
                foreach (var nested in AllStates(sub.stateMachine, prefix + sub.stateMachine.name + "/"))
                    yield return nested;
        }

        internal static IEnumerable<string> AllMachinePaths(AnimatorStateMachine machine, string prefix = "")
        {
            foreach (var sub in machine.stateMachines)
            {
                var path = prefix + sub.stateMachine.name;
                yield return path;
                foreach (var nested in AllMachinePaths(sub.stateMachine, path + "/")) yield return nested;
            }
        }

        static bool TryFindState(AnimatorStateMachine layerRoot, string nameOrPath, string what, out StateAtPath found, out McpToolResult error)
        {
            found = default;
            error = null;
            var matches = AllStates(layerRoot)
                .Where(s => s.Path == nameOrPath || (!nameOrPath.Contains("/") && s.State.name == nameOrPath))
                .ToList();
            if (matches.Count == 1)
            {
                found = matches[0];
                return true;
            }
            error = matches.Count == 0
                ? ToolError.NotFound(what, nameOrPath, suggestion: ToolName.Of(typeof(AnimationTools), nameof(GetControllerInfo)))
                : ToolError.InvalidArgument($"'{nameOrPath}' names states in more than one state machine.",
                    hint: "Pass the state's path instead: " + string.Join(", ", matches.Select(m => $"'{m.Path}'")) + ".");
            return false;
        }

        // Find the machine a new state goes into. An empty path means the layer's own.
        static bool TryFindMachine(AnimatorStateMachine layerRoot, string path, out AnimatorStateMachine machine, out McpToolResult error)
        {
            machine = layerRoot;
            error = null;
            if (string.IsNullOrEmpty(path)) return true;
            foreach (var segment in path.Split('/'))
            {
                var next = machine.stateMachines.FirstOrDefault(c => c.stateMachine.name == segment).stateMachine;
                if (next == null)
                {
                    error = ToolError.NotFound("Sub-state machine", path,
                        suggestion: ToolName.Of(typeof(AnimationTools), nameof(GetControllerInfo)));
                    return false;
                }
                machine = next;
            }
            return true;
        }

        // Equals on a float parameter never fires as meant, so the modes allowed per parameter type
        // are Unity's own rules, as its transition inspector offers them.
        static McpToolResult CheckConditionMode(AnimatorController controller, string parameter, AnimatorConditionMode mode)
        {
            var param = controller.parameters.FirstOrDefault(p => p.name == parameter);
            if (param == null)
                return ToolError.NotFound("Animator parameter", parameter,
                    suggestion: ToolName.Of(typeof(AnimationTools), nameof(AddParameter)));
            string[] allowed;
            switch (param.type)
            {
                case AnimatorControllerParameterType.Bool: allowed = new[] { "If", "IfNot" }; break;
                case AnimatorControllerParameterType.Trigger: allowed = new[] { "If" }; break;
                case AnimatorControllerParameterType.Float: allowed = new[] { "Greater", "Less" }; break;
                default: allowed = new[] { "Greater", "Less", "Equals", "NotEqual" }; break;
            }
            return allowed.Contains(mode.ToString()) ? null
                : ToolError.InvalidArgument("conditionMode", mode.ToString(), allowed: allowed,
                    hint: $"'{parameter}' is a {param.type} parameter.");
        }
    }
}
