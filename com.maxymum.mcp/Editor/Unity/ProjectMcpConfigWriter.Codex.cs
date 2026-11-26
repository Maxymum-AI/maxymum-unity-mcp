// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Keeps our [mcp_servers.maxymum-unity] table in .codex/config.toml pointed at the live endpoint.
    /// The edit is line based and touches only our table, so the user's comments and layout survive. A definition
    /// in a form we do not manage is left alone with a warning, because a duplicate key makes Codex reject the
    /// whole file.</summary>
    internal static partial class ProjectMcpConfigWriter
    {
        /// <summary>Path of the Codex config, relative to the project root.</summary>
        internal const string CodexFileName = ".codex/config.toml";

        // Codex cuts a tool call off after 60 seconds by default. A compile wait or a person reading a prompt
        // takes longer. Written only when absent.
        internal const int CodexToolTimeoutSec = 86400;

        private const string CodexTable = "mcp_servers";

        internal static void WriteOrUpdateCodexAt(string path, int boundPort, string boundPath, string authToken = null)
        {
            if (boundPort <= 0 || string.IsNullOrEmpty(boundPath)) return;
            try
            {
                var url = EndpointUrl(boundPort, boundPath);
                var existing = File.Exists(path) ? File.ReadAllText(path) : "";
                if (!TryApplyCodexEntry(existing, url, authToken, out var updated, out var problem))
                {
                    Debug.LogWarning($"[Maxymum MCP] {CodexFileName} {problem}; leaving it untouched. " +
                                     $"Point its '{ServerKey}' server at {url} by hand.");
                    return;
                }
                WriteIfChanged(path, updated);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Maxymum MCP] Failed to write {CodexFileName}: {ex.Message}");
            }
        }

        internal static void RemoveCodexAt(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                var updated = RemoveCodexEntry(File.ReadAllText(path));
                if (updated == null) return; // nothing of ours.
                if (string.IsNullOrWhiteSpace(updated)) DeleteFileAndEmptyFolder(path);
                else AtomicWrite(path, updated);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Maxymum MCP] Failed to update {CodexFileName} on cleanup: {ex.Message}");
            }
        }

        /// <summary>Add or update our table in a Codex config text so it points at the url.</summary>
        internal static bool TryApplyCodexEntry(string existing, string url, string authToken,
            out string updated, out string problem)
        {
            updated = null;
            var doc = TomlLines.Parse(existing ?? "");
            var scan = ScanCodex(doc.Lines);
            if (scan.Foreign != null)
            {
                // The foreign entry already matches. A warning here would repeat on every domain reload.
                if (ForeignEntryIsCurrent(scan, url, authToken)) { updated = existing; problem = null; return true; }
                problem = scan.Foreign;
                return false;
            }
            if (scan.Main.Count > 1) { problem = $"defines [{CodexTable}.{ServerKey}] more than once"; return false; }
            problem = null;

            var hasToken = !string.IsNullOrEmpty(authToken);
            var urlLine = "url = " + TomlString(url);
            var headersLine = hasToken
                ? "http_headers = { Authorization = " + TomlString("Bearer " + authToken) + " }"
                : null;
            var timeoutLine = "tool_timeout_sec = " + CodexToolTimeoutSec.ToString(CultureInfo.InvariantCulture);

            // Drop any http_headers sub table. It would collide with the inline http_headers we write.
            var skip = new HashSet<int>();
            foreach (var sub in scan.Subs.Where(s => s.SubName == "http_headers"))
                for (var i = sub.Start; i <= sub.End; i++) skip.Add(i);

            var replace = new Dictionary<int, string>();
            var insertAfter = new Dictionary<int, List<string>>();
            var append = new List<string>();

            if (scan.Main.Count == 1)
            {
                var main = scan.Main[0];
                var missing = new List<string>();

                if (main.Keys.TryGetValue("url", out var u)) replace[u] = Indent(doc.Lines[u]) + urlLine;
                else missing.Add(urlLine);

                if (main.Keys.TryGetValue("http_headers", out var h))
                {
                    if (hasToken) replace[h] = Indent(doc.Lines[h]) + headersLine;
                    else skip.Add(h);
                }
                else if (hasToken) missing.Add(headersLine);

                if (!main.Keys.ContainsKey("tool_timeout_sec")) missing.Add(timeoutLine);

                if (missing.Count > 0) insertAfter[main.Start] = missing;
            }
            else
            {
                append.Add($"[{CodexTable}.{ServerKey}]");
                append.Add(urlLine);
                if (hasToken) append.Add(headersLine);
                append.Add(timeoutLine);
            }

            var output = new List<string>();
            for (var i = 0; i < doc.Lines.Count; i++)
            {
                if (skip.Contains(i)) continue;
                output.Add(replace.TryGetValue(i, out var r) ? r : doc.Lines[i]);
                if (insertAfter.TryGetValue(i, out var extra)) output.AddRange(extra);
            }
            if (append.Count > 0)
            {
                if (output.Count > 0 && output[output.Count - 1].Trim().Length > 0) output.Add("");
                output.AddRange(append);
            }

            updated = doc.Join(output, forceTrailingNewline: append.Count > 0);
            return true;
        }

        /// <summary>Remove our table and its sub tables from a Codex config text. Entries in forms we do not manage stay.</summary>
        internal static string RemoveCodexEntry(string existing)
        {
            var doc = TomlLines.Parse(existing ?? "");
            var scan = ScanCodex(doc.Lines);
            var blocks = scan.Main.Concat(scan.Subs).ToList();
            if (blocks.Count == 0) return null;

            var skip = new HashSet<int>();
            foreach (var b in blocks)
            {
                for (var i = b.Start; i <= b.End; i++) skip.Add(i);
                // Take the blank line before the block when only a blank or the end follows, or blanks pile up.
                var before = b.Start - 1;
                var after = b.End + 1;
                if (before >= 0 && doc.Lines[before].Trim().Length == 0
                    && (after >= doc.Lines.Count || doc.Lines[after].Trim().Length == 0))
                    skip.Add(before);
            }

            var output = new List<string>();
            for (var i = 0; i < doc.Lines.Count; i++)
                if (!skip.Contains(i)) output.Add(doc.Lines[i]);
            return doc.Join(output, forceTrailingNewline: false);
        }

        private sealed class CodexBlock
        {
            public int Start;     // header line
            public int End;       // Last content line. Trailing blank and comment lines belong to the next block.
            public string SubName; // null for the [mcp_servers.maxymum-unity] table itself
            public readonly Dictionary<string, int> Keys = new Dictionary<string, int>(StringComparer.Ordinal);
        }

        private sealed class CodexScan
        {
            public readonly List<CodexBlock> Main = new List<CodexBlock>();
            public readonly List<CodexBlock> Subs = new List<CodexBlock>();
            public string Foreign;
            // Key path and value of each foreign definition. A value this scan cannot read sets ForeignUnreadable instead.
            public readonly List<KeyValuePair<string[], string>> ForeignValues = new List<KeyValuePair<string[], string>>();
            public bool ForeignUnreadable;
        }

        private static CodexScan ScanCodex(IReadOnlyList<string> lines)
        {
            var scan = new CodexScan();
            var table = new string[0];
            CodexBlock open = null;
            string multiline = null; // Delimiter of the multiline string being read, or null.
            var depth = 0;           // Open brackets of a value that spans lines, so a nested array line is not read as a header.

            for (var i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                if (multiline != null)
                {
                    if (CountOccurrences(line, multiline) % 2 == 1) multiline = null;
                    if (open != null) open.End = i;
                    continue;
                }
                if (depth > 0)
                {
                    depth = Math.Max(0, depth + BracketDelta(line));
                    if (open != null && line.Trim().Length > 0) open.End = i;
                    continue;
                }

                var trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed[0] == '#') continue;

                if (trimmed[0] == '[')
                {
                    open = null;
                    // A quoted name may hold ']' or '.', so search outside quotes.
                    var isArray = trimmed.StartsWith("[[", StringComparison.Ordinal);
                    var close = IndexOutsideQuotes(trimmed, ']', isArray ? 2 : 1);
                    if (close < 0 || (isArray && (close + 1 >= trimmed.Length || trimmed[close + 1] != ']')))
                    { table = new string[0]; continue; }
                    var inner = trimmed.Substring(isArray ? 2 : 1, close - (isArray ? 2 : 1));
                    table = SplitDotted(inner);

                    if (!IsOurs(table)) continue;
                    if (isArray)
                    {
                        scan.Foreign = $"declares [[{inner.Trim()}]] as an array of tables";
                        scan.ForeignUnreadable = true;
                        continue;
                    }
                    open = new CodexBlock { Start = i, End = i, SubName = table.Length > 2 ? string.Join(".", table.Skip(2)) : null };
                    (open.SubName == null ? scan.Main : scan.Subs).Add(open);
                    continue;
                }

                var eq = IndexOutsideQuotes(trimmed, '=', 0); // a quoted key may hold '=' ("a=b" = 1)
                if (eq > 0)
                {
                    var key = SplitDotted(trimmed.Substring(0, eq));
                    if (open != null && open.SubName == null && key.Length == 1 && !open.Keys.ContainsKey(key[0]))
                        open.Keys[key[0]] = i;
                    var full = table.Concat(key).ToArray();
                    var foreign = open == null && IsOurs(full);
                    if (foreign)
                        scan.Foreign = $"defines '{string.Join(".", full)}' outside a [{CodexTable}.{ServerKey}] table";
                    else if (full.Length == 1 && full[0] == CodexTable)
                    {
                        // A header cannot extend an inline table, so Codex would reject our table. Dotted keys are fine.
                        scan.Foreign = $"assigns '{CodexTable}' an inline value, which a [{CodexTable}.{ServerKey}] table cannot extend";
                        foreign = true;
                    }

                    var value = trimmed.Substring(eq + 1).TrimStart();
                    foreach (var delim in new[] { "\"\"\"", "'''" })
                        if (value.StartsWith(delim, StringComparison.Ordinal) && CountOccurrences(value, delim) % 2 == 1)
                            multiline = delim;
                    if (multiline == null) depth = Math.Max(0, BracketDelta(value));

                    if (foreign)
                    {
                        if (multiline != null || depth > 0) scan.ForeignUnreadable = true;
                        else scan.ForeignValues.Add(new KeyValuePair<string[], string>(full, value));
                    }
                }
                if (open != null) open.End = i;
            }
            return scan;
        }

        private static bool IsOurs(string[] path)
            => path.Length >= 2 && path[0] == CodexTable && path[1] == ServerKey;

        /// <summary>Check whether the foreign definitions hold exactly our url and Authorization header. Other user keys are ignored.</summary>
        private static bool ForeignEntryIsCurrent(CodexScan scan, string url, string authToken)
        {
            if (scan.ForeignUnreadable || scan.Main.Count > 0 || scan.Subs.Count > 0) return false;

            var leaves = new List<KeyValuePair<string[], string>>();
            foreach (var definition in scan.ForeignValues)
            {
                var text = definition.Value;
                var at = 0;
                if (!TryReadTomlValue(text, ref at, definition.Key, leaves)) return false;
                SkipBlanks(text, ref at);
                if (at < text.Length && text[at] != '#') return false; // More than one value on the line.
            }

            string foundUrl = null;
            var headers = new List<KeyValuePair<string[], string>>();
            foreach (var leaf in leaves.Where(l => IsOurs(l.Key) && l.Key.Length > 2))
            {
                if (leaf.Key.Length == 3 && leaf.Key[2] == "url") foundUrl = leaf.Value;
                else if (leaf.Key[2] == "http_headers") headers.Add(leaf);
            }
            if (foundUrl != url) return false;
            if (string.IsNullOrEmpty(authToken)) return headers.Count == 0;
            return headers.Count == 1 && headers[0].Key.Length == 4 && headers[0].Key[3] == "Authorization"
                   && headers[0].Value == "Bearer " + authToken;
        }

        /// <summary>Read the single line TOML value at i into leaves, flattening inline tables. Only string leaves keep their text.</summary>
        private static bool TryReadTomlValue(string s, ref int i, string[] path, List<KeyValuePair<string[], string>> leaves)
        {
            SkipBlanks(s, ref i);
            if (i >= s.Length) return false;

            if (s[i] == '{')
            {
                i++;
                while (true)
                {
                    SkipBlanks(s, ref i);
                    if (i < s.Length && s[i] == '}') { i++; return true; }
                    var eq = IndexOutsideQuotes(s, '=', i);
                    if (eq < 0) return false;
                    var key = SplitDotted(s.Substring(i, eq - i));
                    i = eq + 1;
                    if (!TryReadTomlValue(s, ref i, path.Concat(key).ToArray(), leaves)) return false;
                    SkipBlanks(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    if (i < s.Length && s[i] == '}') { i++; return true; }
                    return false;
                }
            }

            if (s[i] == '"' || s[i] == '\'')
            {
                var quote = s[i];
                if (i + 2 < s.Length && s[i + 1] == quote && s[i + 2] == quote) return false; // a multiline string
                var text = new StringBuilder();
                for (i++; i < s.Length; i++)
                {
                    var c = s[i];
                    if (c == quote)
                    {
                        i++;
                        leaves.Add(new KeyValuePair<string[], string>(path, text.ToString()));
                        return true;
                    }
                    if (quote == '\'' || c != '\\') { text.Append(c); continue; }
                    if (++i >= s.Length) return false;
                    if (s[i] == '"' || s[i] == '\\') text.Append(s[i]);
                    else if (s[i] == 'u' && i + 4 < s.Length && int.TryParse(s.Substring(i + 1, 4),
                                 NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code))
                    {
                        text.Append((char)code);
                        i += 4;
                    }
                    else return false;
                }
                return false; // unterminated
            }

            // Record any other value without its text, since only strings are compared.
            var start = i;
            var nesting = 0;
            var inString = '\0';
            for (; i < s.Length; i++)
            {
                var c = s[i];
                if (inString != '\0')
                {
                    if (inString == '"' && c == '\\') i++;
                    else if (c == inString) inString = '\0';
                    continue;
                }
                if (c == '"' || c == '\'') inString = c;
                else if (c == '[' || c == '{') nesting++;
                else if (c == ']' || c == '}') { if (nesting == 0) break; nesting--; }
                else if (nesting == 0 && (c == ',' || c == '#')) break;
            }
            if (inString != '\0' || nesting != 0 || s.Substring(start, i - start).Trim().Length == 0) return false;
            leaves.Add(new KeyValuePair<string[], string>(path, null));
            return true;
        }

        private static void SkipBlanks(string s, ref int i)
        {
            while (i < s.Length && (s[i] == ' ' || s[i] == '\t')) i++;
        }

        /// <summary>Split a TOML key or table name on dots outside quotes, unquoting each part.</summary>
        private static string[] SplitDotted(string s)
        {
            var parts = new List<string>();
            var sb = new StringBuilder();
            char quote = '\0';
            foreach (var c in s)
            {
                if (quote != '\0')
                {
                    if (c == quote) quote = '\0';
                    else sb.Append(c);
                }
                else if (c == '"' || c == '\'') quote = c;
                else if (c == '.') { parts.Add(sb.ToString().Trim()); sb.Clear(); }
                else sb.Append(c);
            }
            parts.Add(sb.ToString().Trim());
            return parts.ToArray();
        }

        /// <summary>Find the first index of target at or after start that is outside a TOML string.</summary>
        private static int IndexOutsideQuotes(string s, char target, int start)
        {
            char quote = '\0';
            for (var i = start; i < s.Length; i++)
            {
                var c = s[i];
                if (quote != '\0')
                {
                    if (quote == '"' && c == '\\') i++;
                    else if (c == quote) quote = '\0';
                    continue;
                }
                if (c == target) return i;
                if (c == '"' || c == '\'') quote = c;
            }
            return -1;
        }

        /// <summary>Count opening minus closing brackets and braces outside strings and comments.</summary>
        private static int BracketDelta(string s)
        {
            var delta = 0;
            char quote = '\0';
            for (var i = 0; i < s.Length; i++)
            {
                var c = s[i];
                if (quote != '\0')
                {
                    if (quote == '"' && c == '\\') i++;
                    else if (c == quote) quote = '\0';
                    continue;
                }
                if (c == '"' || c == '\'') quote = c;
                else if (c == '#') break;
                else if (c == '[' || c == '{') delta++;
                else if (c == ']' || c == '}') delta--;
            }
            return delta;
        }

        private static int CountOccurrences(string s, string token)
        {
            var n = 0;
            for (var i = s.IndexOf(token, StringComparison.Ordinal); i >= 0; i = s.IndexOf(token, i + token.Length, StringComparison.Ordinal))
                n++;
            return n;
        }

        private static string Indent(string line) => line.Substring(0, line.Length - line.TrimStart().Length);

        /// <summary>Quote a string as a TOML basic string, escaping backslashes, quotes and control characters.</summary>
        internal static string TomlString(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (var c in s)
            {
                if (c == '\\') sb.Append("\\\\");
                else if (c == '"') sb.Append("\\\"");
                else if (c < 0x20 || c == 0x7f) sb.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }

        /// <summary>A file split into lines, remembering its newline style and whether it ended with one.</summary>
        private sealed class TomlLines
        {
            public List<string> Lines;
            private string _newline;
            private bool _trailingNewline;

            public static TomlLines Parse(string text)
            {
                var doc = new TomlLines
                {
                    _newline = text.Contains("\r\n") ? "\r\n" : "\n",
                    _trailingNewline = text.EndsWith("\n", StringComparison.Ordinal),
                };
                doc.Lines = text.Length == 0
                    ? new List<string>()
                    : text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
                if (doc._trailingNewline) doc.Lines.RemoveAt(doc.Lines.Count - 1);
                return doc;
            }

            public string Join(List<string> lines, bool forceTrailingNewline)
            {
                if (lines.Count == 0) return "";
                var text = string.Join(_newline, lines);
                return _trailingNewline || forceTrailingNewline ? text + _newline : text;
            }
        }
    }
}
