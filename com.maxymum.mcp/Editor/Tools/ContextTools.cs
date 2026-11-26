// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;

namespace Maxymum.Mcp.Tools
{
    [McpToolGroup("Mcp")]
    internal static class ContextTools
    {
        [McpTool("mcp_list_contexts",
            "List registered editor-context providers (id, displayName, description, defaultEnabled). Discover what's available before mcp_get_context. Built-ins: selection, active scene, play mode, hierarchy roots, console errors, inspector, current prefab, game/scene view screenshots.")]
        public static object ListContexts()
        {
            var providers = ContextRegistry.Listed.Select(p => new
            {
                id = p.Id,
                displayName = p.DisplayName,
                description = p.Description,
                defaultEnabled = p.DefaultEnabled
            }).ToArray();

            return new
            {
                count = providers.Length,
                providers
            };
        }

        [McpTool("mcp_get_context",
            "Fetch one or more registered editor-context blocks. Pass an array of provider ids (see mcp_list_contexts); returns each provider's text in a map keyed by id. Image providers like 'screenshot_game_view' return inline image content blocks instead of text.")]
        public static object GetContext(
            [McpDescription("Provider ids, e.g. ['selection', 'active_scene']. See mcp_list_contexts.")] string[] ids)
        {
            if (ids == null || ids.Length == 0)
            {
                var available = string.Join(", ", ContextRegistry.Listed.Select(p => p.Id));
                return ToolError.InvalidArgument("ids", "<empty>",
                    hint: $"pass at least one provider id. Available: {available}");
            }

            var unknown = new List<string>();
            var providers = new List<ContextProvider>();
            foreach (var id in ids)
            {
                if (string.IsNullOrEmpty(id)) continue;
                var p = ContextRegistry.FindListed(id);
                if (p == null) unknown.Add(id);
                else providers.Add(p);
            }

            if (unknown.Count > 0)
            {
                var available = string.Join(", ", ContextRegistry.Listed.Select(p => p.Id));
                return ToolError.NotFound("Context provider", string.Join(", ", unknown),
                    hint: $"Available: {available}. Call {ToolName.Of(typeof(ContextTools), nameof(ContextTools.ListContexts))} for what each one provides.");
            }

            // Provider ids are dynamic keys, so contexts is a JObject.
            var contents = new JObject();
            var imageBlocks = new List<McpContent>();

            foreach (var p in providers)
            {
                var result = p.Invoke();
                contents[p.Id] = result?.Text ?? "";
                if (result?.Images != null)
                {
                    foreach (var img in result.Images)
                    {
                        if (img.Bytes == null || img.Bytes.Length == 0) continue;
                        imageBlocks.Add(McpContent.ImageContent(img.Bytes, img.MimeType));
                    }
                }
            }

            if (imageBlocks.Count == 0)
                return new { contexts = contents };

            var compound = new McpToolResult { IsError = false };
            compound.Content.Add(McpContent.TextContent(ToolHelpers.ToJson(new JObject { ["contexts"] = contents })));
            foreach (var img in imageBlocks)
                compound.Content.Add(img);
            return compound;
        }
    }
}
