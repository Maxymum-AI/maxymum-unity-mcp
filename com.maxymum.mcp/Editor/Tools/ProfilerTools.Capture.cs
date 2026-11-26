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
    internal static partial class ProfilerTools
    {
        // Capture analysis
        // Frame indices start at 0, while the Profiler window shows them from 1.

        public enum SamplesSortBy { TotalTime, SelfTime, Calls, GcMemory }

        [McpTool("Load .raw profiler capture into Profiler window so analysis tools can read it. Replaces current unless keepExisting=true. Returns frame index range.")]
        public static object LoadCapture(
            [McpDescription("Path to .raw. Relative resolves from project root.")] string path,
            [McpDescription("Append to current capture instead of replacing")] bool keepExisting = false)
        {
            if (string.IsNullOrEmpty(path))
                return ToolError.InvalidArgument("path", path, hint: "provide a path to a .raw file");

            var projectRoot = System.IO.Path.GetDirectoryName(Application.dataPath);
            var resolved = System.IO.Path.IsPathRooted(path) ? path
                : System.IO.Path.GetFullPath(System.IO.Path.Combine(projectRoot, path));

            if (!System.IO.File.Exists(resolved))
                return ToolError.FileNotFound(resolved);

            if (!ProfilerDriver.LoadProfile(resolved, keepExisting))
                return McpToolResult.Error($"Failed to load profile from '{resolved}'", kind: "LoadFailed");

            int first = ProfilerDriver.firstFrameIndex;
            int last = ProfilerDriver.lastFrameIndex;
            int frameCount = last >= first ? last - first + 1 : 0;

            return new
            {
                path = resolved,
                firstFrameIndex = first,
                lastFrameIndex = last,
                frameCount,
            };
        }

        [McpTool("Return info about currently-loaded profiler capture: frame index range + total. Indices are 0-based; Profiler window shows 1-based (display = index + 1).")]
        public static object CaptureInfo()
        {
            int first = ProfilerDriver.firstFrameIndex;
            int last = ProfilerDriver.lastFrameIndex;
            int frameCount = last >= first ? last - first + 1 : 0;
            return new
            {
                firstFrameIndex = first,
                lastFrameIndex = last,
                frameCount,
                hasCapture = frameCount > 0,
            };
        }

        [McpTool("One-frame summary: frame time, CPU main/render active time, GPU time, GC bytes, top 3 main-thread samples by total time. Pass targetFrameTimeMs (e.g. 16.67 for 60 FPS) for budget delta.")]
        public static object FrameSummary(
            [McpDescription("0-based frame index. See profiler_capture_info for range.")] int frameIndex,
            [McpDescription("Frame budget in ms, e.g. 16.67 (60 FPS), 33.33 (30 FPS)")] float? targetFrameTimeMs = null)
        {
            var rangeErr = CheckFrameInRange(frameIndex);
            if (rangeErr != null) return rangeErr;

            using var main = ProfilerDriver.GetHierarchyFrameDataView(frameIndex, ThreadIndexMain,
                HierarchyFrameDataView.ViewModes.Default,
                HierarchyFrameDataView.columnTotalTime, false);
            if (!main.valid)
                return ToolError.NotFound("frame", frameIndex.ToString(),
                    hint: "no main-thread data for this frame");

            var topSamples = TopChildrenOfRoot(main, 3);
            long? gcAllocBytes = GetCounter(main, "GC Allocated In Frame");
            long? gpuTimeNs = GetCounter(main, "GPU Frame Time");
            long? mainActiveNs = GetCounter(main, "CPU Main Thread Active Time");

            long? renderActiveNs = null;
            using (var renderView = ProfilerDriver.GetHierarchyFrameDataView(frameIndex, ThreadIndexRender,
                HierarchyFrameDataView.ViewModes.Default,
                HierarchyFrameDataView.columnTotalTime, false))
            {
                if (renderView.valid)
                    renderActiveNs = GetCounter(renderView, "CPU Render Thread Active Time");
            }

            float? overBudgetMs = targetFrameTimeMs.HasValue
                ? main.frameTimeMs - targetFrameTimeMs.Value
                : (float?)null;

            return new
            {
                frameIndex,
                displayFrameNumber = frameIndex + 1,
                frameTimeMs = main.frameTimeMs,
                fps = main.frameTimeMs > 0 ? 1000f / main.frameTimeMs : 0f,
                cpuMainActiveMs = NsToMs(mainActiveNs),
                cpuRenderActiveMs = NsToMs(renderActiveNs),
                gpuTimeMs = NsToMs(gpuTimeNs),
                gcAllocBytes,
                targetFrameTimeMs,
                overBudgetMs,
                topMainThreadSamples = topSamples,
            };
        }

        [McpTool("List all threads in a frame with indices + group names. Use threadName as input to profiler_top_samples / profiler_sample_details.")]
        public static object Threads(
            [McpDescription("0-based frame index")] int frameIndex)
        {
            var rangeErr = CheckFrameInRange(frameIndex);
            if (rangeErr != null) return rangeErr;

            var list = new List<object>();
            for (int i = 0; i < ThreadEnumerationCap; i++)
            {
                using var v = ProfilerDriver.GetRawFrameDataView(frameIndex, i);
                if (!v.valid) break;
                list.Add(new
                {
                    threadIndex = i,
                    threadName = v.threadName,
                    threadGroupName = v.threadGroupName,
                });
            }
            return new { frameIndex, threads = list };
        }
    }
}
