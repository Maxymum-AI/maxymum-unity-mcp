// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Profiling;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.Pool;
using UnityEngine.Profiling;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Read live profiler stats, record captures and analyse a loaded .raw capture.</summary>
    [McpToolGroup("Profiler")]
    internal static partial class ProfilerTools
    {
        /// <summary>Upper bound in seconds on SaveData's recording window.</summary>
        internal const int MaxRecordSeconds = 60;

        // Tools

        [McpTool("One-shot profiler snapshot: FPS, managed/mono/graphics memory, draw calls, tris, verts, batches, SetPass calls. Rendering stats require play mode + active game view; otherwise zeros/null with note.")]
        public static object Snapshot()
        {
            // unscaledDeltaTime is near 0 in edit mode.
            float fps = 0;
            if (Time.unscaledDeltaTime > 1e-5f) fps = 1f / Time.unscaledDeltaTime;

            // UnityEditor.UnityStats holds the editor's per frame Game view rendering stats.
            var statsType = typeof(UnityEditor.Editor).Assembly.GetType("UnityEditor.UnityStats");
            object rendering;
            if (statsType == null)
            {
                rendering = new { note = "UnityEditor.UnityStats not available in this Unity version" };
            }
            else
            {
                // Collect unread counters rather than report 0, since a fake zero reads as a measurement.
                var unread = new List<string>();
                var renderNotes = new List<string>();
                if (!EditorApplication.isPlaying)
                {
                    renderNotes.Add("Not in play mode — rendering stats reflect the last frame "
                        + "the game view rendered (may be stale or zero).");
                }

                var stats = new
                {
                    drawCalls = GetStaticInt(statsType, "drawCalls", unread),
                    batches = GetStaticInt(statsType, "batches", unread),
                    setPassCalls = GetStaticInt(statsType, "setPassCalls", unread),
                    triangles = GetStaticInt(statsType, "triangles", unread),
                    vertices = GetStaticInt(statsType, "vertices", unread),
                    shadowCasters = GetStaticInt(statsType, "shadowCasters", unread),
                    renderTextureCount = GetStaticInt(statsType, "renderTextureCount", unread),
                    renderTextureBytes = GetStaticLong(statsType, "renderTextureBytes", unread),
                    screenBytes = GetStaticLong(statsType, "screenBytes", unread),
                    usedTextureCount = GetStaticInt(statsType, "usedTextureCount", unread),
                    usedTextureBytes = GetStaticLong(statsType, "usedTextureBytes", unread),
                };

                if (unread.Count > 0)
                {
                    renderNotes.Add($"Could not read {unread.Count} counter(s) on this Unity "
                        + $"version: {string.Join(", ", unread)}. They are OMITTED, not reported "
                        + "as zero — do not read their absence as a measurement of 0.");
                }

                rendering = new
                {
                    stats.drawCalls,
                    stats.batches,
                    stats.setPassCalls,
                    stats.triangles,
                    stats.vertices,
                    stats.shadowCasters,
                    stats.renderTextureCount,
                    stats.renderTextureBytes,
                    stats.screenBytes,
                    stats.usedTextureCount,
                    stats.usedTextureBytes,
                    // NullValueHandling.Ignore drops this when there is nothing to say.
                    note = renderNotes.Count > 0 ? string.Join(" ", renderNotes) : null
                };
            }

            var audioSettings = AudioSettings.GetConfiguration();

            return new
            {
                isPlaying = EditorApplication.isPlaying,
                profilerEnabled = Profiler.enabled,
                fps,
                unscaledDeltaTimeMs = Time.unscaledDeltaTime * 1000f,
                frameCount = Time.frameCount,
                memory = new
                {
                    managedHeapUsedBytes = Profiler.GetMonoUsedSizeLong(),
                    managedHeapSizeBytes = Profiler.GetMonoHeapSizeLong(),
                    totalAllocatedBytes = Profiler.GetTotalAllocatedMemoryLong(),
                    totalReservedBytes = Profiler.GetTotalReservedMemoryLong(),
                    totalUnusedReservedBytes = Profiler.GetTotalUnusedReservedMemoryLong(),
                    usedForGraphicsBytes = Profiler.GetAllocatedMemoryForGraphicsDriver(),
                    tempAllocatorSize = Profiler.GetTempAllocatorSize()
                },
                rendering,
                audio = new
                {
                    sampleRate = audioSettings.sampleRate,
                    dspBufferSize = audioSettings.dspBufferSize,
                    outputSampleRate = AudioSettings.outputSampleRate
                }
            };
        }

        [McpTool("Enable/disable Profiler (UnityEngine.Profiling.Profiler.enabled). Off reduces overhead; on records per-frame data for Profiler window.",
                 RequiresApproval = true)]
        public static string SetEnabled(
            [McpDescription("True=enable, false=disable")] bool enabled)
        {
            Profiler.enabled = enabled;
            return $"Profiler.enabled = {enabled}";
        }

        [McpTool("Record ProfilerRecorder markers across next N play-mode frames; returns count/avg/min/max (ns). Common: 'Camera.Render', 'GC.Alloc', 'PlayerLoop', 'Render.OpaqueGeometry'. Requires play mode.")]
        public static async System.Threading.Tasks.Task<object> RecordMarkers(
            [McpDescription("Marker names, e.g. 'Camera.Render', 'GC.Alloc'. At least one.")] string[] markers,
            [McpDescription("Play-mode frames to record. Higher = smoother averages.")] [McpRange(1, 600)] int frames = 60)
        {
            if (markers == null || markers.Length == 0)
                return ToolError.InvalidArgument("markers", "<empty>",
                    hint: "pass at least one marker name. Try 'PlayerLoop' or 'Camera.Render'.");
            if (!EditorApplication.isPlaying)
                return ToolError.WrongMode("play mode", "edit mode",
                    hint: "ProfilerRecorder samples are only meaningful while the game is running. Enter play mode first via editor_play.");

            var recorders = new System.Collections.Generic.List<Unity.Profiling.ProfilerRecorder>();
            var samples = new System.Collections.Generic.List<System.Collections.Generic.List<long>>();
            try
            {
                // ProfilerCategory has no Any, so try common categories, most frequent first.
                var candidateCategories = new[]
                {
                    Unity.Profiling.ProfilerCategory.Internal,
                    Unity.Profiling.ProfilerCategory.Scripts,
                    Unity.Profiling.ProfilerCategory.Render,
                    Unity.Profiling.ProfilerCategory.Memory,
                    Unity.Profiling.ProfilerCategory.Physics,
                    Unity.Profiling.ProfilerCategory.Animation,
                    Unity.Profiling.ProfilerCategory.Audio,
                    Unity.Profiling.ProfilerCategory.Gui,
                    Unity.Profiling.ProfilerCategory.Input,
                    Unity.Profiling.ProfilerCategory.Loading,
                    Unity.Profiling.ProfilerCategory.Network,
                    Unity.Profiling.ProfilerCategory.FileIO
                };
                foreach (var name in markers)
                {
                    Unity.Profiling.ProfilerRecorder rec = default;
                    foreach (var cat in candidateCategories)
                    {
                        rec = Unity.Profiling.ProfilerRecorder.StartNew(cat, name, capacity: frames);
                        if (rec.Valid) break;
                        rec.Dispose();
                    }
                    recorders.Add(rec);
                    samples.Add(new System.Collections.Generic.List<long>(frames));
                }

                // In play mode editor frames track game frames closely.
                var startFrame = Time.frameCount;
                while (Time.frameCount - startFrame < frames)
                {
                    await System.Threading.Tasks.Task.Yield();
                }

                for (int i = 0; i < recorders.Count; i++)
                {
                    var rec = recorders[i];
                    int sampleCount = rec.Count;
                    for (int s = 0; s < sampleCount; s++)
                        samples[i].Add(rec.GetSample(s).Value);
                }

                var markerStats = new System.Collections.Generic.List<object>(markers.Length);
                for (int i = 0; i < markers.Length; i++)
                {
                    var s = samples[i];
                    long total = 0, min = long.MaxValue, max = 0;
                    foreach (var v in s)
                    {
                        total += v;
                        if (v < min) min = v;
                        if (v > max) max = v;
                    }
                    var avg = s.Count > 0 ? total / (double)s.Count : 0;
                    markerStats.Add(new
                    {
                        marker = markers[i],
                        sampleCount = s.Count,
                        avgNs = avg,
                        minNs = s.Count > 0 ? min : 0,
                        maxNs = max,
                        valid = recorders[i].Valid
                    });
                }

                return new
                {
                    framesRequested = frames,
                    markers = markerStats
                };
            }
            finally
            {
                foreach (var rec in recorders)
                {
                    if (rec.Valid) rec.Dispose();
                }
            }
        }

        [McpTool("Save profiler buffer to .raw the user can drag into Profiler window. Uses Profiler.logFile / enableBinaryLog. Contains all per-frame data Unity has buffered.",
                 RequiresApproval = true)]
        public static async System.Threading.Tasks.Task<object> SaveData(
            [McpDescription("Output .raw path. Relative resolves from project root.")] string path,
            [McpDescription("Seconds to record before saving. Profiler must be enabled.")] [McpRange(0, MaxRecordSeconds)] int recordSeconds = 0,
            System.Threading.CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(path))
                return ToolError.InvalidArgument("path", path, hint: "provide a file path, e.g. 'ProfilerData/run1.raw'");

            // Backstop for the [McpRange], because this parameter drives a wait loop.
            if (recordSeconds < 0 || recordSeconds > MaxRecordSeconds)
                return ToolError.InvalidArgument("recordSeconds", recordSeconds,
                    hint: $"must be 0..{MaxRecordSeconds}; 0 starts an open-ended recording you " +
                          "stop with profiler_set_enabled(false)");

            var projectRoot = System.IO.Path.GetDirectoryName(Application.dataPath);
            var resolved = System.IO.Path.IsPathRooted(path)
                ? path
                : System.IO.Path.GetFullPath(System.IO.Path.Combine(projectRoot, path));

            var dir = System.IO.Path.GetDirectoryName(resolved);
            if (!string.IsNullOrEmpty(dir) && !System.IO.Directory.Exists(dir))
                System.IO.Directory.CreateDirectory(dir);

            // Save the Profiler state and restore it after, so a user's own recording survives.
            var priorEnabled = UnityEngine.Profiling.Profiler.enabled;
            var priorBinaryLog = UnityEngine.Profiling.Profiler.enableBinaryLog;
            var priorLogFile = UnityEngine.Profiling.Profiler.logFile;

            UnityEngine.Profiling.Profiler.logFile = resolved;
            UnityEngine.Profiling.Profiler.enableBinaryLog = true;
            UnityEngine.Profiling.Profiler.enabled = true;

            if (recordSeconds <= 0)
            {
                return new
                {
                    path = resolved,
                    recording = true,
                    note = "Profiler is now logging to file. Call profiler_set_enabled(false) (or this tool again with recordSeconds>0) to stop."
                };
            }

            // Thread.Sleep on the main thread would freeze the editor. Task.Yield resumes on it instead.
            var start = EditorApplication.timeSinceStartup;
            double elapsed = 0;
            try
            {
                while (elapsed < recordSeconds)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await System.Threading.Tasks.Task.Yield();
                    elapsed = EditorApplication.timeSinceStartup - start;
                }
            }
            finally
            {
                // Always close the log, so a cancelled recording leaves a valid partial .raw. Disable
                // first so the log flushes while it is still the destination.
                UnityEngine.Profiling.Profiler.enabled = false;
                UnityEngine.Profiling.Profiler.logFile = priorLogFile;
                UnityEngine.Profiling.Profiler.enableBinaryLog = priorBinaryLog;
                UnityEngine.Profiling.Profiler.enabled = priorEnabled;
            }

            long size = 0;
            try { size = new System.IO.FileInfo(resolved).Length; } catch { }

            return new
            {
                path = resolved,
                // Report the actual time, since a busy editor overshoots the request.
                recordedSeconds = Math.Round(elapsed, 2),
                requestedSeconds = recordSeconds,
                sizeBytes = size,
                note = "Drop the .raw file into the Profiler window (Window > Analysis > Profiler > Load) to inspect."
            };
        }

        /// <summary>How long a capture may take before the call returns without its outcome.
        /// The callback fires before TakeSnapshot returns, so this bounds only a capture that
        /// never reports.</summary>
        internal const int MemoryCaptureWaitMs = 120_000;

        [McpTool("Capture a memory snapshot (.snap) of this editor process — the game included while in play mode — with Unity's built-in capture " +
                 "(no package needed). Read it with profiler_read_memory_snapshot. managedObjects=false leaves out the managed " +
                 "heap: far smaller and faster, since the managed heap can run to gigabytes. The editor pauses while it captures.",
                 RequiresApproval = true)]
        public static async System.Threading.Tasks.Task<object> TakeMemorySnapshot(
            [McpDescription("Path for .snap (absolute or relative to project root). Default: MemoryCaptures/snapshot-<timestamp>.snap.")] string path = null,
            [McpDescription("Include the managed heap (needed to see script objects; makes the file large)")] bool managedObjects = true)
        {
            var projectRoot = System.IO.Path.GetDirectoryName(Application.dataPath);
            string resolved;
            if (string.IsNullOrEmpty(path))
            {
                var ts = System.DateTime.Now.ToString("yyyyMMdd-HHmmss");
                resolved = System.IO.Path.GetFullPath(System.IO.Path.Combine(projectRoot, "MemoryCaptures", $"snapshot-{ts}.snap"));
            }
            else
            {
                resolved = System.IO.Path.IsPathRooted(path)
                    ? path
                    : System.IO.Path.GetFullPath(System.IO.Path.Combine(projectRoot, path));
            }

            var dir = System.IO.Path.GetDirectoryName(resolved);
            if (!string.IsNullOrEmpty(dir) && !System.IO.Directory.Exists(dir))
                System.IO.Directory.CreateDirectory(dir);

            // MemoryProfiler is the public capture API. The older Experimental one is obsolete as an error.
            var flags = Unity.Profiling.Memory.CaptureFlags.NativeObjects
                        | Unity.Profiling.Memory.CaptureFlags.NativeAllocations
                        | Unity.Profiling.Memory.CaptureFlags.NativeAllocationSites
                        | Unity.Profiling.Memory.CaptureFlags.NativeStackTraces;
            if (managedObjects) flags |= Unity.Profiling.Memory.CaptureFlags.ManagedObjects;

            var finished = new System.Threading.Tasks.TaskCompletionSource<bool>();
            Unity.Profiling.Memory.MemoryProfiler.TakeSnapshot(resolved, (_, ok) => finished.TrySetResult(ok), flags);
            if (!finished.Task.IsCompleted)
                await System.Threading.Tasks.Task.WhenAny(finished.Task, System.Threading.Tasks.Task.Delay(MemoryCaptureWaitMs));
            // Check the task itself, since a result can land while the main thread is busy.
            if (!finished.Task.IsCompleted)
                return McpToolResult.Error($"The memory capture to '{resolved}' had not finished after {MemoryCaptureWaitMs / 1000}s.",
                    hint: "if the file appears later, read it with profiler_read_memory_snapshot.", kind: "Timeout");
            if (!finished.Task.Result)
                return McpToolResult.Error($"Unity reported that the memory capture to '{resolved}' failed.", kind: "CaptureFailed");

            long size = 0;
            try { size = new System.IO.FileInfo(resolved).Length; } catch { }
            var listedByWindow = ListedByMemoryProfilerWindow(resolved, projectRoot);
            return new
            {
                path = resolved,
                sizeBytes = size,
                managedObjects,
                listedByMemoryProfilerWindow = listedByWindow,
                note = "Read it with profiler_read_memory_snapshot (view=summary first, then types/objects/areas/roots, paged). " +
                       (listedByWindow
                           ? "The Memory Profiler window (package com.unity.memoryprofiler) also lists it."
                           : "It is outside MemoryCaptures/, so the Memory Profiler window lists it only through Import.")
            };
        }

        /// <summary>Check whether the Memory Profiler window lists a capture without Import, which it does only under MemoryCaptures/.</summary>
        internal static bool ListedByMemoryProfilerWindow(string resolved, string projectRoot)
        {
            // A rooted path keeps forward slashes while the folder resolves to backslashes on Windows, so a plain string compare misses.
            return Maxymum.Mcp.Editor.Unity.McpPaths.IsStrictlyUnder(resolved,
                System.IO.Path.Combine(projectRoot, "MemoryCaptures"));
        }
    }
}
