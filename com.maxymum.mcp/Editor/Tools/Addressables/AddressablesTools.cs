// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Build;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Addressables tools, compiled only when com.unity.addressables is installed.</summary>
    [McpToolGroup("Addressables")]
    internal static class AddressablesTools
    {
        // Tools

        [McpTool(
            "Lists all Addressable groups in the active settings, with entry counts and default label.")]
        public static object ListGroups()
        {
            if (!TryGetSettings(out var settings, out var errResult)) return errResult;

            return settings.groups
                .Where(g => g != null)
                .Select(g => new
                {
                    name = g.Name,
                    entryCount = g.entries?.Count ?? 0,
                    isDefault = g.Default,
                    readOnly = g.ReadOnly
                })
                .ToArray();
        }

        [McpTool(
            "List Addressable entries, sorted by group then address. Pass a group or label to narrow. Paged: totalCount/truncated say whether more exist; offset/limit walk them.")]
        public static object ListEntries(
            [McpDescription("Group name (exact); omit for every group")] string group = null,
            [McpDescription("Label the entries must carry; omit for any")] string label = null,
            [McpDescription("Entries to skip, for paging")] [McpRange(0, int.MaxValue)] int offset = 0,
            [McpDescription("Entries to return")] [McpRange(1, 1000)] int limit = 200)
        {
            if (!TryGetSettings(out var settings, out var errResult)) return errResult;

            // An unknown group or label is an error, because an empty list would read as an empty group.
            if (!string.IsNullOrEmpty(group) && !settings.groups.Any(g => g != null && string.Equals(group, g.Name, StringComparison.Ordinal)))
                return ToolError.NotFound("Addressables group", group, suggestion: ToolName.Of(typeof(AddressablesTools), nameof(ListGroups)));
            if (!string.IsNullOrEmpty(label) && !settings.GetLabels().Contains(label))
                return ToolError.NotFound("Addressables label", label,
                    hint: $"The labels are: {string.Join(", ", settings.GetLabels())}.");

            var matching = settings.groups
                .Where(g => g != null
                            && (string.IsNullOrEmpty(group) || string.Equals(group, g.Name, StringComparison.Ordinal))
                            && g.entries != null)
                .SelectMany(g => g.entries.Where(e => e != null).Select(entry => (g, entry)))
                .Where(x => string.IsNullOrEmpty(label) || (x.entry.labels != null && x.entry.labels.Contains(label)))
                .OrderBy(x => x.g.Name, StringComparer.Ordinal)
                .ThenBy(x => x.entry.address, StringComparer.Ordinal)
                .ToList();
            var page = ToolPaging.Page(matching, offset, limit);
            return new
            {
                totalCount = page.TotalCount,
                returned = page.Returned,
                offset = page.Offset,
                truncated = page.Truncated,
                entries = page.Items.Select(x => new
                {
                    address = x.entry.address,
                    assetPath = x.entry.AssetPath,
                    guid = x.entry.guid,
                    group = x.g.Name,
                    labels = x.entry.labels?.Where(ls => ls != null).ToList() ?? new System.Collections.Generic.List<string>()
                }).ToList(),
            };
        }

        [McpTool(
            "Marks an asset as Addressable and adds it to a group (default group if omitted). " +
            "Idempotent: if the asset is already addressable, updates its group/address.",
            RequiresApproval = true)]
        public static object AddEntry(
            [McpDescription("Asset path (e.g. 'Assets/Prefabs/Enemy.prefab')")] string path,
            [McpDescription("Group name. Omit for the default group; a name that matches no group is refused (addressables_list_groups lists them).")] string group = null,
            [McpDescription("Address. Defaults to the asset path.")] string address = null)
        {
            if (!TryGetSettings(out var settings, out var errResult)) return errResult;

            var guid = AssetDatabase.AssetPathToGUID(path);
            if (string.IsNullOrEmpty(guid)) return ToolError.NotFound("Asset", path, suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));

            AddressableAssetGroup targetGroup;
            if (!string.IsNullOrEmpty(group))
            {
                targetGroup = settings.FindGroup(group);
                if (targetGroup == null)
                    return ToolError.NotFound("Addressable group", group, suggestion: ToolName.Of(typeof(AddressablesTools), nameof(AddressablesTools.ListGroups)));
            }
            else
            {
                targetGroup = settings.DefaultGroup;
                if (targetGroup == null) return ToolError.Conflict("This project has no default Addressables group.",
                    hint: $"Pass group, or create one with {ToolName.Of(typeof(AddressablesTools), nameof(CreateGroup))}.");
            }

            var entry = settings.CreateOrMoveEntry(guid, targetGroup, readOnly: false, postEvent: true);
            if (entry == null) return ToolError.UnityRefused("Failed to create/move entry");

            if (!string.IsNullOrEmpty(address))
                entry.SetAddress(address, postEvent: true);

            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();

            return new
            {
                assetPath = path,
                guid = guid,
                group = targetGroup.Name,
                address = entry.address
            };
        }

        [McpTool(
            "Removes the Addressable marking from an asset.",
            RequiresApproval = true)]
        public static object RemoveEntry(
            [McpDescription("Asset path")] string path)
        {
            if (!TryGetSettings(out var settings, out var errResult)) return errResult;
            var guid = AssetDatabase.AssetPathToGUID(path);
            if (string.IsNullOrEmpty(guid)) return ToolError.NotFound("Asset", path, suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));

            var ok = settings.RemoveAssetEntry(guid, postEvent: true);

            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
            return ok
                ? (object)$"Removed Addressable entry: {path}"
                : ToolError.NotFound("Addressable entry", path,
                    hint: $"'{path}' is not addressable. Make it addressable with {ToolName.Of(typeof(AddressablesTools), nameof(AddressablesTools.AddEntry))}, or call {ToolName.Of(typeof(AddressablesTools), nameof(AddressablesTools.ListEntries))} for the assets that are.");
        }

        [McpTool(
            "Changes the address of an existing Addressable entry.",
            RequiresApproval = true)]
        public static object SetAddress(
            [McpDescription("Asset path of the existing entry")] string path,
            [McpDescription("New address")] string address)
        {
            if (!TryGetEntry(path, out var settings, out var entry, out var errResult)) return errResult;
            entry.SetAddress(address, postEvent: true);

            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
            return $"Set address of '{path}' to '{address}'";
        }

        [McpTool(
            "Sets (overwrites) the labels on an existing Addressable entry. Unknown labels are added to the settings.",
            RequiresApproval = true)]
        public static object SetLabels(
            [McpDescription("Asset path of the existing entry")] string path,
            [McpDescription("Array of label names to apply (replaces current labels)")] string[] labels)
        {
            if (!TryGetEntry(path, out var settings, out var entry, out var errResult)) return errResult;

            foreach (var lbl in labels)
                settings.AddLabel(lbl, postEvent: false);

            if (entry.labels != null)
            {
                foreach (var l in entry.labels.ToList())
                    entry.SetLabel(l, enable: false, force: true, postEvent: false);
            }
            foreach (var l in labels)
                entry.SetLabel(l, enable: true, force: true, postEvent: false);

            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
            return $"Set {labels.Length} label(s) on '{path}'";
        }

        [McpTool(
            "Builds Addressables content (invokes AddressableAssetSettings.BuildPlayerContent). " +
            "Produces the runtime catalog and bundles under Library/com.unity.addressables/. " +
            "Returns the structured build result: error (null on success), duration, output path and location count.",
            RequiresApproval = true)]
        public static object Build()
        {
            if (!TryGetSettings(out _, out var errResult)) return errResult;

            AddressableAssetSettings.BuildPlayerContent(out AddressablesPlayerBuildResult result);
            // BuildPlayerContent reports a failed build through Error rather than throwing.
            if (!string.IsNullOrEmpty(result?.Error))
                return ToolError.Conflict($"The Addressables build failed: {result.Error}",
                    hint: "console_get_logs logType 'Error' shows the build's messages.");
            return new
            {
                error = string.IsNullOrEmpty(result?.Error) ? null : result.Error,
                duration = result?.Duration ?? 0d,
                outputPath = result?.OutputPath,
                locationCount = result?.LocationCount ?? 0
            };
        }

        [McpTool(
            "Deletes built Addressables content (invokes AddressableAssetSettings.CleanPlayerContent). " +
            "Clears the generated catalog and bundles for the active data builder.",
            RequiresApproval = true)]
        public static object CleanBuild()
        {
            if (!TryGetSettings(out _, out var errResult)) return errResult;

            AddressableAssetSettings.CleanPlayerContent();
            return "Cleaned Addressables build content.";
        }

        [McpTool(
            "Builds an Addressables content update against a previously built content-state file " +
            "(invokes ContentUpdateScript.BuildContentUpdate). Requires a prior full build that " +
            "produced an addressables_content_state.bin; conflicts if that file is missing or invalid.",
            RequiresApproval = true)]
        public static object BuildContentUpdate(
            [McpDescription("Path to the content-state .bin file. Defaults to the active profile's content-state path.")]
            string contentStatePath = null)
        {
            if (!TryGetSettings(out var settings, out var errResult)) return errResult;

            var statePath = string.IsNullOrEmpty(contentStatePath)
                ? ContentUpdateScript.GetContentStateDataPath(false)
                : contentStatePath;

            if (string.IsNullOrEmpty(statePath) || !System.IO.File.Exists(statePath))
                return ToolError.Conflict(
                    $"Content-state file not found: '{statePath}'.",
                    hint: "Run a full addressables_build first to produce addressables_content_state.bin.");

            // BuildContentUpdate returns null when the cached data does not fit the current settings.
            var result = ContentUpdateScript.BuildContentUpdate(settings, statePath);
            if (result == null)
                return ToolError.Conflict(
                    "Content update build aborted: the content-state file is invalid for the current settings.",
                    hint: "Re-run a full addressables_build to refresh the content state, then retry.");

            if (!string.IsNullOrEmpty(result.Error))
                return ToolError.Conflict($"The Addressables content update failed: {result.Error}",
                    hint: "console_get_logs logType 'Error' shows the build's messages.");
            return new
            {
                error = (string)null,
                duration = result.Duration,
                outputPath = result.OutputPath,
                locationCount = result.LocationCount,
                contentStatePath = statePath
            };
        }

        // Group management

        [McpTool(
            "Creates a new Addressable group with the standard BundledAssetGroupSchema + " +
            "ContentUpdateGroupSchema so it's immediately usable. Conflicts if a group with " +
            "that name already exists.",
            RequiresApproval = true)]
        public static object CreateGroup(
            [McpDescription("Name for the new group")] string groupName,
            [McpDescription("Mark the group read-only (cannot be edited in the UI). Default false.")]
            bool readOnly = false)
        {
            if (!TryGetSettings(out var settings, out var errResult)) return errResult;
            if (string.IsNullOrWhiteSpace(groupName))
                return ToolError.InvalidArgument("groupName", groupName, hint: "Provide a non-empty group name.");

            if (settings.FindGroup(groupName) != null)
                return ToolError.Conflict($"Addressable group already exists: '{groupName}'.",
                    hint: "Use addressables_list_groups to see existing groups.");

            var group = settings.CreateGroup(
                groupName,
                setAsDefaultGroup: false,
                readOnly: readOnly,
                postEvent: true,
                schemasToCopy: null,
                types: new[] { typeof(BundledAssetGroupSchema), typeof(ContentUpdateGroupSchema) });

            if (group == null)
                return ToolError.UnityRefused($"Failed to create group '{groupName}'.");

            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();

            return new
            {
                groupName = group.Name,
                guid = group.Guid,
                schemas = group.Schemas?.Where(s => s != null).Select(s => s.GetType().Name).ToArray()
                          ?? Array.Empty<string>()
            };
        }

        [McpTool(
            "Removes an Addressable group (deletes the group asset); the assets in it stop being " +
            "addressable. Refuses to remove the default group. NotFound if the group doesn't exist.",
            RequiresApproval = true)]
        public static object RemoveGroup(
            [McpDescription("Name of the group to remove")] string groupName)
        {
            if (!TryGetSettings(out var settings, out var errResult)) return errResult;

            var group = settings.FindGroup(groupName);
            if (group == null)
                return ToolError.NotFound("Addressable group", groupName, suggestion: ToolName.Of(typeof(AddressablesTools), nameof(AddressablesTools.ListGroups)));

            if (group.IsDefaultGroup())
                return ToolError.Conflict($"Cannot remove the default group: '{groupName}'.",
                    hint: "Set another group as default first, then remove this one.");

            settings.RemoveGroup(group);

            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
            return $"Removed Addressable group: '{groupName}'";
        }

        [McpTool(
            "Configures a group's BundledAssetGroupSchema. Only the supplied fields are changed " +
            "(omit to leave a field untouched). NotFound if the group or its bundled schema is absent.",
            RequiresApproval = true)]
        public static object SetGroupSchema(
            [McpDescription("Name of the group to configure")] string groupName,
            [McpDescription("Build path profile-variable name (e.g. 'Local.BuildPath', 'Remote.BuildPath').")]
            string buildPath = null,
            [McpDescription("Load path profile-variable name (e.g. 'Local.LoadPath', 'Remote.LoadPath').")]
            string loadPath = null,
            [McpDescription("Bundle packing mode: PackTogether, PackSeparately, or PackTogetherByLabel.")]
            string bundleMode = null,
            [McpDescription("Bundle compression: Uncompressed, LZ4, or LZMA.")]
            string compression = null,
            [McpDescription("Whether the group is included in the player build.")]
            bool? includeInBuild = null)
        {
            if (!TryGetSettings(out var settings, out var errResult)) return errResult;

            var group = settings.FindGroup(groupName);
            if (group == null)
                return ToolError.NotFound("Addressable group", groupName, suggestion: ToolName.Of(typeof(AddressablesTools), nameof(AddressablesTools.ListGroups)));

            var schema = group.GetSchema<BundledAssetGroupSchema>();
            if (schema == null)
                return ToolError.NotFound("BundledAssetGroupSchema on group", groupName,
                    hint: "Recreate the group with addressables_create_group, or add the schema in the Addressables window.");

            BundledAssetGroupSchema.BundlePackingMode? parsedMode = null;
            if (bundleMode != null)
            {
                if (!Enum.TryParse(bundleMode, ignoreCase: true, out BundledAssetGroupSchema.BundlePackingMode m))
                    return ToolError.InvalidArgument("bundleMode", bundleMode,
                        allowed: Enum.GetNames(typeof(BundledAssetGroupSchema.BundlePackingMode)));
                parsedMode = m;
            }

            BundledAssetGroupSchema.BundleCompressionMode? parsedCompression = null;
            if (compression != null)
            {
                if (!Enum.TryParse(compression, ignoreCase: true, out BundledAssetGroupSchema.BundleCompressionMode c))
                    return ToolError.InvalidArgument("compression", compression,
                        allowed: Enum.GetNames(typeof(BundledAssetGroupSchema.BundleCompressionMode)));
                parsedCompression = c;
            }

            // Check both names before setting either, so a bad loadPath leaves buildPath unchanged.
            var variables = settings.profileSettings.GetVariableNames();
            foreach (var (field, value) in new[] { ("buildPath", buildPath), ("loadPath", loadPath) })
            {
                if (value != null && !variables.Contains(value))
                    return ToolError.InvalidArgument(field, value, allowed: variables,
                        hint: "must be a profile-variable name (addressables_list_profiles lists them). Nothing was changed.");
            }
            if (buildPath != null) schema.BuildPath.SetVariableByName(settings, buildPath);
            if (loadPath != null) schema.LoadPath.SetVariableByName(settings, loadPath);

            if (parsedMode.HasValue) schema.BundleMode = parsedMode.Value;
            if (parsedCompression.HasValue) schema.Compression = parsedCompression.Value;
            if (includeInBuild.HasValue) schema.IncludeInBuild = includeInBuild.Value;

            EditorUtility.SetDirty(schema);
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();

            return new
            {
                groupName = group.Name,
                buildPath = schema.BuildPath.GetName(settings),
                loadPath = schema.LoadPath.GetName(settings),
                bundleMode = schema.BundleMode,
                compression = schema.Compression,
                includeInBuild = schema.IncludeInBuild
            };
        }

        [McpTool("Create the project's Addressables settings, with a default local group, in Assets/AddressableAssetsData, as the Groups window's 'Create Addressables Settings' button does. Refused when the project has them already.",
            RequiresApproval = true, Effect = McpToolEffect.MutatesAdditively)]
        public static object CreateSettings()
        {
            if (AddressableAssetSettingsDefaultObject.Settings != null)
                return ToolError.Conflict("This project already has Addressables settings. Nothing was changed.",
                    hint: $"Use {ToolName.Of(typeof(AddressablesTools), nameof(ListGroups))} to see its groups.");
            var settings = AddressableAssetSettingsDefaultObject.GetSettings(create: true);
            if (settings == null)
                return ToolError.UnityRefused("Unity did not create the Addressables settings.");
            AssetDatabase.SaveAssets();
            return new
            {
                path = AssetDatabase.GetAssetPath(settings),
                groups = settings.groups.Where(g => g != null).Select(g => g.Name).ToArray(),
                defaultGroup = settings.DefaultGroup?.Name,
            };
        }

        [McpTool("Read one Addressable group's settings: whether it is the default or read-only, its schemas, its bundle settings (build and load paths, packing, compression, included in build) and whether its content is static.")]
        public static object GetGroupSchema(
            [McpDescription("Name of the group")] string groupName)
        {
            if (!TryGetSettings(out var settings, out var errResult)) return errResult;
            var group = settings.FindGroup(groupName);
            if (group == null)
                return ToolError.NotFound("Addressable group", groupName, suggestion: ToolName.Of(typeof(AddressablesTools), nameof(ListGroups)));

            var bundled = group.GetSchema<BundledAssetGroupSchema>();
            var contentUpdate = group.GetSchema<ContentUpdateGroupSchema>();
            return new
            {
                groupName = group.Name,
                isDefault = group.IsDefaultGroup(),
                readOnly = group.ReadOnly,
                schemas = group.Schemas?.Where(s => s != null).Select(s => s.GetType().Name).ToArray() ?? Array.Empty<string>(),
                bundled = bundled == null ? null : new
                {
                    buildPath = bundled.BuildPath.GetName(settings),
                    loadPath = bundled.LoadPath.GetName(settings),
                    bundleMode = bundled.BundleMode.ToString(),
                    compression = bundled.Compression.ToString(),
                    includeInBuild = bundled.IncludeInBuild,
                    includeAddressInCatalog = bundled.IncludeAddressInCatalog,
                    bundleNaming = bundled.BundleNaming.ToString(),
                },
                contentUpdate = contentUpdate == null ? null : new { staticContent = contentUpdate.StaticContent },
            };
        }

        [McpTool("Make an Addressable group the default one, where new entries go when no group is named. A read-only group cannot be the default.",
            RequiresApproval = true)]
        public static object SetDefaultGroup(
            [McpDescription("Name of the group")] string groupName)
        {
            if (!TryGetSettings(out var settings, out var errResult)) return errResult;
            var group = settings.FindGroup(groupName);
            if (group == null)
                return ToolError.NotFound("Addressable group", groupName, suggestion: ToolName.Of(typeof(AddressablesTools), nameof(ListGroups)));
            // The setter only logs an error for a read-only group and keeps the old default.
            if (!group.CanBeSetAsDefault())
                return ToolError.Conflict($"'{groupName}' is read-only, and a read-only group cannot be the default. Nothing was changed.",
                    hint: $"Pick a group that is not read-only; {ToolName.Of(typeof(AddressablesTools), nameof(GetGroupSchema))} says whether a group is.");

            var previous = settings.DefaultGroup?.Name;
            settings.DefaultGroup = group;
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
            return new { groupName = settings.DefaultGroup.Name, previousDefault = previous };
        }

        [McpTool("Rename an Addressable group; its asset file is renamed with it and its entries stay in it.",
            RequiresApproval = true)]
        public static object RenameGroup(
            [McpDescription("Current name of the group")] string groupName,
            [McpDescription("New name; may not contain '/' or '\\', or be the name of another group")] string newName)
        {
            if (!TryGetSettings(out var settings, out var errResult)) return errResult;
            var group = settings.FindGroup(groupName);
            if (group == null)
                return ToolError.NotFound("Addressable group", groupName, suggestion: ToolName.Of(typeof(AddressablesTools), nameof(ListGroups)));
            // The setter swaps slashes for dashes and only logs a failed file rename, so refuse such names first.
            if (string.IsNullOrWhiteSpace(newName) || newName.Trim() != newName
                || newName.IndexOfAny(new[] { '/', '\\' }) >= 0 || newName.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
                return ToolError.InvalidArgument("newName", newName,
                    hint: "Use a plain name without slashes, characters a file name cannot hold, or leading/trailing spaces. Nothing was changed.");
            if (string.Equals(newName, groupName, StringComparison.Ordinal))
                return new { groupName, unchanged = true };
            var other = settings.groups.FirstOrDefault(g => g != null && g != group && string.Equals(g.Name, newName, StringComparison.OrdinalIgnoreCase));
            if (other != null)
                return ToolError.Conflict($"There is already an Addressable group called '{other.Name}'. Nothing was changed.",
                    hint: "Pick another name, or remove that group first.");

            group.Name = newName;
            if (!string.Equals(group.Name, newName, StringComparison.Ordinal))
                return ToolError.UnityRefused($"Unity did not rename the group '{groupName}' to '{newName}'.");
            AssetDatabase.SaveAssets();
            return new { groupName = group.Name, previousName = groupName, path = AssetDatabase.GetAssetPath(group) };
        }

        // Profile management

        [McpTool(
            "Lists Addressables profiles with their variable names, marking the active profile.")]
        public static object ListProfiles()
        {
            if (!TryGetSettings(out var settings, out var errResult)) return errResult;

            var profileSettings = settings.profileSettings;
            var activeId = settings.activeProfileId;
            var variableNames = profileSettings.GetVariableNames();

            return profileSettings.GetAllProfileNames()
                .Select(name =>
                {
                    var id = profileSettings.GetProfileId(name);
                    return new
                    {
                        name,
                        id,
                        isActive = string.Equals(id, activeId, StringComparison.Ordinal),
                        variables = variableNames.Select(v => new
                        {
                            name = v,
                            value = profileSettings.GetValueByName(id, v)
                        }).ToArray()
                    };
                })
                .ToArray();
        }

        [McpTool(
            "Creates a new Addressables profile (copying values from the active profile). " +
            "Conflicts if a profile with that name already exists.",
            RequiresApproval = true)]
        public static object CreateProfile(
            [McpDescription("Name for the new profile")] string name)
        {
            if (!TryGetSettings(out var settings, out var errResult)) return errResult;
            if (string.IsNullOrWhiteSpace(name))
                return ToolError.InvalidArgument("name", name, hint: "Provide a non-empty profile name.");

            var profileSettings = settings.profileSettings;
            // AddProfile returns the existing id for a duplicate name, so check first.
            if (profileSettings.GetAllProfileNames().Contains(name))
                return ToolError.Conflict($"Addressables profile already exists: '{name}'.",
                    hint: "Use addressables_list_profiles to see existing profiles.");

            var id = profileSettings.AddProfile(name, settings.activeProfileId);

            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
            return new { name, id };
        }

        [McpTool(
            "Sets the active Addressables profile by name. NotFound if no such profile exists.",
            RequiresApproval = true)]
        public static object SetActiveProfile(
            [McpDescription("Name of the profile to activate")] string name)
        {
            if (!TryGetSettings(out var settings, out var errResult)) return errResult;

            var id = settings.profileSettings.GetProfileId(name);
            if (string.IsNullOrEmpty(id))
                return ToolError.NotFound("Addressables profile", name, suggestion: ToolName.Of(typeof(AddressablesTools), nameof(AddressablesTools.ListProfiles)));

            settings.activeProfileId = id;

            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
            return new { name, id, isActive = true };
        }

        [McpTool(
            "Sets the value of a named variable in an Addressables profile (by profile name). " +
            "NotFound if the profile or variable doesn't exist.",
            RequiresApproval = true)]
        public static object SetProfileVariable(
            [McpDescription("Name of the profile to edit")] string profileName,
            [McpDescription("Profile variable name (e.g. 'RemoteLoadPath')")] string variableName,
            [McpDescription("New value for the variable")] string value)
        {
            if (!TryGetSettings(out var settings, out var errResult)) return errResult;

            var profileSettings = settings.profileSettings;
            var id = profileSettings.GetProfileId(profileName);
            if (string.IsNullOrEmpty(id))
                return ToolError.NotFound("Addressables profile", profileName, suggestion: ToolName.Of(typeof(AddressablesTools), nameof(AddressablesTools.ListProfiles)));

            if (!profileSettings.GetVariableNames().Contains(variableName))
                return ToolError.NotFound("Addressables profile variable", variableName,
                    suggestion: ToolName.Of(typeof(AddressablesTools), nameof(AddressablesTools.ListProfiles)));

            profileSettings.SetValue(id, variableName, value);

            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
            return new { profileName, variableName, value = profileSettings.GetValueByName(id, variableName) };
        }

        // Helpers

        static bool TryGetSettings(out AddressableAssetSettings settings, out McpToolResult errResult)
        {
            errResult = null;
            settings = AddressableAssetSettingsDefaultObject.Settings;
            if (settings == null)
            {
                errResult = ToolError.Conflict("Addressables settings asset not found.",
                    hint: $"Create them with {ToolName.Of(typeof(AddressablesTools), nameof(CreateSettings))}.");
                return false;
            }
            return true;
        }

        static bool TryGetEntry(string assetPath, out AddressableAssetSettings settings, out AddressableAssetEntry entry, out McpToolResult errResult)
        {
            entry = null;
            if (!TryGetSettings(out settings, out errResult)) return false;
            var guid = AssetDatabase.AssetPathToGUID(assetPath);
            if (string.IsNullOrEmpty(guid))
            {
                errResult = ToolError.NotFound("Asset", assetPath, suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));
                return false;
            }

            entry = settings.FindAssetEntry(guid);
            if (entry == null)
            {
                errResult = ToolError.NotFound("Addressable entry", assetPath,
                    hint: $"'{assetPath}' is not addressable. Make it addressable with {ToolName.Of(typeof(AddressablesTools), nameof(AddressablesTools.AddEntry))}, or call {ToolName.Of(typeof(AddressablesTools), nameof(AddressablesTools.ListEntries))} for the assets that are.");
                return false;
            }
            return true;
        }
    }
}
