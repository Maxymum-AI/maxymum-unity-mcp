// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Maxymum.Mcp.Editor
{
    /// <summary>
    /// Suggests tools for a name that matches none. It ranks the same name in our spelling first, then tools
    /// holding every word of the request, then names a small edit away. The caller passes only names the
    /// requester can call, so a hidden tool is never named.
    /// </summary>
    internal static class ToolNameSuggester
    {
        internal const int MaxSuggestions = 5;

        /// <summary>Spell a requested name the way tool names are spelled.</summary>
        internal static string Normalize(string requested)
        {
            if (string.IsNullOrWhiteSpace(requested)) return "";
            var s = Regex.Replace(requested.Trim(), @"^mcp__[^_]+(?:_[^_]+)*?__", "");
            s = Regex.Replace(s, @"(?<=[a-z0-9])(?=[A-Z])", "_");
            s = Regex.Replace(s, @"[\s\-\.\/]+", "_");
            s = Regex.Replace(s.ToLowerInvariant(), "_+", "_").Trim('_');
            return s;
        }

        /// <summary>Suggest up to <see cref="MaxSuggestions"/> names, best first, and count the tools that matched every word.</summary>
        internal static (IReadOnlyList<string> names, int wordMatches) Suggest(string requested, IEnumerable<string> known)
        {
            var names = known.Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.Ordinal).ToList();
            var wanted = Normalize(requested);
            if (wanted.Length == 0) return (Array.Empty<string>(), 0);
            if (names.Contains(wanted)) return (new[] { wanted }, 0);
            // game_object_destroy has one split too many, so also compare without underscores.
            var squashed = wanted.Replace("_", "");
            var sameLetters = names.Where(n => n.Replace("_", "") == squashed).ToList();
            if (sameLetters.Count > 0) return (sameLetters.Take(MaxSuggestions).ToList(), 0);

            var words = wanted.Split('_').Where(w => w.Length > 0).ToArray();
            var byWords = names
                .Select(n => (name: n, parts: n.Split('_')))
                .Where(x => words.All(w => x.parts.Any(p => p == w || (w.Length >= 3 && p.StartsWith(w, StringComparison.Ordinal)))))
                .OrderBy(x => x.parts.Length - words.Length)
                .ThenBy(x => x.name, StringComparer.Ordinal)
                .Select(x => x.name)
                .ToList();

            var limit = Math.Max(2, wanted.Length / 5);
            var byDistance = names
                .Select(n => (name: n, d: Distance(wanted, n)))
                .Where(x => x.d <= limit)
                .OrderBy(x => x.d).ThenBy(x => x.name, StringComparer.Ordinal)
                .Select(x => x.name);

            var result = byWords.Take(MaxSuggestions).Concat(byDistance)
                .Distinct(StringComparer.Ordinal).Take(MaxSuggestions).ToList();
            return (result, byWords.Count);
        }

        /// <summary>Build the sentence appended to an unknown tool error.</summary>
        internal static string DidYouMean(string requested, IEnumerable<string> known)
        {
            var (names, wordMatches) = Suggest(requested, known);
            if (names.Count == 0) return "";
            var sb = new StringBuilder(" Did you mean ");
            sb.Append(names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " or " + names.Last());
            sb.Append('?');
            var more = wordMatches - names.Count(n => ContainsAllWords(n, Normalize(requested)));
            if (more > 0)
                sb.Append($" ({more} more tool{(more == 1 ? "" : "s")} contain '{Normalize(requested).Replace('_', ' ')}'.)");
            sb.Append(" Tool names are lower_snake_case and matched exactly.");
            return sb.ToString();
        }

        static bool ContainsAllWords(string name, string wanted)
        {
            var parts = name.Split('_');
            return wanted.Split('_').All(w => parts.Any(p => p == w || (w.Length >= 3 && p.StartsWith(w, StringComparison.Ordinal))));
        }

        /// <summary>Compute the Levenshtein distance.</summary>
        internal static int Distance(string a, string b)
        {
            var prev = new int[b.Length + 1];
            var cur = new int[b.Length + 1];
            for (var j = 0; j <= b.Length; j++) prev[j] = j;
            for (var i = 1; i <= a.Length; i++)
            {
                cur[0] = i;
                for (var j = 1; j <= b.Length; j++)
                    cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                (prev, cur) = (cur, prev);
            }
            return prev[b.Length];
        }
    }
}
