// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Text;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Injects EvalGuard.Tick into every loop condition of a snippet so a hung run can be unwound.</summary>
    /// <remarks>
    /// Rewriting the condition works for a loop with no braces and keeps the edit to one span.
    /// foreach, recursion, goto loops and blocking calls are not guarded, and the editor stays blocked on them.
    /// A misparse shows as a compile error, never as changed behaviour.
    /// </remarks>
    internal static class EvalLoopGuard
    {
        // Fully qualified, so a snippet's own EvalGuard or using cannot capture the call.
        internal const string TickCall = "global::Maxymum.Mcp.Tools.EvalGuard.Tick()";

        /// <summary>Guard every while, for and do loop in the snippet and count them.</summary>
        /// <remarks>Zero is normal for an inspection snippet.</remarks>
        internal static string Instrument(string code, out int guarded)
        {
            var sb = new StringBuilder(code.Length + 64);
            guarded = 0;
            int i = 0;

            while (i < code.Length)
            {
                // Copy comments and literals unchanged, so a snippet that prints "while (true)" is untouched.
                int skipped = SkipNonCode(code, i, sb);
                if (skipped > i) { i = skipped; continue; }

                if (IsKeywordAt(code, i, "while", out var afterWhile) &&
                    TryFindOpenParen(code, afterWhile, out var openW))
                {
                    // Also guards a do loop's condition, which runs after the first pass.
                    if (RewriteCondition(code, openW, sb, i, out i)) { guarded++; continue; }
                }

                if (IsKeywordAt(code, i, "for", out var afterFor) &&
                    TryFindOpenParen(code, afterFor, out var openF))
                {
                    if (RewriteForCondition(code, openF, sb, i, out i)) { guarded++; continue; }
                }

                sb.Append(code[i]);
                i++;
            }

            return sb.ToString();
        }

        /// <summary>Copy a comment or literal at i through unchanged and return the index after it.</summary>
        private static int SkipNonCode(string s, int i, StringBuilder sb)
        {
            char c = s[i];

            if (c == '/' && i + 1 < s.Length && s[i + 1] == '/')
            {
                while (i < s.Length && s[i] != '\n') sb.Append(s[i++]);
                return i;
            }

            if (c == '/' && i + 1 < s.Length && s[i + 1] == '*')
            {
                sb.Append(s[i++]).Append(s[i++]);
                while (i < s.Length && !(s[i] == '*' && i + 1 < s.Length && s[i + 1] == '/')) sb.Append(s[i++]);
                if (i < s.Length) { sb.Append(s[i++]); if (i < s.Length) sb.Append(s[i++]); }
                return i;
            }

            // Verbatim strings escape a quote with "", not a backslash.
            bool verbatim = c == '@' && i + 1 < s.Length && s[i + 1] == '"';
            bool interpVerbatim = c == '$' && i + 2 < s.Length && s[i + 1] == '@' && s[i + 2] == '"';
            if (verbatim || interpVerbatim)
            {
                int prefix = verbatim ? 2 : 3;
                for (int k = 0; k < prefix; k++) sb.Append(s[i++]);
                while (i < s.Length)
                {
                    if (s[i] == '"')
                    {
                        if (i + 1 < s.Length && s[i + 1] == '"') { sb.Append(s[i++]).Append(s[i++]); continue; }
                        sb.Append(s[i++]);
                        return i;
                    }
                    sb.Append(s[i++]);
                }
                return i;
            }

            // An interpolation hole is copied as text, so a loop inside one goes unguarded but never breaks the rewrite.
            bool interp = c == '$' && i + 1 < s.Length && s[i + 1] == '"';
            if (c == '"' || interp)
            {
                if (interp) sb.Append(s[i++]);
                sb.Append(s[i++]);
                while (i < s.Length)
                {
                    if (s[i] == '\\' && i + 1 < s.Length) { sb.Append(s[i++]).Append(s[i++]); continue; }
                    if (s[i] == '"') { sb.Append(s[i++]); return i; }
                    sb.Append(s[i++]);
                }
                return i;
            }

            if (c == '\'')
            {
                sb.Append(s[i++]);
                while (i < s.Length)
                {
                    if (s[i] == '\\' && i + 1 < s.Length) { sb.Append(s[i++]).Append(s[i++]); continue; }
                    if (s[i] == '\'') { sb.Append(s[i++]); return i; }
                    sb.Append(s[i++]);
                }
                return i;
            }

            return i;
        }

        /// <summary>Check that word sits at i as a whole token, so foreach never matches for.</summary>
        private static bool IsKeywordAt(string s, int i, string word, out int after)
        {
            after = i + word.Length;
            if (after > s.Length) return false;
            if (string.CompareOrdinal(s, i, word, 0, word.Length) != 0) return false;
            if (i > 0 && IsIdentChar(s[i - 1])) return false;
            if (after < s.Length && IsIdentChar(s[after])) return false;
            return true;
        }

        private static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '@';

        /// <summary>Find the opening parenthesis after a keyword, skipping whitespace.</summary>
        private static bool TryFindOpenParen(string s, int from, out int open)
        {
            int j = from;
            while (j < s.Length && char.IsWhiteSpace(s[j])) j++;
            open = j;
            return j < s.Length && s[j] == '(';
        }

        /// <summary>Rewrite while (COND) as while (Tick() &amp;&amp; (COND)).</summary>
        private static bool RewriteCondition(string s, int open, StringBuilder sb, int keywordStart, out int next)
        {
            next = keywordStart;
            if (!TryMatchParen(s, open, out var close)) return false;

            sb.Append(s, keywordStart, open - keywordStart);      // the keyword and its spacing
            sb.Append('(').Append(TickCall).Append(" && (");
            sb.Append(s, open + 1, close - open - 1);             // the original condition, verbatim
            sb.Append("))");
            next = close + 1;
            return true;
        }

        /// <summary>Insert Tick into the condition clause of a for header, including the empty one in for (;;).</summary>
        private static bool RewriteForCondition(string s, int open, StringBuilder sb, int keywordStart, out int next)
        {
            next = keywordStart;
            if (!TryMatchParen(s, open, out var close)) return false;

            // Track depth so a semicolon inside a lambda or indexer is not taken for the loop's own.
            int depth = 0, first = -1, second = -1;
            for (int k = open + 1; k < close; k++)
            {
                char c = s[k];
                if (c == '(' || c == '[' || c == '{') depth++;
                else if (c == ')' || c == ']' || c == '}') depth--;
                else if (c == ';' && depth == 0)
                {
                    if (first < 0) first = k;
                    else if (second < 0) { second = k; break; }
                }
            }
            if (first < 0 || second < 0) return false;   // A malformed header stays as written.

            var cond = s.Substring(first + 1, second - first - 1).Trim();

            sb.Append(s, keywordStart, open - keywordStart);
            sb.Append('(');
            sb.Append(s, open + 1, first - open);                        // init, including its `;`
            sb.Append(' ').Append(TickCall);
            if (cond.Length > 0) sb.Append(" && (").Append(cond).Append(')');
            sb.Append(s, second, close - second);                        // `;` iter
            sb.Append(')');
            next = close + 1;
            return true;
        }

        /// <summary>Find the ) that matches the ( at open, skipping literals and comments.</summary>
        private static bool TryMatchParen(string s, int open, out int close)
        {
            close = -1;
            var sink = new StringBuilder();
            int depth = 0;
            int i = open;
            while (i < s.Length)
            {
                int skipped = SkipNonCode(s, i, sink);
                if (skipped > i) { i = skipped; continue; }

                if (s[i] == '(') depth++;
                else if (s[i] == ')')
                {
                    depth--;
                    if (depth == 0) { close = i; return true; }
                }
                i++;
            }
            return false;
        }
    }
}
