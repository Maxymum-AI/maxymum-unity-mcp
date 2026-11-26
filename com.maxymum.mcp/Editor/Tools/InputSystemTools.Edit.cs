// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using UnityEditor;

namespace Maxymum.Mcp.Tools
{
    internal static partial class InputSystemTools
    {
        const string AssetHint = "Project-relative path to the existing .inputactions asset";

        [McpTool("Add an empty action map to an existing .inputactions asset.", RequiresApproval = true,
            Effect = McpToolEffect.MutatesAdditively)]
        public static object AddActionMap(
            [McpDescription(AssetHint)] string path,
            [McpDescription("Name of the new action map, e.g. 'UI'")] string map)
        {
            return EditInputAsset(path, (asset, ext) =>
            {
                if (string.IsNullOrWhiteSpace(map)) return ToolError.InvalidArgument("map", map, hint: "Name the action map, e.g. 'UI'.");
                if (FindMap(asset, map) != null) return ToolError.Conflict($"The asset already has an action map called '{map}'.");
                var add = ext.GetMethod("AddActionMap", new[] { asset.GetType(), typeof(string) });
                if (add == null) return MissingApi("AddActionMap");
                add.Invoke(null, new object[] { asset, map });
                return new { path, map };
            });
        }

        [McpTool("Remove an action map, with its actions and bindings, from an existing .inputactions asset.", RequiresApproval = true)]
        public static object RemoveActionMap(
            [McpDescription(AssetHint)] string path,
            [McpDescription("Action map name")] string map)
        {
            return EditInputAsset(path, (asset, ext) =>
            {
                if (FindMap(asset, map) == null) return MapNotFound(map);
                var remove = ext.GetMethod("RemoveActionMap", new[] { asset.GetType(), typeof(string) });
                if (remove == null) return MissingApi("RemoveActionMap");
                remove.Invoke(null, new object[] { asset, map });
                return new { path, removedMap = map };
            });
        }

        [McpTool("Add an action to a map of an existing .inputactions asset, optionally with one simple binding (add more, or composites, with input_add_bindings).",
            RequiresApproval = true, Effect = McpToolEffect.MutatesAdditively)]
        public static object AddAction(
            [McpDescription(AssetHint)] string path,
            [McpDescription("Action map name")] string map,
            [McpDescription("Name of the new action, e.g. 'Jump'")] string action,
            [McpDescription("'Button', 'Value' or 'PassThrough'")] string type = "Button",
            [McpDescription("Control path of one binding, e.g. '<Keyboard>/space'; omit for none")] string bindingPath = null,
            [McpDescription("Expected control type, e.g. 'Vector2' for a Value action driven by a stick")] string expectedControlType = null)
        {
            return EditInputAsset(path, (asset, ext) =>
            {
                if (string.IsNullOrWhiteSpace(action)) return ToolError.InvalidArgument("action", action, hint: "Name the action, e.g. 'Jump'.");
                var mapObj = FindMap(asset, map);
                if (mapObj == null) return MapNotFound(map);
                if (FindAction(mapObj, action) != null) return ToolError.Conflict($"The map '{map}' already has an action called '{action}'.");
                var typeEnum = asset.GetType().Assembly.GetType("UnityEngine.InputSystem.InputActionType");
                var allowed = new[] { "Button", "Value", "PassThrough" };
                var known = allowed.FirstOrDefault(a => string.Equals(a, type, StringComparison.OrdinalIgnoreCase));
                if (typeEnum == null || known == null) return ToolError.InvalidArgument("type", type, allowed: allowed);
                var add = ext.GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name == "AddAction" && m.GetParameters().Length == 8
                                         && m.GetParameters()[0].ParameterType == mapObj.GetType());
                if (add == null) return MissingApi("AddAction");
                add.Invoke(null, new object[] { mapObj, action, Enum.Parse(typeEnum, known), bindingPath, null, null, null, expectedControlType });
                return new { path, map, action, type = known, bindingPath };
            });
        }

        [McpTool("Remove an action, with its bindings, from a map of an existing .inputactions asset.", RequiresApproval = true)]
        public static object RemoveAction(
            [McpDescription(AssetHint)] string path,
            [McpDescription("Action map name")] string map,
            [McpDescription("Action name")] string action)
        {
            return EditInputAsset(path, (asset, ext) =>
            {
                var mapObj = FindMap(asset, map);
                if (mapObj == null) return MapNotFound(map);
                var actionObj = FindAction(mapObj, action);
                if (actionObj == null) return ActionNotFound(map, action);
                var remove = ext.GetMethod("RemoveAction", new[] { actionObj.GetType() });
                if (remove == null) return MissingApi("RemoveAction");
                remove.Invoke(null, new[] { actionObj });
                return new { path, map, removedAction = action };
            });
        }

        [McpTool("Remove one binding of an action, by its index in input_get_asset_info's list. Removing a composite removes its parts with it.",
            RequiresApproval = true)]
        public static object RemoveBinding(
            [McpDescription(AssetHint)] string path,
            [McpDescription("Action map name")] string map,
            [McpDescription("Action name")] string action,
            [McpDescription("0-based index of the binding in the action's list")] int bindingIndex)
        {
            return EditInputAsset(path, (asset, ext) =>
            {
                if (!TryBindingSyntax(asset, ext, map, action, bindingIndex, out var syntax, out var error)) return error;
                var erase = syntax.GetType().GetMethod("Erase", Type.EmptyTypes);
                if (erase == null) return MissingApi("BindingSyntax.Erase");
                erase.Invoke(syntax, null);
                return new { path, map, action, removedBinding = bindingIndex };
            });
        }

        [McpTool("Change one binding of an action: its control path, groups, interactions or processors (each left as it is when omitted).",
            RequiresApproval = true)]
        public static object SetBinding(
            [McpDescription(AssetHint)] string path,
            [McpDescription("Action map name")] string map,
            [McpDescription("Action name")] string action,
            [McpDescription("0-based index of the binding in the action's list")] int bindingIndex,
            [McpDescription("New control path, e.g. '<Gamepad>/buttonEast'")] string bindingPath = null,
            [McpDescription("New control-scheme groups, ';'-separated")] string groups = null,
            [McpDescription("New interactions, e.g. 'hold(duration=0.4)'")] string interactions = null,
            [McpDescription("New processors, e.g. 'invert'")] string processors = null)
        {
            if (bindingPath == null && groups == null && interactions == null && processors == null)
                return ToolError.InvalidArgument("bindingPath", null, hint: "Pass at least one of bindingPath, groups, interactions or processors.");
            return EditInputAsset(path, (asset, ext) =>
            {
                if (!TryBindingSyntax(asset, ext, map, action, bindingIndex, out var syntax, out var error)) return error;
                foreach (var (method, value) in new[] { ("WithPath", bindingPath), ("WithGroups", groups), ("WithInteractions", interactions), ("WithProcessors", processors) })
                {
                    if (value == null) continue;
                    var with = syntax.GetType().GetMethod(method, new[] { typeof(string) });
                    if (with == null) return MissingApi("BindingSyntax." + method);
                    syntax = with.Invoke(syntax, new object[] { value });
                }
                return new { path, map, action, bindingIndex, bindingPath, groups, interactions, processors };
            });
        }

        // Shared

        // A change that returns an error writes nothing. One that throws is undone by a reimport,
        // because the loaded asset is a shared instance.
        static object EditInputAsset(string path, Func<object, Type, object> change)
        {
            if (!TryFindInputActionAssetType(out var assetType, out var pkgErr)) return pkgErr;
            if (string.IsNullOrWhiteSpace(path))
                return ToolError.InvalidArgument("path", path, hint: "Provide the path to an existing .inputactions asset.");
            path = path.Replace('\\', '/');
            var asset = AssetDatabase.LoadMainAssetAtPath(path);
            if (asset == null || !assetType.IsInstanceOfType(asset))
                return ToolError.NotFound("InputActionAsset", path, suggestion: ToolName.Of(typeof(InputSystemTools), nameof(ListAssets)));
            var ext = assetType.Assembly.GetType("UnityEngine.InputSystem.InputActionSetupExtensions");
            var toJson = assetType.GetMethod("ToJson", BindingFlags.Public | BindingFlags.Instance);
            if (ext == null || toJson == null) return MissingApi("InputActionSetupExtensions");

            object result;
            string json;
            try
            {
                result = change(asset, ext);
                if (result is McpToolResult refused && refused.IsError) return refused;
                json = (string)toJson.Invoke(asset, null);
            }
            catch (Exception ex)
            {
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                var inner = (ex as TargetInvocationException)?.InnerException ?? ex;
                return ToolError.UnityRefused($"The Input System refused the change, and the asset was left as it was: {inner.Message}");
            }
            File.WriteAllText(Path.GetFullPath(path), json);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            return result;
        }

        static object FindMap(object asset, string map) =>
            string.IsNullOrEmpty(map) ? null
                : asset.GetType().GetMethod("FindActionMap", new[] { typeof(string), typeof(bool) })?.Invoke(asset, new object[] { map, false });

        static object FindAction(object mapObj, string action) =>
            string.IsNullOrEmpty(action) ? null
                : mapObj.GetType().GetMethod("FindAction", new[] { typeof(string), typeof(bool) })?.Invoke(mapObj, new object[] { action, false });

        static bool TryBindingSyntax(object asset, Type ext, string map, string action, int bindingIndex, out object syntax, out McpToolResult error)
        {
            syntax = null;
            var mapObj = FindMap(asset, map);
            if (mapObj == null) { error = MapNotFound(map); return false; }
            var actionObj = FindAction(mapObj, action);
            if (actionObj == null) { error = ActionNotFound(map, action); return false; }
            var count = BindingCount(actionObj);
            if (bindingIndex < 0 || bindingIndex >= count)
            {
                error = ToolError.InvalidArgument("bindingIndex", bindingIndex,
                    hint: $"'{map}/{action}' has {count} binding(s), composite parts included; {ToolName.Of(typeof(InputSystemTools), nameof(GetAssetInfo))} lists them.");
                return false;
            }
            var change = ext.GetMethod("ChangeBinding", new[] { actionObj.GetType(), typeof(int) });
            if (change == null) { error = MissingApi("ChangeBinding"); return false; }
            syntax = change.Invoke(null, new object[] { actionObj, bindingIndex });
            error = null;
            return true;
        }

        static McpToolResult MapNotFound(string map) =>
            ToolError.NotFound("action map", map, suggestion: ToolName.Of(typeof(InputSystemTools), nameof(GetAssetInfo)));

        static McpToolResult ActionNotFound(string map, string action) =>
            ToolError.NotFound("action", $"{map}/{action}", suggestion: ToolName.Of(typeof(InputSystemTools), nameof(GetAssetInfo)));

        static McpToolResult MissingApi(string member) =>
            ToolError.UnsupportedVersion("Input System", $"InputActionSetupExtensions.{member} was not found.");
    }
}
