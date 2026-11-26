// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

// MCP Notifications Example. Tools send log messages and progress updates to the client while
// they run.
//
// This file sits under Editor because importing a sample copies it into Assets. Outside an
// Editor folder it compiles into Assembly-CSharp, which cannot reference the package's editor
// assemblies. Keep it under Editor, or give it an asmdef limited to the Editor platform.

using System.Threading.Tasks;
using Maxymum.Mcp;

public static class NotificationsExample
{
    // A long running tool that reports progress. McpProgress.TryReportAsync does nothing when the
    // client asked for no progress, so call it every time.
    [McpTool("build_level", "Builds and processes level data")]
    public static async Task<McpToolResult> BuildLevel(
        [McpDescription("Name of the level to build")] string levelName)
    {
        await McpNotify.LogAsync("info", $"Starting build for level: {levelName}");

        await McpProgress.TryReportAsync(0, 100, "Loading assets...");
        await Task.Delay(500); // Simulate work

        await McpProgress.TryReportAsync(25, 100, "Processing geometry...");
        await Task.Delay(500);

        await McpProgress.TryReportAsync(50, 100, "Baking lighting...");
        await McpNotify.LogAsync("debug", "Using lightmap resolution: 40 texels/unit");
        await Task.Delay(500);

        await McpProgress.TryReportAsync(75, 100, "Generating navmesh...");
        await Task.Delay(500);

        await McpProgress.TryReportAsync(100, 100, "Build complete!");
        await McpNotify.LogAsync("info", $"Level '{levelName}' built successfully");

        return McpToolResult.Success($"Level '{levelName}' built successfully in 4 steps.");
    }

    // A tool that sends log notifications at various severity levels.
    [McpTool("analyze_scene", "Analyzes the current scene for issues")]
    public static async Task<McpToolResult> AnalyzeScene()
    {
        await McpNotify.LogAsync("info", "Starting scene analysis...", logger: "SceneAnalyzer");

        await McpNotify.LogAsync("debug", "Checking for missing references...", logger: "SceneAnalyzer");
        await Task.Delay(200);

        await McpNotify.LogAsync("warning", "Found 3 objects with missing material references", logger: "SceneAnalyzer");
        await Task.Delay(200);

        await McpNotify.LogAsync("debug", "Checking for performance issues...", logger: "SceneAnalyzer");
        await Task.Delay(200);

        await McpNotify.LogAsync("error", "Shadow cascade count exceeds recommended maximum (4 > 3)", logger: "SceneAnalyzer");
        await Task.Delay(200);

        await McpNotify.LogAsync("info", "Scene analysis complete", logger: "SceneAnalyzer");

        return McpToolResult.Success(
            "Analysis complete: 1 error, 1 warning found.\n" +
            "- ERROR: Shadow cascade count too high\n" +
            "- WARNING: 3 objects with missing materials");
    }
}
