// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Maxymum.Mcp.Editor.Unity.Settings;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>
    /// Checkpoints of Assets, ProjectSettings and Packages in a private Git repository outside the project.
    /// The store stays out of Library because deleting Library is standard Unity advice.
    /// Without git every checkpoint tool refuses. A file copy fallback would quietly lose script changes.
    /// A checkpoint name is a Git tag, and restore and delete also take a commit hash.
    /// </summary>
    [McpToolGroup("Checkpoint")]
    // Resetting these statics on a play mode change at worst repeats one console line or queues one extra session checkpoint.
    [Unity.Scripting.LifecycleManagement.AutoStaticsCleanup]
    internal static partial class CheckpointTools
    {
        [InitializeOnLoadMethod]
        private static void OnDomainLoad()
        {
            McpServerBootstrap.SessionInitialized -= OnSessionInitialized;
            McpServerBootstrap.SessionInitialized += OnSessionInitialized;
            AssemblyReloadEvents.beforeAssemblyReload -= RememberInterruptedSessionCheckpoint;
            AssemblyReloadEvents.beforeAssemblyReload += RememberInterruptedSessionCheckpoint;
            TestRunListener.RunEnded -= TakeSessionCheckpointHeldForTestRun;
            TestRunListener.RunEnded += TakeSessionCheckpointHeldForTestRun;

            // A reload kills every git process, which stopped the last session checkpoint, so take it again.
            if (SessionState.GetBool(InterruptedSessionCheckpointKey, false))
            {
                SessionState.EraseBool(InterruptedSessionCheckpointKey);
                _ = Maxymum.Mcp.Editor.Unity.Threading.MainThreadDispatcher.InvokeAsync(RequestSessionCheckpoint);
            }
        }

        const string InterruptedSessionCheckpointKey = "MaxymumMcp.SessionCheckpointInterrupted";

        static void OnSessionInitialized(string sessionId)
        {
            // This runs on the HTTP thread. Unlike delayCall, the dispatcher queue runs while the editor is
            // unfocused, and runs this before any later tool call.
            _ = Maxymum.Mcp.Editor.Unity.Threading.MainThreadDispatcher.InvokeAsync(RequestSessionCheckpoint);
        }

        // Session start checkpoint
        // A client that opens a session per call asks for a checkpoint per call. A request that arrives during a run folds into one more run after it.

        internal const int Idle = 0, Running = 1, RunningAndRequested = 2;
        static int s_sessionCheckpoint;

        /// <summary>Set when a reload killed the running session checkpoint.</summary>
        static volatile bool s_sessionCheckpointInterrupted;

        /// <summary>Start the session checkpoint on the main thread, or fold the request into one more run after the current one.</summary>
        internal static void RequestSessionCheckpoint()
        {
            if (!McpServerBootstrap.AutoCheckpointEnabled) return;
            if (!GitCheckpointStore.IsGitAvailable) return;
            // Git reading the project during a test run makes the tests' asset writes fail.
            if (TestRunListener.RunInProgress)
            {
                SessionState.SetBool(HeldForTestRunKey, true);
                return;
            }
            if (TryBeginRun(ref s_sessionCheckpoint)) StartSessionCheckpoint();
        }

        // Kept in SessionState so a script reload during the test run keeps it.
        const string HeldForTestRunKey = "MaxymumMcp.SessionCheckpointHeldForTestRun";

        static void TakeSessionCheckpointHeldForTestRun()
        {
            if (!SessionState.GetBool(HeldForTestRunKey, false)) return;
            SessionState.EraseBool(HeldForTestRunKey);
            RequestSessionCheckpoint();
        }

        /// <summary>Start a run when idle, or owe one more run when one is already going. True means the caller starts the run now.</summary>
        internal static bool TryBeginRun(ref int state)
        {
            while (true)
            {
                var current = System.Threading.Volatile.Read(ref state);
                if (current == Idle)
                {
                    if (System.Threading.Interlocked.CompareExchange(ref state, Running, Idle) == Idle) return true;
                    continue;
                }
                if (current == Running
                    && System.Threading.Interlocked.CompareExchange(ref state, RunningAndRequested, Running) != Running)
                    continue;
                return false;
            }
        }

        /// <summary>End a run, and hand back the owed run when there is one. With <paramref name="mayRerun"/> false the state goes idle, since the domain is going away.</summary>
        internal static bool FinishRun(ref int state, bool mayRerun)
        {
            while (true)
            {
                var current = System.Threading.Volatile.Read(ref state);
                if (current == RunningAndRequested && mayRerun)
                {
                    if (System.Threading.Interlocked.CompareExchange(ref state, Running, RunningAndRequested) == RunningAndRequested)
                        return true;
                    continue;
                }
                if (System.Threading.Interlocked.CompareExchange(ref state, Idle, current) == current) return false;
            }
        }

        /// <summary>Take the session checkpoint on the main thread while holding <see cref="Running"/>. Only the git work leaves the main thread.</summary>
        static void StartSessionCheckpoint()
        {
            System.Threading.Tasks.Task<object> job = null;
            try
            {
                if (!ShouldSkipFirstAutoCheckpoint())
                    job = Create(McpServerBootstrap.AutoCheckpointName);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Maxymum MCP] Could not take the automatic snapshot: {ex.Message}");
            }

            if (job == null)
            {
                FinishSessionCheckpoint();
                return;
            }

            // Not awaited, so the main thread stays free. The continuation logs failures only.
            job.ContinueWith(t =>
            {
                try
                {
                    if (Maxymum.Mcp.Editor.Unity.ChildProcess.IsStopping)
                        s_sessionCheckpointInterrupted = true;
                    else if (t.IsFaulted)
                        Debug.LogWarning($"[Maxymum MCP] Could not take the automatic snapshot: {t.Exception?.GetBaseException().Message}");
                    // A cancelled task is not faulted, and its .Result would throw unobserved here.
                    else if (t.IsCompletedSuccessfully && t.Result is McpToolResult err && err.IsError)
                        Debug.LogWarning($"[Maxymum MCP] The automatic snapshot was skipped: {err.Content[0].Text}");
                }
                finally
                {
                    FinishSessionCheckpoint();
                }
            }, System.Threading.Tasks.TaskScheduler.Default);
        }

        /// <summary>End the session checkpoint and start the owed one if any. Safe on any thread.</summary>
        static void FinishSessionCheckpoint()
        {
            if (FinishRun(ref s_sessionCheckpoint, mayRerun: !Maxymum.Mcp.Editor.Unity.ChildProcess.IsStopping))
                _ = Maxymum.Mcp.Editor.Unity.Threading.MainThreadDispatcher.InvokeAsync(StartSessionCheckpoint);
        }

        /// <summary>Note an unfinished session checkpoint in SessionState before a reload, so the next domain retries it. The continuation cannot write SessionState off the main thread.</summary>
        static void RememberInterruptedSessionCheckpoint()
        {
            if (s_sessionCheckpointInterrupted
                || System.Threading.Volatile.Read(ref s_sessionCheckpoint) != Idle)
                SessionState.SetBool(InterruptedSessionCheckpointKey, true);
        }

        private static bool s_announcedFirstCheckpointSkip;

        /// <summary>Skip the automatic checkpoint when the project has none yet, since the first one hashes every asset and takes minutes on a large project.</summary>
        internal static bool ShouldSkipFirstAutoCheckpoint()
        {
            // A busy store means a checkpoint is being written, so the first snapshot is already under way.
            if (GitCheckpointStore.TryHasAnyCheckpoint() ?? true) return false;

            if (!s_announcedFirstCheckpointSkip)
            {
                s_announcedFirstCheckpointSkip = true;
                Debug.Log("[Maxymum MCP] Auto-checkpoint skipped: this project has no checkpoints yet, and "
                        + "the first one snapshots every asset — minutes of work on a large project. "
                        + "Run checkpoint_create once and automatic checkpoints take over from there.");
            }
            return true;
        }

        // Tools

        [McpTool("Save open scenes, then commit Assets/, ProjectSettings/, Packages/ to a private Git repo stored outside the project. Tags with given name (overwrites prior tag). Fails without git.",
                 RequiresApproval = true)]
        public static async System.Threading.Tasks.Task<object> Create(
            [McpDescription("Checkpoint name (alphanumerics, _, -, .). Used as Git tag.")] string name)
        {
            if (!GitCheckpointStore.IsGitAvailable)
                return ToolError.Conflict("Git is not installed",
                    hint: "Install Git and restart Unity to enable checkpoints.");

            var err = ValidateName(name);
            if (err != null) return ToolError.InvalidArgument(err);

            // Calls that change the project wait until the git step ends.
            using var pending = GitCheckpointStore.SnapshotPending();

            // Save dirty scenes and assets so the snapshot matches the editor.
            var saveNote = SaveAllOpenScenesAndAssets();

            // McpServerSettings works only on the main thread, so read it before the pool thread work.
            var retention = McpServerSettings.instance.CheckpointRetention;
            var budgetMb = McpServerSettings.instance.CheckpointMaxStoreMb;
            var retentionDays = McpServerSettings.instance.CheckpointRetentionDays;

            // Git runs off the main thread, since the first checkpoint takes minutes. It touches no Unity API.
            // Commit, tag and prune hold the store together, so no other checkpoint lands between them.
            (string hash, bool tagged, bool replaced) work;
            try
            {
                work = await System.Threading.Tasks.Task.Run(() =>
                {
                    using var store = GitCheckpointStore.Hold("writing a checkpoint");
                    var existed = GitCheckpointStore.ResolveTag(name) != null;
                    var h = GitCheckpointStore.CreateCommit($"checkpoint: {name}");
                    if (h == null) return (hash: (string)null, tagged: false, replaced: false);
                    var ok = GitCheckpointStore.CreateOrReplaceTag(name, h);
                    if (ok) GitCheckpointStore.Prune(retention, budgetMb, retentionDays);
                    return (hash: h, tagged: ok, replaced: existed);
                }).ConfigureAwait(false);
            }
            catch (GitCheckpointStore.StoreBusyException ex)
            {
                // Off the main thread the store waits, so busy means a script reload.
                // Scenes were already saved, so the hint cannot say nothing changed.
                return ToolError.Conflict($"Checkpoint '{name}' was not created: {ex.Message}",
                    hint: "No snapshot was taken. Create it again once the reload has finished.");
            }

            var hash = work.hash;
            if (hash == null && Maxymum.Mcp.Editor.Unity.ChildProcess.IsStopping)
                return ToolError.Conflict($"Checkpoint '{name}' was not created: the editor started reloading scripts, which stops every git process first.",
                    hint: "Create it again once the reload has finished.");
            if (hash == null)
                return ToolError.Conflict("Failed to create commit",
                    hint: "Look at the warning logged above in the Unity Console for the git error.");

            if (!work.tagged)
                return ToolError.UnityRefused($"Commit '{hash}' was created, but tagging it as '{name}' failed.");

            if (saveNote != null)
            {
                // Report what the snapshot misses, or a restore looks like lost work.
                return new
                {
                    name,
                    hash,
                    createdUtc = DateTime.UtcNow.ToString("o"),
                    replacedExisting = work.replaced,
                    note = saveNote
                };
            }

            return new
            {
                name,
                hash,
                createdUtc = DateTime.UtcNow.ToString("o"),
                replacedExisting = work.replaced
            };
        }

        [McpTool("Diff the current working tree (live Assets/, ProjectSettings/, Packages/) against a checkpoint to answer \"what did I change since the checkpoint?\" before create/restore. Default compares against the latest checkpoint commit. nameOnly=true returns just the changed-file list with A/M/D status (cheap); nameOnly=false adds the full unified diff — note that .unity/.prefab YAML diffs are fileID-noisy and hard to interpret (a semantic differ is out of scope). Read-only.",
                 RequiresApproval = false)]
        public static object Diff(
            [McpDescription("Tag name or commit hash to compare against. Omit to use the latest checkpoint commit.")] string checkpointRef = null,
            [McpDescription("true: changed-file list only (A/M/D status). false: also include the full unified diff body.")] bool nameOnly = true)
        {
            if (!GitCheckpointStore.IsGitAvailable)
                return ToolError.Conflict("Git is not installed",
                    hint: "Install Git and restart Unity to enable checkpoints.");

            try
            {
                using var store = GitCheckpointStore.Hold("diffing against a checkpoint");

                var resolved = ResolveDiffRef(checkpointRef, out var resolveErr);
                if (resolveErr != null) return resolveErr;

                var diff = GitCheckpointStore.DiffWorkingTree(resolved, nameOnly);
                if (!diff.Ok)
                    return ToolError.Conflict("Failed to diff against checkpoint",
                        hint: diff.Error);

                var changed = diff.Entries
                    .Select(e => new { status = e.Status, path = e.Path })
                    .ToArray();

                if (nameOnly)
                    return new { checkpointRef = resolved, changedFiles = changed };

                return new { checkpointRef = resolved, changedFiles = changed, rawDiff = diff.RawDiff };
            }
            catch (GitCheckpointStore.StoreBusyException ex)
            {
                return StoreBusy(ex);
            }
        }

        [McpTool("Restore project to a checkpoint, discarding later changes to Assets/, ProjectSettings/, Packages/ (they are first kept as a 'before-restore-<time>' checkpoint, so the restore can be undone). Accepts tag name or commit hash. Edit mode only. Set dryRun=true to PREVIEW the blast radius (which files the restore would change or discard) without touching the working tree.",
                 RequiresApproval = true)]
        public static object Restore(
            [McpDescription("Tag name or commit hash")] string name,
            [McpDescription("true: preview which files restore would change/discard without resetting; false: actually restore.")] bool dryRun = false)
        {
            if (!GitCheckpointStore.IsGitAvailable)
                return ToolError.Conflict("Git is not installed",
                    hint: "Install Git and restart Unity to enable checkpoints.");

            if (EditorApplication.isPlayingOrWillChangePlaymode)
                return ToolError.WrongMode("Edit mode", "play mode",
                    hint: "call editor_stop to exit play mode before restoring a checkpoint.");

            if (string.IsNullOrEmpty(name))
                return ToolError.InvalidArgument("name is required");

            try
            {
                // Take the store before the scene save, so a busy answer can truly say nothing changed.
                using var store = GitCheckpointStore.Hold("restoring a checkpoint");

                var hash = GitCheckpointStore.ResolveTag(name);
                if (hash == null)
                    return ToolError.NotFound("Checkpoint", name, suggestion: ToolName.Of(typeof(CheckpointTools), nameof(CheckpointTools.List)));

                if (dryRun)
                {
                    var preview = GitCheckpointStore.DiffWorkingTree(hash, nameOnly: true);
                    if (!preview.Ok)
                        return ToolError.Conflict("Failed to compute restore preview",
                            hint: preview.Error);

                    return new
                    {
                        name,
                        hash,
                        dryRun = true,
                        wouldChange = preview.Entries
                            .Select(e => new { status = e.Status, path = e.Path })
                            .ToArray(),
                        note = "Preview only — nothing was changed. Restore would reset these paths to the checkpoint and clean untracked files within Assets/, ProjectSettings/, Packages/."
                    };
                }

                // Save first so the checkpoint kept before the reset holds unsaved edits.
                var saveNote = SaveAllOpenScenesAndAssets();

                // Reopen every saved scene that was open, since reopening only the active one closes the additive ones.
                var activeBefore = UnityEngine.SceneManagement.SceneManager.GetActiveScene().path;
                var openBefore = Enumerable.Range(0, UnityEngine.SceneManagement.SceneManager.sceneCount)
                    .Select(UnityEngine.SceneManagement.SceneManager.GetSceneAt)
                    .Where(sc => sc.isLoaded && !string.IsNullOrEmpty(sc.path))
                    .Select(sc => sc.path).ToList();

                if (!GitCheckpointStore.Restore(hash, out var beforeRestore))
                    return ToolError.Conflict("Failed to restore checkpoint",
                        hint: "Check the warning above for the git error.");

                AssetDatabase.Refresh(ImportAssetOptions.ForceUpdate);

                var reopened = new List<string>();
                foreach (var scenePath in openBefore.Where(System.IO.File.Exists))
                {
                    EditorSceneManager.OpenScene(scenePath, reopened.Count == 0 ? OpenSceneMode.Single : OpenSceneMode.Additive);
                    reopened.Add(scenePath);
                }
                var active = UnityEngine.SceneManagement.SceneManager.GetSceneByPath(activeBefore);
                if (active.IsValid() && active.isLoaded) UnityEngine.SceneManagement.SceneManager.SetActiveScene(active);

                return new
                {
                    name,
                    hash,
                    beforeRestore,
                    note = beforeRestore != null
                        ? $"What this restore discarded is kept as checkpoint '{beforeRestore}': checkpoint_restore it to undo."
                        : "The state before the restore could not be kept as a checkpoint (see the console)."
                };
            }
            catch (GitCheckpointStore.StoreBusyException ex)
            {
                return StoreBusy(ex);
            }
        }

        [McpTool("List checkpoints NEWEST FIRST with commit hash, message, timestamp, plus the disk size of the checkpoint store and its configured budget. Paged: totalCount/truncated say whether more exist; offset/limit walk them; nameFilter narrows by substring first.")]
        public static object List(
            [McpDescription("Case-insensitive substring of the checkpoint name. Applied BEFORE paging.")] string nameFilter = null,
            [McpDescription("Checkpoints to skip (newest first), for paging.")] int offset = 0,
            [McpDescription("Checkpoints to return.")] [McpRange(1, 200)] int limit = 50)
        {
            if (!GitCheckpointStore.IsGitAvailable)
                return ToolError.Conflict("Git is not installed",
                    hint: "Install Git and restart Unity to enable checkpoints.");
            if (offset < 0) return ToolError.InvalidArgument("offset", offset, hint: "0 or more");

            IReadOnlyList<GitCheckpointStore.TagRecord> tags;
            try
            {
                tags = GitCheckpointStore.ListTags();
            }
            catch (GitCheckpointStore.StoreBusyException ex)
            {
                return StoreBusy(ex);
            }

            var page = PageCheckpoints(tags, nameFilter, offset, limit, out var total);
            var checkpoints = page.Select(t => new
            {
                name = t.Name,
                hash = t.CommitHash,
                message = t.Message,
                createdUtc = DateTimeOffset.FromUnixTimeSeconds(t.UnixSeconds).UtcDateTime.ToString("o")
            }).ToArray();

            // Checkpoint sizes vary widely, so the count says little about disk cost.
            var bytes = GitCheckpointStore.StoreSizeBytes();
            return new
            {
                totalCount = total,
                returned = checkpoints.Length,
                offset,
                truncated = offset + checkpoints.Length < total,
                checkpoints,
                storeSizeBytes = bytes,
                storeSize = GitCheckpointStore.FormatBytes(bytes),
                storeBudgetMb = McpServerSettings.instance.CheckpointMaxStoreMb,
            };
        }

        /// <summary>Filter, sort and page checkpoints newest first. Ties sort by name so pages stay stable.</summary>
        internal static IReadOnlyList<GitCheckpointStore.TagRecord> PageCheckpoints(
            IEnumerable<GitCheckpointStore.TagRecord> tags, string nameFilter, int offset, int limit, out int total)
        {
            var matching = (tags ?? Enumerable.Empty<GitCheckpointStore.TagRecord>())
                .Where(t => string.IsNullOrEmpty(nameFilter)
                            || (t.Name ?? "").IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderByDescending(t => t.UnixSeconds)
                .ThenBy(t => t.Name, StringComparer.Ordinal)
                .ToList();
            total = matching.Count;
            return matching.Skip(Math.Max(0, offset)).Take(Math.Max(1, limit)).ToList();
        }

        [McpTool("Delete a named checkpoint.", RequiresApproval = true)]
        public static object Delete(
            [McpDescription("Checkpoint name")] string name)
        {
            if (!GitCheckpointStore.IsGitAvailable)
                return ToolError.Conflict("Git is not installed",
                    hint: "Install Git and restart Unity to enable checkpoints.");

            var err = ValidateName(name);
            if (err != null) return ToolError.InvalidArgument(err);

            try
            {
                using var store = GitCheckpointStore.Hold("deleting a checkpoint");

                if (GitCheckpointStore.ResolveTag(name) == null)
                    return ToolError.NotFound("Checkpoint", name, suggestion: ToolName.Of(typeof(CheckpointTools), nameof(CheckpointTools.List)));

                if (!GitCheckpointStore.DeleteTag(name))
                    return ToolError.UnityRefused($"Failed to delete checkpoint '{name}'");

                return $"Deleted checkpoint '{name}'";
            }
            catch (GitCheckpointStore.StoreBusyException ex)
            {
                return StoreBusy(ex);
            }
        }

        /// <summary>Build the answer for a store that stayed busy past <see cref="GitCheckpointStore.MainThreadWaitMs"/>. Callers take the store before any change.</summary>
        internal static McpToolResult StoreBusy(GitCheckpointStore.StoreBusyException ex) =>
            ToolError.Conflict(ex.Message,
                hint: "Nothing was changed. It is usually a checkpoint being written in the background; call this again once it has finished.");

        /// <summary>Resolve the diff base, defaulting to the latest checkpoint commit.</summary>
        static string ResolveDiffRef(string checkpointRef, out object error)
        {
            error = null;

            if (string.IsNullOrWhiteSpace(checkpointRef))
            {
                var head = GitCheckpointStore.ResolveHead();
                if (head == null)
                    error = ToolError.Conflict("No checkpoints exist yet",
                        hint: "Run checkpoint_create first, then diff against it.");
                return head;
            }

            var resolved = GitCheckpointStore.ResolveTag(checkpointRef);
            if (resolved == null)
                error = ToolError.NotFound("Checkpoint", checkpointRef, suggestion: ToolName.Of(typeof(CheckpointTools), nameof(CheckpointTools.List)));
            return resolved;
        }

        /// <summary>Save open scenes and assets before a checkpoint, with a note on anything left unsaved.</summary>
        internal static string SaveAllOpenScenesAndAssets()
        {
            string note = null;

            // Unity cannot save scenes in play mode, so skip only the scene save and still run SaveAssets.
            if (EditorApplication.isPlaying)
            {
                note = "Editor was in Play mode, so open scenes were not saved — Unity cannot save "
                     + "during play, and play-mode scene changes are discarded when play stops. "
                     + "Assets and project settings were captured as normal.";
            }
            else
            {
                // SaveOpenScenes opens a modal Save As dialog for an untitled scene, which hangs the editor.
                for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
                {
                    var scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                    if (!scene.isLoaded || !scene.isDirty || string.IsNullOrEmpty(scene.path)) continue;
                    // One scene failing to save must not skip the others or the asset save.
                    try { EditorSceneManager.SaveScene(scene); }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[Maxymum MCP] Could not save the scene '{scene.path}' before the snapshot: {ex.Message}");
                        note = $"Scene '{scene.path}' could not be saved ({ex.Message}), so its "
                             + "unsaved changes are not in this checkpoint.";
                    }
                }
            }

            try { AssetDatabase.SaveAssets(); }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Maxymum MCP] Could not save the assets before the snapshot: {ex.Message}");
            }
            return note;
        }

        /// <summary>Explain why <paramref name="name"/> is not a valid checkpoint name.</summary>
        internal static string ValidateName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "name is required";
            if (name.Length > GitCheckpointStore.MaxCheckpointNameLength)
                return $"name must be <= {GitCheckpointStore.MaxCheckpointNameLength} chars";
            foreach (var c in name)
            {
                if (!(char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.'))
                    return $"name may only contain alphanumerics, _, -, . — got '{c}'";
            }
            return null;
        }
    }
}
