// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Formats compiler messages for tool results, errors first, then deprecations, then other warnings.</summary>
    internal static class DiagnosticsFormatter
    {
        public static string Format(IReadOnlyList<UnityEventBridge.CompilerMessageInfo> messages)
        {
            if (messages == null || messages.Count == 0)
                return "Compile clean (0 errors, 0 warnings).";

            var errors = new List<string>();
            var deprecations = new List<string>();
            var otherWarnings = new List<string>();
            foreach (var m in messages)
            {
                var location = string.IsNullOrEmpty(m.File) ? "" : $"{m.File}({m.Line},{m.Column}): ";
                var line = (location + (m.Message ?? "")).Split('\n')[0];
                if (line.Length > 240) line = line.Substring(0, 237) + "...";

                if (m.IsError) errors.Add(line);
                else if (IsDeprecationWarning(line)) deprecations.Add(line);
                else otherWarnings.Add(line);
            }

            if (errors.Count == 0 && deprecations.Count == 0 && otherWarnings.Count == 0)
                return "Compile clean (0 errors, 0 warnings).";

            var sb = new StringBuilder();
            if (errors.Count > 0)
            {
                sb.Append("[COMPILE ERRORS (").Append(errors.Count).Append(") — fix before continuing]\n");
                foreach (var e in errors.Take(20)) sb.Append("  ").Append(e).Append('\n');
                if (errors.Count > 20) sb.Append("  ... +").Append(errors.Count - 20).Append(" more (call script_compile_check to see all)\n");
            }
            if (deprecations.Count > 0)
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append("[DEPRECATION WARNINGS (").Append(deprecations.Count).Append(") — non-blocking. Replace with the modern API when practical]\n");
                foreach (var d in deprecations.Take(20)) sb.Append("  ").Append(d).Append('\n');
                if (deprecations.Count > 20) sb.Append("  ... +").Append(deprecations.Count - 20).Append(" more\n");
            }
            if (otherWarnings.Count > 0)
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append("[Other warnings (").Append(otherWarnings.Count).Append(")]\n");
                foreach (var w in otherWarnings.Take(10)) sb.Append("  ").Append(w).Append('\n');
                if (otherWarnings.Count > 10) sb.Append("  ... +").Append(otherWarnings.Count - 10).Append(" more\n");
            }
            return sb.ToString().TrimEnd('\n');
        }

        internal static bool IsDeprecationWarning(string line)
        {
            if (string.IsNullOrEmpty(line)) return false;
            return line.Contains("CS0612")
                || line.Contains("CS0618")
                || line.Contains("CS0619")
                || line.Contains("UnityUpgradable")
                || line.IndexOf("obsolete", StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("deprecated", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
