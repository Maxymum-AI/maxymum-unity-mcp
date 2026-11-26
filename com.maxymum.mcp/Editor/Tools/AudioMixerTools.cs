// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Linq;
using System.Reflection;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Audio;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Tools that read and edit AudioMixer assets. Mixer values apply only in play mode.</summary>
    [McpToolGroup("AudioMixer")]
    internal static class AudioMixerTools
    {
        // Tools

        [McpTool("List all AudioMixer assets in the project.")]
        public static object List()
        {
            var mixers = AssetDatabase.FindAssets("t:AudioMixer")
                .Select(guid =>
                {
                    var path = AssetDatabase.GUIDToAssetPath(guid);
                    return new
                    {
                        assetPath = path,
                        name = System.IO.Path.GetFileNameWithoutExtension(path),
                        guid = guid
                    };
                })
                .ToArray();
            return new
            {
                count = mixers.Length,
                mixers = mixers
            };
        }

        [McpTool("Return groups, snapshots, and exposed parameter names for an AudioMixer asset.")]
        public static object GetInfo(AudioMixer mixer)
        {
            var all = mixer.FindMatchingGroups("");
            var paths = GroupPaths(mixer, all);
            var groups = all
                .Select(g =>
                {
                    paths.TryGetValue(g, out var path);
                    var cut = path?.LastIndexOf('/') ?? -1;
                    return new
                    {
                        name = g.name,
                        parent = cut > 0 ? path.Substring(path.LastIndexOf('/', cut - 1) + 1, cut - path.LastIndexOf('/', cut - 1) - 1) : null,
                        path,
                        // audioGroup holds the owning mixer's name, not the group's.
                        audioGroup = g.audioMixer != null ? g.audioMixer.name : null
                    };
                })
                .ToArray();

            // AudioMixer finds a snapshot only by name, so read the full lists through SerializedObject.
            var snapshots = new System.Collections.Generic.List<string>();
            var exposed = new System.Collections.Generic.List<string>();
            try
            {
                var so = new SerializedObject(mixer);
                var snapshotsProp = so.FindProperty("m_Snapshots");
                if (snapshotsProp != null && snapshotsProp.isArray)
                {
                    for (int i = 0; i < snapshotsProp.arraySize; i++)
                    {
                        var elem = snapshotsProp.GetArrayElementAtIndex(i).objectReferenceValue;
                        if (elem != null) snapshots.Add(elem.name);
                    }
                }
                var exposedProp = so.FindProperty("m_ExposedParameters");
                if (exposedProp != null && exposedProp.isArray)
                {
                    for (int i = 0; i < exposedProp.arraySize; i++)
                    {
                        var elem = exposedProp.GetArrayElementAtIndex(i);
                        var nameProp = elem.FindPropertyRelative("name");
                        if (nameProp != null) exposed.Add(nameProp.stringValue);
                    }
                }
            }
            catch { /* The serialized layout differs across Unity versions. */ }

            return new
            {
                assetPath = AssetDatabase.GetAssetPath(mixer),
                name = mixer.name,
                groupCount = groups.Length,
                groups = groups,
                snapshots = snapshots.ToArray(),
                exposedParameters = exposed.ToArray()
            };
        }

        [McpTool("Set an exposed float parameter on an AudioMixer (e.g. routed Volume in dB). Play mode only: Unity applies mixer values only while playing. audiomixer_clear_float hands the parameter back to the snapshots.",
            RequiresApproval = true)]
        public static object SetFloat(
            AudioMixer mixer,
            [McpDescription("Exposed parameter name")] string parameterName,
            [McpDescription("Value, e.g. -80..0 for volume in dB")] float value)
        {
            // In edit mode SetFloat fails even for an exposed parameter, so GetFloat tells the wrong mode apart from a missing name.
            if (!Application.isPlaying && mixer.GetFloat(parameterName, out _))
                return ToolError.WrongMode("play mode", "edit mode",
                    hint: "Unity applies mixer values only while playing. Call editor_play first, or change the "
                        + "snapshot's value in the Audio Mixer window to keep it outside play mode.");
            if (!mixer.SetFloat(parameterName, value))
                return ToolError.NotFound("Exposed parameter", parameterName,
                    hint: $"Only exposed parameters can be set (expose one in the Audio Mixer window). Call {ToolName.Of(typeof(AudioMixerTools), nameof(AudioMixerTools.GetInfo))} for the exposed ones.");
            return new
            {
                parameter = parameterName,
                value = value
            };
        }

        [McpTool("Clear a value set with audiomixer_set_float, so the exposed parameter follows the mixer's snapshots again.",
            RequiresApproval = true)]
        public static object ClearFloat(
            AudioMixer mixer,
            [McpDescription("Exposed parameter name")] string parameterName)
        {
            if (!mixer.ClearFloat(parameterName))
                return ToolError.NotFound("Exposed parameter", parameterName,
                    suggestion: ToolName.Of(typeof(AudioMixerTools), nameof(AudioMixerTools.GetInfo)));
            mixer.GetFloat(parameterName, out var value);
            return new
            {
                parameter = parameterName,
                value = value
            };
        }

        [McpTool("Read the current value of an exposed float parameter on an AudioMixer.")]
        public static object GetFloat(
            AudioMixer mixer,
            [McpDescription("Exposed parameter name")] string parameterName)
        {
            if (!mixer.GetFloat(parameterName, out var value))
                return ToolError.NotFound("Exposed parameter", parameterName,
                    suggestion: ToolName.Of(typeof(AudioMixerTools), nameof(AudioMixerTools.GetInfo)));
            return new
            {
                parameter = parameterName,
                value = value
            };
        }

        [McpTool("Transition an AudioMixer to a named snapshot over the given duration. Requires play mode for audible effect.",
            RequiresApproval = true)]
        public static object TransitionSnapshot(
            AudioMixer mixer,
            [McpDescription("Snapshot name")] string snapshotName,
            [McpDescription("Transition time (seconds)")] [McpRange(0f, 60f)] float timeToReach = 0f)
        {
            var snap = mixer.FindSnapshot(snapshotName);
            if (snap == null)
                return ToolError.NotFound("Snapshot", snapshotName, suggestion: ToolName.Of(typeof(AudioMixerTools), nameof(AudioMixerTools.GetInfo)));
            snap.TransitionTo(timeToReach);
            return $"Transitioning to '{snapshotName}' over {timeToReach}s";
        }

        // Authoring
        // Unity has no public API to create a mixer, add a group or expose a parameter. ObjectFactory.CreateInstance throws and ProjectWindowUtil.CreateAudioMixer is private.
        // So these tools call the internal AudioMixerController through reflection, and a missing member returns an Unsupported error.

        const string k_controllerTypeName = "UnityEditor.Audio.AudioMixerController";

        [McpTool("Create a new AudioMixer asset. Uses the internal mixer-controller API via reflection — may be Unsupported on some Unity versions (create the .mixer via the Project window then use the other tools).",
            RequiresApproval = true,
            Effect = McpToolEffect.MutatesAdditively)]
        public static object Create(
            [McpDescription("Asset path ending in '.mixer', e.g. 'Assets/Audio/MainMixer.mixer'")] string path)
        {
            if (string.IsNullOrEmpty(path))
                return ToolError.InvalidArgument("path is empty");
            if (!path.EndsWith(".mixer", StringComparison.OrdinalIgnoreCase))
                path += ".mixer";
            if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path) != null)
                return ToolError.Conflict($"An asset already exists at '{path}'.",
                    hint: "Pick a different path or delete the existing asset first.");

            var controllerType = ResolveControllerType();
            if (controllerType == null)
                return UnsupportedController();

            var create = controllerType.GetMethod("CreateMixerControllerAtPath",
                BindingFlags.Public | BindingFlags.Static,
                null, new[] { typeof(string) }, null);
            if (create == null)
                return ToolError.UnsupportedVersion("Unity", "AudioMixerController.CreateMixerControllerAtPath is missing.",
                    hint: "Ask the user to create the mixer in the Project window (Create > Audio Mixer).");

            var controller = create.Invoke(null, new object[] { path }) as UnityEngine.Object;
            if (controller == null)
                return ToolError.UnityRefused($"Unity did not create the mixer at '{path}'.");

            AssetDatabase.SaveAssets();
            AssetDatabase.ImportAsset(path);
            return new
            {
                assetPath = path,
                guid = AssetDatabase.AssetPathToGUID(path)
            };
        }

        [McpTool("Add an AudioMixerGroup to a mixer, optionally under a named parent group. Internal API via reflection — may be Unsupported (add groups via the Audio Mixer window).",
            RequiresApproval = true,
            Effect = McpToolEffect.MutatesAdditively)]
        public static object AddGroup(
            AudioMixer mixer,
            [McpDescription("New group name")] string groupName,
            [McpDescription("Parent group name. Omit to attach under the master group.")] string parentGroupName = null)
        {
            if (string.IsNullOrEmpty(groupName))
                return ToolError.InvalidArgument("groupName is empty");

            // In the editor every AudioMixer is an AudioMixerController.
            var controllerType = ResolveControllerType();
            if (controllerType == null || !controllerType.IsInstanceOfType(mixer))
                return UnsupportedController();

            if (mixer.FindMatchingGroups(string.Empty).Any(g => g != null && g.name == groupName))
                return ToolError.Conflict($"Group '{groupName}' already exists in '{mixer.name}'.");

            object parentGroup;
            if (string.IsNullOrEmpty(parentGroupName))
            {
                var masterProp = controllerType.GetProperty("masterGroup",
                    BindingFlags.Public | BindingFlags.Instance);
                parentGroup = masterProp?.GetValue(mixer);
                if (parentGroup == null)
                    return ToolError.UnsupportedVersion("Unity", "AudioMixerController.masterGroup is missing.",
                        hint: "Ask the user to add the group in the Audio Mixer window.");
            }
            else
            {
                var matchedGroup = mixer.FindMatchingGroups(parentGroupName)
                    .FirstOrDefault(g => g != null && g.name == parentGroupName);
                if (matchedGroup == null)
                    return ToolError.NotFound("Parent group", parentGroupName, suggestion: ToolName.Of(typeof(AudioMixerTools), nameof(AudioMixerTools.GetInfo)));
                parentGroup = matchedGroup; // Every AudioMixerGroup here is an AudioMixerGroupController.
            }

            // Check AddChildToParent first, since CreateNewGroup records no Undo and an unplaced group would stay.
            if (FindMethod(controllerType, "AddChildToParent", new[] { parentGroup.GetType(), parentGroup.GetType() }) == null)
                return ToolError.UnsupportedVersion("Unity", "AudioMixerController.AddChildToParent is missing.",
                    hint: "Ask the user to add the group in the Audio Mixer window.");

            // The bool argument of CreateNewGroup is storeUndo.
            var createGroup = FindMethod(controllerType, "CreateNewGroup",
                new[] { typeof(string), typeof(bool) }) ??
                FindMethod(controllerType, "CreateNewGroup", new[] { typeof(string) });
            if (createGroup == null)
                return ToolError.UnsupportedVersion("Unity", "AudioMixerController.CreateNewGroup is missing.",
                    hint: "Ask the user to add the group in the Audio Mixer window.");

            var createArgs = createGroup.GetParameters().Length == 2
                ? new object[] { groupName, false }
                : new object[] { groupName };
            var newGroup = createGroup.Invoke(mixer, createArgs);
            if (newGroup == null)
                return ToolError.UnityRefused($"Unity did not create the group '{groupName}'.");

            var attachErr = AttachGroup(controllerType, mixer, newGroup, parentGroup);
            if (attachErr != null) return attachErr;

            EditorUtility.SetDirty(mixer);
            AssetDatabase.SaveAssets();
            return new
            {
                mixer = mixer.name,
                group = groupName,
                parent = parentGroupName ?? "Master"
            };
        }

        [McpTool("Expose a group's Volume or Pitch as a named mixer parameter (so audiomixer_set_float can drive it). Internal API via reflection — may be Unsupported (expose via the Audio Mixer window).",
            RequiresApproval = true)]
        public static object ExposeParameter(
            AudioMixer mixer,
            [McpDescription("Group whose parameter to expose")] string groupName,
            [McpDescription("'Volume' or 'Pitch'")] string parameterType,
            [McpDescription("Exposed parameter name used with audiomixer_set_float / audiomixer_get_float")] string exposedName)
        {
            if (string.IsNullOrEmpty(exposedName))
                return ToolError.InvalidArgument("exposedName is empty");
            if (parameterType != "Volume" && parameterType != "Pitch")
                return ToolError.InvalidArgument("parameterType", parameterType,
                    allowed: new[] { "Volume", "Pitch" });

            var controllerType = ResolveControllerType();
            if (controllerType == null || !controllerType.IsInstanceOfType(mixer))
                return UnsupportedController();

            var group = mixer.FindMatchingGroups(groupName)
                .FirstOrDefault(g => g != null && g.name == groupName);
            if (group == null)
                return ToolError.NotFound("Group", groupName, suggestion: ToolName.Of(typeof(AudioMixerTools), nameof(AudioMixerTools.GetInfo)));

            // Every member used here is internal to Unity, and a miss returns Unsupported.
            // AddExposedParameter picks its own name, so the entry is renamed afterwards.
            var groupType = group.GetType();
            var guidMethodName = parameterType == "Volume" ? "GetGUIDForVolume" : "GetGUIDForPitch";
            var guidMethod = groupType.GetMethod(guidMethodName,
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic,
                null, Type.EmptyTypes, null);
            if (guidMethod == null)
                return ToolError.UnsupportedVersion("Unity", $"AudioMixerGroupController.{guidMethodName} is missing.",
                    hint: "Ask the user to expose it in the Audio Mixer window (right-click the slider > Expose).");

            var guid = guidMethod.Invoke(group, null);

            // Exposing a GUID twice throws inside Unity.
            if (IsGuidExposed(controllerType, mixer, guid))
                return ToolError.Conflict($"{parameterType} of '{groupName}' is already exposed on this mixer.",
                    hint: "audiomixer_get_info lists exposed parameters; pick a different group/parameter.");

            var pathType = ResolveType("UnityEditor.Audio.AudioGroupParameterPath");
            var paramPathBase = ResolveType("UnityEditor.Audio.AudioParameterPath");
            if (pathType == null || paramPathBase == null)
                return ToolError.UnsupportedVersion("Unity", "UnityEditor.Audio.AudioGroupParameterPath is missing.",
                    hint: "Ask the user to expose it in the Audio Mixer window (right-click the slider > Expose).");

            var pathCtor = pathType.GetConstructor(new[] { groupType, guid.GetType() })
                ?? pathType.GetConstructors().FirstOrDefault(c => c.GetParameters().Length == 2);
            if (pathCtor == null)
                return ToolError.UnsupportedVersion("Unity", "The AudioGroupParameterPath(group, guid) constructor is missing.",
                    hint: "Ask the user to expose it in the Audio Mixer window (right-click the slider > Expose).");

            var add = FindMethod(controllerType, "AddExposedParameter", new[] { paramPathBase });
            if (add == null)
                return ToolError.UnsupportedVersion("Unity", "AudioMixerController.AddExposedParameter is missing.",
                    hint: "Ask the user to expose it in the Audio Mixer window (right-click the slider > Expose).");

            var path = pathCtor.Invoke(new[] { group, guid });
            add.Invoke(mixer, new[] { path });

            var renamed = SetExposedParameterName(controllerType, mixer, guid, exposedName);

            EditorUtility.SetDirty(mixer);
            AssetDatabase.SaveAssets();
            // Report the name the mixer holds, since the rename can fail.
            var actual = ExposedNameFor(controllerType, mixer, guid) ?? (renamed ? exposedName : null);
            return new
            {
                mixer = mixer.name,
                group = groupName,
                parameterType,
                exposedName = actual,
                requestedName = exposedName,
                renamed = renamed && actual == exposedName
                    ? "ok"
                    : $"not renamed: Unity named it '{actual}'; use that name, or rename it in the Audio Mixer window"
            };
        }

        // Authoring helpers

        static Type ResolveControllerType()
        {
            return ResolveType(k_controllerTypeName);
        }

        // The internal audio types live in UnityEditor.dll beside AudioImporter, not in the module that owns AudioMixer.
        static Type ResolveType(string fullName)
        {
            return typeof(AudioImporter).Assembly.GetType(fullName)
                ?? ToolHelpers.FindType(fullName);
        }

        static McpToolResult UnsupportedController()
        {
            return ToolError.UnsupportedVersion("Unity", "UnityEditor.Audio.AudioMixerController is missing.",
                hint: "Ask the user to make the change in the Audio Mixer window or the Project window.");
        }

        static MethodInfo FindMethod(Type type, string name, Type[] paramTypes)
        {
            return type.GetMethod(name,
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static,
                null, paramTypes, null);
        }

        static McpToolResult AttachGroup(Type controllerType, AudioMixer mixer, object newGroup, object parentGroup)
        {
            // Child and parent share the AudioMixerGroupController type.
            var groupCtrlType = newGroup.GetType();
            var addChild = FindMethod(controllerType, "AddChildToParent",
                new[] { groupCtrlType, groupCtrlType });
            if (addChild != null)
            {
                addChild.Invoke(mixer, new[] { newGroup, parentGroup });

                // This throws on a new mixer with no view yet. It only affects the mixer window, so ignore that.
                var addToView = FindMethod(controllerType, "AddGroupToCurrentView", new[] { groupCtrlType });
                if (addToView != null)
                {
                    try { addToView.Invoke(mixer, new[] { newGroup }); }
                    catch (Exception) { }
                }
                return null;
            }

            return ToolError.Unsupported(
                "The group was made, but this Unity version could not place it under its parent group.",
                hint: "AudioMixerController.AddChildToParent is missing. Ask the user to drag the group under its parent in the Audio Mixer window.");
        }

        // A reflection miss returns false and lets the add go ahead.
        static bool IsGuidExposed(Type controllerType, AudioMixer mixer, object guid)
        {
            var arr = ReadExposedParameters(controllerType, mixer);
            if (arr == null) return false;
            foreach (var entry in arr)
            {
                if (entry == null) continue;
                var entryGuid = entry.GetType().GetField("guid")?.GetValue(entry);
                if (entryGuid != null && entryGuid.Equals(guid)) return true;
            }
            return false;
        }

        // The entries are structs, so the whole array is patched and written back.
        static bool SetExposedParameterName(Type controllerType, AudioMixer mixer, object guid, string exposedName)
        {
            var prop = controllerType.GetProperty("exposedParameters",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (prop == null || !prop.CanWrite) return false;

            if (!(prop.GetValue(mixer) is Array arr)) return false;

            var changed = false;
            for (var i = 0; i < arr.Length; i++)
            {
                var entry = arr.GetValue(i);
                if (entry == null) continue;
                var guidField = entry.GetType().GetField("guid");
                var nameField = entry.GetType().GetField("name");
                if (guidField == null || nameField == null) continue;
                if (!Equals(guidField.GetValue(entry), guid)) continue;

                nameField.SetValue(entry, exposedName);
                arr.SetValue(entry, i);
                changed = true;
            }

            if (!changed) return false;
            prop.SetValue(mixer, arr);
            return true;
        }

        static string ExposedNameFor(Type controllerType, AudioMixer mixer, object guid)
        {
            var arr = ReadExposedParameters(controllerType, mixer);
            if (arr == null) return null;
            foreach (var entry in arr)
            {
                if (entry == null) continue;
                var guidField = entry.GetType().GetField("guid");
                var nameField = entry.GetType().GetField("name");
                if (guidField == null || nameField == null) continue;
                if (Equals(guidField.GetValue(entry), guid)) return nameField.GetValue(entry) as string;
            }
            return null;
        }

        // FindMatchingGroups matches the path "P/C" only for a child C of P, which gives each group's path from the master.
        static System.Collections.Generic.Dictionary<AudioMixerGroup, string> GroupPaths(AudioMixer mixer, AudioMixerGroup[] all)
        {
            var paths = new System.Collections.Generic.Dictionary<AudioMixerGroup, string>();
            if (all.Length == 0) return paths;
            var master = all[0];
            paths[master] = master.name;
            var frontier = new System.Collections.Generic.Queue<AudioMixerGroup>();
            frontier.Enqueue(master);
            while (frontier.Count > 0)
            {
                var parent = frontier.Dequeue();
                foreach (var g in all)
                {
                    if (paths.ContainsKey(g)) continue;
                    var candidate = paths[parent] + "/" + g.name;
                    if (mixer.FindMatchingGroups(candidate).Contains(g))
                    {
                        paths[g] = candidate;
                        frontier.Enqueue(g);
                    }
                }
            }
            return paths;
        }

        static Array ReadExposedParameters(Type controllerType, AudioMixer mixer)
        {
            var prop = controllerType.GetProperty("exposedParameters",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            return prop?.GetValue(mixer) as Array;
        }
    }
}
