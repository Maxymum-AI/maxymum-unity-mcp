// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Core.Serialization
{
    /// <summary>
    /// Encodes a value as TOON (https://toonformat.dev/), the default result encoding.
    /// It declares a uniform object array's fields once and lists the rows as CSV.
    /// Implements a subset of the v3.2 working draft.
    /// </summary>
    [NoAutoStaticsCleanup]
    internal static partial class ToonWriter
    {
        private const string Indent = "  "; // 2 spaces per spec
        private static readonly Regex s_numericPattern = new Regex(
            @"^-?\d+(\.\d+)?([eE][+-]?\d+)?$",
            RegexOptions.Compiled);

        /// <summary>Encode an object as TOON, with the key names JSON serialization gives it.</summary>
        public static string Write(object value)
        {
            if (value == null) return "null";
            var token = JToken.FromObject(value, McpJsonSerializer.Serializer);
            return Write(token);
        }

        /// <summary>Encode a pre-built <see cref="JToken"/> as TOON.</summary>
        public static string Write(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return "null";

            var sb = new StringBuilder();
            WriteRoot(token, sb);
            if (sb.Length > 0 && sb[sb.Length - 1] == '\n')
                sb.Length -= 1;
            return sb.ToString();
        }

        private static void WriteRoot(JToken token, StringBuilder sb)
        {
            switch (token.Type)
            {
                case JTokenType.Object:
                    WriteObjectBody((JObject)token, sb, depth: 0);
                    break;
                case JTokenType.Array:
                    WriteRootArray((JArray)token, sb);
                    break;
                default:
                    sb.Append(FormatScalar(token));
                    sb.Append('\n');
                    break;
            }
        }

        private static void WriteRootArray(JArray arr, StringBuilder sb)
        {
            // A root array has no key prefix.
            if (arr.Count == 0)
            {
                sb.Append("[]\n");
                return;
            }

            if (TryGetUniformObjectColumns(arr, out var cols))
            {
                sb.Append('[').Append(arr.Count).Append(']').Append('{');
                AppendColumns(sb, cols);
                sb.Append("}:\n");
                foreach (JObject row in arr.Cast<JObject>())
                {
                    sb.Append(Indent);
                    AppendCsvRow(sb, row, cols);
                    sb.Append('\n');
                }
                return;
            }

            if (IsAllPrimitive(arr))
            {
                sb.Append('[').Append(arr.Count).Append(']').Append(": ");
                AppendCsvPrimitives(sb, arr);
                sb.Append('\n');
                return;
            }

            // Mixed shapes use the list form.
            sb.Append('[').Append(arr.Count).Append("]:\n");
            foreach (var child in arr)
            {
                WriteListItem(child, sb, depth: 1);
            }
        }

        private static void WriteObjectBody(JObject obj, StringBuilder sb, int depth)
        {
            foreach (var prop in obj.Properties())
            {
                WriteKeyed(prop.Name, prop.Value, sb, depth);
            }
        }

        private static void WriteKeyed(string key, JToken value, StringBuilder sb, int depth)
        {
            AppendIndent(sb, depth);
            sb.Append(FormatKey(key));

            switch (value.Type)
            {
                case JTokenType.Null:
                    sb.Append(": null\n");
                    return;

                case JTokenType.Object:
                {
                    var nested = (JObject)value;
                    if (nested.Count == 0)
                    {
                        sb.Append(": {}\n");
                        return;
                    }
                    sb.Append(":\n");
                    WriteObjectBody(nested, sb, depth + 1);
                    return;
                }

                case JTokenType.Array:
                    AppendArrayValue((JArray)value, sb, depth);
                    return;

                default:
                    sb.Append(": ").Append(FormatScalar(value)).Append('\n');
                    return;
            }
        }

        private static void WriteListItem(JToken item, StringBuilder sb, int depth)
        {
            AppendIndent(sb, depth);
            sb.Append("- ");

            switch (item.Type)
            {
                case JTokenType.Object:
                {
                    var nested = (JObject)item;
                    if (nested.Count == 0)
                    {
                        sb.Append("{}\n");
                        return;
                    }
                    // The first property shares the "- " line and the rest indent one level deeper.
                    bool first = true;
                    foreach (var prop in nested.Properties())
                    {
                        if (first)
                        {
                            sb.Append(FormatKey(prop.Name));
                            WriteInlineOrBlockValue(prop.Value, sb, depth + 1);
                            first = false;
                        }
                        else
                        {
                            AppendIndent(sb, depth + 1);
                            sb.Append(FormatKey(prop.Name));
                            WriteInlineOrBlockValue(prop.Value, sb, depth + 1);
                        }
                    }
                    return;
                }
                case JTokenType.Array:
                {
                    var arr = (JArray)item;
                    if (arr.Count == 0) { sb.Append("[]\n"); return; }
                    sb.Append('[').Append(arr.Count).Append("]:\n");
                    foreach (var child in arr)
                        WriteListItem(child, sb, depth + 1);
                    return;
                }
                default:
                    sb.Append(FormatScalar(item)).Append('\n');
                    return;
            }
        }

        private static void WriteInlineOrBlockValue(JToken value, StringBuilder sb, int depth)
        {
            switch (value.Type)
            {
                case JTokenType.Null:
                    sb.Append(": null\n");
                    return;
                case JTokenType.Object:
                {
                    var nested = (JObject)value;
                    if (nested.Count == 0) { sb.Append(": {}\n"); return; }
                    sb.Append(":\n");
                    WriteObjectBody(nested, sb, depth + 1);
                    return;
                }
                case JTokenType.Array:
                    AppendArrayValue((JArray)value, sb, depth);
                    return;
                default:
                    sb.Append(": ").Append(FormatScalar(value)).Append('\n');
                    return;
            }
        }

        /// <summary>Emit an array in the tabular, inline or list form, whichever fits.</summary>
        private static void AppendArrayValue(JArray arr, StringBuilder sb, int depth)
        {
            if (arr.Count == 0) { sb.Append(": []\n"); return; }

            if (TryGetUniformObjectColumns(arr, out var cols))
            {
                sb.Append('[').Append(arr.Count).Append(']').Append('{');
                AppendColumns(sb, cols);
                sb.Append("}:\n");
                foreach (JObject row in arr.Cast<JObject>())
                {
                    AppendIndent(sb, depth + 1);
                    AppendCsvRow(sb, row, cols);
                    sb.Append('\n');
                }
                return;
            }

            if (IsAllPrimitive(arr))
            {
                sb.Append('[').Append(arr.Count).Append("]: ");
                AppendCsvPrimitives(sb, arr);
                sb.Append('\n');
                return;
            }

            sb.Append('[').Append(arr.Count).Append("]:\n");
            foreach (var child in arr)
                WriteListItem(child, sb, depth + 1);
        }

        // Helpers

        private static void AppendIndent(StringBuilder sb, int depth)
        {
            for (int i = 0; i < depth; i++) sb.Append(Indent);
        }

        private static void AppendColumns(StringBuilder sb, IReadOnlyList<string> cols)
        {
            for (int i = 0; i < cols.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(FormatKey(cols[i]));
            }
        }

        private static void AppendCsvRow(StringBuilder sb, JObject row, IReadOnlyList<string> cols)
        {
            for (int i = 0; i < cols.Count; i++)
            {
                if (i > 0) sb.Append(',');
                row.TryGetValue(cols[i], out var v);
                sb.Append(FormatScalar(v));
            }
        }

        private static void AppendCsvPrimitives(StringBuilder sb, JArray arr)
        {
            for (int i = 0; i < arr.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(FormatScalar(arr[i]));
            }
        }

        // Uniform means every element is an object with the same keys in the same order, because the header takes the first row's order.
        private static bool TryGetUniformObjectColumns(JArray arr, out IReadOnlyList<string> cols)
        {
            cols = null;
            if (arr.Count == 0) return false;

            var first = arr[0] as JObject;
            if (first == null) return false;

            var firstCols = first.Properties().Select(p => p.Name).ToArray();
            if (firstCols.Length == 0) return false;
            // A CSV row holds only scalar cells.
            foreach (var prop in first.Properties())
                if (!IsPrimitive(prop.Value)) return false;

            for (int i = 1; i < arr.Count; i++)
            {
                var obj = arr[i] as JObject;
                if (obj == null) return false;
                if (obj.Count != firstCols.Length) return false;
                int j = 0;
                foreach (var prop in obj.Properties())
                {
                    if (prop.Name != firstCols[j]) return false;
                    if (!IsPrimitive(prop.Value)) return false;
                    j++;
                }
            }

            cols = firstCols;
            return true;
        }

        private static bool IsAllPrimitive(JArray arr)
        {
            foreach (var item in arr)
                if (!IsPrimitive(item)) return false;
            return true;
        }

        private static bool IsPrimitive(JToken t)
        {
            if (t == null) return true;
            switch (t.Type)
            {
                case JTokenType.Object:
                case JTokenType.Array:
                    return false;
                default:
                    return true;
            }
        }

        // Scalar and key formatting

        private static string FormatKey(string key)
        {
            // On a keyed line '[' starts an array header, so quote keys like m_Materials.Array.data[0].
            return NeedsQuoting(key) || key.IndexOf('[') >= 0 ? Quote(key) : key;
        }

        private static string FormatScalar(JToken token)
        {
            if (token == null) return "null";
            switch (token.Type)
            {
                case JTokenType.Null:
                    return "null";
                case JTokenType.Boolean:
                    return token.Value<bool>() ? "true" : "false";
                case JTokenType.Integer:
                    return token.Value<long>().ToString(CultureInfo.InvariantCulture);
                case JTokenType.Float:
                    // The "R" format keeps a double exact when read back.
                    return token.Value<double>().ToString("R", CultureInfo.InvariantCulture);
                case JTokenType.String:
                {
                    var s = token.Value<string>() ?? "";
                    return NeedsQuoting(s) ? Quote(s) : s;
                }
                case JTokenType.Date:
                {
                    // ISO 8601 holds colons, so always quote.
                    var dt = token.Value<DateTime>();
                    return Quote(dt.ToString("O", CultureInfo.InvariantCulture));
                }
                case JTokenType.Guid:
                    return Quote(token.Value<Guid>().ToString());
                case JTokenType.TimeSpan:
                    return Quote(token.Value<TimeSpan>().ToString());
                case JTokenType.Uri:
                {
                    var s = token.Value<Uri>()?.ToString() ?? "";
                    return NeedsQuoting(s) ? Quote(s) : s;
                }
                default:
                    var fallback = token.ToString();
                    return NeedsQuoting(fallback) ? Quote(fallback) : fallback;
            }
        }

        // Quoting too often is safe and quoting too rarely is not, so this errs toward quotes.
        private static bool NeedsQuoting(string s)
        {
            if (s == null) return false;
            if (s.Length == 0) return true; // empty must be "" to be distinguishable
            // Would read back as another type.
            if (s == "null" || s == "true" || s == "false") return true;
            // Would read back as a number.
            if (s_numericPattern.IsMatch(s)) return true;
            // Would read as indent, a list item, an array or an object.
            char first = s[0];
            if (first == ' ' || first == '\t' || first == '-' || first == '[' || first == '{') return true;
            // A bare value would lose its trailing whitespace.
            char last = s[s.Length - 1];
            if (last == ' ' || last == '\t') return true;
            // Would break the format.
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == ',' || c == ':' || c == '\n' || c == '\r' || c == '\t' || c == '"' || c == '\\')
                    return true;
                // Quoted so it can be escaped.
                if (c < 0x20) return true;
            }
            return false;
        }

        private static string Quote(string s)
        {
            var sb = new StringBuilder(s.Length + 2);
            sb.Append('"');
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }
    }
}
