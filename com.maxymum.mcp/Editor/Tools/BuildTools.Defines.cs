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
    /// <summary>Scripting defines, platform switching and player builds.</summary>
    internal static partial class BuildTools
    {
        // Scripting define symbols

        private static UnityEditor.Build.NamedBuildTarget CurrentNamedTarget()
            => UnityEditor.Build.NamedBuildTarget.FromBuildTargetGroup(EditorUserBuildSettings.selectedBuildTargetGroup);

        private static string[] CurrentDefines(UnityEditor.Build.NamedBuildTarget target)
        {
            var raw = PlayerSettings.GetScriptingDefineSymbols(target);
            return string.IsNullOrEmpty(raw) ? new string[0] : raw.Split(';');
        }

        /// <summary>Merge added and removed defines into the existing set, apart from PlayerSettings so tests avoid a recompile.</summary>
        internal static string[] ComputeDefines(string[] existing, string[] add, string[] remove)
        {
            var set = new List<string>();
            void AddAll(string[] src)
            {
                if (src == null) return;
                foreach (var d in src)
                {
                    if (string.IsNullOrWhiteSpace(d)) continue;
                    var t = d.Trim();
                    if (!set.Contains(t)) set.Add(t);
                }
            }
            AddAll(existing);
            AddAll(add);
            if (remove != null)
                foreach (var d in remove)
                    if (!string.IsNullOrWhiteSpace(d)) set.Remove(d.Trim());
            return set.ToArray();
        }

        [McpTool("playersettings_get_scripting_defines", "Get scripting define symbols for the platform selected in the Build window (EditorUserBuildSettings.selectedBuildTargetGroup).")]
        public static object GetScriptingDefines()
        {
            return new
            {
                buildTargetGroup = EditorUserBuildSettings.selectedBuildTargetGroup.ToString(),
                defines = CurrentDefines(CurrentNamedTarget())
            };
        }

        [McpTool("playersettings_add_scripting_define", "Add a scripting define symbol (the platform selected in the Build window, EditorUserBuildSettings.selectedBuildTargetGroup). Triggers a recompile.",
            RequiresApproval = true)]
        public static object AddScriptingDefine(
            [McpDescription("Define symbol, e.g. 'MY_FEATURE'")] string define)
        {
            if (string.IsNullOrWhiteSpace(define)) return ToolError.InvalidArgument("define is empty");
            var target = CurrentNamedTarget();
            var updated = ComputeDefines(CurrentDefines(target), new[] { define }, null);
            PlayerSettings.SetScriptingDefineSymbols(target, updated);
            return new { added = define.Trim(), defines = updated };
        }

        [McpTool("playersettings_remove_scripting_define", "Remove a scripting define symbol (the platform selected in the Build window, EditorUserBuildSettings.selectedBuildTargetGroup). Triggers a recompile.",
            RequiresApproval = true)]
        public static object RemoveScriptingDefine(
            [McpDescription("Define symbol to remove")] string define)
        {
            var target = CurrentNamedTarget();
            var existing = CurrentDefines(target);
            if (!existing.Contains(define?.Trim()))
                return ToolError.NotFound("Scripting define", define, suggestion: ToolName.Of(typeof(BuildTools), nameof(BuildTools.GetScriptingDefines)));
            var updated = ComputeDefines(existing, null, new[] { define });
            PlayerSettings.SetScriptingDefineSymbols(target, updated);
            return new { removed = define.Trim(), defines = updated };
        }

        [McpTool("playersettings_set_scripting_defines", "Replace the entire scripting define symbol set (the platform selected in the Build window, EditorUserBuildSettings.selectedBuildTargetGroup). Triggers a recompile.",
            RequiresApproval = true)]
        public static object SetScriptingDefines(
            [McpDescription("Full set of define symbols")] string[] defines)
        {
            var target = CurrentNamedTarget();
            var updated = ComputeDefines(null, defines, null);
            PlayerSettings.SetScriptingDefineSymbols(target, updated);
            return new { defines = updated };
        }

        [McpTool("Switch the active build platform.", RequiresApproval = true)]
        public static object SwitchPlatform(
            [McpDescription("'Standalone', 'iOS', 'Android', 'WebGL', 'StandaloneWindows64', 'StandaloneOSX', 'StandaloneLinux64'")] string platform)
        {
            BuildTarget target;
            BuildTargetGroup group;

            switch (platform.ToLower())
            {
                case "standalone":
                case "standalonewindows64":
                    target = BuildTarget.StandaloneWindows64;
                    group = BuildTargetGroup.Standalone;
                    break;
                case "standaloneosx":
                    target = BuildTarget.StandaloneOSX;
                    group = BuildTargetGroup.Standalone;
                    break;
                case "standalonelinux64":
                    target = BuildTarget.StandaloneLinux64;
                    group = BuildTargetGroup.Standalone;
                    break;
                case "ios":
                    target = BuildTarget.iOS;
                    group = BuildTargetGroup.iOS;
                    break;
                case "android":
                    target = BuildTarget.Android;
                    group = BuildTargetGroup.Android;
                    break;
                case "webgl":
                    target = BuildTarget.WebGL;
                    group = BuildTargetGroup.WebGL;
                    break;
                default:
                    return ToolError.InvalidArgument("platform", platform,
                        allowed: new[] { "Standalone", "StandaloneWindows64", "StandaloneOSX", "StandaloneLinux64", "iOS", "Android", "WebGL" });
            }

            if (EditorUserBuildSettings.activeBuildTarget == target)
                return $"Already on platform: {platform}";

            // Switching to a target without its build support module does nothing.
            if (!BuildPipeline.IsBuildTargetSupported(group, target))
                return ToolError.Conflict($"Build support for {target} is not installed.",
                    hint: $"install the {target} module via Unity Hub (Installs > {Application.unityVersion} > Add Modules).");

            EditorUserBuildSettings.SwitchActiveBuildTarget(group, target);
            return $"Switching to platform: {platform} (this may take a while)";
        }

        [McpTool("Get path to Unity's .sln for standalone compilation with dotnet build or msbuild.")]
        public static object GetSolutionPath()
        {
            var projectRoot = Path.GetDirectoryName(Application.dataPath);
            var productName = PlayerSettings.productName;

            // Unity names the .sln after the project folder or the product.
            var dirName = Path.GetFileName(projectRoot);
            string slnPath = null;

            var candidates = new[]
            {
                Path.Combine(projectRoot, dirName + ".sln"),
                Path.Combine(projectRoot, productName + ".sln")
            };

            foreach (var candidate in candidates)
            {
                if (File.Exists(candidate))
                {
                    slnPath = candidate;
                    break;
                }
            }

            if (slnPath == null)
            {
                var slnFiles = Directory.GetFiles(projectRoot, "*.sln");
                if (slnFiles.Length > 0)
                    slnPath = slnFiles[0];
            }

            return new
            {
                projectRoot,
                solutionPath = slnPath,
                solutionExists = slnPath != null,
                dotnetAvailable = DotnetBuilder.IsAvailable(),
                hint = slnPath == null
                    ? "No .sln found. Open the project in Unity and select Assets > Open C# Project to generate it."
                    : null
            };
        }

        [McpTool("build_player",
            "Invoke BuildPipeline.BuildPlayer to produce a player build. Returns BuildReport summary (result, size, time, error/warning counts, top diagnostics) + largest files. Long-running (minutes); blocks the editor, and reports progress every 15s while it builds to a client that sent _meta.progressToken.",
            RequiresApproval = true)]
        public static async System.Threading.Tasks.Task<object> BuildPlayer(
            [McpDescription("Output path (file for Standalone, folder for iOS/Android/WebGL). Relative resolves from project root.")] string outputPath,
            [McpDescription("Target platform name, e.g. 'StandaloneWindows64', 'Android', 'WebGL'. Defaults to active build target.")] string target = null,
            [McpDescription("Scene asset paths to include. Default: enabled scenes from Build Settings.")] string[] scenes = null,
            [McpDescription("Development build (debug symbols, profiler enabled).")] bool developmentBuild = false,
            [McpDescription("Allow script debugging in development builds.")] bool allowDebugging = false,
            [McpDescription("Auto-run player after build.")] bool autoRunPlayer = false,
            [McpDescription("Clean incremental build cache (full rebuild — slower).")] bool cleanBuildCache = false,
            [McpDescription("Capture a detailed BuildReport (incl. scenesUsingAssets). Slightly slower; re-read later with build_get_report.")] bool detailedReport = false)
        {
            if (string.IsNullOrEmpty(outputPath))
                return ToolError.InvalidArgument("outputPath", "<empty>",
                    hint: "provide a file path (Standalone) or folder path (iOS/Android/WebGL).");

            BuildTarget buildTarget;
            if (string.IsNullOrEmpty(target))
            {
                buildTarget = EditorUserBuildSettings.activeBuildTarget;
            }
            else if (!System.Enum.TryParse(target, ignoreCase: true, result: out buildTarget))
            {
                return ToolError.InvalidArgument("target", target,
                    allowed: System.Enum.GetNames(typeof(BuildTarget)));
            }

            var projectRoot = Path.GetDirectoryName(Application.dataPath);
            var resolvedOutput = Path.IsPathRooted(outputPath)
                ? outputPath
                : Path.GetFullPath(Path.Combine(projectRoot, outputPath));

            string[] sceneList;
            if (scenes != null && scenes.Length > 0)
            {
                sceneList = scenes;
            }
            else
            {
                sceneList = EditorBuildSettings.scenes
                    .Where(s => s.enabled && !string.IsNullOrEmpty(s.path))
                    .Select(s => s.path)
                    .ToArray();
            }

            if (sceneList.Length == 0)
                return ToolError.Conflict("No scenes to build",
                    hint: "add scenes via build_add_scene or pass an explicit 'scenes' array.");

            var parentDir = Path.GetDirectoryName(resolvedOutput);
            if (!string.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir))
                Directory.CreateDirectory(parentDir);

            var options = BuildOptions.None;
            if (developmentBuild) options |= BuildOptions.Development;
            if (allowDebugging) options |= BuildOptions.AllowDebugging;
            if (autoRunPlayer) options |= BuildOptions.AutoRunPlayer;
            if (cleanBuildCache) options |= BuildOptions.CleanBuildCache;
            if (detailedReport) options |= BuildOptions.DetailedBuildReport;

            var buildOptions = new BuildPlayerOptions
            {
                scenes = sceneList,
                locationPathName = resolvedOutput,
                target = buildTarget,
                targetGroup = BuildPipeline.GetBuildTargetGroup(buildTarget),
                options = options
            };

            // BuildPlayer blocks the main thread for minutes. Progress from a pool thread keeps the call alive.
            UnityEditor.Build.Reporting.BuildReport report;
            using (var progress = Maxymum.Mcp.Editor.Unity.BlockingProgress.ForCurrentCall($"Building {buildTarget}"))
            {
                progress.Report($"Build started: {buildTarget}, {sceneList.Length} scene(s). The editor is busy until it is done.");
                report = BuildPipeline.BuildPlayer(buildOptions);
                progress.Finish(report?.summary.result == UnityEditor.Build.Reporting.BuildResult.Succeeded
                    ? "Build succeeded"
                    : "Build finished with errors");
            }
            await System.Threading.Tasks.Task.CompletedTask;   // the tool returns a Task because its callers await it

            return BuildReportToResult(report, resolvedOutput, buildTarget, sceneList.Length);
        }

        private static object BuildReportToResult(
            UnityEditor.Build.Reporting.BuildReport report,
            string outputPath, BuildTarget target, int sceneCount)
        {
            if (report == null)
                return ToolError.Conflict("BuildPipeline.BuildPlayer returned no report",
                    hint: "check the Editor.log for details.");

            var summary = report.summary;
            var success = summary.result == UnityEditor.Build.Reporting.BuildResult.Succeeded;

            // Capped to keep the response small. Editor.log has the full report.
            const int maxDiagnostics = 20;
            var errors = new System.Collections.Generic.List<BuildDiagnostic>();
            var warnings = new System.Collections.Generic.List<BuildDiagnostic>();
            foreach (var step in report.steps)
            {
                foreach (var msg in step.messages)
                {
                    var level = msg.type;
                    if (level == LogType.Error || level == LogType.Exception || level == LogType.Assert)
                    {
                        if (errors.Count < maxDiagnostics)
                            errors.Add(new BuildDiagnostic { step = step.name, message = msg.content });
                    }
                    else if (level == LogType.Warning)
                    {
                        if (warnings.Count < maxDiagnostics)
                            warnings.Add(new BuildDiagnostic { step = step.name, message = msg.content });
                    }
                }
            }

            var topFiles = new System.Collections.Generic.List<object>();
            try
            {
                var files = report.GetFiles();
                if (files != null)
                {
                    foreach (var f in files.OrderByDescending(f => f.size).Take(10))
                    {
                        topFiles.Add(new
                        {
                            path = f.path,
                            role = f.role,
                            sizeBytes = (long)f.size
                        });
                    }
                }
            }
            catch
            {
                // GetFiles throws on some platforms and Unity versions.
            }

            if (!success)
            {
                var listed = string.Join("\n", errors.Select((e, i) => $"{i + 1}. [{e.step}] {e.message}"));
                var more = summary.totalErrors > errors.Count ? $"\n(and {summary.totalErrors - errors.Count} more: see Editor.log)" : "";
                return McpToolResult.Error(
                    $"Build {summary.result}: {summary.totalErrors} error(s), {summary.totalWarnings} warning(s)",
                    hint: errors.Count > 0 ? "Errors:\n" + listed + more : "see Editor.log",
                    kind: "BuildFailed");
            }

            return new
            {
                success,
                result = summary.result.ToString(),
                outputPath,
                target = target.ToString(),
                sceneCount,
                totalSizeBytes = (long)summary.totalSize,
                totalSizeFormatted = FormatBytes((long)summary.totalSize),
                totalTimeSeconds = summary.totalTime.TotalSeconds,
                errorCount = summary.totalErrors,
                warningCount = summary.totalWarnings,
                errors,
                warnings,
                topFiles
            };
        }
    }
}
