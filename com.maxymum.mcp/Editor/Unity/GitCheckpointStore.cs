// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>The private git repository that stores checkpoints, and the one place that runs git for them.</summary>
    /// <remarks>It lives outside the project under the user's application data, keyed by project id, and tracks Assets, ProjectSettings and Packages. Files round trip byte for byte through <see cref="LineEndingRules"/>. One git process runs against it at a time through <see cref="Hold"/>, and none survives a domain reload.</remarks>
    [NoAutoStaticsCleanup]
    internal static partial class GitCheckpointStore
    {
        /// <summary>The old store location inside the project, read only to migrate an existing store.</summary>
        const string LegacyRepoRelativeRoot = "Library/McpCheckpoints";

        /// <summary>Folder name under the per-user application-data root.</summary>
        const string StoreFolderName = "McpCheckpoints";
        const string GitDirName = ".git";
        const int DefaultTimeoutMs = 5 * 60 * 1000;
        const int DetectTimeoutMs = 2 * 1000;
        const int StaleLockThresholdSeconds = 60;

        // Sparse-checkout patterns. Library/ stays out simply by not being listed.
        static readonly string[] TrackedPaths = { "Assets", "ProjectSettings", "Packages" };

        const string GitUserName = "Maxymum Unity MCP";
        const string GitUserEmail = "maxymum-unity@maxymum.local";

        static string s_projectRoot;
        static string s_repoRoot;
        static string s_gitDir;
        static string s_workTree;
        static string s_gitExe;
        static bool s_detected;

        public static bool IsGitAvailable => !string.IsNullOrEmpty(s_gitExe);
        /// <summary>The store folder in use, for tests that redirect it.</summary>
        internal static string RepoRootForTests => s_repoRoot;
        public static bool IsRepoInitialized => Directory.Exists(s_gitDir);

        /// <summary>Point the store at a throwaway project root until the scope is disposed. Tests only.</summary>
        /// <remarks><see cref="Restore"/> runs <c>reset --hard</c> and <c>clean -fdx</c>, so tests must never run it on the live project. The scope does not swap git detection, because that is environment state.</remarks>
        internal static IDisposable RedirectForTests(string projectRoot)
        {
            if (string.IsNullOrWhiteSpace(projectRoot))
                throw new ArgumentException("projectRoot is required", nameof(projectRoot));

            // Init runs only in a live editor, so detect git here for headless test runs.
            Detect();

            return new RedirectScope(projectRoot);
        }

        /// <summary>Save and restore the four path fields. Dispose is idempotent, since a second restore would write the temp paths over the real ones.</summary>
        sealed class RedirectScope : IDisposable
        {
            readonly string _projectRoot;
            readonly string _repoRoot;
            readonly string _gitDir;
            readonly string _workTree;
            bool _disposed;

            internal RedirectScope(string projectRoot)
            {
                // Swap under the gate, so an operation already running finishes against its own paths.
                using var store = Hold("switching stores for a test");
                _projectRoot = s_projectRoot;
                _repoRoot = s_repoRoot;
                _gitDir = s_gitDir;
                _workTree = s_workTree;

                s_projectRoot = projectRoot;
                // Beside the throwaway project, not under Library, because production keeps the store outside.
                s_repoRoot = Path.Combine(projectRoot, "CheckpointStore");
                s_gitDir = Path.Combine(s_repoRoot, GitDirName);
                s_workTree = projectRoot;
            }

            public void Dispose()
            {
                if (_disposed) return;
                using var store = Hold("switching stores for a test");
                _disposed = true;
                s_projectRoot = _projectRoot;
                s_repoRoot = _repoRoot;
                s_gitDir = _gitDir;
                s_workTree = _workTree;
            }
        }

        [InitializeOnLoadMethod]
        static void Init()
        {
            // Domain load runs on the main thread, and Hold's wait policy needs to know that thread.
            s_mainThreadId = Thread.CurrentThread.ManagedThreadId;
            AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeReload;
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeReload;
            EditorApplication.quitting -= OnQuitting;
            EditorApplication.quitting += OnQuitting;

            try
            {
                s_projectRoot = Path.GetDirectoryName(Application.dataPath) ?? ".";
                s_workTree = s_projectRoot;

                // Resolve on the main thread, because the project id reads Unity API and later git calls run on a pool thread.
                s_repoRoot = ResolveStoreRoot();
                s_gitDir = Path.Combine(s_repoRoot, GitDirName);
                Detect();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Maxymum MCP] Could not set up the snapshot store: {ex.Message}");
            }
        }

        /// <summary>Pick this project's store, adopting one left under an older project id or the old in project location.</summary>
        /// <remarks>Candidates are asked for by name, never found by scanning. The store root is shared by every project, and restoring another project's history runs <c>reset --hard</c> over real work. The first hit is migrated into place.</remarks>
        internal static string ResolveStoreRoot() =>
            ResolveStoreRoot(
                ExternalRepoRoot(ProjectIdResolver.Resolve()),
                ProjectIdResolver.HistoricalIds().Select(ExternalRepoRoot),
                Path.Combine(s_projectRoot, LegacyRepoRelativeRoot));

        /// <summary>Pick the store from explicit candidates, so tests can check the order without an editor.</summary>
        internal static string ResolveStoreRoot(string current, IEnumerable<string> historical, string inProject)
        {
            if (HasStore(current)) return current;

            foreach (var candidate in historical)
            {
                if (string.IsNullOrEmpty(candidate)) continue;
                if (string.Equals(candidate, current, StringComparison.OrdinalIgnoreCase)) continue;
                if (!HasStore(candidate)) continue;

                if (MigrateLegacyStore(candidate, current))
                {
                    Debug.Log("[Maxymum MCP] Adopted the checkpoint store left under an earlier project id. "
                            + "Its history is intact.");
                    return current;
                }

                // The move failed, so keep using the store where it is.
                return candidate;
            }

            return MigrateLegacyStore(inProject, current) ? current : inProject;
        }

        static bool HasStore(string root) =>
            !string.IsNullOrEmpty(root) && Directory.Exists(Path.Combine(root, GitDirName));

        /// <summary>Get the checkpoint store path for a project id, under the user's application data.</summary>
        /// <remarks>It is not under Library, because deleting Library is common Unity advice and would destroy every snapshot. It is keyed by project id so a renamed or moved project keeps its history. The store does not travel with a copied project.</remarks>
        internal static string ExternalRepoRoot(string projectId)
        {
            var id = string.IsNullOrWhiteSpace(projectId) ? "unknown-project" : projectId;
            return Path.Combine(ApplicationDataRoot(), "Maxymum", StoreFolderName, id);
        }

        /// <summary>Get the user's local application data folder.</summary>
        /// <remarks>.NET maps <c>LocalApplicationData</c> to <c>~/.local/share</c> on macOS, so macOS uses <c>~/Library/Application Support</c>.</remarks>
        static string ApplicationDataRoot()
        {
            if (Application.platform == RuntimePlatform.OSXEditor)
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrEmpty(home))
                    return Path.Combine(home, "Library", "Application Support");
            }

            var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(appData)) return appData;

            // A store in an odd place beats throwing and having no checkpoints.
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return string.IsNullOrEmpty(profile) ? "." : Path.Combine(profile, ".maxymum");
        }

        /// <summary>Move a store from <paramref name="legacyRoot"/> to <paramref name="newRoot"/>. Returns true when <paramref name="newRoot"/> is the one to use.</summary>
        /// <remarks><see cref="Directory.Move"/> fails across volumes, so the fallback copies to a staging folder, renames it into place and then deletes the original. A copy that dies halfway leaves the original for the next load to retry.</remarks>
        internal static bool MigrateLegacyStore(string legacyRoot, string newRoot)
        {
            try
            {
                if (Directory.Exists(Path.Combine(newRoot, GitDirName))) return true;
                if (!Directory.Exists(Path.Combine(legacyRoot, GitDirName))) return true;

                var parent = Path.GetDirectoryName(newRoot);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

                try
                {
                    Directory.Move(legacyRoot, newRoot);
                    Debug.Log($"[Maxymum MCP] Checkpoint store moved out of Library to {newRoot} — it now "
                            + "survives deleting the Library folder.");
                    return true;
                }
                catch (IOException)
                {
                    // Another volume, or something holds a handle, so fall through to copy.
                }

                var staging = newRoot + ".migrating";
                if (Directory.Exists(staging)) DeleteTree(staging);
                CopyTree(legacyRoot, staging);
                Directory.Move(staging, newRoot);
                DeleteTree(legacyRoot);   // a failure from here on costs disk, never data
                Debug.Log($"[Maxymum MCP] Checkpoint store copied out of Library to {newRoot} — it now "
                        + "survives deleting the Library folder.");
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[Maxymum MCP] Could not move the checkpoint store out of Library "
                               + $"({ex.Message}). Still using the old location, with every "
                               + "checkpoint intact; it will be retried on the next load.");
                return false;
            }
        }

        static void CopyTree(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(dir.Replace(from, to));
            foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
                File.Copy(file, file.Replace(from, to), overwrite: true);
        }

        /// <summary>Delete a folder tree, clearing read only attributes first.</summary>
        /// <remarks>git leaves pack files read only, and Windows then refuses a recursive delete.</remarks>
        static void DeleteTree(string path)
        {
            if (!Directory.Exists(path)) return;
            foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try { File.SetAttributes(f, FileAttributes.Normal); }
                catch (Exception) { }
            }
            Directory.Delete(path, recursive: true);
        }

        static void Detect()
        {
            if (s_detected) return;
            s_detected = true;

            try
            {
                using var p = new Process();
                p.StartInfo = new ProcessStartInfo
                {
                    FileName = "git",
                    Arguments = "--version",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                p.Start();
                if (!p.WaitForExit(DetectTimeoutMs))
                {
                    try { p.Kill(); } catch { }
                    Debug.Log("[Maxymum MCP] Git detection timed out — checkpoints disabled.");
                    return;
                }
                if (p.ExitCode == 0)
                {
                    s_gitExe = "git";
                }
            }
            catch (Exception)
            {
                // Git is not installed. That is a valid state, so log nothing.
            }
        }

        /// <summary>Initialise the store on first use. Safe to call repeatedly.</summary>
        public static bool EnsureInitialized()
        {
            if (!IsGitAvailable) return false;
            using var store = Hold("initialising the checkpoint store");

            TryClearStaleLock();

            if (IsRepoInitialized)
            {
                // An existing store may lack the rules file, so this runs for existing stores too.
                WriteLineEndingRules();
                return true;
            }

            try
            {
                Directory.CreateDirectory(s_repoRoot);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Maxymum MCP] Could not create the snapshot store's folder: {ex.Message}");
                return false;
            }

            var init = RunGit("init");
            if (init.ExitCode != 0)
            {
                Debug.LogWarning($"[Maxymum MCP] Could not create the snapshot store (git init): {init.StdErr}");
                return false;
            }

            // Sparse checkout limits work tree operations to the tracked paths, as a second guard.
            RunGit("config core.sparseCheckout true");
            try
            {
                var sparseDir = Path.Combine(s_gitDir, "info");
                Directory.CreateDirectory(sparseDir);
                var content = string.Empty;
                foreach (var t in TrackedPaths) content += $"/{t}/\n";
                File.WriteAllText(Path.Combine(sparseDir, "sparse-checkout"), content);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Maxymum MCP] Could not limit the snapshot store to the project's folders: {ex.Message}");
            }

            WriteLineEndingRules();

            RunGit($"config user.email \"{GitUserEmail}\"");
            RunGit($"config user.name \"{GitUserName}\"");

            return true;
        }

        /// <summary>
        /// Removes the repo's .git/index.lock if it is older than the stale threshold,
        /// recovering repos left inconsistent by a crashed earlier run.
        /// </summary>
        public static void TryClearStaleLock()
        {
            try
            {
                var lockPath = Path.Combine(s_gitDir, "index.lock");
                if (!File.Exists(lockPath)) return;
                var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(lockPath);
                if (age.TotalSeconds < StaleLockThresholdSeconds) return;
                File.Delete(lockPath);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Maxymum MCP] Could not remove a leftover lock in the snapshot store: {ex.Message}");
            }
        }

        /// <summary>Commit the tracked paths as a new root checkpoint and return its hash.</summary>
        public static string CreateCommit(string message)
        {
            using var store = Hold("writing a checkpoint");
            if (!EnsureInitialized()) return null;

            var pathArgs = string.Join(" ", TrackedPaths);

            // Before the add, so the add builds on exact blobs.
            var exact = MakeIndexExact(pathArgs);

            var stage = RunGit($"add -A -- {pathArgs}");
            if (stage.ExitCode != 0)
            {
                Debug.LogWarning($"[Maxymum MCP] Could not take the snapshot (git add): {stage.StdErr}");
                return null;
            }

            MigrateLegacyHistoryOnce();

            // Each checkpoint is a parentless commit reachable only through its own ref, so gc can reclaim a pruned one.
            var tree = RunGit("write-tree");
            if (tree.ExitCode != 0)
            {
                Debug.LogWarning($"[Maxymum MCP] Could not take the snapshot (git write-tree): {tree.StdErr}");
                return null;
            }

            // Mark only a fully exact tree, or a restore would apply rules that do not fit it.
            var marker = exact ? $" -m \"{ExactLineEndingsTrailer}\"" : "";
            var commit = RunGit($"commit-tree {tree.StdOut.Trim()} -m \"{Escape(message)}\"{marker}");
            if (commit.ExitCode != 0)
            {
                Debug.LogWarning($"[Maxymum MCP] Could not take the snapshot (git commit-tree): {commit.StdErr}");
                return null;
            }

            var hash = commit.StdOut.Trim();

            // Give it a ref, because restore takes a raw hash and an unreferenced commit is lost at the next gc.
            RunGit($"update-ref {CheckpointRefPrefix}{NextRefId()} {hash}");

            // Restore starts from reset --hard HEAD, so HEAD follows the newest checkpoint whatever the branch name.
            RunGit($"update-ref HEAD {hash}");

            s_knownNonEmptyStore = s_gitDir;
            return hash;
        }

        internal const string CheckpointRefPrefix = "refs/checkpoints/";

        /// <summary>True when this project has at least one checkpoint, counting a legacy HEAD.</summary>
        public static bool HasAnyCheckpoint()
        {
            if (!IsRepoInitialized) return false;
            if (string.Equals(s_knownNonEmptyStore, s_gitDir, StringComparison.Ordinal)) return true;
            using var store = Hold("checking for checkpoints");

            var refs = RunGit($"for-each-ref --count=1 --format=\"%(objectname)\" {CheckpointRefPrefix}");
            var found = (refs.ExitCode == 0 && !string.IsNullOrWhiteSpace(refs.StdOut))
                        || RunGit("rev-parse --verify \"HEAD^{commit}\"").ExitCode == 0;
            if (found) s_knownNonEmptyStore = s_gitDir;
            return found;
        }

        /// <summary><see cref="HasAnyCheckpoint"/> without waiting for the store. Null when it is busy.</summary>
        /// <remarks>The session start check runs on the main thread and must not freeze the editor. A store once seen with a checkpoint is remembered, because retention never empties one.</remarks>
        internal static bool? TryHasAnyCheckpoint()
        {
            if (!IsRepoInitialized) return false;
            if (string.Equals(s_knownNonEmptyStore, s_gitDir, StringComparison.Ordinal)) return true;
            if (!TryHold(0, "checking for checkpoints", out var store)) return null;
            using (store) return HasAnyCheckpoint();
        }

        /// <summary>The store last seen holding a checkpoint. Keyed by its path rather than a bool,
        /// so <see cref="RedirectForTests"/> cannot carry one project's answer into another's.</summary>
        static string s_knownNonEmptyStore;

        /// <summary>
        /// Formats a byte count as a human readable size for checkpoint_list.
        /// </summary>
        internal static string FormatBytes(long bytes)
        {
            if (bytes >= 1024L * 1024 * 1024)
                return (bytes / (1024.0 * 1024 * 1024)).ToString("0.0") + " GB";
            if (bytes >= 1024 * 1024) return (bytes / (1024.0 * 1024)).ToString("0") + " MB";
            if (bytes >= 1024) return (bytes / 1024.0).ToString("0") + " KB";
            return bytes + " B";
        }

        /// <summary>True when a commit has a parent. Tests only.</summary>
        internal static bool HasParentForTests(string hash)
        {
            var r = RunGit($"rev-list --parents -n 1 {Escape(hash)}");
            if (r.ExitCode != 0) return false;
            return r.StdOut.Trim().Split(' ').Length > 1;
        }

        /// <summary>True when the commit object still exists.</summary>
        internal static bool CommitExistsForTests(string hash)
            => RunGit($"cat-file -e {Escape(hash)}^{{commit}}").ExitCode == 0;

        /// <summary>Every per-checkpoint ref, for the legacy-store test.</summary>
        internal static string[] CheckpointRefsForTests()
        {
            var r = RunGit($"for-each-ref --format=\"%(refname)\" {CheckpointRefPrefix}");
            return r.ExitCode != 0
                ? new string[0]
                : r.StdOut.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
        }

        internal static void DeleteRefForTests(string refName) => RunGit($"update-ref -d {refName}");

        /// <summary>Pack every object. Tests only.</summary>
        internal static void PackForTests() => RunGit("repack -a -d -q");

        /// <summary>
        /// An unmarked checkpoint, taken under the machine's and the project's line ending rules.
        /// For the tests of a store that holds unmarked checkpoints.
        /// </summary>
        internal static string CreateLegacyCommitForTests(string message)
        {
            using var store = Hold("writing an old-style checkpoint for a test");
            if (!EnsureInitialized()) return null;

            using (SuspendLineEndingRules())
            {
                var pathArgs = string.Join(" ", TrackedPaths);
                if (RunGit($"add -A -- {pathArgs}", lineEndings: LineEndings.Legacy).ExitCode != 0) return null;
                var tree = RunGit("write-tree");
                if (tree.ExitCode != 0) return null;
                var commit = RunGit($"commit-tree {tree.StdOut.Trim()} -m \"{Escape(message)}\"");
                if (commit.ExitCode != 0) return null;

                var hash = commit.StdOut.Trim();
                RunGit($"update-ref {CheckpointRefPrefix}{NextRefId()} {hash}");
                RunGit($"update-ref HEAD {hash}");
                s_exactIndexStore = null;   // the index holds what the legacy rules made of it
                return hash;
            }
        }

        /// <summary>The blob a checkpoint holds for a path, so a test can compare what was stored
        /// rather than what a restore makes of it.</summary>
        internal static string BlobIdForTests(string rev, string relativePath) =>
            RunGit($"rev-parse \"{Escape(rev)}:{Escape(relativePath)}\"").StdOut?.Trim();

        /// <summary>Make a sortable ref id from the current ticks.</summary>
        /// <remarks>Retention sorts by ref name because commit dates have one second granularity.</remarks>
        private static string NextRefId() =>
            DateTime.UtcNow.Ticks.ToString("D19", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>Add one ref at the legacy branch tip before the first root commit.</summary>
        /// <remarks>Moving HEAD would otherwise leave the legacy chain unreachable, and gc would delete it. Retention treats the chain as one old checkpoint.</remarks>
        private static void MigrateLegacyHistoryOnce()
        {
            var existing = RunGit($"for-each-ref --format=\"%(refname)\" {CheckpointRefPrefix}");
            if (existing.ExitCode == 0 && !string.IsNullOrWhiteSpace(existing.StdOut)) return;

            var head = RunGit("rev-parse --verify \"HEAD^{commit}\"");
            if (head.ExitCode != 0) return;   // a fresh repo has nothing to preserve

            RunGit($"update-ref {CheckpointRefPrefix}{NextRefId()}-legacy {head.StdOut.Trim()}");
        }

        /// <summary>True for a checkpoint the plugin named, marked by a leading underscore.</summary>
        /// <remarks>Retention protects only names a user chose. Every checkpoint has a tag, so the name is the only place to mark it.</remarks>
        internal static bool IsAutoCheckpointName(string name) =>
            !string.IsNullOrEmpty(name) && name[0] == '_';

        /// <summary>Longest checkpoint name the tools accept. Automatic names are built to fit it.</summary>
        internal const int MaxCheckpointNameLength = 64;

        /// <summary>Build the name for the checkpoint before an external client's first write after a quiet gap.</summary>
        /// <remarks>The client name keeps only tag safe characters and is cut to fit <see cref="MaxCheckpointNameLength"/> beside the time, since a longer name is refused.</remarks>
        public static string NewAutoExternalName(string clientName)
        {
            const string prefix = "_external_";
            var suffix = $"_{DateTime.UtcNow.Ticks:x}";
            var client = new StringBuilder();
            foreach (var c in clientName ?? "")
            {
                if (char.IsLetterOrDigit(c)) client.Append(c);
                else if (client.Length > 0 && client[client.Length - 1] != '-') client.Append('-');
            }
            var room = MaxCheckpointNameLength - prefix.Length - suffix.Length;
            if (client.Length > room) client.Length = room;
            var name = client.ToString().TrimEnd('-');
            return prefix + (name.Length == 0 ? "client" : name) + suffix;
        }

        /// <summary>Create or move a tag to the commit, so a repeated name replaces the old tag.</summary>
        public static bool CreateOrReplaceTag(string name, string commitHash)
        {
            if (!IsRepoInitialized) return false;
            var r = RunGit($"tag -f \"{Escape(name)}\" {commitHash}");
            return r.ExitCode == 0;
        }

        /// <summary>Resolve a tag or any revision to its commit hash.</summary>
        public static string ResolveTag(string name)
        {
            if (!IsRepoInitialized) return null;
            // ^{commit} peels to a commit object.
            var r = RunGit($"rev-parse --verify \"{Escape(name)}^{{commit}}\"");
            if (r.ExitCode != 0) return null;
            var hash = r.StdOut.Trim();
            return string.IsNullOrEmpty(hash) ? null : hash;
        }

        public static bool DeleteTag(string name)
        {
            if (!IsRepoInitialized) return false;
            var r = RunGit($"tag -d \"{Escape(name)}\"");
            return r.ExitCode == 0;
        }

        /// <summary>Resolve HEAD, the newest checkpoint.</summary>
        public static string ResolveHead()
        {
            if (!IsRepoInitialized) return null;
            var r = RunGit("rev-parse --verify \"HEAD^{commit}\"");
            if (r.ExitCode != 0) return null;
            var hash = r.StdOut.Trim();
            return string.IsNullOrEmpty(hash) ? null : hash;
        }

        public sealed class TagRecord
        {
            public string Name;
            public string CommitHash;
            public string Message;
            public long UnixSeconds;
        }

        /// <summary>List every tag with its commit, message and time.</summary>
        public static IReadOnlyList<TagRecord> ListTags()
        {
            var list = new List<TagRecord>();
            if (!IsRepoInitialized) return list;
            using var store = Hold("listing checkpoints");

            // %(*objectname) peels annotated tags, and %(objectname) covers lightweight ones.
            var r = RunGit("for-each-ref --format=\"%(refname:short)|%(objectname)|%(*objectname)\" refs/tags/");
            if (r.ExitCode != 0 || string.IsNullOrWhiteSpace(r.StdOut)) return list;

            foreach (var line in r.StdOut.Split('\n'))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0) continue;
                var parts = trimmed.Split('|');
                if (parts.Length < 2) continue;
                var name = parts[0];
                var commit = !string.IsNullOrEmpty(parts.Length > 2 ? parts[2] : null) ? parts[2] : parts[1];
                if (string.IsNullOrEmpty(commit)) continue;

                list.Add(new TagRecord { Name = name, CommitHash = commit });
            }

            // One batched git call, since a log per tag costs a process spawn each.
            FillTagDetails(list);
            return list;
        }

        /// <summary>Fill each record's message and time with one <c>log --no-walk</c> per chunk of commits.</summary>
        /// <remarks>Output is keyed by <c>%H</c> because <c>--no-walk</c> sorts by date and merges repeated hashes. On failure the records keep their defaults.</remarks>
        static void FillTagDetails(List<TagRecord> records)
        {
            if (records.Count == 0) return;

            var details = new Dictionary<string, (string Message, long Unix)>(StringComparer.Ordinal);
            // Chunked so a long history cannot overflow the Windows command line limit.
            const int chunkSize = 300;
            var hashes = records.Select(t => t.CommitHash).Distinct(StringComparer.Ordinal).ToList();
            for (var i = 0; i < hashes.Count; i += chunkSize)
            {
                var chunk = string.Join(" ", hashes.Skip(i).Take(chunkSize));
                var detail = RunGit($"log --no-walk --format=\"%H|%s|%ct\" {chunk}");
                if (detail.ExitCode != 0) continue;

                foreach (var line in detail.StdOut.Split('\n'))
                {
                    var trimmed = line.Trim();
                    if (trimmed.Length == 0) continue;
                    // Split into 3 at most, because a commit subject may contain '|'.
                    var parts = trimmed.Split(new[] { '|' }, 3);
                    if (parts.Length < 3) continue;
                    long.TryParse(parts[2], out var unix);
                    details[parts[0]] = (parts[1], unix);
                }
            }

            foreach (var record in records)
            {
                if (!details.TryGetValue(record.CommitHash, out var d)) continue;
                record.Message = d.Message;
                record.UnixSeconds = d.Unix;
            }
        }

        /// <summary>Prefix of the checkpoint a restore takes of the state it is about to discard.</summary>
        internal const string BeforeRestoreTagPrefix = "before-restore-";

        /// <summary>Restore the work tree to a commit or tag.</summary>
        /// <remarks>The discarded state is first committed and tagged, named in <paramref name="beforeRestoreTag"/>, so the restore can be undone. A checkpoint marked with <see cref="ExactLineEndingsTrailer"/> comes back byte for byte, and an unmarked one under its original rules.</remarks>
        public static bool Restore(string hashOrTag, out string beforeRestoreTag)
        {
            beforeRestoreTag = null;
            if (!IsRepoInitialized) return false;
            using var store = Hold("restoring a checkpoint");

            // Resolve the target first, or a bad target would cost the work tree for nothing.
            var exact = StoresExactLineEndings(hashOrTag);
            if (exact == null)
            {
                Debug.LogWarning($"[Maxymum MCP] Checkpoint '{hashOrTag}' does not resolve to a commit; nothing was restored.");
                return false;
            }
            var before = CreateCommit($"State before restoring {hashOrTag}");
            if (before != null)
            {
                var tag = BeforeRestoreTagPrefix + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
                if (CreateOrReplaceTag(tag, before)) beforeRestoreTag = tag;
            }

            if (exact == false) return RestoreUnderLegacyLineEndings(hashOrTag);

            WriteLineEndingRules();
            return RestoreTree(hashOrTag, LineEndings.Exact, environment: null);
        }

        static bool RestoreTree(string hashOrTag, LineEndings lineEndings,
            IReadOnlyDictionary<string, string> environment)
        {
            GitResult Git(string arguments) =>
                RunGit(arguments, environment: environment, lineEndings: lineEndings);

            var pathArgs = string.Join(" ", TrackedPaths);

            var reset1 = Git("reset --hard HEAD");
            if (reset1.ExitCode != 0)
            {
                Debug.LogWarning($"[Maxymum MCP] Could not restore the snapshot (git reset): {reset1.StdErr}");
                return false;
            }

            // -x also removes ignored files, so nothing Unity generated since survives.
            Git($"clean -fdx -- {pathArgs}");

            var resetTo = Git($"reset \"{Escape(hashOrTag)}\" -- {pathArgs}");
            if (resetTo.ExitCode != 0)
            {
                Debug.LogWarning($"[Maxymum MCP] Could not restore the snapshot {hashOrTag} (git reset): {resetTo.StdErr}");
                return false;
            }

            var checkout = Git($"checkout -- {pathArgs}");
            if (checkout.ExitCode != 0)
            {
                Debug.LogWarning($"[Maxymum MCP] Could not restore the snapshot's files (git checkout): {checkout.StdErr}");
                return false;
            }

            // Clean again, because the reset leaves files the checkpoint lacks as untracked.
            Git($"clean -fdx -- {pathArgs}");

            return true;
        }

        /// <summary>Restore an unmarked checkpoint under the line ending rules it was taken with.</summary>
        /// <remarks>Its blobs do not record which files were CRLF, and exact rules would rewrite every CRLF file as LF. It runs on a scratch index, so the real index keeps its exact blobs for the next checkpoint.</remarks>
        static bool RestoreUnderLegacyLineEndings(string hashOrTag)
        {
            var realIndex = Path.Combine(s_gitDir, "index");
            var scratch = Path.Combine(s_gitDir, "index.checkpoint-restore-" + Guid.NewGuid().ToString("N"));
            try
            {
                try { if (File.Exists(realIndex)) File.Copy(realIndex, scratch, overwrite: true); }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[Maxymum MCP] Could not copy the checkpoint store's index to restore from: {ex.Message}");
                    return false;
                }
                var env = new Dictionary<string, string> { ["GIT_INDEX_FILE"] = scratch };
                using (SuspendLineEndingRules())
                    return RestoreTree(hashOrTag, LineEndings.Legacy, env);
            }
            finally
            {
                try { if (File.Exists(scratch)) File.Delete(scratch); } catch { /* a stray scratch index is inert */ }
            }
        }

        /// <summary>Read a tracked file at a commit or tag. <paramref name="relativePath"/> is forward slashed and project relative.</summary>
        public static string ReadFileAtRef(string hashOrTag, string relativePath)
        {
            if (!IsRepoInitialized) return null;
            if (string.IsNullOrEmpty(hashOrTag) || string.IsNullOrEmpty(relativePath)) return null;

            // git wants forward slashes in the pathspec regardless of platform.
            var normalized = relativePath.Replace('\\', '/');
            var r = RunGit($"show \"{Escape(hashOrTag)}:{Escape(normalized)}\"");
            if (r.ExitCode != 0) return null;
            return r.StdOut;
        }

        public sealed class DiffEntry
        {
            public string Status;
            public string Path;
        }

        public sealed class DiffResult
        {
            public bool Ok;
            public string Error;
            public IReadOnlyList<DiffEntry> Entries;
            public string RawDiff;
        }

        /// <summary>Diff the tracked paths in the work tree against a checkpoint, which is the before side.</summary>
        /// <remarks><paramref name="nameOnly"/> skips the unified diff and leaves <see cref="DiffResult.RawDiff"/> null.</remarks>
        public static DiffResult DiffWorkingTree(string hashOrTag, bool nameOnly)
        {
            if (!IsRepoInitialized)
                return new DiffResult { Ok = false, Error = "checkpoint repo not initialized" };
            using var store = Hold("diffing against a checkpoint");

            var pathArgs = string.Join(" ", TrackedPaths);

            // git diff misses files the index lacks, so stage into a copy. Restore depends on the real index.
            var realIndex = Path.Combine(s_gitDir, "index");
            var tempIndex = Path.Combine(s_gitDir, "index.checkpoint-diff-" + Guid.NewGuid().ToString("N"));
            var env = new Dictionary<string, string> { ["GIT_INDEX_FILE"] = tempIndex };

            // An unmarked checkpoint stores CRLF files as LF, so ignore that difference, as its restore does.
            var ignoreCr = StoresExactLineEndings(hashOrTag) == false ? " --ignore-cr-at-eol" : "";
            WriteLineEndingRules();
            try
            {
                if (File.Exists(realIndex)) File.Copy(realIndex, tempIndex, overwrite: true);

                var stage = RunGit($"add -A -- {pathArgs}", environment: env);
                if (stage.ExitCode != 0)
                    return new DiffResult { Ok = false, Error = stage.StdErr };

                var nameStatus = RunGit($"diff --cached --name-status{ignoreCr} \"{Escape(hashOrTag)}\" -- {pathArgs}", environment: env);
                if (nameStatus.ExitCode != 0)
                    return new DiffResult { Ok = false, Error = nameStatus.StdErr };

                var entries = new List<DiffEntry>();
                foreach (var rawLine in nameStatus.StdOut.Split('\n'))
                {
                    var line = rawLine.TrimEnd('\r');
                    if (line.Length == 0) continue;
                    // Each line is "status\tpath", or "status\told\tnew" for a rename or copy.
                    var tab = line.IndexOf('\t');
                    if (tab < 0) continue;
                    var status = line.Substring(0, tab);
                    var rest = line.Substring(tab + 1);
                    var lastTab = rest.LastIndexOf('\t');
                    var path = lastTab >= 0 ? rest.Substring(lastTab + 1) : rest;
                    entries.Add(new DiffEntry { Status = status, Path = path });
                }

                string rawDiff = null;
                if (!nameOnly)
                {
                    var full = RunGit($"diff --cached{ignoreCr} \"{Escape(hashOrTag)}\" -- {pathArgs}", environment: env);
                    if (full.ExitCode != 0)
                        return new DiffResult { Ok = false, Error = full.StdErr };
                    rawDiff = full.StdOut;
                }

                return new DiffResult { Ok = true, Entries = entries, RawDiff = rawDiff };
            }
            finally
            {
                try { if (File.Exists(tempIndex)) File.Delete(tempIndex); } catch { /* a stray temp index is inert */ }
            }
        }

        /// <summary>Apply checkpoint retention by age, count and store size, keeping every checkpoint a user named.</summary>
        /// <remarks>Zero turns off the size or age limit. Size is measured again after each pass, and the loop stops when a pass frees nothing, so a store that cannot shrink is never emptied. A failure is logged, never thrown.</remarks>
        public static void Prune(int keepCount, int maxStoreMb, int retentionDays) =>
            Prune(keepCount, maxStoreMb, retentionDays, DateTimeOffset.UtcNow);

        /// <summary>Prune against a given time, so tests can check the age pass.</summary>
        internal static void Prune(int keepCount, int maxStoreMb, int retentionDays, DateTimeOffset now)
        {
            if (!IsRepoInitialized) return;
            if (keepCount < 1) keepCount = 1;

            try
            {
                using var store = Hold("applying checkpoint retention");

                // Newest first, by ref name, which is a tick count.
                var refs = RunGit($"for-each-ref --sort=-refname --format=\"%(refname) %(objectname) %(committerdate:unix)\" {CheckpointRefPrefix}");
                if (refs.ExitCode != 0) return;

                var lines = refs.StdOut.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);

                // A commit with a user chosen tag survives every pass.
                var tagsByCommit = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                foreach (var t in ListTags())
                {
                    if (!tagsByCommit.TryGetValue(t.CommitHash, out var names))
                        tagsByCommit[t.CommitHash] = names = new List<string>();
                    names.Add(t.Name);
                }

                bool IsUserNamed(string hash) =>
                    tagsByCommit.TryGetValue(hash, out var names)
                    && names.Any(n => !IsAutoCheckpointName(n));

                // Delete the tags too, since a tag alone keeps the commit reachable and listed.
                void Drop(string refName, string hash)
                {
                    RunGit($"update-ref -d {refName}");
                    if (!tagsByCommit.TryGetValue(hash, out var names)) return;
                    foreach (var n in names) RunGit($"tag -d \"{Escape(n)}\"");
                    tagsByCommit.Remove(hash);
                }

                // The age and size passes keep the two newest checkpoints, so retention never empties the store.
                const int floor = 2;
                var dropped = 0;

                // Age pass
                if (retentionDays > 0)
                {
                    var cutoff = now.ToUnixTimeSeconds() - (long)retentionDays * 86400;
                    for (int i = lines.Length - 1; i >= floor; i--)   // oldest first
                    {
                        var parts = lines[i].Split(' ');
                        if (parts.Length < 3) continue;
                        if (!long.TryParse(parts[2], out var unix)) continue;
                        // Every entry after the first young one is newer still.
                        if (unix >= cutoff) break;
                        if (IsUserNamed(parts[1])) continue;
                        Drop(parts[0], parts[1]);
                        dropped++;
                    }

                    if (dropped > 0)
                    {
                        var after = RunGit($"for-each-ref --sort=-refname --format=\"%(refname) %(objectname) %(committerdate:unix)\" {CheckpointRefPrefix}");
                        if (after.ExitCode != 0) return;
                        lines = after.StdOut.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                    }
                }

                // Count pass
                for (int i = keepCount; i < lines.Length; i++)
                {
                    var parts = lines[i].Split(' ');
                    if (parts.Length < 2) continue;
                    if (IsUserNamed(parts[1])) continue;
                    Drop(parts[0], parts[1]);
                    dropped++;
                }

                // Dropped commits are parentless and unreferenced, so prune can free them.
                if (dropped > 0) ReclaimUnreachable();

                if (maxStoreMb <= 0) return;

                long budget = (long)maxStoreMb * 1024 * 1024;
                var size = StoreSizeBytes();
                // Drops free only loose objects, so no drop helps when the packs alone exceed the budget.
                if (size <= budget || PackedBytes() >= budget) return;

                for (int pass = 0; pass < 6 && size > budget; pass++)
                {
                    var live = RunGit($"for-each-ref --sort=-refname --format=\"%(refname) %(objectname)\" {CheckpointRefPrefix}");
                    if (live.ExitCode != 0) return;
                    var remaining = live.StdOut.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);

                    var droppedThisPass = 0;
                    for (int i = remaining.Length - 1; i >= floor && droppedThisPass < 8; i--)
                    {
                        var parts = remaining[i].Split(' ');
                        if (parts.Length < 2) continue;
                        if (IsUserNamed(parts[1])) continue;   // a named checkpoint is never evicted for size
                        Drop(parts[0], parts[1]);
                        droppedThisPass++;
                    }

                    if (droppedThisPass == 0) break;   // nothing left that may be dropped
                    ReclaimUnreachable();

                    var after = StoreSizeBytes();
                    if (after >= size) break;   // that freed nothing, and the next pass would not either
                    size = after;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Maxymum MCP] Could not delete old snapshots: {ex.Message}");
            }
        }

        /// <summary>Expire reflogs and prune the loose objects only dropped checkpoints used.</summary>
        /// <remarks>gc repacks the whole store, which holds the gate too long and dies at the next reload. Prune frees only loose objects, which is what checkpoints write. <c>--prune=now</c> is safe only because the caller holds the gate.</remarks>
        static void ReclaimUnreachable()
        {
            RunGit("reflog expire --expire=now --all");
            RunGit("prune --expire=now");
        }

        /// <summary>Bytes held in pack files — the part of the store that
        /// <see cref="ReclaimUnreachable"/> cannot shrink.</summary>
        static long PackedBytes()
        {
            try
            {
                var pack = Path.Combine(s_gitDir, "objects", "pack");
                if (!Directory.Exists(pack)) return 0;
                long total = 0;
                foreach (var f in Directory.EnumerateFiles(pack))
                {
                    try { total += new FileInfo(f).Length; }
                    catch (IOException) { }
                }
                return total;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        /// <summary>Sum the bytes on disk under the store's .git folder.</summary>
        public static long StoreSizeBytes()
        {
            if (!IsRepoInitialized) return 0;
            try
            {
                long total = 0;
                foreach (var f in Directory.EnumerateFiles(s_gitDir, "*", SearchOption.AllDirectories))
                {
                    try { total += new FileInfo(f).Length; }
                    catch (IOException) { /* a file git is rewriting under us is not worth failing for */ }
                }
                return total;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        // Line endings

        /// <summary>The store's <c>info/attributes</c>, which keeps every file byte for byte.</summary>
        /// <remarks>Git for Windows defaults to <c>core.autocrlf</c> true, which would restore Unity's LF files as CRLF. The <c>-c</c> flag is not enough, because the work tree is the project and its <c>.gitattributes</c> can turn conversion back on, and <c>info/attributes</c> outranks it. Only line endings change, so LFS filters still apply.</remarks>
        const string LineEndingRules = "* -text\n";

        /// <summary>Marks a checkpoint whose tree holds every file exactly as on disk. It sits in the message body because listings show only the first line.</summary>
        /// <remarks>An unmarked checkpoint stored CRLF files as LF without recording it, so it is restored under its original rules.</remarks>
        const string ExactLineEndingsTrailer = "Line-Endings: exact";

        /// <summary>How one git command treats line endings.</summary>
        enum LineEndings
        {
            /// <summary>Every file exactly as it is on disk (<see cref="LineEndingRules"/>).</summary>
            Exact,
            /// <summary>As the machine's git config and the project's .gitattributes say. Only for an
            /// unmarked checkpoint, and only inside <see cref="SuspendLineEndingRules"/>.</summary>
            Legacy,
        }

        /// <summary>Write <see cref="LineEndingRules"/> unless it is already in place.</summary>
        /// <remarks>When this fails the next checkpoint stays unmarked, since a project's <c>text=auto</c> could still apply.</remarks>
        static bool WriteLineEndingRules()
        {
            try
            {
                var path = LineEndingRulesPath();
                if (File.Exists(path) && File.ReadAllText(path) == LineEndingRules) return true;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, LineEndingRules);
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Maxymum MCP] Could not write the checkpoint store's line-ending rules: {ex.Message}");
                return false;
            }
        }

        static string LineEndingRulesPath() => Path.Combine(s_gitDir, "info", "attributes");

        /// <summary>Remove <see cref="LineEndingRules"/> until disposed, for commands that need an unmarked checkpoint's rules.</summary>
        /// <remarks>Call it only while holding the store, since the file affects every git command. If the editor dies inside, the next converting operation writes the file again.</remarks>
        static IDisposable SuspendLineEndingRules()
        {
            try { File.Delete(LineEndingRulesPath()); }
            catch (Exception ex) { Debug.LogWarning($"[Maxymum MCP] Could not set the checkpoint store's line-ending rules aside: {ex.Message}"); }
            return new LineEndingRulesRestorer();
        }

        sealed class LineEndingRulesRestorer : IDisposable
        {
            bool _restored;

            public void Dispose()
            {
                if (_restored) return;
                _restored = true;
                WriteLineEndingRules();
            }
        }

        /// <summary>Bring every tracked file in the index to its exact blob, and return whether the index is exact.</summary>
        /// <remarks>Git rereads a file only when its size or time changes, so an untouched CRLF file keeps its LF blob. <c>add --renormalize</c> rereads every file once.</remarks>
        static bool MakeIndexExact(string pathArgs)
        {
            if (!WriteLineEndingRules()) return false;
            if (string.Equals(s_exactIndexStore, s_gitDir, StringComparison.Ordinal)) return true;

            // With no index at all, the add about to run reads every file under the rules above.
            var exact = !File.Exists(Path.Combine(s_gitDir, "index"))
                        || StoresExactLineEndings("HEAD") == true;
            if (!exact)
            {
                var renormalize = RunGit($"add --renormalize -- {pathArgs}");
                exact = renormalize.ExitCode == 0;
                if (!exact && !renormalize.Stopped
                    && !string.Equals(s_renormalizeWarnedStore, s_gitDir, StringComparison.Ordinal))
                {
                    s_renormalizeWarnedStore = s_gitDir;
                    Debug.LogWarning("[Maxymum MCP] Checkpoints cannot store exact line endings yet: re-reading the "
                                   + $"project's files failed ({renormalize.StdErr?.Trim()}). The next "
                                   + "checkpoint tries again.");
                }
            }

            if (exact) s_exactIndexStore = s_gitDir;
            return exact;
        }

        /// <summary>The store whose index is known to be exact, and the one already warned about.
        /// Keyed by path like <see cref="s_knownNonEmptyStore"/>, so a test redirect cannot carry
        /// either answer into another store.</summary>
        static string s_exactIndexStore, s_renormalizeWarnedStore;

        /// <summary>Whether a checkpoint carries <see cref="ExactLineEndingsTrailer"/>; null when
        /// <paramref name="rev"/> does not resolve to a commit.</summary>
        static bool? StoresExactLineEndings(string rev)
        {
            // %b is the body. Its first paragraph is the caller's message and can say anything.
            var r = RunGit($"log -1 --format=%b \"{Escape(rev)}^{{commit}}\"");
            if (r.ExitCode != 0) return null;
            foreach (var line in (r.StdOut ?? "").Split('\n'))
                if (line.Trim() == ExactLineEndingsTrailer) return true;
            return false;
        }

        // One git process at a time

        /// <summary>Held by every git command and multi command operation, so only one git runs in the store.</summary>
        /// <remarks>Concurrent checkpoints would collide on <c>index.lock</c>, and <see cref="Prune"/>'s <c>--prune=now</c> would delete another checkpoint's loose objects. It is reentrant through a per thread depth, so the outermost holder names the busy message. It is thread affine, so never hold it across an await.</remarks>
        static readonly object s_gate = new object();
        [ThreadStatic] static int t_holdDepth;
        static string s_holderPurpose;
        static DateTime s_heldSinceUtc;
        static int s_mainThreadId;

        /// <summary>How long a main thread caller waits before hearing the store is busy. Other callers wait until it is free.</summary>
        /// <remarks>The editor freezes while the main thread waits. Writable only so tests can shorten it.</remarks>
        internal static int MainThreadWaitMs = 5000;

        /// <summary>The store was held by someone else for longer than the caller may wait, or the
        /// editor is reloading. Nothing was done.</summary>
        internal sealed class StoreBusyException : Exception
        {
            internal StoreBusyException(string message) : base(message) { }
        }

        /// <summary>Take the store for the calling thread until disposed. Word <paramref name="purpose"/> for a person, since a busy caller sees it.</summary>
        /// <exception cref="StoreBusyException">On the main thread, when the store stays held for
        /// <see cref="MainThreadWaitMs"/>; on any other, when the editor starts a reload while it
        /// waits.</exception>
        internal static IDisposable Hold(string purpose = "running a git command")
        {
            var waitMs = Thread.CurrentThread.ManagedThreadId == s_mainThreadId
                ? MainThreadWaitMs
                : Timeout.Infinite;
            if (!TryHold(waitMs, purpose, out var holding))
                throw new StoreBusyException(DescribeBusy());
            return holding;
        }

        // Git reading the project
        // Unity rewrites a new .meta with an exclusive open, which fails while git reads it. Calls that change the project wait while the store is held or a snapshot is pending.
        static int s_holders, s_snapshotsPending;

        /// <summary>True while another thread holds the store, or a snapshot has been started and
        /// has not finished. Any thread. False for the thread holding the store itself, which would
        /// otherwise wait on itself.</summary>
        internal static bool IsReadingProjectForOthers =>
            (Volatile.Read(ref s_holders) > 0 && t_holdDepth == 0) || Volatile.Read(ref s_snapshotsPending) > 0;

        /// <summary>Mark a snapshot pending until disposed, so a queued call cannot slip in before the pool thread takes the store.</summary>
        internal static IDisposable SnapshotPending()
        {
            Interlocked.Increment(ref s_snapshotsPending);
            return new PendingSnapshot();
        }

        sealed class PendingSnapshot : IDisposable
        {
            int _released;
            public void Dispose()
            {
                if (Interlocked.Exchange(ref _released, 1) == 0) Interlocked.Decrement(ref s_snapshotsPending);
            }
        }

        /// <summary>Take the store, giving up after <paramref name="waitMs"/>. <see cref="Timeout.Infinite"/> waits until it is free.</summary>
        internal static bool TryHold(int waitMs, string purpose, out IDisposable holding)
        {
            holding = null;
            if (t_holdDepth > 0)
            {
                t_holdDepth++;
                holding = new Holding();
                return true;
            }

            if (waitMs == Timeout.Infinite)
            {
                // Wait in slices, so a queued pool thread notices a reload instead of waiting out its deadline.
                while (!Monitor.TryEnter(s_gate, 250))
                    if (ChildProcess.IsStopping) throw new StoreBusyException(ChildProcess.StoppedMessage);
            }
            else if (!Monitor.TryEnter(s_gate, waitMs))
            {
                return false;
            }

            t_holdDepth = 1;
            Interlocked.Increment(ref s_holders);
            s_holderPurpose = purpose;
            s_heldSinceUtc = DateTime.UtcNow;
            holding = new Holding();
            return true;
        }

        sealed class Holding : IDisposable
        {
            bool _released;

            public void Dispose()
            {
                if (_released) return;
                _released = true;
                if (--t_holdDepth > 0) return;
                s_holderPurpose = null;
                Interlocked.Decrement(ref s_holders);
                Monitor.Exit(s_gate);
            }
        }

        static string DescribeBusy()
        {
            var purpose = s_holderPurpose ?? "running a git command";
            var seconds = Math.Max(0, (DateTime.UtcNow - s_heldSinceUtc).TotalSeconds);
            return $"The checkpoint store is busy: it has been {purpose} for {seconds:0}s.";
        }

        /// <summary>Stop every git process before a reload and wait for its operation to release the store.</summary>
        /// <remarks><see cref="ChildProcess"/> also stops on this event, and calling it here makes the handler order irrelevant.</remarks>
        static void OnBeforeReload() => StopGitAndWait(ChildProcess.ReloadWaitMs);

        static void OnQuitting() => StopGitAndWait(ChildProcess.QuitWaitMs);

        static void StopGitAndWait(int waitMs)
        {
            ChildProcess.StopAll(waitMs);
            // This thread already holds the store, so waiting would deadlock.
            if (t_holdDepth > 0) return;
            if (Monitor.TryEnter(s_gate, waitMs))
            {
                Monitor.Exit(s_gate);
                return;
            }
            Debug.LogWarning($"[Maxymum MCP] {DescribeBusy()} It did not stop before the script reload.");
        }

        // Process invocation

        struct GitResult
        {
            public int ExitCode;
            public string StdOut;
            public string StdErr;
            /// <summary>Not run, or killed, because the editor is reloading scripts or quitting.</summary>
            public bool Stopped;
        }

        static GitResult RunGit(string arguments,
            IReadOnlyDictionary<string, string> environment = null, LineEndings lineEndings = LineEndings.Exact)
        {
            if (!IsGitAvailable) return new GitResult { ExitCode = -1, StdErr = "Git not available" };

            // On the command line, so it outranks the machine config and reaches a store with no rules file yet.
            var config = lineEndings == LineEndings.Exact ? "-c core.autocrlf=false " : "";
            var psi = new ProcessStartInfo
            {
                FileName = s_gitExe,
                Arguments = $"{config}--git-dir=\"{s_gitDir}\" --work-tree=\"{s_workTree}\" {arguments}",
                WorkingDirectory = s_workTree,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            if (environment != null)
                foreach (var kv in environment) psi.Environment[kv.Key] = kv.Value;

            using (Hold())
            {
                ChildProcess.Result r;
                try
                {
                    var described = arguments.Length > 120 ? arguments.Substring(0, 120) + "…" : arguments;
                    r = ChildProcess.Run(psi, DefaultTimeoutMs, "git " + described);
                }
                catch (Exception ex)
                {
                    return new GitResult { ExitCode = -1, StdErr = ex.Message };
                }

                if (r.KilledUtc != DateTime.MinValue) ClearLocksLeftBy(r.KilledUtc);

                if (r.Stopped)
                    return new GitResult { ExitCode = -1, StdErr = r.StdErr, Stopped = true };
                if (r.TimedOut)
                    return new GitResult
                    {
                        ExitCode = -1,
                        StdErr = $"git {Verb(arguments)} did not finish in {DefaultTimeoutMs / 1000}s and was stopped",
                    };
                return new GitResult { ExitCode = r.ExitCode, StdOut = r.StdOut, StdErr = r.StdErr };
            }
        }

        static string Verb(string arguments)
        {
            var space = arguments.IndexOf(' ');
            return space < 0 ? arguments : arguments.Substring(0, space);
        }

        /// <summary>Delete the lock files a killed git left behind.</summary>
        /// <remarks>Safe because the caller holds the gate, so no git of ours runs. Only files written before the kill are touched, with a few retries for a dying process.</remarks>
        internal static void ClearLocksLeftBy(DateTime killedUtc)
        {
            foreach (var path in LockFiles())
            {
                for (var attempt = 0; attempt < 5; attempt++)
                {
                    try
                    {
                        if (!File.Exists(path) || File.GetLastWriteTimeUtc(path) > killedUtc) break;
                        File.Delete(path);
                        break;
                    }
                    catch (IOException) { Thread.Sleep(50); }
                    catch (UnauthorizedAccessException) { Thread.Sleep(50); }
                }
            }
        }

        /// <summary>List the lock files in the store's top folder, refs and logs.</summary>
        internal static List<string> LockFiles()
        {
            var found = new List<string>();
            void Add(string dir, SearchOption depth)
            {
                try
                {
                    if (Directory.Exists(dir)) found.AddRange(Directory.GetFiles(dir, "*.lock", depth));
                }
                catch (Exception) { /* a directory git is rewriting under us is not worth failing for */ }
            }
            Add(s_gitDir, SearchOption.TopDirectoryOnly);
            Add(Path.Combine(s_gitDir, "refs"), SearchOption.AllDirectories);
            Add(Path.Combine(s_gitDir, "logs"), SearchOption.AllDirectories);
            return found;
        }

        static string Escape(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            return value
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\n", " ")
                .Replace("\r", " ");
        }
    }
}
