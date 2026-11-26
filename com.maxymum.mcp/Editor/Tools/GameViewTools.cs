// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using Maxymum.Mcp;
using UnityEditor;

namespace Maxymum.Mcp.Tools
{
    /// <summary>
    /// Set the Game view rendering resolution through PlayModeWindow.
    /// The size list is read through Unity's internal GameViewSizes, which has no public API, so an existing entry of that size is selected and not added again.
    /// </summary>
    [McpToolGroup("GameView")]
    internal static class GameViewTools
    {
        [McpTool("Set the Game view rendering resolution. Use before screenshot_game_view to verify UI layouts at specific device resolutions. Selects an entry of that size already in the Game view's size list (built in, or made by the user under any name); only when there is none is one added, named 'MCP WxH'. The result names the entry and whether it was created.",
            RequiresApproval = true, Requires = McpToolRequirements.GraphicsDevice)]
        public static object SetResolution(
            [McpDescription("Width in pixels")] [McpRange(64, 8192)] int width,
            [McpDescription("Height in pixels")] [McpRange(64, 8192)] int height)
        {
            // Unity resizes the first entry whose name starts with the given one and adds one only
            // when none does, so "MCP 100x100" would resize "MCP 100x1000".
            string entry = null;
            bool? created = null;
            var entries = ReadSizeList();
            if (entries != null)
            {
                int index = PickSizeEntry(entries, width, height);
                created = index < 0;
                entry = index >= 0 ? entries[index].Text : NewSizeLabel(entries, width, height);
            }
            PlayModeWindow.SetCustomRenderingResolution((uint)width, (uint)height, entry ?? $"MCP {width}x{height}");

            // Read back the resolution that took effect.
            PlayModeWindow.GetRenderingResolution(out var actualWidth, out var actualHeight);
            return new { width = (int)actualWidth, height = (int)actualHeight, entry, created };
        }

        [McpTool("Current Game view rendering resolution.")]
        public static object GetResolution()
        {
            PlayModeWindow.GetRenderingResolution(out var width, out var height);
            return new { width = (int)width, height = (int)height };
        }

        internal readonly struct SizeEntry
        {
            public readonly string Text;
            public readonly bool IsFixedResolution;
            public readonly int Width;
            public readonly int Height;

            public SizeEntry(string text, bool isFixedResolution, int width, int height)
            {
                Text = text;
                IsFixedResolution = isFixedResolution;
                Width = width;
                Height = height;
            }
        }

        /// <summary>Find the first fixed resolution entry of this size that its own name reaches. An entry is unreachable when an earlier entry's name starts with its name.</summary>
        internal static int PickSizeEntry(IReadOnlyList<SizeEntry> entries, int width, int height)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (e.IsFixedResolution && e.Width == width && e.Height == height
                    && !string.IsNullOrEmpty(e.Text) && FirstStartingWith(entries, e.Text) == i)
                    return i;
            }
            return -1;
        }

        /// <summary>Name a new entry so no existing entry's name starts with it.</summary>
        internal static string NewSizeLabel(IReadOnlyList<SizeEntry> entries, int width, int height)
        {
            var label = $"MCP {width}x{height}";
            for (int n = 2; FirstStartingWith(entries, label) >= 0; n++) label = $"MCP {width}x{height} ({n})";
            return label;
        }

        // Use Unity's own culture sensitive StartsWith, so the match is the one Unity makes.
        static int FirstStartingWith(IReadOnlyList<SizeEntry> entries, string name)
        {
            for (int i = 0; i < entries.Count; i++)
                if (entries[i].Text != null && entries[i].Text.StartsWith(name)) return i;
            return -1;
        }

        /// <summary>Read the current size group's entries in menu order. Without the internal members the tool works by name alone.</summary>
        internal static List<SizeEntry> ReadSizeList()
        {
            try
            {
                var sizesType = typeof(PlayModeWindow).Assembly.GetType("UnityEditor.GameViewSizes");
                if (sizesType == null) return null;
                var sizes = typeof(ScriptableSingleton<>).MakeGenericType(sizesType).GetProperty("instance")?.GetValue(null);
                var group = sizes == null ? null : sizesType.GetProperty("currentGroup")?.GetValue(sizes);
                var count = group?.GetType().GetMethod("GetTotalCount", Type.EmptyTypes);
                var get = group?.GetType().GetMethod("GetGameViewSize", new[] { typeof(int) });
                if (count == null || get == null) return null;

                var entries = new List<SizeEntry>();
                for (int i = 0, n = (int)count.Invoke(group, null); i < n; i++)
                {
                    var size = get.Invoke(group, new object[] { i });
                    var t = size.GetType();
                    entries.Add(new SizeEntry(
                        (string)t.GetProperty("displayText").GetValue(size),
                        t.GetProperty("sizeType").GetValue(size).ToString() == "FixedResolution",
                        (int)t.GetProperty("width").GetValue(size),
                        (int)t.GetProperty("height").GetValue(size)));
                }
                return entries;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
