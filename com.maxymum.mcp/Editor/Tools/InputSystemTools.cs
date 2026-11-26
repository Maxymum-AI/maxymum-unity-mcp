// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Maxymum.Mcp.Editor.Unity;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Tools that read, create and edit Input System action assets. The package is optional, so every type is reached by reflection.</summary>
    [McpToolGroup("Input")]
    internal static partial class InputSystemTools
    {
        // Tools

        [McpTool("List all .inputactions assets with action map and action counts.")]
        public static object ListAssets()
        {
            if (!TryFindInputActionAssetType(out _, out var err)) return err;

            var assets = AssetDatabase.FindAssets("t:InputActionAsset")
                .Select(guid => AssetDatabase.GUIDToAssetPath(guid))
                .Select(path => new { path, asset = AssetDatabase.LoadMainAssetAtPath(path) })
                .Where(x => x.asset != null)
                .Select(x =>
                {
                    int mapCount = 0;
                    int actionCount = 0;
                    var maps = x.asset.GetType().GetProperty("actionMaps")?.GetValue(x.asset) as IEnumerable;
                    if (maps != null)
                    {
                        foreach (var map in maps)
                        {
                            mapCount++;
                            var actions = map?.GetType().GetProperty("actions")?.GetValue(map) as IEnumerable;
                            if (actions != null)
                                foreach (var _ in actions) actionCount++;
                        }
                    }
                    return new
                    {
                        assetPath = x.path,
                        name = System.IO.Path.GetFileNameWithoutExtension(x.path),
                        mapCount,
                        actionCount
                    };
                })
                .ToArray();

            return new
            {
                count = assets.Length,
                assets
            };
        }

        [McpTool("Dump InputActionAsset structure: action maps, actions (with type), bindings (path and group).")]
        public static object GetAssetInfo(
            [McpDescription("Asset path of the .inputactions file")] string path)
        {
            if (!TryFindInputActionAssetType(out _, out var err)) return err;

            var asset = AssetDatabase.LoadMainAssetAtPath(path);
            if (asset == null)
                return ToolError.NotFound("InputActionAsset", path, suggestion: ToolName.Of(typeof(InputSystemTools), nameof(InputSystemTools.ListAssets)));

            var maps = asset.GetType().GetProperty("actionMaps")?.GetValue(asset) as IEnumerable;
            if (maps == null)
                return ToolError.UnityRefused("Could not enumerate actionMaps on the asset");

            var mapsOut = new System.Collections.Generic.List<object>();
            foreach (var map in maps)
            {
                if (map == null) continue;
                var mapName = map.GetType().GetProperty("name")?.GetValue(map) as string;
                var actionsOut = new System.Collections.Generic.List<object>();

                var actions = map.GetType().GetProperty("actions")?.GetValue(map) as IEnumerable;
                if (actions != null)
                {
                    foreach (var action in actions)
                    {
                        if (action == null) continue;
                        var actionName = action.GetType().GetProperty("name")?.GetValue(action) as string;
                        var actionType = action.GetType().GetProperty("type")?.GetValue(action)?.ToString();
                        var expectedControl = action.GetType().GetProperty("expectedControlType")?.GetValue(action) as string;

                        var bindingsOut = new System.Collections.Generic.List<object>();
                        var bindings = action.GetType().GetProperty("bindings")?.GetValue(action) as IEnumerable;
                        if (bindings != null)
                        {
                            foreach (var binding in bindings)
                            {
                                bindingsOut.Add(new
                                {
                                    path = binding.GetType().GetProperty("path")?.GetValue(binding) as string,
                                    groups = binding.GetType().GetProperty("groups")?.GetValue(binding) as string,
                                    interactions = binding.GetType().GetProperty("interactions")?.GetValue(binding) as string
                                });
                            }
                        }

                        actionsOut.Add(new
                        {
                            name = actionName,
                            type = actionType,
                            expectedControlType = expectedControl,
                            bindings = bindingsOut
                        });
                    }
                }

                mapsOut.Add(new
                {
                    name = mapName,
                    actionCount = actionsOut.Count,
                    actions = actionsOut
                });
            }

            var codeGen = ReadCodeGenInfo(path);

            return new
            {
                assetPath = path,
                mapCount = mapsOut.Count,
                maps = mapsOut,
                codeGen,
            };
        }

        [McpTool("Enable/disable C# wrapper-class generation on a .inputactions asset. With code-gen on, Unity emits a `new {ClassName}()` C# class next to the asset so MonoBehaviours subscribe without holding an InputActionAsset ref. Off: must add [SerializeField] InputActionAsset and look up maps/actions by name. Call input_get_asset_info to check current state.", RequiresApproval = true)]
        public static object EnableCodeGen(
            [McpDescription("Asset path of the .inputactions file")] string path,
            [McpDescription("Class name for generated wrapper. Default: asset filename.")] string className = null,
            [McpDescription("Namespace for generated wrapper. Empty = global.")] string @namespace = null,
            [McpDescription("False disables code generation.")] bool enable = true)
        {
            if (!TryFindInputActionAssetType(out _, out var err)) return err;

            if (!TryApplyCodeGenSettings(path, enable, className, @namespace, out var applyErr))
                return applyErr;

            return new
            {
                assetPath = path,
                enabled = enable,
                codeGen = ReadCodeGenInfo(path),
            };
        }

        /// <summary>Set the wrapper code fields on the importer of <paramref name="assetPath"/> and reimport it.</summary>
        private static bool TryApplyCodeGenSettings(string assetPath, bool enable, string className, string codeNamespace, out McpToolResult error)
        {
            error = null;
            var importer = AssetImporter.GetAtPath(assetPath);
            if (importer == null)
            {
                error = ToolError.NotFound("InputActionAsset importer", assetPath, suggestion: ToolName.Of(typeof(InputSystemTools), nameof(InputSystemTools.ListAssets)));
                return false;
            }

            var importerType = importer.GetType();
            // The wrapper fields are not public. SerializedObject writes them to the .meta, so a reimport keeps them.
            var so = new SerializedObject(importer);
            var generateProp = so.FindProperty("m_GenerateWrapperCode");
            if (generateProp == null)
            {
                so.Dispose();
                error = ToolError.UnsupportedVersion("Input System", $"Importer '{importerType.Name}' does not expose 'm_GenerateWrapperCode'. Package version may have changed.");
                return false;
            }

            generateProp.boolValue = enable;
            if (enable)
            {
                var classNameProp = so.FindProperty("m_WrapperClassName");
                var nsProp = so.FindProperty("m_WrapperCodeNamespace");
                if (classNameProp != null && !string.IsNullOrEmpty(className))
                    classNameProp.stringValue = className;
                if (nsProp != null && codeNamespace != null)
                    nsProp.stringValue = codeNamespace;
            }

            so.ApplyModifiedPropertiesWithoutUndo();
            so.Dispose();

            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            return true;
        }

        /// <summary>Read the wrapper code fields from the asset's importer. Missing fields read as defaults, so the result shape never changes.</summary>
        private static object ReadCodeGenInfo(string assetPath)
        {
            var importer = AssetImporter.GetAtPath(assetPath);
            if (importer == null)
                return new { enabled = false, className = (string)null, codeNamespace = (string)null, wrapperFilePath = (string)null };

            var so = new SerializedObject(importer);
            try
            {
                var enabled = so.FindProperty("m_GenerateWrapperCode")?.boolValue ?? false;
                var className = so.FindProperty("m_WrapperClassName")?.stringValue;
                var codeNamespace = so.FindProperty("m_WrapperCodeNamespace")?.stringValue;

                // Unity names the wrapper class after the asset when none is set.
                if (string.IsNullOrEmpty(className))
                    className = System.IO.Path.GetFileNameWithoutExtension(assetPath);

                // Assumes the wrapper sits next to the asset, named after the class.
                var dir = System.IO.Path.GetDirectoryName(assetPath)?.Replace('\\', '/');
                var wrapperFilePath = string.IsNullOrEmpty(dir)
                    ? $"{className}.cs"
                    : $"{dir}/{className}.cs";

                return new
                {
                    enabled,
                    className,
                    codeNamespace = string.IsNullOrEmpty(codeNamespace) ? null : codeNamespace,
                    wrapperFilePath,
                };
            }
            finally { so.Dispose(); }
        }

        [McpTool("Create a new .inputactions asset with action maps, actions, and bindings in one call — INCLUDING composites (WASD/arrows as a 2DVector, 1DAxis, ButtonWithOneModifier), so a full player-input asset needs no follow-up call. Optionally flip on C# wrapper-class generation in the same call so the asset is immediately usable without a follow-up input_enable_code_gen step. Use input_add_bindings to add bindings to an asset that already exists.", RequiresApproval = true)]
        public static object CreateAsset(
            [McpDescription("Project-relative path. Must start with 'Assets/'. '.inputactions' appended if missing. E.g. 'Assets/Input/Player.inputactions'.")]
            string path,
            [McpDescription("Action maps. Each: { name, actions?: [ { name, type?: 'Button'|'Value'|'PassThrough' (default 'Button'), expectedControlType?, bindings?: [ ... ] } ] }. Each binding is EITHER simple — { path: '<Keyboard>/space', groups?, interactions?, processors? } — OR a composite: { composite: '2DVector(mode=2)', parts: { Up: '<Keyboard>/w', Down: '<Keyboard>/s', Left: '<Keyboard>/a', Right: '<Keyboard>/d' }, groups?, interactions?, processors? }. Composite names: '2DVector' (mode=2 is digital-normalized, the usual WASD choice), '1DAxis', 'ButtonWithOneModifier', 'OneModifier'. Part names must match the composite ('Up'/'Down'/'Left'/'Right', 'Negative'/'Positive', 'Modifier'/'Binding'). For a Value action driven by a 2DVector, set expectedControlType: 'Vector2'.")]
            JArray maps,
            [McpDescription("Overwrite existing asset at path. Default false returns Conflict.")]
            bool overwrite = false,
            [McpDescription("True turns on C# wrapper-class generation so a `new {ClassName}()` script is emitted next to the asset (same effect as input_enable_code_gen). Default false matches Unity's create-asset default.")]
            bool generateWrapperCode = false,
            [McpDescription("Class name for the generated wrapper. Only honored when generateWrapperCode=true. Default: asset filename.")]
            string wrapperClassName = null,
            [McpDescription("Namespace for the generated wrapper. Only honored when generateWrapperCode=true. Empty / null = global namespace.")]
            string wrapperCodeNamespace = null)
        {
            if (!TryFindInputActionAssetType(out var assetType, out var pkgErr)) return pkgErr;

            if (string.IsNullOrWhiteSpace(path))
                return ToolError.InvalidArgument("path", path, hint: "Provide a project-relative path under 'Assets/'.");
            var normalized = path.Replace('\\', '/');
            if (!normalized.StartsWith("Assets/", StringComparison.Ordinal) && normalized != "Assets")
                return ToolError.InvalidArgument("path", path, hint: "Path must start with 'Assets/'.");
            if (!normalized.EndsWith(".inputactions", StringComparison.OrdinalIgnoreCase))
                normalized += ".inputactions";
            path = normalized;

            bool existed = File.Exists(path);
            if (existed && !overwrite)
            {
                return ToolError.Conflict(
                    $"Asset already exists at '{path}'.",
                    hint: "Set overwrite=true to replace, or call input_get_asset_info to inspect it first.");
            }

            var inputActionTypeType = assetType.Assembly.GetType("UnityEngine.InputSystem.InputActionType");
            var actionMapType = assetType.Assembly.GetType("UnityEngine.InputSystem.InputActionMap");
            var actionType = assetType.Assembly.GetType("UnityEngine.InputSystem.InputAction");
            var setupExtType = assetType.Assembly.GetType("UnityEngine.InputSystem.InputActionSetupExtensions");
            if (inputActionTypeType == null || actionMapType == null || actionType == null || setupExtType == null)
                return ToolError.UnsupportedVersion("Input System", "Required InputSystem types not found (UnityEngine.InputSystem.{InputActionType,InputActionMap,InputAction,InputActionSetupExtensions}). Package version may be incompatible.");

            var addActionMap = setupExtType.GetMethod("AddActionMap",
                BindingFlags.Public | BindingFlags.Static, null,
                new[] { assetType, typeof(string) }, null);
            var addAction = setupExtType.GetMethod("AddAction",
                BindingFlags.Public | BindingFlags.Static, null,
                new[] { actionMapType, typeof(string), inputActionTypeType, typeof(string), typeof(string), typeof(string), typeof(string), typeof(string) }, null);
            var addBinding = setupExtType.GetMethod("AddBinding",
                BindingFlags.Public | BindingFlags.Static, null,
                new[] { actionType, typeof(string), typeof(string), typeof(string), typeof(string) }, null);
            var toJson = assetType.GetMethod("ToJson", BindingFlags.Public | BindingFlags.Instance);
            if (addActionMap == null || addAction == null || addBinding == null || toJson == null)
                return ToolError.UnsupportedVersion("Input System", "InputSystem API surface does not match expected signatures (AddActionMap/AddAction/AddBinding/ToJson). Package version may have changed.");

            var allowedTypes = new[] { "Button", "Value", "PassThrough" };
            var maybeMaps = maps ?? new JArray();

            for (int i = 0; i < maybeMaps.Count; i++)
            {
                if (!(maybeMaps[i] is JObject map))
                    return ToolError.InvalidArgument($"maps[{i}]", maybeMaps[i]?.ToString(), hint: "Each map must be an object with a 'name' field.");
                var mapName = (string)map["name"];
                if (string.IsNullOrEmpty(mapName))
                    return ToolError.InvalidArgument($"maps[{i}].name", mapName, hint: "Every action map needs a non-empty name.");

                var actions = map["actions"] as JArray;
                if (actions == null) continue;
                for (int a = 0; a < actions.Count; a++)
                {
                    if (!(actions[a] is JObject action))
                        return ToolError.InvalidArgument($"maps[{i}].actions[{a}]", actions[a]?.ToString(), hint: "Each action must be an object with a 'name' field.");
                    var actionName = (string)action["name"];
                    if (string.IsNullOrEmpty(actionName))
                        return ToolError.InvalidArgument($"maps[{i}].actions[{a}].name", actionName, hint: "Every action needs a non-empty name.");
                    var typeStr = (string)action["type"] ?? "Button";
                    if (!allowedTypes.Any(t => string.Equals(t, typeStr, StringComparison.OrdinalIgnoreCase)))
                        return ToolError.InvalidArgument($"maps[{i}].actions[{a}].type", typeStr, allowed: allowedTypes);

                    var bindings = action["bindings"] as JArray;
                    if (bindings == null) continue;
                    for (int b = 0; b < bindings.Count; b++)
                    {
                        if (!(bindings[b] is JObject binding))
                            return ToolError.InvalidArgument($"maps[{i}].actions[{a}].bindings[{b}]", bindings[b]?.ToString(), hint: "Each binding must be an object with a 'path' or a 'composite' field.");
                        var bindingErr = ValidateBindingEntry(binding, $"maps[{i}].actions[{a}].bindings[{b}]");
                        if (bindingErr != null) return bindingErr;
                    }
                }
            }

            // Resolved only for a composite, so an older Input System still creates simple bindings.
            MethodInfo addComposite = null, withMethod = null;
            var anyComposite = maybeMaps.OfType<JObject>()
                .SelectMany(m => (m["actions"] as JArray ?? new JArray()).OfType<JObject>())
                .Any(act => WantsComposite(act["bindings"] as JArray));
            if (anyComposite)
            {
                var apiErr = ResolveCompositeApi(setupExtType, actionType, out addComposite, out withMethod);
                if (apiErr != null) return apiErr;
            }

            int mapCount = 0;
            int actionCount = 0;
            int simpleAdded = 0, compositesAdded = 0, partsAdded = 0;
            var assetInstance = ScriptableObject.CreateInstance(assetType);
            string json;
            try
            {
                foreach (JObject map in maybeMaps.Cast<JObject>())
                {
                    var mapName = (string)map["name"];
                    var addedMap = addActionMap.Invoke(null, new object[] { assetInstance, mapName });
                    mapCount++;

                    if (!(map["actions"] is JArray actions)) continue;
                    foreach (JObject action in actions.Cast<JObject>())
                    {
                        var actionName = (string)action["name"];
                        var typeStr = (string)action["type"] ?? "Button";
                        var typeValue = Enum.Parse(inputActionTypeType, typeStr, ignoreCase: true);
                        var expectedControlType = (string)action["expectedControlType"];
                        var addedAction = addAction.Invoke(null, new object[] { addedMap, actionName, typeValue, null, null, null, null, expectedControlType });
                        actionCount++;

                        if (!(action["bindings"] is JArray bindings)) continue;
                        foreach (JObject binding in bindings.Cast<JObject>())
                        {
                            EmitBindingEntry(binding, addedAction,
                                addBinding, addComposite, withMethod,
                                ref simpleAdded, ref compositesAdded, ref partsAdded);
                        }
                    }
                }

                json = (string)toJson.Invoke(assetInstance, null);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(assetInstance);
            }

            var absolutePath = Path.GetFullPath(path);
            var parentDir = Path.GetDirectoryName(absolutePath);
            if (!string.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir))
                Directory.CreateDirectory(parentDir);
            File.WriteAllText(absolutePath, json);

            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);

            if (generateWrapperCode)
            {
                if (!TryApplyCodeGenSettings(path, true, wrapperClassName, wrapperCodeNamespace, out var codeGenErr))
                    return codeGenErr;
            }

            return new
            {
                assetPath = path,
                guid = AssetDatabase.AssetPathToGUID(path),
                mapCount,
                actionCount,
                // Counts a composite root plus its parts, as the asset does. The split counts expose lost parts.
                bindingCount = simpleAdded + compositesAdded + partsAdded,
                simpleAdded,
                compositesAdded,
                partsAdded,
                overwritten = existed,
                codeGen = ReadCodeGenInfo(path),
            };
        }

        // Shared binding authoring

        /// <summary>Validate one simple or composite binding entry. <paramref name="field"/> is the entry's path in the caller's arguments.</summary>
        private static object ValidateBindingEntry(JObject entry, string field)
        {
            var path = (string)entry["path"];
            var composite = (string)entry["composite"];
            var hasPath = !string.IsNullOrWhiteSpace(path);
            var hasComposite = !string.IsNullOrWhiteSpace(composite);

            if (hasPath == hasComposite)
            {
                return ToolError.InvalidArgument(field, entry.ToString(),
                    hint: "Provide exactly one of 'path' (simple binding, e.g. '<Keyboard>/space') "
                        + "or 'composite' (+ 'parts'), e.g. "
                        + "{ composite: '2DVector(mode=2)', parts: { Up: '<Keyboard>/w', "
                        + "Down: '<Keyboard>/s', Left: '<Keyboard>/a', Right: '<Keyboard>/d' } }.");
            }
            if (!hasComposite) return null;

            if (!(entry["parts"] is JObject parts) || !parts.Properties().Any())
            {
                return ToolError.InvalidArgument($"{field}.parts", entry["parts"]?.ToString(),
                    hint: "A composite needs parts, e.g. { Up: '<Keyboard>/w', Down: '<Keyboard>/s' }.");
            }
            foreach (var part in parts.Properties())
            {
                if (string.IsNullOrWhiteSpace((string)part.Value))
                    return ToolError.InvalidArgument($"{field}.parts.{part.Name}", part.Value?.ToString(),
                        hint: "Every part needs a control path, e.g. '<Keyboard>/w'.");
            }
            return null;
        }

        private static bool WantsComposite(JArray entries)
            => entries != null && entries.OfType<JObject>()
                .Any(e => !string.IsNullOrWhiteSpace((string)e["composite"]));

        /// <summary>Find AddCompositeBinding and CompositeSyntax.With before the asset is touched. A missing With found later leaves a composite with no parts. With matches any overload whose parameters are all strings.</summary>
        private static object ResolveCompositeApi(
            Type setupExtType, Type actionType, out MethodInfo addComposite, out MethodInfo withMethod)
        {
            addComposite = setupExtType.GetMethod("AddCompositeBinding",
                BindingFlags.Public | BindingFlags.Static, null,
                new[] { actionType, typeof(string), typeof(string), typeof(string) }, null);
            withMethod = setupExtType.GetNestedType("CompositeSyntax", BindingFlags.Public)?
                .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m => m.Name == "With"
                    && m.GetParameters().Length >= 2
                    && m.GetParameters().All(p => p.ParameterType == typeof(string)));

            if (addComposite == null || withMethod == null)
            {
                return ToolError.UnsupportedVersion("Input System", "InputActionSetupExtensions.AddCompositeBinding / CompositeSyntax.With not found "
                    + "— composite bindings are unsupported on this InputSystem version.");
            }
            return null;
        }

        /// <summary>
        /// Adds one entry to an action, simple or composite, and advances the counters.
        /// </summary>
        private static void EmitBindingEntry(
            JObject entry, object actionObj,
            MethodInfo addBinding, MethodInfo addComposite, MethodInfo withMethod,
            ref int simpleAdded, ref int compositesAdded, ref int partsAdded)
        {
            var groups = (string)entry["groups"];
            var interactions = (string)entry["interactions"];
            var processors = (string)entry["processors"];
            var composite = (string)entry["composite"];

            if (string.IsNullOrWhiteSpace(composite))
            {
                addBinding.Invoke(null, new object[] { actionObj, (string)entry["path"], interactions, processors, groups });
                simpleAdded++;
                return;
            }

            // CompositeSyntax is a struct and With returns a new value, so reassign it or every part rewrites part 0.
            var syntax = addComposite.Invoke(null, new object[] { actionObj, composite, interactions, processors });
            var withParams = withMethod.GetParameters();
            foreach (var part in ((JObject)entry["parts"]).Properties())
            {
                var args = new object[withParams.Length];
                args[0] = part.Name;
                args[1] = (string)part.Value;
                if (withParams.Length > 2) args[2] = groups;
                if (withParams.Length > 3) args[3] = processors;
                syntax = withMethod.Invoke(syntax, args);
                partsAdded++;
            }
            compositesAdded++;
        }

        [McpTool("Add bindings to an action in an EXISTING .inputactions asset — including composites (WASD/arrows as a 2DVector, 1DAxis, ButtonWithOneModifier). Use this instead of script_evaluate: hand-written binding scripts have to re-derive the load → FindActionMap → AddCompositeBinding → ToJson → WriteAllText → ImportAsset sequence every time, and a missed reimport silently loses the edit. Call input_get_asset_info first to see current maps/actions/bindings; input_create_asset if the asset doesn't exist yet.",
            RequiresApproval = true)]
        public static object AddBindings(
            [McpDescription("Project-relative path to the existing .inputactions asset, e.g. 'Assets/Input/PlayerInputActions.inputactions'.")]
            string path,
            [McpDescription("Action map name, e.g. 'Player'.")]
            string map,
            [McpDescription("Action name within the map, e.g. 'Move'.")]
            string action,
            [McpDescription("Bindings to add, in order. Each entry is EITHER simple — { path: '<Keyboard>/space', groups?, interactions?, processors? } — OR a composite: { composite: '2DVector(mode=2)', parts: { Up: '<Keyboard>/w', Down: '<Keyboard>/s', Left: '<Keyboard>/a', Right: '<Keyboard>/d' }, groups?, interactions?, processors? }. Composite names: '2DVector' (mode=2 is digital-normalized, the usual WASD choice), '1DAxis', 'ButtonWithOneModifier', 'OneModifier'. Part names must match the composite ('Up'/'Down'/'Left'/'Right', 'Negative'/'Positive', 'Modifier'/'Binding').")]
            JArray bindings,
            [McpDescription("Erase the action's existing bindings first (a rebind rather than an addition). Default false appends.")]
            bool clearExisting = false)
        {
            if (!TryFindInputActionAssetType(out var assetType, out var pkgErr)) return pkgErr;

            if (string.IsNullOrWhiteSpace(path))
                return ToolError.InvalidArgument("path", path, hint: "Provide the path to an existing .inputactions asset.");
            if (string.IsNullOrWhiteSpace(map))
                return ToolError.InvalidArgument("map", map, hint: "Name the action map, e.g. 'Player'.");
            if (string.IsNullOrWhiteSpace(action))
                return ToolError.InvalidArgument("action", action, hint: "Name the action, e.g. 'Move'.");

            path = path.Replace('\\', '/');
            var assetObj = AssetDatabase.LoadMainAssetAtPath(path);
            if (assetObj == null || !assetType.IsInstanceOfType(assetObj))
                return ToolError.NotFound("InputActionAsset", path, suggestion: ToolName.Of(typeof(InputSystemTools), nameof(InputSystemTools.ListAssets)));

            // Validate the whole batch first, so a bad entry changes nothing.
            var entries = bindings ?? new JArray();
            if (entries.Count == 0)
                return ToolError.InvalidArgument("bindings", "[]", hint: "Provide at least one binding entry.");
            for (int i = 0; i < entries.Count; i++)
            {
                if (!(entries[i] is JObject entry))
                    return ToolError.InvalidArgument($"bindings[{i}]", entries[i]?.ToString(), hint: "Each entry must be an object.");
                var entryErr = ValidateBindingEntry(entry, $"bindings[{i}]");
                if (entryErr != null) return entryErr;
            }

            var setupExtType = assetType.Assembly.GetType("UnityEngine.InputSystem.InputActionSetupExtensions");
            var actionType = assetType.Assembly.GetType("UnityEngine.InputSystem.InputAction");
            if (setupExtType == null || actionType == null)
                return ToolError.UnsupportedVersion("Input System", "Required InputSystem types not found (InputActionSetupExtensions / InputAction). Package version may be incompatible.");

            var addBinding = setupExtType.GetMethod("AddBinding",
                BindingFlags.Public | BindingFlags.Static, null,
                new[] { actionType, typeof(string), typeof(string), typeof(string), typeof(string) }, null);
            var changeBinding = setupExtType.GetMethod("ChangeBinding",
                BindingFlags.Public | BindingFlags.Static, null,
                new[] { actionType, typeof(int) }, null);
            var toJson = assetType.GetMethod("ToJson", BindingFlags.Public | BindingFlags.Instance);
            if (addBinding == null || toJson == null)
                return ToolError.UnsupportedVersion("Input System", "InputSystem API surface does not match expected signatures (AddBinding/ToJson). Package version may have changed.");

            MethodInfo addComposite = null, withMethod = null;
            if (WantsComposite(entries))
            {
                var apiErr = ResolveCompositeApi(setupExtType, actionType, out addComposite, out withMethod);
                if (apiErr != null) return apiErr;
            }

            MethodInfo eraseMethod = null;
            if (clearExisting)
            {
                var bindingSyntaxType = setupExtType.GetNestedType("BindingSyntax", BindingFlags.Public);
                eraseMethod = bindingSyntaxType?.GetMethod("Erase", BindingFlags.Public | BindingFlags.Instance);
                if (changeBinding == null || eraseMethod == null)
                    return ToolError.UnsupportedVersion("Input System", "InputActionSetupExtensions.ChangeBinding/BindingSyntax.Erase not found — cannot clear existing bindings on this package version.");
            }

            var mapObj = assetObj.GetType()
                .GetMethod("FindActionMap", new[] { typeof(string), typeof(bool) })
                ?.Invoke(assetObj, new object[] { map, false });
            if (mapObj == null)
                return ToolError.NotFound("action map", map, suggestion: ToolName.Of(typeof(InputSystemTools), nameof(InputSystemTools.GetAssetInfo)));

            var actionObj = mapObj.GetType()
                .GetMethod("FindAction", new[] { typeof(string), typeof(bool) })
                ?.Invoke(mapObj, new object[] { action, false });
            if (actionObj == null)
                return ToolError.NotFound("action", $"{map}/{action}", suggestion: ToolName.Of(typeof(InputSystemTools), nameof(InputSystemTools.GetAssetInfo)));

            int cleared = 0, simpleAdded = 0, compositesAdded = 0, partsAdded = 0;
            string json;
            try
            {
                if (clearExisting)
                {
                    // Erase index 0 until empty. cleared counts entries, since erasing a composite
                    // root also erases its parts.
                    var before = BindingCount(actionObj);
                    var guard = 0;
                    while (BindingCount(actionObj) > 0)
                    {
                        var syntax = changeBinding.Invoke(null, new object[] { actionObj, 0 });
                        eraseMethod.Invoke(syntax, null);
                        if (++guard > 512) break; // never spin on an API that won't shrink
                    }
                    cleared = before - BindingCount(actionObj);
                }

                foreach (JObject entry in entries.Cast<JObject>())
                {
                    EmitBindingEntry(entry, actionObj,
                        addBinding, addComposite, withMethod,
                        ref simpleAdded, ref compositesAdded, ref partsAdded);
                }

                json = (string)toJson.Invoke(assetObj, null);
            }
            catch (Exception ex)
            {
                // The loaded asset is shared, so a partial edit shows project wide. A reimport drops it.
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                var inner = (ex as TargetInvocationException)?.InnerException ?? ex;
                return ToolError.Conflict($"Binding failed and the in-memory asset was reverted: {inner.Message}",
                    hint: "Check control paths (e.g. '<Keyboard>/w') and composite part names against input_get_asset_info.");
            }

            // Without the reimport the edit stays in memory and is lost on the next domain reload.
            File.WriteAllText(Path.GetFullPath(path), json);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);

            return new
            {
                assetPath = path,
                map,
                action,
                cleared,
                simpleAdded,
                compositesAdded,
                partsAdded,
                bindingCount = BindingCount(actionObj),
            };
        }

        /// <summary>Count an action's bindings, composite parts included.</summary>
        private static int BindingCount(object actionObj)
        {
            var bindings = actionObj?.GetType().GetProperty("bindings")?.GetValue(actionObj);
            if (bindings == null) return 0;
            var countProp = bindings.GetType().GetProperty("Count");
            return countProp?.GetValue(bindings) is int n ? n : 0;
        }

        private static bool TryFindInputActionAssetType(out Type type, out McpToolResult err)
        {
            type = null;
            foreach (var assembly in LoadedAssemblies.All())
            {
                type = assembly.GetType("UnityEngine.InputSystem.InputActionAsset");
                if (type != null) { err = null; return true; }
            }
            err = ToolError.MissingPackage("com.unity.inputsystem",
                hint: "Install via Package Manager (Window > Package Manager > Unity Registry > Input System).");
            return false;
        }
    }
}
