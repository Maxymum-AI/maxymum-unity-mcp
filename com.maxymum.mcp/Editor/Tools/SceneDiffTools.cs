// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.IO;
using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Diff a scene or prefab by GameObject, component and property instead of raw YAML lines.</summary>
    /// <remarks>The before side comes from the checkpoint repository at a ref and the after side from disk. PrefabInstance modifications and reparenting are not interpreted.</remarks>
    [McpToolGroup("Scene")]
    internal static class SceneDiffTools
    {
        [McpTool("Semantic diff of a .unity scene or .prefab against a checkpoint: parses the Unity YAML on both sides and reports GameObjects added/removed/renamed, components added/removed, and changed scalar properties — readable where checkpoint_diff's raw unified diff is fileID-noise. Before side = the checkpoint Git repo at 'checkpointRef' (default latest checkpoint commit); after side = the live file on disk. PrefabInstance overrides and reparenting are not interpreted (a note points you to the raw diff). Read-only.",
                 RequiresApproval = false)]
        public static object SemanticDiff(
            [McpDescription("Project-relative path to the .unity or .prefab file (e.g. Assets/Scenes/SampleScene.unity).")] string path,
            [McpDescription("Checkpoint tag name or commit hash for the 'before' side. Omit to use the latest checkpoint commit.")] string checkpointRef = null)
        {
            if (!GitCheckpointStore.IsGitAvailable)
                return ToolError.Conflict("Git is not installed",
                    hint: "Install Git and restart Unity to enable checkpoints and semantic diffs.");

            if (string.IsNullOrWhiteSpace(path))
                return ToolError.InvalidArgument("path", path, hint: "provide a project-relative path to a .unity or .prefab file.");

            var ext = Path.GetExtension(path);
            if (!ext.Equals(".unity", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".prefab", StringComparison.OrdinalIgnoreCase))
                return ToolError.InvalidArgument("path", path,
                    hint: "semantic diff only supports Unity YAML scenes (.unity) and prefabs (.prefab). Use checkpoint_diff for other files.");

            // The checkpoint work tree is the project root, so one relative path names both file and blob.
            var relative = path.Replace('\\', '/').TrimStart('/');
            var projectRoot = Path.GetDirectoryName(Application.dataPath);
            var diskPath = Path.Combine(projectRoot, relative);

            if (!File.Exists(diskPath))
                return ToolError.FileNotFound(path,
                    hint: "no such file under the project root. Pass a path relative to the project root, e.g. Assets/Scenes/Main.unity.");

            string resolvedRef;
            string beforeText;
            try
            {
                using var store = GitCheckpointStore.Hold("reading a file from a checkpoint");
                if (string.IsNullOrWhiteSpace(checkpointRef))
                {
                    resolvedRef = GitCheckpointStore.ResolveHead();
                    if (resolvedRef == null)
                        return ToolError.Conflict("No checkpoints exist yet",
                            hint: "Run checkpoint_create first, then semantic-diff against it.");
                }
                else
                {
                    resolvedRef = GitCheckpointStore.ResolveTag(checkpointRef);
                    if (resolvedRef == null)
                        return ToolError.NotFound("Checkpoint", checkpointRef, suggestion: ToolName.Of(typeof(CheckpointTools), nameof(CheckpointTools.List)));
                }

                beforeText = GitCheckpointStore.ReadFileAtRef(resolvedRef, relative);
            }
            catch (GitCheckpointStore.StoreBusyException ex)
            {
                return CheckpointTools.StoreBusy(ex);
            }

            if (beforeText == null)
                return ToolError.NotFound("File in checkpoint", $"{resolvedRef}:{relative}",
                    suggestion: ToolName.Of(typeof(CheckpointTools), nameof(CheckpointTools.Diff)),
                    hint: "the file does not exist at that checkpoint (it may be new since the checkpoint). Compare with checkpoint_diff to confirm.");

            var afterText = File.ReadAllText(diskPath);

            var diff = SceneYamlDiff.Diff(beforeText, afterText);

            return new
            {
                path = relative,
                checkpointRef = resolvedRef,
                hasChanges = diff.HasChanges,
                addedGameObjects = diff.AddedGameObjects
                    .Select(g => new { fileId = g.FileId, name = g.Name })
                    .ToArray(),
                removedGameObjects = diff.RemovedGameObjects
                    .Select(g => new { fileId = g.FileId, name = g.Name })
                    .ToArray(),
                renamedGameObjects = diff.RenamedGameObjects
                    .Select(r => new { fileId = r.FileId, from = r.From, to = r.To })
                    .ToArray(),
                addedComponents = diff.AddedComponents
                    .Select(c => new { gameObjectFileId = c.GameObjectFileId, gameObject = c.GameObjectName, componentFileId = c.ComponentFileId, type = c.ComponentType })
                    .ToArray(),
                removedComponents = diff.RemovedComponents
                    .Select(c => new { gameObjectFileId = c.GameObjectFileId, gameObject = c.GameObjectName, componentFileId = c.ComponentFileId, type = c.ComponentType })
                    .ToArray(),
                changedProperties = diff.ChangedScalars
                    .Select(s => new { fileId = s.FileId, ownerType = s.OwnerType, ownerName = s.OwnerName, property = s.Property, from = s.From, to = s.To })
                    .ToArray(),
                notes = diff.Notes.ToArray()
            };
        }
    }
}
