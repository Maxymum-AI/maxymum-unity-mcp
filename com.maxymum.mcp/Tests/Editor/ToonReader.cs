// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Core.Serialization
{
    /// <summary>
    /// Parses TOON that ToonWriter produced back into a JToken, so tests can read a TOON result as fields.
    /// A round trip loses the integer and float distinction, so 1.0 returns as 1.
    /// A DateTime returns as its ISO 8601 string.
    /// </summary>
    [NoAutoStaticsCleanup]
    internal static partial class ToonReader
    {
        /// <summary>Must match the pattern ToonWriter quotes against, or a value can pass the writer and change type here.</summary>
        private static readonly Regex s_numericPattern = new Regex(
            @"^-?\d+(\.\d+)?([eE][+-]?\d+)?$",
            RegexOptions.Compiled);

        private const int IndentWidth = 2;

        /// <summary>Parse TOON text that ToonWriter produced.</summary>
        /// <remarks>Fails closed, since a wrong parse would invent fields.</remarks>
        public static bool TryRead(string text, out JToken token)
        {
            token = null;
            if (string.IsNullOrEmpty(text)) return false;
            try
            {
                token = Read(text);
                return token != null;
            }
            catch (FormatException)
            {
                return false;
            }
        }

        public static JToken Read(string text)
        {
            if (text == null) throw new FormatException("null input");

            var lines = SplitLines(text);
            var cursor = new Cursor(lines);
            cursor.SkipBlanks();
            if (cursor.AtEnd) throw new FormatException("empty document");

            var first = cursor.Current;
            if (IndentOf(first) != 0)
                throw new FormatException("document starts indented");

            JToken result;
            if (first.StartsWith("[", StringComparison.Ordinal))
            {
                result = ReadArrayAtHeader(cursor, first, headerStart: 0, indent: 0);
            }
            else if (TryFindKeyEnd(first, 0, out _, out _))
            {
                result = ReadObjectBody(cursor, indent: 0);
            }
            else
            {
                // A bare scalar document is one line with no key or header.
                result = ParseScalar(first);
                cursor.Advance();
            }

            cursor.SkipBlanks();
            if (!cursor.AtEnd)
                throw new FormatException("trailing content at line " + cursor.Index);
            return result;
        }

        // Structure

        private static JObject ReadObjectBody(Cursor cursor, int indent)
        {
            var obj = new JObject();
            while (true)
            {
                cursor.SkipBlanks();
                if (cursor.AtEnd) break;
                var line = cursor.Current;
                if (IndentOf(line) != indent) break;

                var start = indent * IndentWidth;
                if (!TryFindKeyEnd(line, start, out var key, out var afterKey))
                    throw new FormatException("expected 'key' at line " + cursor.Index + ": " + line);

                obj[key] = ReadValueAfterKey(cursor, line, afterKey, indent);
            }
            return obj;
        }

        /// <summary>Read the value after a key. The rest of the line decides its form.</summary>
        /// <remarks>Only this method advances past a keyed line, since array and object forms continue onto later lines.</remarks>
        private static JToken ReadValueAfterKey(Cursor cursor, string line, int afterKey, int indent)
        {
            if (afterKey < line.Length && line[afterKey] == '[')
                return ReadArrayAtHeader(cursor, line, afterKey, indent);

            if (afterKey >= line.Length || line[afterKey] != ':')
                throw new FormatException("expected ':' in: " + line);

            var rest = Remainder(line, afterKey);
            cursor.Advance();
            if (rest.Length == 0)
                return ReadObjectBody(cursor, indent + 1);   // 'key:' + indented body
            if (rest == "{}") return new JObject();
            if (rest == "[]") return new JArray();
            return ParseScalar(rest);
        }

        /// <summary>Read an array starting at the [ of its header, for keyed and root arrays alike.</summary>
        private static JArray ReadArrayAtHeader(Cursor cursor, string line, int headerStart, int indent)
        {
            if (line.Length > headerStart + 1 && line[headerStart + 1] == ']')
            {
                // Only a root array reaches here as [], since a keyed one is written key: [].
                if (Remainder(line, headerStart + 1).Length != 0)
                    throw new FormatException("unexpected content after '[]': " + line);
                cursor.Advance();
                return new JArray();
            }

            var close = line.IndexOf(']', headerStart);
            if (close < 0) throw new FormatException("unterminated '[' in: " + line);
            if (!int.TryParse(line.Substring(headerStart + 1, close - headerStart - 1),
                    NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) || count < 0)
                throw new FormatException("bad array count in: " + line);

            var arr = new JArray();
            var pos = close + 1;

            if (pos < line.Length && line[pos] == '{')
            {
                var braceEnd = line.IndexOf('}', pos);
                if (braceEnd < 0) throw new FormatException("unterminated '{' in: " + line);
                var cols = SplitCsv(line.Substring(pos + 1, braceEnd - pos - 1));
                for (int i = 0; i < cols.Count; i++) cols[i] = UnquoteIfQuoted(cols[i]);
                if (braceEnd + 1 >= line.Length || line[braceEnd + 1] != ':')
                    throw new FormatException("expected ':' after columns in: " + line);
                cursor.Advance();
                ReadTabularRows(cursor, arr, cols, count, indent + 1);
                return arr;
            }

            if (pos >= line.Length || line[pos] != ':')
                throw new FormatException("expected ':' after array length in: " + line);

            var rest = Remainder(line, pos);
            cursor.Advance();

            if (rest.Length > 0)
            {
                foreach (var cell in SplitCsv(rest)) arr.Add(ParseScalar(cell));
                return arr;
            }

            ReadListItems(cursor, arr, indent + 1);
            return arr;
        }

        private static void ReadTabularRows(Cursor cursor, JArray arr, IReadOnlyList<string> cols,
                                            int count, int rowIndent)
        {
            for (int r = 0; r < count; r++)
            {
                cursor.SkipBlanks();
                if (cursor.AtEnd || IndentOf(cursor.Current) != rowIndent)
                    throw new FormatException("expected " + count + " rows, got " + r);

                var cells = SplitCsv(cursor.Current.Substring(rowIndent * IndentWidth));
                if (cells.Count != cols.Count)
                    throw new FormatException("row " + r + " has " + cells.Count
                                              + " cells, header declares " + cols.Count);
                var row = new JObject();
                for (int c = 0; c < cols.Count; c++) row[cols[c]] = ParseScalar(cells[c]);
                arr.Add(row);
                cursor.Advance();
            }
        }

        private static void ReadListItems(Cursor cursor, JArray arr, int itemIndent)
        {
            while (true)
            {
                cursor.SkipBlanks();
                if (cursor.AtEnd) break;
                var line = cursor.Current;
                if (IndentOf(line) != itemIndent) break;
                var start = itemIndent * IndentWidth;
                if (!line.Substring(start).StartsWith("- ", StringComparison.Ordinal)) break;

                arr.Add(ReadListItem(cursor, line, start + 2, itemIndent));
            }
        }

        /// <summary>Read one list item, whose body sits at itemIndent + 1 because "- " shifts the first property into that column.</summary>
        private static JToken ReadListItem(Cursor cursor, string line, int contentStart, int itemIndent)
        {
            var body = itemIndent + 1;
            var rest = line.Substring(contentStart);

            if (rest == "{}") { cursor.Advance(); return new JObject(); }
            if (rest == "[]") { cursor.Advance(); return new JArray(); }

            if (rest.StartsWith("[", StringComparison.Ordinal))
            {
                // A nested array as a list item has its children at itemIndent + 1.
                return ReadArrayAtHeader(cursor, line, contentStart, itemIndent);
            }

            if (TryFindKeyEnd(line, contentStart, out var key, out var afterKey))
            {
                var obj = new JObject { [key] = ReadValueAfterKey(cursor, line, afterKey, body) };
                // Remaining properties of the same item, at the body indent.
                var more = ReadObjectBody(cursor, body);
                foreach (var prop in more.Properties()) obj[prop.Name] = prop.Value;
                return obj;
            }

            cursor.Advance();
            return ParseScalar(rest);
        }

        // Lexing

        /// <summary>Find the key at start and the index just past it. A key is bare up to : or [, or fully quoted.</summary>
        private static bool TryFindKeyEnd(string line, int start, out string key, out int afterKey)
        {
            key = null;
            afterKey = -1;
            if (start >= line.Length) return false;

            if (line[start] == '"')
            {
                var end = FindClosingQuote(line, start);
                if (end < 0) return false;
                key = Unquote(line.Substring(start, end - start + 1));
                afterKey = end + 1;
                return afterKey < line.Length && (line[afterKey] == ':' || line[afterKey] == '[');
            }

            for (int i = start; i < line.Length; i++)
            {
                var c = line[i];
                if (c == ':' || (c == '[' && LooksLikeArrayHeader(line, i)))
                {
                    if (i == start) return false;
                    key = line.Substring(start, i - start);
                    afterKey = i;
                    return true;
                }
                // A bare key never contains a comma or quote, so this is not a keyed line.
                if (c == ',' || c == '"') return false;
            }
            return false;
        }

        /// <summary>Check whether the [ at i opens an array header and is not a character in a bare scalar.</summary>
        /// <remarks>The writer quotes only a leading [, so a root scalar or list item such as a[br is written bare.</remarks>
        private static bool LooksLikeArrayHeader(string line, int i)
        {
            var j = i + 1;
            var digits = 0;
            while (j < line.Length && line[j] >= '0' && line[j] <= '9') { j++; digits++; }
            if (digits == 0 || j >= line.Length || line[j] != ']') return false;
            j++;

            if (j < line.Length && line[j] == '{')
            {
                var close = line.IndexOf('}', j);
                if (close < 0) return false;
                j = close + 1;
            }
            return j < line.Length && line[j] == ':';
        }

        /// <summary>Return what follows a colon, without the one separating space.</summary>
        private static string Remainder(string line, int colonIndex)
        {
            var rest = line.Substring(colonIndex + 1);
            if (rest.Length > 0 && rest[0] == ' ') rest = rest.Substring(1);
            return rest;
        }

        /// <summary>Split on commas outside quotes, since the writer quotes a cell that holds a comma.</summary>
        private static List<string> SplitCsv(string s)
        {
            var parts = new List<string>();
            var sb = new StringBuilder();
            var inQuotes = false;
            for (int i = 0; i < s.Length; i++)
            {
                var c = s[i];
                if (inQuotes)
                {
                    sb.Append(c);
                    if (c == '\\' && i + 1 < s.Length) { sb.Append(s[++i]); continue; }
                    if (c == '"') inQuotes = false;
                    continue;
                }
                if (c == '"') { inQuotes = true; sb.Append(c); continue; }
                if (c == ',') { parts.Add(sb.ToString()); sb.Length = 0; continue; }
                sb.Append(c);
            }
            parts.Add(sb.ToString());
            return parts;
        }

        private static int FindClosingQuote(string s, int openIndex)
        {
            for (int i = openIndex + 1; i < s.Length; i++)
            {
                if (s[i] == '\\') { i++; continue; }
                if (s[i] == '"') return i;
            }
            return -1;
        }

        private static string UnquoteIfQuoted(string s)
            => s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"' ? Unquote(s) : s;

        private static string Unquote(string quoted)
        {
            var sb = new StringBuilder(quoted.Length);
            for (int i = 1; i < quoted.Length - 1; i++)
            {
                var c = quoted[i];
                if (c != '\\') { sb.Append(c); continue; }
                if (++i >= quoted.Length - 1) throw new FormatException("dangling escape");
                switch (quoted[i])
                {
                    case '\\': sb.Append('\\'); break;
                    case '"': sb.Append('"'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (i + 4 >= quoted.Length) throw new FormatException("truncated \\u escape");
                        sb.Append((char)int.Parse(quoted.Substring(i + 1, 4),
                            NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        i += 4;
                        break;
                    default: throw new FormatException("unknown escape \\" + quoted[i]);
                }
            }
            return sb.ToString();
        }

        /// <summary>Parse a scalar. A quoted token is always a string and a bare one is whatever it looks like.</summary>
        private static JToken ParseScalar(string s)
        {
            if (s.Length == 0) return new JValue(string.Empty);
            if (s[0] == '"' && s.Length >= 2 && s[s.Length - 1] == '"')
                return new JValue(Unquote(s));

            if (s == "null") return JValue.CreateNull();
            if (s == "true") return new JValue(true);
            if (s == "false") return new JValue(false);

            if (s_numericPattern.IsMatch(s))
            {
                if (s.IndexOf('.') < 0 && s.IndexOf('e') < 0 && s.IndexOf('E') < 0
                    && long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l))
                    return new JValue(l);
                if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                    return new JValue(d);
            }

            return new JValue(s);
        }

        private static int IndentOf(string line)
        {
            int spaces = 0;
            while (spaces < line.Length && line[spaces] == ' ') spaces++;
            return spaces / IndentWidth;
        }

        private static string[] SplitLines(string text)
            => text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        private sealed class Cursor
        {
            private readonly string[] _lines;
            private int _i;

            internal Cursor(string[] lines) { _lines = lines; }

            internal bool AtEnd => _i >= _lines.Length;
            internal string Current => _lines[_i];
            internal int Index => _i;
            internal void Advance() => _i++;

            /// <summary>Skip blank lines, which copied wire text and hand written fixtures can carry.</summary>
            internal void SkipBlanks()
            {
                while (_i < _lines.Length && _lines[_i].Trim().Length == 0) _i++;
            }
        }
    }
}
