// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    internal static partial class ScriptTools
    {
        // Syntax check before writing
        // Unbalanced delimiters or an unterminated string, char literal or block comment always fail compilation, but only after a write and a domain reload. This check blocks those. It skips semantic checks, which would flag types not yet compiled.

        internal readonly struct SyntaxIssue
        {
            public readonly int Line;
            public readonly string Message;
            public SyntaxIssue(int line, string message) { Line = line; Message = message; }
        }

        /// <summary>Check delimiter balance, skipping comments, strings and char literals.</summary>
        /// <remarks>Every issue it reports fails compilation.</remarks>
        internal static List<SyntaxIssue> CheckSyntax(string content)
        {
            var issues = new List<SyntaxIssue>();
            if (string.IsNullOrEmpty(content)) return issues;

            // Keep each opener's line, to report where an unmatched one started.
            var stack = new List<(char open, int line)>();
            int line = 1;
            int n = content.Length;

            for (int i = 0; i < n; i++)
            {
                char c = content[i];

                if (c == '\n') { line++; continue; }

                if (c == '/' && i + 1 < n && content[i + 1] == '/')
                {
                    while (i < n && content[i] != '\n') i++;
                    // Step back so the loop's i++ lands on the newline and counts it.
                    i--;
                    continue;
                }

                if (c == '/' && i + 1 < n && content[i + 1] == '*')
                {
                    int startLine = line;
                    i += 2;
                    bool closed = false;
                    while (i < n)
                    {
                        if (content[i] == '\n') line++;
                        else if (content[i] == '*' && i + 1 < n && content[i + 1] == '/') { i++; closed = true; break; }
                        i++;
                    }
                    if (!closed)
                        issues.Add(new SyntaxIssue(startLine, "Unterminated block comment ('/*' with no matching '*/')."));
                    continue;
                }

                // Skip a char literal so a brace inside it never counts.
                if (c == '\'')
                {
                    int startLine = line;
                    i++;
                    bool closed = false;
                    while (i < n)
                    {
                        char d = content[i];
                        if (d == '\n') { line++; break; }      // char literal can't span a newline
                        if (d == '\\') { i++; }                 // skip an escaped char such as \'
                        else if (d == '\'') { closed = true; break; }
                        i++;
                    }
                    if (!closed)
                        issues.Add(new SyntaxIssue(startLine, "Unterminated character literal."));
                    continue;
                }

                // Skip a string literal. An interpolation hole holds real code, so its braces are balanced below.
                bool isString =
                    c == '"'
                    || (c == '@' && i + 1 < n && content[i + 1] == '"')
                    || (c == '@' && i + 1 < n && content[i + 1] == '$' && i + 2 < n && content[i + 2] == '"')
                    || (c == '$' && i + 1 < n && content[i + 1] == '"')
                    || (c == '$' && i + 1 < n && content[i + 1] == '@' && i + 2 < n && content[i + 2] == '"');
                if (isString)
                {
                    bool verbatim = false, interpolated = false;
                    while (i < n && (content[i] == '@' || content[i] == '$'))
                    {
                        if (content[i] == '@') verbatim = true;
                        else interpolated = true;
                        i++;
                    }
                    // content[i] is now the opening quote.
                    int startLine = line;
                    i++;
                    bool closed = false;
                    while (i < n)
                    {
                        char d = content[i];
                        if (d == '\n')
                        {
                            line++;
                            if (!verbatim) break; // only a verbatim string spans a newline
                        }
                        else if (d == '"')
                        {
                            if (verbatim && i + 1 < n && content[i + 1] == '"') { i++; } // a doubled quote is an escaped quote
                            else { closed = true; break; }
                        }
                        else if (!verbatim && d == '\\')
                        {
                            i++; // skip an escaped char such as \"
                        }
                        else if (interpolated && d == '{')
                        {
                            // "{{" is a literal brace inside an interpolated string, not a hole.
                            if (i + 1 < n && content[i + 1] == '{') { i++; }
                            else
                            {
                                // Balance braces inside the hole and skip nested literals whole.
                                int holeDepth = 1;
                                i++;
                                while (i < n && holeDepth > 0)
                                {
                                    char h = content[i];
                                    if (h == '\n') line++;
                                    else if (h == '{') holeDepth++;
                                    else if (h == '}') holeDepth--;
                                    else if (h == '"' || h == '\'')
                                    {
                                        char q = h;
                                        i++;
                                        while (i < n && content[i] != q)
                                        {
                                            if (content[i] == '\n') line++;
                                            else if (content[i] == '\\') i++;
                                            i++;
                                        }
                                    }
                                    if (holeDepth == 0) break;
                                    i++;
                                }
                                // The i++ below moves past the closing '}'.
                            }
                        }
                        i++;
                    }
                    if (!closed)
                        issues.Add(new SyntaxIssue(startLine, "Unterminated string literal."));
                    continue;
                }

                if (c == '{' || c == '(' || c == '[')
                {
                    stack.Add((c, line));
                }
                else if (c == '}' || c == ')' || c == ']')
                {
                    char expectedOpen = c == '}' ? '{' : c == ')' ? '(' : '[';
                    if (stack.Count == 0)
                    {
                        issues.Add(new SyntaxIssue(line, $"Unexpected closing '{c}' with no matching opener."));
                    }
                    else
                    {
                        var top = stack[stack.Count - 1];
                        stack.RemoveAt(stack.Count - 1);
                        if (top.open != expectedOpen)
                            issues.Add(new SyntaxIssue(line,
                                $"Mismatched closing '{c}' — expected a closer for '{top.open}' opened on line {top.line}."));
                    }
                }
            }

            foreach (var open in stack)
            {
                char expectedClose = open.open == '{' ? '}' : open.open == '(' ? ')' : ']';
                issues.Add(new SyntaxIssue(open.line,
                    $"Unclosed '{open.open}' opened on line {open.line} — missing '{expectedClose}'."));
            }

            return issues;
        }

        /// <summary>Block a write whose content is structurally broken C#.</summary>
        internal static McpToolResult CheckSyntaxForWrite(string content)
        {
            var issues = CheckSyntax(content);
            if (issues.Count == 0) return null;

            const int maxShown = 5;
            var shown = issues.Take(maxShown).ToArray();
            var more = issues.Count > shown.Length ? $" (+{issues.Count - shown.Length} more)" : "";
            var summary = string.Join("; ", shown.Select(s => $"line {s.Line}: {s.Message}"));

            return ToolError.InvalidArgument(
                $"Script has {issues.Count} syntax error(s){more}, not written: {summary}",
                hint:
                "These are structural errors (unbalanced braces/parens/brackets or an unterminated " +
                "string/comment) that are guaranteed to fail compilation — blocking here avoids a " +
                "full domain-reload round-trip to discover them. Fix the balance and retry. Note: " +
                "this is a structural check only; missing types/usings are NOT checked here and the " +
                "compiler remains the authority for everything subtler than delimiter balance.");
        }
    }
}
