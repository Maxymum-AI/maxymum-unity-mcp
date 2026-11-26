// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Reads the last build report and runs dotnet build outside Unity.</summary>
    internal static partial class BuildTools
    {
        // Build report analysis

        [McpTool("build_get_report",
            "Re-open the latest BuildReport (BuildReport.GetLatestReport) without rebuilding: summary, largest output files, and a packed-asset breakdown grouped by source folder or asset type. Answers 'why is my build so big?'. The report is the latest Player OR AssetBundle build's (summary.buildType says which), read from Library/LastBuild.buildreport, so it survives an editor restart; Conflict when no build has ever been made (or Library was deleted).")]
        public static object GetBuildReport(
            [McpDescription("Number of largest output files to return.")] [McpRange(1, 200)] int topFiles = 20,
            [McpDescription("Number of top asset groups to return per breakdown.")] [McpRange(1, 200)] int topAssets = 20,
            [McpDescription("How to group the packed-asset breakdown: 'folder' (top-level Assets subfolder) or 'type' (file extension).")] string groupBy = "folder")
        {
            if (groupBy != "folder" && groupBy != "type")
                return ToolError.InvalidArgument("groupBy", groupBy, allowed: new[] { "folder", "type" });

            var report = UnityEditor.Build.Reporting.BuildReport.GetLatestReport();
            if (report == null)
                return ToolError.Conflict("No build report available.",
                    hint: "no build has been made in this project since Library was last deleted (Library/LastBuild.buildreport is missing); run build_player first.");

            var summary = report.summary;

            var files = new List<object>();
            try
            {
                var reportFiles = report.GetFiles();
                if (reportFiles != null)
                {
                    foreach (var f in reportFiles.OrderByDescending(f => f.size).Take(topFiles))
                        files.Add(new { path = f.path, role = f.role, sizeBytes = (long)f.size });
                }
            }
            catch
            {
                // GetFiles throws on some platforms and Unity versions.
            }

            var byAsset = new Dictionary<string, long>();
            long totalPacked = 0;
            try
            {
                foreach (var pak in report.packedAssets)
                {
                    foreach (var info in pak.contents)
                    {
                        var src = string.IsNullOrEmpty(info.sourceAssetPath) ? "<unknown>" : info.sourceAssetPath;
                        var size = (long)info.packedSize;
                        totalPacked += size;
                        byAsset.TryGetValue(src, out var cur);
                        byAsset[src] = cur + size;
                    }
                }
            }
            catch
            {
                // A failed breakdown must not fail the whole report.
            }

            var grouped = new Dictionary<string, long>();
            foreach (var kv in byAsset)
            {
                var key = groupBy == "type" ? ExtensionOf(kv.Key) : TopFolderOf(kv.Key);
                grouped.TryGetValue(key, out var cur);
                grouped[key] = cur + kv.Value;
            }

            var groups = grouped
                .OrderByDescending(kv => kv.Value)
                .Take(topAssets)
                .Select(kv => new { group = kv.Key, sizeBytes = kv.Value, sizeFormatted = FormatBytes(kv.Value) })
                .ToArray();

            var topAssetsList = byAsset
                .OrderByDescending(kv => kv.Value)
                .Take(topAssets)
                .Select(kv => new { sourceAssetPath = kv.Key, sizeBytes = kv.Value, sizeFormatted = FormatBytes(kv.Value) })
                .ToArray();

            // strippingInfo is null on builds without IL2CPP or stripping.
            object stripping;
            if (report.strippingInfo != null)
            {
                var modules = report.strippingInfo.includedModules?.ToArray() ?? new string[0];
                stripping = new { includedModuleCount = modules.Length, includedModules = modules };
            }
            else
            {
                stripping = new { note = "No stripping info — build is not IL2CPP/stripped, or the report did not capture it." };
            }

            return new
            {
                result = summary.result.ToString(),
                // An AssetBundle build replaces the report a player build left.
                buildType = summary.buildType.ToString(),
                buildEndedAtUtc = summary.buildEndedAt.ToUniversalTime().ToString("o"),
                platform = summary.platform.ToString(),
                outputPath = summary.outputPath,
                totalSizeBytes = (long)summary.totalSize,
                totalSizeFormatted = FormatBytes((long)summary.totalSize),
                totalTimeSeconds = summary.totalTime.TotalSeconds,
                errorCount = summary.totalErrors,
                warningCount = summary.totalWarnings,
                topFiles = files,
                packedAssets = new
                {
                    groupBy,
                    totalPackedBytes = totalPacked,
                    totalPackedFormatted = FormatBytes(totalPacked),
                    groups,
                    topAssets = topAssetsList
                },
                stripping
            };
        }

        // Keep the first two path segments, so "Assets/Art/Foo/bar.png" groups under "Assets/Art".
        private static string TopFolderOf(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return "<unknown>";
            var parts = assetPath.Replace('\\', '/').Split('/');
            if (parts.Length <= 1) return parts[0];
            return parts[0] + "/" + parts[1];
        }

        private static string ExtensionOf(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return "<unknown>";
            var ext = Path.GetExtension(assetPath);
            return string.IsNullOrEmpty(ext) ? "<none>" : ext.ToLowerInvariant();
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024L * 1024) return $"{bytes / 1024.0:F1} KB";
            if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
            return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
        }

        // No approval, because dotnet build changes nothing in the Unity project and never reloads the domain.
        [McpTool("Run dotnet build on Unity's .sln. Returns structured compiler output. Faster than Unity domain reload.")]
        public static async Task<object> Dotnet(
            [McpDescription("'Debug' or 'Release'")] string configuration = "Debug",
            [McpDescription("Specific .csproj. Omit to build whole .sln.")] string project = null,
            [McpDescription("Timeout (seconds)")] [McpRange(10, 1800)] int timeoutSeconds = 120,
            [McpDescription("Most errors, and most warnings, to list; errorCount and warningCount are always the totals")] [McpRange(1, 1000)] int maxDiagnostics = 50)
        {
            if (!DotnetBuilder.IsAvailable())
                return ToolError.MissingPackage(".NET SDK",
                    hint: "Install .NET SDK from https://dotnet.microsoft.com/download so `dotnet build` is available on PATH.");

            var projectRoot = Path.GetDirectoryName(Application.dataPath);
            var targetPath = project;

            if (string.IsNullOrEmpty(targetPath))
            {
                // Unity's csprojs list scripts and refresh only on import. A copy that globs them sees a new script.
                targetPath = DotnetBuilder.ResolveGlobSolution(projectRoot);
                if (targetPath == null)
                    return ToolError.NotFound(".sln file", projectRoot,
                        hint: "Unity writes it on Assets > Open C# Project; ask the user to do that once, then call this again.");
            }

            // The build stays incremental. ResolveGlobSolution rewrites the glob csproj on each call,
            // so the game scripts always recompile and their warnings show again.
            var build = await DotnetBuilder.RunBuildAsync(targetPath, configuration, timeoutSeconds);
            if (build.TimedOut)
                return ToolError.Conflict($"Build timed out after {timeoutSeconds}s",
                    hint: "raise timeoutSeconds or check for a stuck dotnet process.");

            var fullOutput = build.Output ?? "";
            return new
            {
                success = build.Success,
                exitCode = build.ExitCode,
                errorCount = build.Errors.Count,
                warningCount = build.Warnings.Count,
                // A broken project can return thousands of identical errors.
                errors = Capped(build.Errors, maxDiagnostics, out var errorsTruncated).Select(d => new { file = d.File, line = d.Line, column = d.Column, code = d.Code, message = d.Message }).ToArray(),
                warnings = Capped(build.Warnings, maxDiagnostics, out var warningsTruncated).Select(d => new { file = d.File, line = d.Line, column = d.Column, code = d.Code, message = d.Message }).ToArray(),
                truncated = errorsTruncated || warningsTruncated,
                // An output file lock happens only after the source compiled, so it is not a compile error.
                outputFileLocks = build.OutputFileLocks.Select(d => new { code = d.Code, message = d.Message }).ToArray(),
                note = build.OutputFileLocks.Count > 0 && build.Errors.Count == 0
                    ? "The source compiled; the build could not write its output because another process holds "
                      + "the file (an IDE build, antivirus, a second build). Transient — retry."
                    : null,
                output = fullOutput.Length > 5000 ? fullOutput.Substring(0, 5000) + "\n... (truncated)" : fullOutput
            };
        }

        /// <summary>Take the first <paramref name="max"/> items and report whether any were left out.</summary>
        internal static List<T> Capped<T>(IReadOnlyList<T> items, int max, out bool truncated)
        {
            truncated = items.Count > max;
            return truncated ? items.Take(max).ToList() : items.ToList();
        }
    }
}
