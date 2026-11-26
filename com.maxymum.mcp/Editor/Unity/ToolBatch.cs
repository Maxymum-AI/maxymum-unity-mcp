// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp.Editor.Unity.Settings;
using Maxymum.Mcp.Editor.Unity.Threading;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Reference counted scope that batches write tools into one compile at the end. LockReloadAssemblies is not held across the batch, because it also blocks the compile the batch requests.</summary>
    [InitializeOnLoad]
    [NoAutoStaticsCleanup]
    internal static partial class ToolBatch
    {
        /// <summary>Bounds the wait for Unity to start a compile it was asked for.</summary>
        private const int CompileStartTimeoutSeconds = 4;

        /// <summary>Bounds the wait for a running compile, or a dotnet build, to finish.</summary>
        private const int CompileFinishTimeoutSeconds = 120;

        private static int s_refcount;
        private static bool s_scriptsChanged;
        private static readonly List<FileSystemWatcher> s_watchers = new();

        // .cs files changed during the batch. The dotnet build uses them to find new scripts that no csproj lists yet. Watcher events arrive on pool threads, so access is locked.
        private static readonly HashSet<string> s_changedScriptPaths = new(StringComparer.OrdinalIgnoreCase);
        private static readonly object s_changedPathsLock = new();

        // Scripts dotnet build verified that Unity has not imported yet. It outlives the batch because the import can come many batches later.
        private static bool s_unityImportPending;

        static ToolBatch()
        {
            // Stop the watchers before a reload so their OS handles close at once, not at finalization.
            AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeAssemblyReload;
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeAssemblyReload;
        }

        private static void OnBeforeAssemblyReload()
        {
            StopFileWatchers();
        }

        /// <summary>True while at least one batch scope is open.</summary>
        public static bool IsActive => s_refcount > 0;

        /// <summary>Open scope count, so a test can check that its own scope balanced. A client batch may hold a scope while tests run.</summary>
        internal static int OpenScopeCountForTest => s_refcount;

        /// <summary>Lets a fixture that writes scripts restore IsUnityImportPending to what it found. A flag left true makes the next suite run a real import.</summary>
        internal static bool UnityImportPendingForTests
        {
            get => s_unityImportPending;
            set => s_unityImportPending = value;
        }

        /// <summary>Open a batch scope from any thread. The outermost scope watches Assets and Packages for compile input changes.</summary>
        public static Task BeginAsync()
        {
            return MainThreadDispatcher.InvokeAsync(() =>
            {
                if (s_refcount == 0)
                {
                    s_scriptsChanged = false;
                    lock (s_changedPathsLock) s_changedScriptPaths.Clear();
                    StartFileWatchers();
                }
                s_refcount++;
            });
        }

        /// <summary>Make the batch compile even when the watchers saw no script change.</summary>
        /// <param name="changedScriptPath">The .cs file the caller wrote. It lets the dotnet build find a new script the watcher may miss.</param>
        public static void MarkScriptsChanged(string changedScriptPath = null)
        {
            s_scriptsChanged = true;
            if (!string.IsNullOrEmpty(changedScriptPath))
                RecordChangedScriptPath(changedScriptPath);
        }

        /// <summary>Watch Assets and Packages so any change to a compile input marks scripts changed.</summary>
        private static void StartFileWatchers()
        {
            var assetsPath = Application.dataPath;
            TryAddWatcher(assetsPath);

            var projectRoot = Path.GetDirectoryName(assetsPath);
            if (!string.IsNullOrEmpty(projectRoot))
            {
                var packagesPath = Path.Combine(projectRoot, "Packages");
                TryAddWatcher(packagesPath);
            }
        }

        // Files that change what compiles. .meta is left out because Unity rewrites it on import without a script change.
        private static readonly string[] s_compileTriggeringExtensions =
            { ".cs", ".asmdef", ".asmref", ".rsp" };

        private static void TryAddWatcher(string path)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return;
            try
            {
                // One watcher covers every compile input, so the handler checks the extension. The big buffer survives bursts.
                var w = new FileSystemWatcher(path)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size,
                    InternalBufferSize = 64 * 1024,
                };
                w.Changed += OnAnyFsEvent;
                w.Created += OnAnyFsEvent;
                w.Deleted += OnAnyFsEvent;
                w.Renamed += OnAnyFsRenamed;
                w.Error += OnWatcherError;
                w.EnableRaisingEvents = true;
                s_watchers.Add(w);
            }
            catch (Exception ex)
            {
                // Without a watcher, only tools that call MarkScriptsChanged trigger a compile.
                Debug.LogWarning($"[Maxymum MCP] Could not watch '{path}' for script changes: {ex.Message}");
            }
        }

        private static bool IsCompileTriggering(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            foreach (var ext in s_compileTriggeringExtensions)
            {
                if (path.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static void OnAnyFsEvent(object sender, FileSystemEventArgs e)
        {
            if (IsCompileTriggering(e.FullPath))
            {
                s_scriptsChanged = true;
                RecordChangedScriptPath(e.FullPath);
            }
        }

        private static void OnAnyFsRenamed(object sender, RenamedEventArgs e)
        {
            // Either name counts, since a rename can add a script to an assembly or remove one.
            if (IsCompileTriggering(e.FullPath) || IsCompileTriggering(e.OldFullPath))
            {
                s_scriptsChanged = true;
                RecordChangedScriptPath(e.FullPath);
            }
        }

        // Keep only .cs paths, because only scripts are injected into a build.
        private static void RecordChangedScriptPath(string fullPath)
        {
            if (!string.IsNullOrEmpty(fullPath) && fullPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                lock (s_changedPathsLock) s_changedScriptPaths.Add(fullPath);
            }
        }

        // Test accessors for the recorded script paths.
        internal static List<string> ChangedScriptPathsSnapshotForTest()
        {
            lock (s_changedPathsLock) return new List<string>(s_changedScriptPaths);
        }
        internal static void ClearChangedScriptPathsForTest()
        {
            lock (s_changedPathsLock) s_changedScriptPaths.Clear();
        }

        /// <summary>
        /// Forgets every script change recorded in the open batch, for a test that deleted the
        /// scripts it wrote. Closing the batch then requests no compile. Under the test runner a
        /// requested compile cannot start until the run ends, and each script_evaluate build after
        /// it waits behind it.
        /// </summary>
        internal static void ForgetScriptChangesForTest()
        {
            s_scriptsChanged = false;
            ClearChangedScriptPathsForTest();
        }

        // Take and clear the recorded paths, so writes during the build start a fresh set.
        private static List<string> DrainChangedScriptPaths()
        {
            lock (s_changedPathsLock)
            {
                var list = new List<string>(s_changedScriptPaths);
                s_changedScriptPaths.Clear();
                return list;
            }
        }

        private static void OnWatcherError(object sender, ErrorEventArgs e)
        {
            // After an overflow the missed events are unknown, so assume scripts changed.
            s_scriptsChanged = true;
            Debug.LogWarning($"[Maxymum MCP] Watching for script changes failed: {e.GetException()?.Message}");
        }

        private static void StopFileWatchers()
        {
            foreach (var w in s_watchers)
            {
                try
                {
                    w.EnableRaisingEvents = false;
                    w.Changed -= OnAnyFsEvent;
                    w.Created -= OnAnyFsEvent;
                    w.Deleted -= OnAnyFsEvent;
                    w.Renamed -= OnAnyFsRenamed;
                    w.Error -= OnWatcherError;
                    w.Dispose();
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[Maxymum MCP] Could not stop watching for script changes: {ex.Message}");
                }
            }
            s_watchers.Clear();
        }

        /// <summary>Close a batch scope from any thread. The outermost scope compiles when scripts changed and returns the result.</summary>
        /// <param name="startTimeoutSeconds">How long to wait for the compile to start. Short, because Unity rarely starts late once asked.</param>
        public static async Task<BatchResult> EndAsync(
            int startTimeoutSeconds = CompileStartTimeoutSeconds,
            CancellationToken cancellationToken = default)
        {
            // Watcher events land on pool threads, so give the last write's event time to set s_scriptsChanged.
            await Task.Delay(50, cancellationToken);

            // Decrement on the main thread so EndAsync calls do not race. A compile with no change logs a warning.
            var trigger = await MainThreadDispatcher.InvokeAsync(() =>
            {
                if (s_refcount <= 0)
                    throw new InvalidOperationException("ToolBatch.EndAsync called with no active batch.");

                s_refcount--;
                if (s_refcount > 0)
                    return new { isInner = true, scriptsChanged = false };

                var scriptsChanged = s_scriptsChanged;
                StopFileWatchers();
                return new { isInner = false, scriptsChanged };
            });

            if (trigger.isInner) return BatchResult.Empty;
            if (!trigger.scriptsChanged) return BatchResult.Empty;

            // dotnet build avoids a domain reload. Unity imports the scripts later.
            if (ShouldUseDotnetBuild())
                return await RunDotnetBuildBatchAsync(cancellationToken);

            var snapshot = await MainThreadDispatcher.InvokeAsync(() =>
            {
                var snap = DateTime.UtcNow;
                // A domain reload may fire during the compile wait.
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                CompilationPipeline.RequestScriptCompilation();
                return snap;
            });

            return await WaitForBatchCompileAsync(snapshot, startTimeoutSeconds, cancellationToken);
        }

        /// <summary>Check whether the batch compile uses dotnet build. It needs the setting on and the .NET SDK installed.</summary>
        private static bool ShouldUseDotnetBuild()
        {
            try
            {
                if (!McpServerSettings.instance.UseDotnetCompile) return false;
            }
            catch
            {
                // Reading the singleton during reload teardown can throw.
                return false;
            }
            return DotnetBuilder.IsAvailable();
        }

        /// <summary>True when dotnet build verified scripts that Unity has not imported yet. Await EnsureUnityImportedAsync before a tool needs their types.</summary>
        public static bool IsUnityImportPending => s_unityImportPending;

        /// <summary>Import the scripts a dotnet build verified and wait for Unity's compile. The deferred domain reload happens here, so only tools the user asks for should call it.</summary>
        public static async Task<BatchResult> EnsureUnityImportedAsync(
            CancellationToken cancellationToken = default)
        {
            if (!s_unityImportPending) return BatchResult.Empty;

            var snapshot = await MainThreadDispatcher.InvokeAsync(() =>
            {
                s_unityImportPending = false;
                var snap = DateTime.UtcNow;
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                CompilationPipeline.RequestScriptCompilation();
                return snap;
            });

            return await WaitForBatchCompileAsync(snapshot, CompileStartTimeoutSeconds, cancellationToken);
        }

        /// <summary>Verify the changed scripts with dotnet build off the main thread and mark a Unity import pending.</summary>
        private static async Task<BatchResult> RunDotnetBuildBatchAsync(CancellationToken cancellationToken)
        {
            var changedPaths = DrainChangedScriptPaths();

            var projectRoot = await MainThreadDispatcher.InvokeAsync(() =>
                Path.GetDirectoryName(Application.dataPath));

            // Unity updates csproj lists only on import, so find scripts none lists yet. On failure, build everything.
            DotnetBuilder.NewFileResolution resolution;
            try
            {
                resolution = await MainThreadDispatcher.InvokeAsync(() =>
                    DotnetBuilder.ResolveNewFiles(changedPaths, projectRoot));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Maxymum MCP] Could not list the new script files ({ex.GetType().Name}: {ex.Message}); " +
                                 "checking the whole project instead.");
                resolution = new DotnetBuilder.NewFileResolution();
            }

            // Fall back to Unity's compile when there is no csproj or solution to build.
            async Task<BatchResult> FallBackToUnityAsync()
            {
                s_unityImportPending = false;
                var snap = await MainThreadDispatcher.InvokeAsync(() =>
                {
                    var s = DateTime.UtcNow;
                    AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                    CompilationPipeline.RequestScriptCompilation();
                    return s;
                });
                return await WaitForBatchCompileAsync(snap, CompileStartTimeoutSeconds, cancellationToken);
            }

            if (resolution.OwningCsprojMissing)
                return await FallBackToUnityAsync();

            // Build csproj variants with the new files, so their errors show before Unity regenerates them.
            if (resolution.NewFilesByCsproj.Count > 0)
            {
                var verifyBuild = await DotnetBuilder.RunVerifyBuildAsync(
                    resolution.NewFilesByCsproj, "Debug", CompileFinishTimeoutSeconds, cancellationToken, projectRoot);
                s_unityImportPending = true;
                if (verifyBuild.TimedOut)
                    return BatchResult.DotnetTimedOut(CompileFinishTimeoutSeconds);
                return BatchResult.FromDotnet(verifyBuild);
            }

            // The glob solution also covers files from earlier batches that Unity has not imported yet.
            var solution = DotnetBuilder.ResolveGlobSolution(projectRoot);
            if (solution == null)
                return await FallBackToUnityAsync();

            // Incremental, because a full rebuild on every batch is too slow.
            var build = await DotnetBuilder.RunBuildAsync(solution, "Debug", CompileFinishTimeoutSeconds, cancellationToken);

            // The files are on disk whether or not the build passed, so Unity still has to import them.
            s_unityImportPending = true;

            if (build.TimedOut)
                return BatchResult.DotnetTimedOut(CompileFinishTimeoutSeconds);

            return BatchResult.FromDotnet(build);
        }

        /// <summary>Wait for a requested compile to start and finish, turning either timeout into a note.</summary>
        private static async Task<BatchResult> WaitForBatchCompileAsync(
            DateTime snapshot,
            int startTimeoutSeconds,
            CancellationToken cancellationToken)
        {
            // Unity holds this compile until Play mode stops, so waiting would run to the timeout.
            if (await MainThreadDispatcher.InvokeAsync(() => PlayModeCompileDeferral.IsDeferredNow()))
                return BatchResult.DeferredUntilPlayModeEnds();

            // A finish time past the snapshot also counts, for a compile too fast to see start.
            var startDeadline = DateTime.UtcNow.AddSeconds(startTimeoutSeconds);
            bool started = false;
            while (DateTime.UtcNow < startDeadline)
            {
                var probe = await MainThreadDispatcher.InvokeAsync(() => new
                {
                    isCompiling = SafeEditorState.IsCompilingOrUnknown(),
                    finishedAt = UnityEventBridge.LastCompilationFinishedUtc,
                });
                if (probe.isCompiling || probe.finishedAt > snapshot)
                {
                    started = true;
                    break;
                }
                await Task.Delay(100, cancellationToken);
            }

            if (!started)
            {
                // No compile started, because nothing changed or auto refresh is off. The note tells the model to verify.
                return BatchResult.StartTimedOut(startTimeoutSeconds);
            }

            var (msgs, finishTimedOut) = await WaitForCompileFinishAsync(snapshot, cancellationToken);
            if (finishTimedOut)
                return BatchResult.FinishTimedOut(CompileFinishTimeoutSeconds);
            return BatchResult.FromMessages(msgs);
        }

        /// <summary>Wait for the next CompilationFinished after the snapshot, until the finish timeout or cancellation.</summary>
        private static async Task<(IReadOnlyList<UnityEventBridge.CompilerMessageInfo> messages, bool timedOut)> WaitForCompileFinishAsync(
            DateTime snapshot, CancellationToken cancellationToken)
        {
            if (UnityEventBridge.LastCompilationFinishedUtc > snapshot)
                return (UnityEventBridge.LastCompilationMessages, false);

            var tcs = new TaskCompletionSource<(IReadOnlyList<UnityEventBridge.CompilerMessageInfo>, bool)>();
            void handler(bool success, List<UnityEventBridge.CompilerMessageInfo> messages)
            {
                UnityEventBridge.CompilationFinished -= handler;
                tcs.TrySetResult((messages, false));
            }

            UnityEventBridge.CompilationFinished += handler;

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(CompileFinishTimeoutSeconds));
            using var reg = cts.Token.Register(() =>
            {
                UnityEventBridge.CompilationFinished -= handler;
                tcs.TrySetResult((UnityEventBridge.LastCompilationMessages, true));
            });

            // Check again, since the event may have fired before the handler subscribed. TrySetResult wins only once.
            if (UnityEventBridge.LastCompilationFinishedUtc > snapshot)
            {
                UnityEventBridge.CompilationFinished -= handler;
                tcs.TrySetResult((UnityEventBridge.LastCompilationMessages, false));
            }

            return await tcs.Task;
        }
    }
}
