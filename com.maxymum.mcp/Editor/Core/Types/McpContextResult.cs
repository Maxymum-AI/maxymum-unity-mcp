// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;

namespace Maxymum.Mcp
{
    /// <summary>What a context provider returns when it has images, alone or beside text.</summary>
    public sealed class McpContextResult
    {
        public string Text { get; set; }
        public IReadOnlyList<McpContextImage> Images { get; set; }

        public static McpContextResult FromText(string text)
            => new McpContextResult { Text = text };

        public static McpContextResult FromImage(byte[] bytes, string mimeType = "image/png")
            => new McpContextResult { Images = new[] { new McpContextImage(bytes, mimeType) } };

        public static McpContextResult Combined(string text, byte[] imageBytes, string mimeType = "image/png")
            => new McpContextResult { Text = text, Images = new[] { new McpContextImage(imageBytes, mimeType) } };

        /// <summary>Implicit conversion so providers can return plain strings.</summary>
        public static implicit operator McpContextResult(string text) => FromText(text);

        public bool IsEmpty =>
            string.IsNullOrWhiteSpace(Text) && (Images == null || Images.Count == 0);
    }

    /// <summary>One inline image to attach to a context block.</summary>
    public readonly struct McpContextImage
    {
        public byte[] Bytes { get; }
        public string MimeType { get; }
        public McpContextImage(byte[] bytes, string mimeType)
        {
            Bytes = bytes;
            MimeType = mimeType;
        }
    }
}
