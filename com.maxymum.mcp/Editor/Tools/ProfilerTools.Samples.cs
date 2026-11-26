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
    /// <summary>Analyse a loaded capture per marker and per thread to find what cost time or allocated.</summary>
    internal static partial class ProfilerTools
    {
        [McpTool("Return top N samples in a thread for a frame, sorted by column. Each result: sampleId (pass to profiler_sample_details), name, totalTimeMs, selfTimeMs, callCount, gcAllocBytes.")]
        public static object TopSamples(
            [McpDescription("0-based frame index")] int frameIndex,
            [McpDescription("Thread name, e.g. 'Main Thread', 'Render Thread', 'Job.Worker 0'. See profiler_threads.")] string threadName = "Main Thread",
            [McpDescription("Max top samples")] [McpRange(1, 200)] int topN = 10,
            [McpDescription("Sort column")] SamplesSortBy sortBy = SamplesSortBy.TotalTime)
        {
            var rangeErr = CheckFrameInRange(frameIndex);
            if (rangeErr != null) return rangeErr;

            int threadIdx = FindThreadIndex(frameIndex, threadName);
            if (threadIdx < 0)
                return ToolError.NotFound("thread", threadName, suggestion: ToolName.Of(typeof(ProfilerTools), nameof(ProfilerTools.Threads)));

            using var view = ProfilerDriver.GetHierarchyFrameDataView(frameIndex, threadIdx,
                HierarchyFrameDataView.ViewModes.Default,
                SortColumn(sortBy), false);
            if (!view.valid)
                return ToolError.NotFound("frame", frameIndex.ToString(),
                    hint: $"thread '{threadName}' has no data in this frame");

            return new
            {
                frameIndex,
                threadName = view.threadName,
                threadIndex = threadIdx,
                frameTimeMs = view.frameTimeMs,
                sortBy = sortBy.ToString(),
                samples = TopChildrenOfRoot(view, topN),
            };
        }

        [McpTool("Return top GC-allocating samples in a frame. Samples with GcMemory < minBytes filtered out so trivial allocs don't dominate.")]
        public static object GcAllocations(
            [McpDescription("0-based frame index")] int frameIndex,
            [McpDescription("Max top allocators")] [McpRange(1, 200)] int topN = 10,
            [McpDescription("Allocation size floor in bytes")] long minBytes = 8192)
        {
            var rangeErr = CheckFrameInRange(frameIndex);
            if (rangeErr != null) return rangeErr;

            using var view = ProfilerDriver.GetHierarchyFrameDataView(frameIndex, ThreadIndexMain,
                HierarchyFrameDataView.ViewModes.Default,
                HierarchyFrameDataView.columnGcMemory, false);
            if (!view.valid) return ToolError.NotFound("frame", frameIndex.ToString());

            using var _ = ListPool<int>.Get(out var children);
            view.GetItemChildren(view.GetRootItemID(), children);

            var allocators = new List<object>();
            foreach (var id in children)
            {
                long bytes = (long)view.GetItemColumnDataAsFloat(id, HierarchyFrameDataView.columnGcMemory);
                if (bytes < minBytes) break; // Sorted descending, so the rest are below the floor.
                if (allocators.Count >= topN) break;
                allocators.Add(new
                {
                    sampleId = id,
                    name = view.GetItemName(id),
                    gcAllocBytes = bytes,
                    totalTimeMs = view.GetItemColumnDataAsFloat(id, HierarchyFrameDataView.columnTotalTime),
                    callCount = (int)view.GetItemColumnDataAsFloat(id, HierarchyFrameDataView.columnCalls),
                });
            }

            return new
            {
                frameIndex,
                frameTotalGcAllocBytes = GetCounter(view, "GC Allocated In Frame"),
                minBytesThreshold = minBytes,
                allocators,
            };
        }

        [McpTool("Aggregate frame timings across range: min/avg/max/p95 frame time, total GC. If targetFrameTimeMs given, also count of over-budget frames + slowest N. Use to locate spikes before drilling in with profiler_frame_summary.")]
        public static object FrameRangeSummary(
            [McpDescription("0-based inclusive start. Clamped to capture range.")] int startFrame,
            [McpDescription("0-based inclusive end. Clamped to capture range.")] int endFrame,
            [McpDescription("Frame budget in ms — frames over this count as 'over budget'")] float? targetFrameTimeMs = null,
            [McpDescription("Max slowest frames to return")] [McpRange(0, 50)] int worstFramesN = 5)
        {
            int first = ProfilerDriver.firstFrameIndex;
            int last = ProfilerDriver.lastFrameIndex;
            if (last < first) return NoCaptureLoaded();

            startFrame = Math.Max(startFrame, first);
            endFrame = Math.Min(endFrame, last);
            if (startFrame > endFrame)
                return ToolError.InvalidArgument(
                    $"empty range [{startFrame},{endFrame}] (clamped to capture {first}..{last})");

            int n = endFrame - startFrame + 1;
            var times = new float[n];
            long totalAlloc = 0;
            int overBudget = 0;

            for (int i = 0; i < n; i++)
            {
                int f = startFrame + i;
                using var view = ProfilerDriver.GetHierarchyFrameDataView(f, ThreadIndexMain,
                    HierarchyFrameDataView.ViewModes.Default,
                    HierarchyFrameDataView.columnTotalTime, false);
                if (!view.valid) continue;
                times[i] = view.frameTimeMs;
                var alloc = GetCounter(view, "GC Allocated In Frame");
                if (alloc.HasValue) totalAlloc += alloc.Value;
                if (targetFrameTimeMs.HasValue && view.frameTimeMs > targetFrameTimeMs.Value) overBudget++;
            }

            var nonZero = times.Where(t => t > 0).OrderBy(t => t).ToArray();
            float min = 0, max = 0, avg = 0, p95 = 0;
            if (nonZero.Length > 0)
            {
                min = nonZero[0];
                max = nonZero[nonZero.Length - 1];
                avg = nonZero.Average();
                int p95Idx = Math.Min(nonZero.Length - 1, (int)Math.Ceiling(nonZero.Length * 0.95) - 1);
                if (p95Idx < 0) p95Idx = 0;
                p95 = nonZero[p95Idx];
            }

            var byTime = new (int frameIndex, float ms)[n];
            for (int i = 0; i < n; i++) byTime[i] = (startFrame + i, times[i]);
            Array.Sort(byTime, (a, b) => b.ms.CompareTo(a.ms));
            var worst = byTime.Take(worstFramesN)
                .Select(p => new { frameIndex = p.frameIndex, frameTimeMs = p.ms })
                .ToArray();

            return new
            {
                startFrame,
                endFrame,
                frameCount = n,
                validFrames = nonZero.Length,
                frameTimeMs = new { min, avg, p95, max },
                gcAllocBytesTotal = totalAlloc,
                targetFrameTimeMs,
                framesOverBudget = targetFrameTimeMs.HasValue ? (int?)overBudget : null,
                worstFrames = worst,
            };
        }

        [McpTool("Deep details for one sample: total/self time, GC bytes, call count, up to 20 children, resolved callstack (if capture used 'Capture Callstacks'). sampleId only valid in same frame+thread+sort context it came from.")]
        public static object SampleDetails(
            [McpDescription("0-based frame index")] int frameIndex,
            [McpDescription("Thread name (see profiler_threads)")] string threadName,
            [McpDescription("Sample id from prior profiler_top_samples / profiler_gc_allocations")] int sampleId)
        {
            var rangeErr = CheckFrameInRange(frameIndex);
            if (rangeErr != null) return rangeErr;

            int threadIdx = FindThreadIndex(frameIndex, threadName);
            if (threadIdx < 0)
                return ToolError.NotFound("thread", threadName, suggestion: ToolName.Of(typeof(ProfilerTools), nameof(ProfilerTools.Threads)));

            using var view = ProfilerDriver.GetHierarchyFrameDataView(frameIndex, threadIdx,
                HierarchyFrameDataView.ViewModes.Default,
                HierarchyFrameDataView.columnTotalTime, false);
            if (!view.valid) return ToolError.NotFound("frame", frameIndex.ToString());

            var sampleName = view.GetItemName(sampleId);
            if (string.IsNullOrEmpty(sampleName))
                return ToolError.NotFound("sample", sampleId.ToString(),
                    hint: "sample ids are only valid within the same frame+thread+sort context they came from");

            using var _ = ListPool<int>.Get(out var childIds);
            view.GetItemChildren(sampleId, childIds);

            var childList = new List<object>(Math.Min(childIds.Count, 20));
            for (int i = 0; i < childIds.Count && i < 20; i++)
            {
                int c = childIds[i];
                childList.Add(new
                {
                    sampleId = c,
                    name = view.GetItemName(c),
                    totalTimeMs = view.GetItemColumnDataAsFloat(c, HierarchyFrameDataView.columnTotalTime),
                    selfTimeMs = view.GetItemColumnDataAsFloat(c, HierarchyFrameDataView.columnSelfTime),
                    callCount = (int)view.GetItemColumnDataAsFloat(c, HierarchyFrameDataView.columnCalls),
                    gcAllocBytes = (long)view.GetItemColumnDataAsFloat(c, HierarchyFrameDataView.columnGcMemory),
                });
            }

            int instanceCount = view.GetItemMergedSamplesCount(sampleId);
            string callstack = null;
            if (instanceCount > 0)
            {
                using var __ = ListPool<ulong>.Get(out var stackBuf);
                view.GetItemMergedSampleCallstack(sampleId, 0, stackBuf);
                if (stackBuf.Count > 0)
                    callstack = view.ResolveItemMergedSampleCallstack(sampleId, 0);
            }

            return new
            {
                frameIndex,
                threadName = view.threadName,
                sampleId,
                name = sampleName,
                totalTimeMs = view.GetItemColumnDataAsFloat(sampleId, HierarchyFrameDataView.columnTotalTime),
                selfTimeMs = view.GetItemColumnDataAsFloat(sampleId, HierarchyFrameDataView.columnSelfTime),
                callCount = (int)view.GetItemColumnDataAsFloat(sampleId, HierarchyFrameDataView.columnCalls),
                gcAllocBytes = (long)view.GetItemColumnDataAsFloat(sampleId, HierarchyFrameDataView.columnGcMemory),
                childCount = childIds.Count,
                children = childList,
                instanceCount,
                callstack,
            };
        }

        [McpTool("Search every frame in range for a named marker (e.g. 'Camera.Render', 'GC.Alloc') on the given thread; returns frames ranked by total time. Use to find spikes of known cost across a long capture.")]
        public static object FindMarker(
            [McpDescription("Marker (sample) name. Exact match.")] string markerName,
            [McpDescription("Start of range. Defaults to capture start.")] int? startFrame = null,
            [McpDescription("End of range. Defaults to capture end.")] int? endFrame = null,
            [McpDescription("Thread to search. Default 'Main Thread'.")] string threadName = "Main Thread",
            [McpDescription("Max top hits")] [McpRange(1, 200)] int topN = 20)
        {
            if (string.IsNullOrEmpty(markerName))
                return ToolError.InvalidArgument("markerName", markerName);

            int first = ProfilerDriver.firstFrameIndex;
            int last = ProfilerDriver.lastFrameIndex;
            if (last < first) return NoCaptureLoaded();

            int s = Math.Max(startFrame ?? first, first);
            int e = Math.Min(endFrame ?? last, last);
            if (s > e) return ToolError.InvalidArgument($"empty range [{s},{e}]");

            var hits = new List<(int frame, float total, float self, int calls, long gc)>();
            for (int f = s; f <= e; f++)
            {
                int threadIdx = FindThreadIndex(f, threadName);
                if (threadIdx < 0) continue;
                using var view = ProfilerDriver.GetHierarchyFrameDataView(f, threadIdx,
                    HierarchyFrameDataView.ViewModes.Default | HierarchyFrameDataView.ViewModes.MergeSamplesWithTheSameName,
                    HierarchyFrameDataView.columnTotalTime, false);
                if (!view.valid) continue;

                int root = view.GetRootItemID();
                var queue = new Queue<int>();
                queue.Enqueue(root);
                using var __ = ListPool<int>.Get(out var children);
                while (queue.Count > 0)
                {
                    int id = queue.Dequeue();
                    if (id != root && view.GetItemName(id) == markerName)
                    {
                        hits.Add((f,
                            view.GetItemColumnDataAsFloat(id, HierarchyFrameDataView.columnTotalTime),
                            view.GetItemColumnDataAsFloat(id, HierarchyFrameDataView.columnSelfTime),
                            (int)view.GetItemColumnDataAsFloat(id, HierarchyFrameDataView.columnCalls),
                            (long)view.GetItemColumnDataAsFloat(id, HierarchyFrameDataView.columnGcMemory)));
                        continue; // Skip a match's children so nested markers of the same name count once.
                    }
                    children.Clear();
                    view.GetItemChildren(id, children);
                    foreach (var c in children) queue.Enqueue(c);
                }
            }

            hits.Sort((a, b) => b.total.CompareTo(a.total));
            var top = hits.Take(topN).Select(h => new
            {
                frameIndex = h.frame,
                totalTimeMs = h.total,
                selfTimeMs = h.self,
                callCount = h.calls,
                gcAllocBytes = h.gc,
            }).ToArray();

            return new
            {
                markerName,
                threadName,
                startFrame = s,
                endFrame = e,
                framesSearched = e - s + 1,
                hitCount = hits.Count,
                hits = top,
            };
        }

        [McpTool("Find samples on a related thread that overlap (wall-clock) a sample on another thread. Investigate cross-thread dependencies — e.g. what was render thread doing while main was inside a sample?")]
        public static object RelatedSamplesOnThread(
            [McpDescription("0-based frame index")] int frameIndex,
            [McpDescription("Thread of original sample")] string threadName,
            [McpDescription("Sample id from prior profiler_top_samples on same thread+frame")] int sampleId,
            [McpDescription("Thread to look for overlap, e.g. 'Render Thread'")] string relatedThreadName)
        {
            var rangeErr = CheckFrameInRange(frameIndex);
            if (rangeErr != null) return rangeErr;

            int srcIdx = FindThreadIndex(frameIndex, threadName);
            if (srcIdx < 0)
                return ToolError.NotFound("thread", threadName, suggestion: ToolName.Of(typeof(ProfilerTools), nameof(ProfilerTools.Threads)));
            int dstIdx = FindThreadIndex(frameIndex, relatedThreadName);
            if (dstIdx < 0)
                return ToolError.NotFound("related thread", relatedThreadName, suggestion: ToolName.Of(typeof(ProfilerTools), nameof(ProfilerTools.Threads)));

            using var src = ProfilerDriver.GetHierarchyFrameDataView(frameIndex, srcIdx,
                HierarchyFrameDataView.ViewModes.Default,
                HierarchyFrameDataView.columnTotalTime, false);
            if (!src.valid) return ToolError.NotFound("frame", frameIndex.ToString());

            string srcName = src.GetItemName(sampleId);
            if (string.IsNullOrEmpty(srcName))
                return ToolError.NotFound("sample", sampleId.ToString(),
                    hint: "sample ids are only valid within the same frame+thread they came from");

            double srcStart = src.GetItemColumnDataAsDouble(sampleId, HierarchyFrameDataView.columnStartTime);
            double srcTotal = src.GetItemColumnDataAsDouble(sampleId, HierarchyFrameDataView.columnTotalTime);

            using var dst = ProfilerDriver.GetHierarchyFrameDataView(frameIndex, dstIdx,
                HierarchyFrameDataView.ViewModes.Default,
                HierarchyFrameDataView.columnTotalTime, false);
            if (!dst.valid) return ToolError.NotFound("related frame", frameIndex.ToString());

            int dstRoot = dst.GetRootItemID();
            var overlapping = new List<object>();
            var queue = new Queue<int>();
            queue.Enqueue(dstRoot);
            using var _ = ListPool<int>.Get(out var children);
            while (queue.Count > 0 && overlapping.Count < 20)
            {
                int id = queue.Dequeue();
                if (id != dstRoot)
                {
                    double dStart = dst.GetItemColumnDataAsDouble(id, HierarchyFrameDataView.columnStartTime);
                    double dTotal = dst.GetItemColumnDataAsDouble(id, HierarchyFrameDataView.columnTotalTime);
                    if (srcStart < dStart + dTotal && dStart < srcStart + srcTotal)
                    {
                        overlapping.Add(new
                        {
                            sampleId = id,
                            name = dst.GetItemName(id),
                            startTimeMs = dStart,
                            totalTimeMs = (float)dTotal,
                        });
                    }
                }
                children.Clear();
                dst.GetItemChildren(id, children);
                foreach (var c in children) queue.Enqueue(c);
            }

            return new
            {
                frameIndex,
                sourceThread = threadName,
                sourceSampleId = sampleId,
                sourceSampleName = srcName,
                sourceStartMs = srcStart,
                sourceTotalMs = srcTotal,
                relatedThread = relatedThreadName,
                overlappingSamples = overlapping,
            };
        }

        // Helpers for capture analysis

        const int ThreadIndexMain = 0;
        const int ThreadIndexRender = 1;
        const int ThreadEnumerationCap = 256;

        static object CheckFrameInRange(int frameIndex)
        {
            int first = ProfilerDriver.firstFrameIndex;
            int last = ProfilerDriver.lastFrameIndex;
            if (last < first) return NoCaptureLoaded();
            if (frameIndex < first || frameIndex > last)
                return ToolError.InvalidArgument(
                    $"frame {frameIndex} out of range [{first}..{last}]",
                    hint: "use profiler_capture_info to see the valid range");
            return null;
        }

        static McpToolResult NoCaptureLoaded() =>
            ToolError.WrongMode("loaded capture", "no capture",
                hint: "call profiler_load_capture first, or open a .raw in the Profiler window");

        static int FindThreadIndex(int frameIndex, string threadName)
        {
            for (int i = 0; i < ThreadEnumerationCap; i++)
            {
                using var v = ProfilerDriver.GetRawFrameDataView(frameIndex, i);
                if (!v.valid) return -1;
                if (v.threadName == threadName) return i;
            }
            return -1;
        }

        static List<object> TopChildrenOfRoot(HierarchyFrameDataView view, int topN)
        {
            using var _ = ListPool<int>.Get(out var children);
            view.GetItemChildren(view.GetRootItemID(), children);
            int count = Math.Min(topN, children.Count);
            var result = new List<object>(count);
            for (int i = 0; i < count; i++)
            {
                int id = children[i];
                result.Add(new
                {
                    sampleId = id,
                    name = view.GetItemName(id),
                    totalTimeMs = view.GetItemColumnDataAsFloat(id, HierarchyFrameDataView.columnTotalTime),
                    selfTimeMs = view.GetItemColumnDataAsFloat(id, HierarchyFrameDataView.columnSelfTime),
                    callCount = (int)view.GetItemColumnDataAsFloat(id, HierarchyFrameDataView.columnCalls),
                    gcAllocBytes = (long)view.GetItemColumnDataAsFloat(id, HierarchyFrameDataView.columnGcMemory),
                });
            }
            return result;
        }

        static int SortColumn(SamplesSortBy sortBy) => sortBy switch
        {
            SamplesSortBy.TotalTime => HierarchyFrameDataView.columnTotalTime,
            SamplesSortBy.SelfTime => HierarchyFrameDataView.columnSelfTime,
            SamplesSortBy.Calls => HierarchyFrameDataView.columnCalls,
            SamplesSortBy.GcMemory => HierarchyFrameDataView.columnGcMemory,
            _ => HierarchyFrameDataView.columnTotalTime,
        };

        static long? GetCounter(FrameDataView view, string markerName)
        {
            var id = view.GetMarkerId(markerName);
            if (id == FrameDataView.invalidMarkerId) return null;
            var v = view.GetCounterValueAsLong(id);
            // Negative means the counter is unavailable this frame, so report null, not zero.
            return v < 0 ? (long?)null : v;
        }

        static float? NsToMs(long? ns) => ns.HasValue ? ns.Value / 1_000_000f : (float?)null;

        // UnityStats helpers

        /// <summary>Read a static int counter from UnityStats.</summary>
        /// <remarks>A failed read stays null, never 0, because a fake zero reads as a real measurement. unread names each failed counter.</remarks>
        static int? GetStaticInt(Type type, string name, List<string> unread)
        {
            try
            {
                var p = type.GetProperty(name, BindingFlags.Public | BindingFlags.Static);
                if (p != null) return Convert.ToInt32(p.GetValue(null) ?? 0);
                var f = type.GetField(name, BindingFlags.Public | BindingFlags.Static);
                if (f != null) return Convert.ToInt32(f.GetValue(null) ?? 0);
            }
            catch { /* fall through to "unread", so a failure never reads as a measurement */ }
            unread?.Add(name);
            return null;
        }

        /// <summary>Read a static long counter from UnityStats, as GetStaticInt does for an int.</summary>
        static long? GetStaticLong(Type type, string name, List<string> unread)
        {
            try
            {
                var p = type.GetProperty(name, BindingFlags.Public | BindingFlags.Static);
                if (p != null) return Convert.ToInt64(p.GetValue(null) ?? 0);
                var f = type.GetField(name, BindingFlags.Public | BindingFlags.Static);
                if (f != null) return Convert.ToInt64(f.GetValue(null) ?? 0);
            }
            catch { /* fall through to "unread" */ }
            unread?.Add(name);
            return null;
        }
    }
}
