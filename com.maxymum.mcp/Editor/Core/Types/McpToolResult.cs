// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Text;
using Maxymum.Mcp.Core.Serialization;

namespace Maxymum.Mcp
{
    public sealed class McpToolResult
    {
        public List<McpContent> Content { get; set; } = new List<McpContent>();
        public bool IsError { get; set; }

        public static McpToolResult Success(string text)
        {
            var result = new McpToolResult();
            result.Content.Add(McpContent.TextContent(text));
            return result;
        }

        /// <summary>Wrap a tool's return value, passing a string or McpToolResult through and serializing anything else to JSON.</summary>
        public static McpToolResult Success(object content)
        {
            if (content == null) return Success("");
            if (content is McpToolResult passthrough) return passthrough;
            if (content is string s) return Success(s);
            return Success(McpJsonSerializer.Serialize(content));
        }

        /// <summary>
        /// Build a tool error whose text is a JSON object with message and optional kind, hint and tool.
        /// It parses as JSON and still reads as text.
        /// </summary>
        public static McpToolResult Error(string message, string hint = null, string kind = null, string tool = null)
        {
            var result = new McpToolResult { IsError = true };
            result.Content.Add(McpContent.TextContent(FormatErrorBody(message, hint, kind, tool)));
            return result;
        }

        private static string FormatErrorBody(string message, string hint, string kind, string tool)
        {
            var sb = new StringBuilder(128);
            sb.Append('{');
            bool first = true;
            if (!string.IsNullOrEmpty(kind)) { AppendField(sb, "kind", kind, ref first); }
            AppendField(sb, "message", message ?? "", ref first);
            if (!string.IsNullOrEmpty(tool)) { AppendField(sb, "tool", tool, ref first); }
            if (!string.IsNullOrEmpty(hint)) { AppendField(sb, "hint", hint, ref first); }
            sb.Append('}');
            return sb.ToString();
        }

        private static void AppendField(StringBuilder sb, string name, string value, ref bool first)
        {
            if (!first) sb.Append(',');
            sb.Append('"').Append(name).Append("\":");
            AppendQuoted(sb, value);
            first = false;
        }

        private static void AppendQuoted(StringBuilder sb, string value)
        {
            sb.Append('"');
            foreach (var c in value)
            {
                switch (c)
                {
                    case '"':  sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n");  break;
                    case '\r': sb.Append("\\r");  break;
                    case '\t': sb.Append("\\t");  break;
                    case '\b': sb.Append("\\b");  break;
                    case '\f': sb.Append("\\f");  break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
