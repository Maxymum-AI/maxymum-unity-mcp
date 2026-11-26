// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

// Basic MCP Tool Examples
// Shows how to expose simple methods to an MCP client via [McpTool] attributes.
// The MCP server discovers it automatically once it compiles.
//
// This file sits under Editor because importing a sample copies it into Assets. Outside an
// Editor folder it compiles into Assembly-CSharp, which cannot reference the package's editor
// assemblies. Keep it under Editor, or give it an asmdef limited to the Editor platform.

using Maxymum.Mcp;
using UnityEngine;

public static class BasicToolsExample
{
    // A simple tool that returns a string.
    // The agent sees this as a callable tool with no parameters.
    [McpTool("get_player_health", "Returns the player's current health")]
    public static string GetPlayerHealth()
    {
        // Replace with your actual game logic
        return "Player health: 100/100";
    }

    // A tool with typed parameters. The MCP server generates JSON Schema
    // automatically from the method signature, so the agent knows what to send.
    [McpTool("teleport_player", "Teleports the player to world coordinates")]
    public static string TeleportPlayer(
        [McpDescription("X coordinate")] float x,
        [McpDescription("Y coordinate")] float y,
        [McpDescription("Z coordinate")] float z)
    {
        var pos = new Vector3(x, y, z);

        // Replace with your teleport logic, such as Player.Instance.transform.position = pos.

        return $"Teleported player to {pos}";
    }

    // Returning McpToolResult gives you more control over the response.
    [McpTool("spawn_enemy", "Spawns an enemy at the given position")]
    public static McpToolResult SpawnEnemy(
        [McpDescription("Enemy type: goblin, skeleton, or dragon")] string type,
        [McpDescription("X coordinate")] float x,
        [McpDescription("Y coordinate")] float y,
        [McpDescription("Z coordinate")] float z)
    {
        if (type != "goblin" && type != "skeleton" && type != "dragon")
        {
            return McpToolResult.Error($"Unknown enemy type: {type}. Use goblin, skeleton, or dragon.");
        }

        var pos = new Vector3(x, y, z);

        // Replace with your actual spawn logic
        Debug.Log($"Spawning {type} at {pos}");

        return McpToolResult.Success($"Spawned {type} at {pos}");
    }
}
