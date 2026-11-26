// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Text;

namespace Maxymum.Mcp.Tools
{
    /// <summary>
    /// Bounds the log lines <c>script_evaluate</c> sends back. It keeps the first and last lines, counts what
    /// is left out between them, and keeps the error lines from that gap.
    /// </summary>
    /// <remarks>
    /// A snippet answers with <c>return</c>, so real log output is a few lines. The budget of 4,000 characters
    /// at each end plus 4,000 of error lines returns such output unchanged and keeps the worst case near
    /// 12,000 characters. Every line also reaches the Unity Console, so nothing is lost.
    /// </remarks>
    internal static class EvalLogOutput
    {
        internal const string LogTag = "LOG";
        internal const string WarningTag = "WRN";
        internal const string ErrorTag = "ERR";

        /// <summary>Characters of lines kept from the start, when the whole output is over budget.</summary>
        internal const int HeadChars = 4000;
        /// <summary>Characters of lines kept from the end.</summary>
        internal const int TailChars = 4000;
        /// <summary>Characters of error lines kept from the part left out.</summary>
        internal const int GapErrorChars = 4000;
        /// <summary>Longest single line kept whole once the output is shortened. A longer one keeps its start and says how much was cut.</summary>
        internal const int MaxLineChars = 1000;

        internal static int Budget => HeadChars + TailChars;

        /// <summary>One captured line, with its tag and the logged text.</summary>
        internal readonly struct Line
        {
            public readonly string Tag;
            public readonly string Text;
            public Line(string tag, string text) { Tag = tag; Text = text ?? ""; }
            public override string ToString() => "[" + Tag + "] " + Text;
            public bool IsError => Tag == ErrorTag;
        }

        /// <summary>The bounded output and how many lines were left out of it.</summary>
        internal readonly struct Bounded
        {
            public readonly string Text;
            public readonly int TotalLines;
            public readonly int OmittedLines;
            public Bounded(string text, int total, int omitted) { Text = text; TotalLines = total; OmittedLines = omitted; }
        }

        /// <summary>
        /// Bound the output to one string. Output that fits in <see cref="Budget"/> is returned unchanged. Otherwise
        /// it keeps the first and last lines that fit their share, one line saying what was left out between them,
        /// and the error lines from that gap.
        /// </summary>
        internal static Bounded Bound(IReadOnlyList<Line> lines)
        {
            var whole = Join(lines, 0, lines.Count);
            if (whole.Length <= Budget) return new Bounded(whole, lines.Count, 0);

            // With a few very long lines, shortening each one may be enough, and then no line is left out.
            var clippedAll = new StringBuilder();
            for (int i = 0; i < lines.Count && clippedAll.Length <= Budget; i++)
                clippedAll.Append(i > 0 ? "\n" : "").Append(Clip(lines[i]));
            if (clippedAll.Length <= Budget) return new Bounded(clippedAll.ToString(), lines.Count, 0);

            // The head takes lines from the start while they fit, and always at least one.
            int headEnd = 0, used = 0;
            while (headEnd < lines.Count)
            {
                var len = Clip(lines[headEnd]).Length + 1;
                if (headEnd > 0 && used + len > HeadChars) break;
                used += len;
                headEnd++;
            }

            // The tail takes lines from the end while they fit, and never reaches back into the head.
            int tailStart = lines.Count;
            used = 0;
            while (tailStart > headEnd)
            {
                var len = Clip(lines[tailStart - 1]).Length + 1;
                if (tailStart < lines.Count && used + len > TailChars) break;
                used += len;
                tailStart--;
            }

            var sb = new StringBuilder();
            for (int i = 0; i < headEnd; i++) sb.Append(Clip(lines[i])).Append('\n');

            if (tailStart > headEnd)
            {
                // Count the gap by tag and keep its error lines while they fit.
                int logs = 0, warnings = 0, errors = 0, errorsKept = 0, errorChars = 0;
                var keptErrors = new List<string>();
                for (int i = headEnd; i < tailStart; i++)
                {
                    var line = lines[i];
                    if (line.IsError)
                    {
                        errors++;
                        var clipped = Clip(line);
                        if (errorChars + clipped.Length + 1 <= GapErrorChars)
                        {
                            keptErrors.Add(clipped);
                            errorChars += clipped.Length + 1;
                            errorsKept++;
                        }
                    }
                    else if (line.Tag == WarningTag) warnings++;
                    else logs++;
                }

                sb.Append(GapLine(tailStart - headEnd, logs, warnings, errors, errorsKept)).Append('\n');
                foreach (var e in keptErrors) sb.Append(e).Append('\n');
            }

            for (int i = tailStart; i < lines.Count; i++) sb.Append(Clip(lines[i])).Append('\n');

            sb.Length--; // the last newline
            var omitted = tailStart - headEnd;
            return new Bounded(sb.ToString(), lines.Count, omitted);
        }

        /// <summary>
        /// Build the line that stands in for the part left out. It counts every kind of line in the gap, so no
        /// error goes unmentioned when more exist than fit.
        /// </summary>
        internal static string GapLine(int gapLines, int logs, int warnings, int errors, int errorsKept)
        {
            var kinds = new List<string>();
            if (logs > 0) kinds.Add(Plural(logs, "log line"));
            if (warnings > 0) kinds.Add(Plural(warnings, "warning"));
            if (errors > 0) kinds.Add(Plural(errors, "error"));

            var text = "[... " + Plural(gapLines, "line") + " left out here (" + string.Join(", ", kinds) + ")";
            if (errors > 0)
                text += errorsKept == errors
                    ? (errors == 1 ? "; the error is" : "; all " + errors + " errors are") + " shown below"
                    : "; the first " + errorsKept + " of the " + errors + " errors are shown below";
            return text + ". Every line was also written to the Unity Console. ...]";
        }

        static string Plural(int n, string noun) => n + " " + noun + (n == 1 ? "" : "s");

        static string Join(IReadOnlyList<Line> lines, int from, int to)
        {
            var sb = new StringBuilder();
            for (int i = from; i < to; i++)
            {
                if (i > from) sb.Append('\n');
                sb.Append(lines[i].ToString());
            }
            return sb.ToString();
        }

        /// <summary>Shorten a line to <see cref="MaxLineChars"/> and say how much was cut.</summary>
        internal static string Clip(Line line)
        {
            var s = line.ToString();
            if (s.Length <= MaxLineChars) return s;
            return s.Substring(0, MaxLineChars) + " [... " + (s.Length - MaxLineChars) + " more characters]";
        }
    }
}
