// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Reads and writes any importer's settings as serialized properties.</summary>
    internal static partial class AssetTools
    {
        [McpTool("List an asset's import settings: its importer's serialized properties (propertyPath, type, value, hasChildren), one level at a time; pass a propertyPath as parentPath to list what is inside it. Works for every importer: texture, model, audio, video, font, and others. Paged.")]
        public static object GetImportSettings(
            [McpDescription("Asset path")] string path,
            [McpDescription("A property whose children to list; omit for the top level")] string parentPath = null,
            [McpDescription("Properties to skip, for paging")] [McpRange(0, int.MaxValue)] int offset = 0,
            [McpDescription("Properties to return")] [McpRange(1, 1000)] int limit = 300)
        {
            var importer = ImporterAt(path, out var error);
            if (importer == null) return error;

            var all = new List<JObject>();
            using (var so = new SerializedObject(importer))
            {
                SerializedProperty it, end = null;
                if (string.IsNullOrEmpty(parentPath)) it = so.GetIterator();
                else
                {
                    var parent = so.FindProperty(parentPath);
                    if (parent == null) return ToolError.PropertyNotFound(so, parentPath, ToolName.Of(typeof(AssetTools), nameof(GetImportSettings)));
                    it = parent.Copy();
                    end = parent.GetEndProperty();
                }
                for (var more = it.NextVisible(enterChildren: true);
                     more && (end == null || !SerializedProperty.EqualContents(it, end));
                     more = it.NextVisible(enterChildren: false))
                {
                    if (it.name == "m_Script") continue;
                    all.Add(new JObject
                    {
                        ["propertyPath"] = it.propertyPath,
                        ["type"] = it.propertyType.ToString(),
                        ["value"] = SerializedPropertyHelpers.ReadValue(it),
                        ["hasChildren"] = it.hasVisibleChildren,
                    });
                }
            }

            var page = ToolPaging.Page(all, offset, limit);
            return new JObject
            {
                ["path"] = path,
                ["importer"] = importer.GetType().Name,
                ["parentPath"] = parentPath,
                ["totalCount"] = page.TotalCount,
                ["returned"] = page.Returned,
                ["offset"] = page.Offset,
                ["truncated"] = page.Truncated,
                ["properties"] = new JArray(page.Items),
            };
        }

        [McpTool("Set an asset's import settings by property path (from asset_get_import_settings), then reimport it once. Every value is checked first: one that does not fit changes nothing.",
            RequiresApproval = true)]
        public static object SetImportSettings(
            [McpDescription("Asset path")] string path,
            [McpDescription("Map of property path to JSON value, e.g. {\"m_IsReadable\": true}; same value shapes as component_set_property")] JObject properties)
        {
            if (properties == null || properties.Count == 0)
                return ToolError.InvalidArgument("properties", null, hint: "Pass at least one property path and value.");
            var importer = ImporterAt(path, out var error);
            if (importer == null) return error;

            using (var so = new SerializedObject(importer))
            {
                var problems = new List<string>();
                foreach (var p in properties.Properties())
                {
                    var prop = so.FindProperty(p.Name);
                    if (prop == null) { problems.Add($"{p.Name}: the importer has no such property"); continue; }
                    var err = SerializedPropertyHelpers.ApplyValueToProperty(prop, p.Value);
                    if (err != null) problems.Add($"{p.Name}: {err}");
                }
                if (problems.Count > 0)
                    return ToolError.InvalidArgument($"Nothing was changed: {problems.Count} of the settings could not be set.",
                        hint: string.Join(" ", problems) + $" {ToolName.Of(typeof(AssetTools), nameof(GetImportSettings))} lists the importer's properties.");
                so.ApplyModifiedPropertiesWithoutUndo();
            }
            importer.SaveAndReimport();
            return new { path, importer = importer.GetType().Name, changed = properties.Properties().Select(p => p.Name).ToList() };
        }

        static AssetImporter ImporterAt(string path, out McpToolResult error)
        {
            error = null;
            if (string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets)))
            {
                error = ToolError.NotFound("Asset", path, suggestion: ToolName.Of(typeof(AssetTools), nameof(Find)));
                return null;
            }
            var importer = AssetImporter.GetAtPath(path);
            if (importer == null)
                error = ToolError.Unsupported($"'{path}' has no importer whose settings can be read.");
            return importer;
        }
    }
}
