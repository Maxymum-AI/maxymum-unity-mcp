// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

// MCP Annotations Example
// Annotations let you control who sees each piece of content in a tool response.
// "user" = shown to the human, "assistant" = sent to the AI model.
// This is useful when you want to show a friendly message to the user
// while giving structured data to the AI for further processing.
//
// This file sits under Editor because importing a sample copies it into Assets. Outside an
// Editor folder it compiles into Assembly-CSharp, which cannot reference the package's editor
// assemblies. Keep it under Editor, or give it an asmdef limited to the Editor platform.

using Maxymum.Mcp;

public static class AnnotationsExample
{
    // Returns two content items: a human-readable summary for the user,
    // and structured JSON for the AI assistant.
    [McpTool("get_scene_summary", "Gets a summary of the current scene")]
    public static McpToolResult GetSceneSummary()
    {
        var userContent = McpContent.TextContent(
            "The scene has 42 GameObjects, 12 lights, and 3 cameras.");
        userContent.Annotations = new McpAnnotations
        {
            Audience = new[] { "user" },
            Priority = 1.0f
        };

        var assistantContent = McpContent.TextContent(
            "{\"gameObjects\": 42, \"lights\": 12, \"cameras\": 3, \"activeScene\": \"MainLevel\"}");
        assistantContent.Annotations = new McpAnnotations
        {
            Audience = new[] { "assistant" },
            Priority = 0.5f
        };

        var result = new McpToolResult();
        result.Content.Add(userContent);
        result.Content.Add(assistantContent);
        return result;
    }

    // Content can target both audiences when useful for everyone.
    [McpTool("get_build_info", "Returns build information")]
    public static McpToolResult GetBuildInfo()
    {
        var content = McpContent.TextContent(
            "Build: v1.2.3 | Platform: Windows | Debug mode: ON");
        content.Annotations = new McpAnnotations
        {
            Audience = new[] { "user", "assistant" }
        };

        var result = new McpToolResult();
        result.Content.Add(content);
        return result;
    }

    // Low-priority background info that the AI can use but isn't urgent.
    [McpTool("get_performance_metrics", "Returns current performance metrics")]
    public static McpToolResult GetPerformanceMetrics()
    {
        var content = McpContent.TextContent(
            "{\"fps\": 60, \"drawCalls\": 150, \"triangles\": 25000, \"memoryMB\": 512}");
        content.Annotations = new McpAnnotations
        {
            Audience = new[] { "assistant" },
            Priority = 0.2f  // Low priority background context.
        };

        var result = new McpToolResult();
        result.Content.Add(content);
        return result;
    }
}
