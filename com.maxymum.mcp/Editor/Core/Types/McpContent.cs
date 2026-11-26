// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

namespace Maxymum.Mcp
{
    public sealed class McpContent
    {
        public string Type { get; set; }
        public string Text { get; set; }
        public string Data { get; set; }
        public string MimeType { get; set; }
        public McpAnnotations Annotations { get; set; }

        public static McpContent TextContent(string text)
        {
            return new McpContent { Type = "text", Text = text };
        }

        public static McpContent ImageContent(byte[] data, string mimeType = "image/png")
        {
            return new McpContent
            {
                Type = "image",
                Data = System.Convert.ToBase64String(data),
                MimeType = mimeType
            };
        }
    }
}
