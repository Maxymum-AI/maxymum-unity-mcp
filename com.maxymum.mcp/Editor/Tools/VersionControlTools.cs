// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections.Generic;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor.VersionControl;
using VcTask = UnityEditor.VersionControl.Task;

namespace Maxymum.Mcp.Tools
{
    [McpToolGroup("VersionControl")]
    internal static class VersionControlTools
    {
        // Read only tools

        [McpTool("Get current UnityEditor.VersionControl provider status (enabled, active, online state).")]
        public static object GetStatus()
        {
            return new
            {
                enabled = Provider.enabled,
                isActive = Provider.isActive,
                onlineState = Provider.onlineState,
                offlineReason = Provider.offlineReason ?? ""
            };
        }

        [McpTool("Get VC state (checked out, added, locked, etc.) for a single asset.")]
        public static object GetAssetInfo(
            [McpDescription("Asset path, e.g. 'Assets/Scripts/Player.cs'")] string path)
        {
            if (!RequireActive(out var error)) return error;

            var asset = Provider.GetAssetByPath(path);
            if (asset == null)
                return McpToolResult.Error($"Version control has no record of '{path}'.",
                    hint: $"Call {ToolName.Of(typeof(VersionControlTools), nameof(VersionControlTools.GetChanges))} for the assets version control knows.", kind: "NotFound");

            // Refresh state from the server for an accurate snapshot.
            var list = new AssetList();
            list.Add(asset);
            var statusTask = Provider.Status(list, false);
            if (!WaitForTask(statusTask, out var waitError))
                return ToolError.Conflict(waitError);

            return SerializeAsset(asset);
        }

        [McpTool("List assets with local VC changes (checked out, added/deleted locally, etc.).")]
        public static object GetChanges(
            [McpDescription("Folders to scan. Default: entire Assets.")] string[] folders = null)
        {
            if (!RequireActive(out var error)) return error;

            var paths = folders != null && folders.Length > 0 ? folders : new[] { "Assets" };
            var targets = ResolveAssets(paths, out var resolveErr);
            if (resolveErr != null)
                return ToolError.NotFound("Asset in version control", resolveErr,
                    suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));

            var statusTask = Provider.Status(targets, true);
            if (!WaitForTask(statusTask, out var waitError))
                return ToolError.Conflict(waitError);

            var changed = new List<JObject>();
            if (statusTask.assetList != null)
            {
                foreach (var asset in statusTask.assetList)
                {
                    if (!HasLocalChange(asset.state)) continue;
                    changed.Add(SerializeAsset(asset));
                }
            }

            return new
            {
                count = changed.Count,
                changes = changed
            };
        }

        // Mutating tools
        // Every tool below needs RequiresApproval. Without it the tool advertises readOnlyHint true to clients.

        [McpTool("Check out assets for editing (e.g. Perforce p4 edit).", RequiresApproval = true)]
        public static object Checkout(
            [McpDescription("Asset paths")] string[] paths,
            [McpDescription("'Asset', 'Meta', or 'Both'")] string mode = "Both")
        {
            if (!RequireActive(out var error)) return error;

            var assets = ResolveAssets(paths, out var err);
            if (err != null) return ToolError.NotFound("Asset in version control", err,
                suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));

            var checkoutMode = ParseCheckoutMode(mode);
            var task = Provider.Checkout(assets, checkoutMode);
            return FinishTask(task, $"Checked out {assets.Count} asset(s)");
        }

        [McpTool("Add assets to VC (mark for add on next submit).", RequiresApproval = true)]
        public static object Add(
            [McpDescription("Asset paths")] string[] paths,
            [McpDescription("Recursively add folder children (default true)")] bool recursive = true)
        {
            if (!RequireActive(out var error)) return error;

            var assets = ResolveAssets(paths, out var err);
            if (err != null) return ToolError.NotFound("Asset in version control", err,
                suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));

            var task = Provider.Add(assets, recursive);
            return FinishTask(task, $"Added {assets.Count} asset(s) to VC");
        }

        [McpTool("Revert local changes on assets (discards edits since last sync). NOT UNDOABLE — uncommitted work is gone.", RequiresApproval = true)]
        public static object Revert(
            [McpDescription("Asset paths")] string[] paths,
            [McpDescription("'Normal', 'Unchanged', 'KeepModifications'")] string mode = "Normal")
        {
            if (!RequireActive(out var error)) return error;

            var assets = ResolveAssets(paths, out var err);
            if (err != null) return ToolError.NotFound("Asset in version control", err,
                suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));

            var revertMode = ParseRevertMode(mode);
            var task = Provider.Revert(assets, revertMode);
            return FinishTask(task, $"Reverted {assets.Count} asset(s)");
        }

        [McpTool("Mark assets for deletion in VC (e.g. Perforce p4 delete). Removes the LOCAL file "
            + "too — not undoable here; recovery is a sync from the server.",
            RequiresApproval = true)]
        public static object Delete(
            [McpDescription("Asset paths")] string[] paths)
        {
            if (!RequireActive(out var error)) return error;

            var assets = ResolveAssets(paths, out var err);
            if (err != null) return ToolError.NotFound("Asset in version control", err,
                suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));

            var task = Provider.Delete(assets);
            return FinishTask(task, $"Deleted {assets.Count} asset(s)");
        }

        [McpTool("Pull latest revision of assets from VC server. Overwrites local files; defaults to the ENTIRE Assets tree when no paths are given.", RequiresApproval = true)]
        public static object GetLatest(
            [McpDescription("Asset paths. Default: entire Assets.")] string[] paths = null)
        {
            if (!RequireActive(out var error)) return error;

            var targetPaths = paths != null && paths.Length > 0 ? paths : new[] { "Assets" };
            var assets = ResolveAssets(targetPaths, out var err);
            if (err != null) return ToolError.NotFound("Asset in version control", err,
                suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));

            var task = Provider.GetLatest(assets);
            return FinishTask(task, $"Updated {assets.Count} asset(s) to latest");
        }

        [McpTool("Lock or unlock assets on the VC server.", RequiresApproval = true)]
        public static object Lock(
            [McpDescription("Asset paths")] string[] paths,
            [McpDescription("True=lock, false=unlock")] bool @lock = true)
        {
            if (!RequireActive(out var error)) return error;

            var assets = ResolveAssets(paths, out var err);
            if (err != null) return ToolError.NotFound("Asset in version control", err,
                suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));

            var task = Provider.Lock(assets, @lock);
            var verb = @lock ? "Locked" : "Unlocked";
            return FinishTask(task, $"{verb} {assets.Count} asset(s)");
        }

        [McpTool("Submit (commit) pending changes to VC server with a description.", RequiresApproval = true)]
        public static object Submit(
            [McpDescription("Commit message")] string description,
            [McpDescription("Asset paths. Default: default changeset.")] string[] paths = null,
            [McpDescription("Save only, don't submit (create/update pending changelist)")] bool saveOnly = false)
        {
            if (!RequireActive(out var error)) return error;
            if (string.IsNullOrWhiteSpace(description))
                return ToolError.InvalidArgument("A non-empty description is required for submit.");

            AssetList assets = null;
            if (paths != null && paths.Length > 0)
            {
                assets = ResolveAssets(paths, out var err);
                if (err != null) return ToolError.NotFound("Asset in version control", err,
                    suggestion: ToolName.Of(typeof(AssetTools), nameof(AssetTools.Find)));
            }

            var changeSet = new ChangeSet(description);
            var task = Provider.Submit(changeSet, assets, description, saveOnly);
            var verb = saveOnly ? "Saved changelist" : "Submitted";
            var count = assets?.Count ?? 0;
            return FinishTask(task, count > 0 ? $"{verb} ({count} asset(s))" : verb);
        }

        // Helpers

        private static bool RequireActive(out McpToolResult error)
        {
            if (!Provider.enabled)
            {
                error = ToolError.Conflict("Version control provider is not enabled in Project Settings.",
                    hint: "Open Edit > Project Settings > Version Control and select a provider.");
                return false;
            }
            if (!Provider.isActive)
            {
                error = ToolError.Conflict(
                    $"Version control is not active (online state: {Provider.onlineState}, reason: {Provider.offlineReason}).",
                    hint: "Check the VC server connection in Project Settings > Version Control.");
                return false;
            }
            error = null;
            return true;
        }

        private static AssetList ResolveAssets(string[] paths, out string error)
        {
            error = null;
            var list = new AssetList();
            if (paths == null) return list;

            foreach (var path in paths)
            {
                if (string.IsNullOrEmpty(path)) continue;
                var asset = Provider.GetAssetByPath(path);
                if (asset == null)
                {
                    error = path;
                    return null;
                }
                list.Add(asset);
            }
            return list;
        }

        private static bool WaitForTask(VcTask task, out string error)
        {
            error = null;
            if (task == null)
            {
                error = "Provider returned a null task.";
                return false;
            }

            try
            {
                task.Wait();
            }
            catch (Exception ex)
            {
                error = $"Task wait failed: {ex.Message}";
                return false;
            }

            if (!task.success)
            {
                error = BuildTaskErrorMessage(task);
                return false;
            }
            return true;
        }

        private static object FinishTask(VcTask task, string successMessage)
        {
            if (!WaitForTask(task, out var err))
                return ToolError.Conflict(err);

            var assets = new List<JObject>();
            if (task.assetList != null && task.assetList.Count > 0)
            {
                foreach (var asset in task.assetList)
                    assets.Add(SerializeAsset(asset));
            }

            return new
            {
                message = successMessage,
                resultCode = task.resultCode,
                assets = assets.Count > 0 ? assets : null
            };
        }

        private static string BuildTaskErrorMessage(VcTask task)
        {
            var parts = new List<string> { $"VC task failed (code {task.resultCode})" };
            if (task.messages != null)
            {
                foreach (var msg in task.messages)
                {
                    var text = msg?.message;
                    if (!string.IsNullOrEmpty(text))
                        parts.Add(text);
                }
            }
            return string.Join(": ", parts);
        }

        private static JObject SerializeAsset(Asset asset)
        {
            return new JObject
            {
                ["path"] = asset.path,
                ["name"] = asset.name,
                ["isFolder"] = asset.isFolder,
                ["isMeta"] = asset.isMeta,
                ["state"] = asset.state.ToString(),
                ["readOnly"] = asset.readOnly,
                ["locked"] = asset.locked
            };
        }

        private static bool HasLocalChange(Asset.States state)
        {
            return (state & (Asset.States.CheckedOutLocal
                             | Asset.States.AddedLocal
                             | Asset.States.DeletedLocal
                             | Asset.States.LockedLocal
                             | Asset.States.MovedLocal)) != 0;
        }

        private static CheckoutMode ParseCheckoutMode(string mode)
        {
            if (string.IsNullOrEmpty(mode)) return CheckoutMode.Both;
            if (Enum.TryParse<CheckoutMode>(mode, true, out var parsed))
                return parsed;
            return CheckoutMode.Both;
        }

        private static RevertMode ParseRevertMode(string mode)
        {
            if (string.IsNullOrEmpty(mode)) return RevertMode.Normal;
            if (Enum.TryParse<RevertMode>(mode, true, out var parsed))
                return parsed;
            return RevertMode.Normal;
        }
    }
}
