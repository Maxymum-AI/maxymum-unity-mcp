// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// A continuation reads task.Result only after checking the task succeeded, since a cancelled task is not faulted and its Result throws.
    /// The throw goes unobserved, so the continuation's work silently does not happen.
    /// Tasks are rarely cancelled, so only a sweep of every ContinueWith finds it.
    /// </summary>
    [TestFixture]
    public class TaskContinuationSafetyTests
    {
        /// <summary>Lines after a ContinueWith to scan for the antecedent's use. A longer window reaches into the next member.</summary>
        private const int WindowLines = 20;

        [Test]
        public void NoContinuationReadsResultWithoutKnowingTheTaskSucceeded()
        {
            var root = ToolNameReferenceTests.PackageRoot();
            var editor = Path.Combine(root, "Editor");
            Assert.IsTrue(Directory.Exists(editor),
                "package sources not locatable — this guard READS source, so it asserts nothing "
                + "until it can, and a silent skip in a suite this size is a pass.");

            var offenders = new List<string>();
            var scanned = 0;

            foreach (var file in Directory.GetFiles(editor, "*.cs", SearchOption.AllDirectories))
            {
                scanned++;
                var lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                {
                    if (lines[i].IndexOf("ContinueWith", StringComparison.Ordinal) < 0) continue;

                    var end = Math.Min(lines.Length, i + WindowLines);
                    var window = string.Join("\n", Sub(lines, i, end));

                    // OnlyOnFaulted and OnlyOnRanToCompletion already settle the outcome.
                    if (window.Contains("OnlyOnFaulted") || window.Contains("OnlyOnRanToCompletion"))
                        continue;

                    var code = CodeOnly(Sub(lines, i, end));
                    if (code.IndexOf(".Result", StringComparison.Ordinal) < 0) continue;

                    if (code.Contains("IsCompletedSuccessfully") || code.Contains("IsCanceled"))
                        continue;

                    offenders.Add($"  {file.Substring(root.Length + 1)}:{i + 1} — {lines[i].Trim()}");
                }
            }

            Assert.Greater(scanned, 100,
                $"scanned only {scanned} files — the walk is broken, not the package clean.");
            CollectionAssert.IsEmpty(offenders,
                "a continuation reads .Result while checking at most IsFaulted. A CANCELLED task is "
                + "not faulted and .Result on one throws, unobserved, inside the continuation — so "
                + "the work silently does not happen. Guard with IsCompletedSuccessfully, or return "
                + "early on IsCanceled. If the task genuinely cannot be cancelled, say so with "
                + "IsCompletedSuccessfully anyway: it costs nothing and the next reader cannot "
                + "verify your claim.\n"
                + string.Join("\n", offenders));
        }

        private static string[] Sub(string[] lines, int from, int to)
        {
            var outp = new string[to - from];
            Array.Copy(lines, from, outp, 0, to - from);
            return outp;
        }

        /// <summary>Drop comment lines, which can quote the defect and trip the scan.</summary>
        private static string CodeOnly(string[] lines)
        {
            var kept = new List<string>();
            foreach (var l in lines)
            {
                var t = l.TrimStart();
                if (t.StartsWith("//", StringComparison.Ordinal)
                    || t.StartsWith("*", StringComparison.Ordinal)) continue;
                kept.Add(l);
            }
            return string.Join("\n", kept);
        }
    }
}
