// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

// MCP Elicitation Example
// Elicitation lets a tool pause execution to ask the user a question.
// The server sends a structured form to the client, the user fills it in,
// and the tool resumes with the user's answer.
//
// The client must support elicitation, or the request times out.
//
// This file sits under Editor because importing a sample copies it into Assets. Outside an
// Editor folder it compiles into Assembly-CSharp, which cannot reference the package's editor
// assemblies. Keep it under Editor, or give it an asmdef limited to the Editor platform.

using System.Threading.Tasks;
using Maxymum.Mcp;
using Newtonsoft.Json.Linq;
using UnityEngine;

public static class ElicitationExample
{
    // Asks the user which build configuration to use before deploying.
    // The client renders a form with the schema you provide.
    [McpTool("deploy_build", "Deploys the current build to a target environment")]
    public static async Task<McpToolResult> DeployBuild()
    {
        // The schema tells the client which form fields to render.
        var schema = new JObject
        {
            ["type"] = "object",
            ["properties"] = new JObject
            {
                ["environment"] = new JObject
                {
                    ["type"] = "string",
                    ["enum"] = new JArray("development", "staging", "production"),
                    ["description"] = "Target deployment environment"
                },
                ["includeDebugSymbols"] = new JObject
                {
                    ["type"] = "boolean",
                    ["description"] = "Include debug symbols in the build"
                }
            },
            ["required"] = new JArray("environment")
        };

        // Pauses the tool until the user answers.
        var result = await McpElicitation.RequestAsync(
            "Which environment should we deploy to?",
            schema);

        if (result.IsDeclined || result.IsCancelled)
        {
            return McpToolResult.Success("Deployment cancelled by user.");
        }

        if (!result.IsAccepted)
        {
            return McpToolResult.Error("Unexpected elicitation response.");
        }

        var environment = result.Content["environment"].Value<string>();
        var includeDebug = result.Content["includeDebugSymbols"]?.Value<bool>() ?? false;

        Debug.Log($"Deploying to {environment} (debug symbols: {includeDebug})");

        await McpNotify.LogAsync("info", $"Deploying to {environment}...");

        return McpToolResult.Success(
            $"Deployed successfully to {environment}" +
            (includeDebug ? " with debug symbols" : "") + ".");
    }

    // A confirmation dialog — uses a simple boolean schema.
    [McpTool("clear_scene", "Removes all objects from the current scene")]
    public static async Task<McpToolResult> ClearScene()
    {
        var schema = new JObject
        {
            ["type"] = "object",
            ["properties"] = new JObject
            {
                ["confirm"] = new JObject
                {
                    ["type"] = "boolean",
                    ["description"] = "Are you sure you want to delete all objects?"
                }
            },
            ["required"] = new JArray("confirm")
        };

        var result = await McpElicitation.RequestAsync(
            "This will remove ALL objects from the scene. This cannot be undone.",
            schema);

        if (!result.IsAccepted)
        {
            return McpToolResult.Success("Operation cancelled.");
        }

        var confirmed = result.Content["confirm"]?.Value<bool>() ?? false;
        if (!confirmed)
        {
            return McpToolResult.Success("User chose not to proceed.");
        }

        Debug.Log("Clearing all scene objects");

        return McpToolResult.Success("Scene cleared. All objects have been removed.");
    }
}
