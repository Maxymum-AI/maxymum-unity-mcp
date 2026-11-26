// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Read and write the ProjectSettings/*.asset managers through SerializedObject.</summary>
    [McpToolGroup("ProjectSettings")]
    [AutoStaticsCleanup]
    internal static partial class ProjectSettingsTools
    {
        // Friendly aliases for ProjectSettings files. A raw "ProjectSettings/X.asset" path also works.
        private static (string alias, string file)[] s_aliases = BuildAliases();

        private static (string alias, string file)[] BuildAliases() =>
            new (string alias, string file)[]
        {
            ("player",    "ProjectSettings.asset"),
            ("physics",   "DynamicsManager.asset"),
            ("physics2d", "Physics2DSettings.asset"),
            ("time",      "TimeManager.asset"),
            ("audio",     "AudioManager.asset"),
            ("graphics",  "GraphicsSettings.asset"),
            ("quality",   "QualitySettings.asset"),
            ("input",     "InputManager.asset"),
            ("editor",    "EditorSettings.asset"),
            ("tags",      "TagManager.asset"),
            ("navmesh",   "NavMeshAreas.asset"),
            ("editorbuild", "EditorBuildSettings.asset"),
            ("vfx",       "VFXManager.asset"),
            ("xr",        "XRSettings.asset"),
            ("cluster",   "ClusterInputManager.asset"),
        };

        private static string ProjectSettingsDir =>
            Path.Combine(Directory.GetCurrentDirectory(), "ProjectSettings");

        // Only a path that exists on disk resolves.
        private static string ResolveSettingsPath(string settingsFile)
        {
            if (string.IsNullOrWhiteSpace(settingsFile)) return null;
            var trimmed = settingsFile.Trim();

            foreach (var (alias, file) in s_aliases)
            {
                if (string.Equals(alias, trimmed, System.StringComparison.OrdinalIgnoreCase))
                {
                    var p = "ProjectSettings/" + file;
                    return File.Exists(Path.Combine(Directory.GetCurrentDirectory(), p)) ? p : null;
                }
            }

            var rel = trimmed.Replace('\\', '/');
            if (!rel.StartsWith("ProjectSettings/", System.StringComparison.OrdinalIgnoreCase))
                rel = "ProjectSettings/" + rel;
            return File.Exists(Path.Combine(Directory.GetCurrentDirectory(), rel)) ? rel : null;
        }

        // Only LoadAllAssetsAtPath resolves these assets. LoadAssetAtPath returns null for them.
        private static Object LoadSettingsObject(string projectRelativePath)
        {
            var all = AssetDatabase.LoadAllAssetsAtPath(projectRelativePath);
            if (all == null) return null;
            return all.FirstOrDefault(a => a != null);
        }

        // Discovery

        [McpTool("projectsettings_list_assets",
            "List the project's ProjectSettings/*.asset manager files that exist on disk, plus the alias map (e.g. 'physics'->DynamicsManager.asset) usable by projectsettings_get_properties / projectsettings_set_property.")]
        public static object ListAssets()
        {
            var dir = ProjectSettingsDir;
            var existing = Directory.Exists(dir)
                ? Directory.GetFiles(dir, "*.asset").Select(Path.GetFileName).OrderBy(n => n).ToArray()
                : new string[0];

            var existingSet = new HashSet<string>(existing, System.StringComparer.OrdinalIgnoreCase);

            return new
            {
                files = existing.Select(name => new
                {
                    name,
                    path = "ProjectSettings/" + name
                }).ToArray(),
                aliases = s_aliases.Select(a => new
                {
                    alias = a.alias,
                    file = a.file,
                    exists = existingSet.Contains(a.file)
                }).ToArray()
            };
        }

        [McpTool("projectsettings_get_properties",
            "List visible SerializedProperties of a ProjectSettings manager asset (propertyPath/type/value/hasChildren), one level at a time: pass a property's path as parentPath to list what is inside it (a struct's fields, an array's elements). Discovery tool for the paths projectsettings_set_property takes. settingsFile is an alias (physics/time/audio/graphics/quality/editor/player/input) or a raw 'ProjectSettings/X.asset' path. Paged: totalCount/truncated say whether more exist.")]
        public static object GetProperties(
            [McpDescription("Alias (physics/time/audio/graphics/quality/editor/player/input/...) or raw 'ProjectSettings/X.asset' path. See projectsettings_list_assets.")] string settingsFile,
            [McpDescription("A property whose children to list, e.g. 'm_QualitySettings' or 'm_QualitySettings.Array.data[0]'; omit for the top level")] string parentPath = null,
            [McpDescription("Properties to skip, for paging")] [McpRange(0, int.MaxValue)] int offset = 0,
            [McpDescription("Properties to return")] [McpRange(1, 1000)] int limit = 300)
        {
            var path = ResolveSettingsPath(settingsFile);
            if (path == null)
                return ToolError.NotFound("ProjectSettings file", settingsFile,
                    suggestion: ToolName.Of(typeof(ProjectSettingsTools), nameof(ProjectSettingsTools.ListAssets)));

            var obj = LoadSettingsObject(path);
            if (obj == null)
                return ToolError.Unsupported($"'{path}' exists but holds no loadable manager object.",
                    hint: "Some ProjectSettings assets are text-only (e.g. ProjectVersion.txt) and have no SerializedObject.");

            // Walk every level, because projectsettings_set_property needs nested paths.
            var all = new List<JObject>();
            using (var so = new SerializedObject(obj))
            {
                SerializedProperty it, end = null;
                if (string.IsNullOrEmpty(parentPath))
                    it = so.GetIterator();
                else
                {
                    var parent = so.FindProperty(parentPath);
                    if (parent == null)
                        return ToolError.PropertyNotFound(so, parentPath, ToolName.Of(typeof(ProjectSettingsTools), nameof(GetProperties)));
                    it = parent.Copy();
                    end = parent.GetEndProperty();
                }

                // Enter the first child, then walk its visible siblings up to the parent's end.
                for (var more = it.NextVisible(enterChildren: true);
                     more && (end == null || !SerializedProperty.EqualContents(it, end));
                     more = it.NextVisible(enterChildren: false))
                {
                    if (it.name == "m_Script") continue;
                    all.Add(new JObject
                    {
                        ["propertyPath"] = it.propertyPath,
                        ["type"] = it.propertyType.ToString(),
                        ["value"] = SafeValue(it),
                        ["hasChildren"] = it.hasVisibleChildren,
                    });
                }
            }

            var page = ToolPaging.Page(all, offset, limit);
            return new JObject
            {
                ["settingsFile"] = settingsFile,
                ["path"] = path,
                ["parentPath"] = parentPath,
                ["totalCount"] = page.TotalCount,
                ["returned"] = page.Returned,
                ["offset"] = page.Offset,
                ["truncated"] = page.Truncated,
                ["properties"] = new JArray(page.Items)
            };
        }

        [McpTool("projectsettings_set_property",
            "Set one SerializedProperty on a ProjectSettings manager asset. settingsFile is an alias or 'ProjectSettings/X.asset'; propertyPath comes from projectsettings_get_properties; value uses the same JSON shape as component_set_property. NOTE: some settings only take effect after an editor restart.",
            RequiresApproval = true)]
        public static object SetProperty(
            [McpDescription("Alias (physics/time/audio/graphics/quality/...) or raw 'ProjectSettings/X.asset' path. See projectsettings_list_assets.")] string settingsFile,
            [McpDescription("SerializedProperty path from projectsettings_get_properties (e.g. 'm_Gravity', 'm_DefaultContactOffset').")] string propertyPath,
            [McpDescription("JSON value matching the property type. Scalars (bool/int/float/string) pass as-is. Vector2: {x,y}; Vector3: {x,y,z}; Color: {r,g,b,a}. Enums: name or int. See component_set_property for the full shape.")] JToken value)
        {
            var path = ResolveSettingsPath(settingsFile);
            if (path == null)
                return ToolError.NotFound("ProjectSettings file", settingsFile,
                    suggestion: ToolName.Of(typeof(ProjectSettingsTools), nameof(ProjectSettingsTools.ListAssets)));

            var obj = LoadSettingsObject(path);
            if (obj == null)
                return ToolError.UnityRefused($"'{path}' exists but holds no loadable manager object.");

            var so = new SerializedObject(obj);
            var prop = so.FindProperty(propertyPath);
            if (prop == null)
            {
                var missing = ToolError.PropertyNotFound(so, propertyPath, ToolName.Of(typeof(ProjectSettingsTools), nameof(ProjectSettingsTools.GetProperties)));
                so.Dispose();
                return missing;
            }

            var err = SerializedPropertyHelpers.ApplyValueToProperty(prop, value);
            if (err != null)
            {
                so.Dispose();
                return ToolError.InvalidArgument(err);
            }

            // ProjectSettings assets have no Undo tracking.
            so.ApplyModifiedPropertiesWithoutUndo();
            so.Dispose();
            AssetDatabase.SaveAssets();

            // Read back from a fresh SerializedObject to report what stuck.
            var readBackSo = new SerializedObject(LoadSettingsObject(path));
            var readBack = readBackSo.FindProperty(propertyPath);
            var readValue = readBack != null ? SafeValue(readBack) : null;
            readBackSo.Dispose();

            return new JObject
            {
                ["settingsFile"] = settingsFile,
                ["path"] = path,
                ["propertyPath"] = propertyPath,
                ["value"] = readValue
            };
        }

        // Enter Play Mode

        [McpTool("editorsettings_get_enter_play_mode",
            "Read EditorSettings Enter Play Mode options: whether the fast-enter optimization is enabled and which reloads (DisableDomainReload / DisableSceneReload) are skipped.")]
        public static object GetEnterPlayMode()
        {
            return new
            {
                enabled = EditorSettings.enterPlayModeOptionsEnabled,
                options = EditorSettings.enterPlayModeOptions,
                disableDomainReload = (EditorSettings.enterPlayModeOptions & EnterPlayModeOptions.DisableDomainReload) != 0,
                disableSceneReload = (EditorSettings.enterPlayModeOptions & EnterPlayModeOptions.DisableSceneReload) != 0
            };
        }

        [McpTool("editorsettings_set_enter_play_mode",
            "Configure EditorSettings Enter Play Mode options. Set enabled=true + disableDomainReload=true for fast play-mode iteration (skips the C# domain reload). Omit a flag to leave it unchanged.",
            RequiresApproval = true)]
        public static object SetEnterPlayMode(
            [McpDescription("Master switch for the fast-enter optimization. When false, Unity always does a full domain + scene reload.")] bool? enabled = null,
            [McpDescription("Skip the C# domain (script) reload on entering play mode — the big iteration-speed win. Requires enabled=true to take effect.")] bool? disableDomainReload = null,
            [McpDescription("Skip the scene reload on entering play mode. Requires enabled=true to take effect.")] bool? disableSceneReload = null)
        {
            if (enabled.HasValue)
                EditorSettings.enterPlayModeOptionsEnabled = enabled.Value;

            var opts = EditorSettings.enterPlayModeOptions;
            if (disableDomainReload.HasValue)
                opts = disableDomainReload.Value
                    ? opts | EnterPlayModeOptions.DisableDomainReload
                    : opts & ~EnterPlayModeOptions.DisableDomainReload;
            if (disableSceneReload.HasValue)
                opts = disableSceneReload.Value
                    ? opts | EnterPlayModeOptions.DisableSceneReload
                    : opts & ~EnterPlayModeOptions.DisableSceneReload;
            EditorSettings.enterPlayModeOptions = opts;

            return GetEnterPlayMode();
        }

        // Helpers

        // Fall back to a "(Type)" placeholder so one unreadable property does not abort the walk.
        private static JToken SafeValue(SerializedProperty p)
        {
            try { return SerializedPropertyHelpers.ReadValue(p); }
            catch (System.Exception) { return "(" + p.propertyType + ")"; }
        }
    }
}
