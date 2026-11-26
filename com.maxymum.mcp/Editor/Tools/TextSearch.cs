// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Scope and run the text search behind script_find_in_file.</summary>
    /// <remarks>Scope runs on the main thread for the Package Manager. Scan reads files in parallel on pool threads with no cache.</remarks>
    [NoAutoStaticsCleanup]
    internal static class TextSearch
    {
        /// <summary>Code and other hand-written text Unity projects keep beside their scripts.</summary>
        internal static readonly string[] DefaultFileTypes = { "cs", "shader", "hlsl", "cginc", "compute", "uss", "uxml", "asmdef", "asmref" };

        /// <summary>Larger files are generated or minified, not what a code search is for.</summary>
        internal const long MaxFileBytes = 2 * 1024 * 1024;

        /// <summary>Receives the managed thread id each file is read on, for tests.</summary>
        internal static Action<int> ReadThreadForTests;

        internal static void NoteReadThread() => ReadThreadForTests?.Invoke(Thread.CurrentThread.ManagedThreadId);

        /// <summary>A searched folder with its display name and its path on disk.</summary>
        internal readonly struct Root
        {
            public readonly string Display, Physical;
            public Root(string display, string physical) { Display = display; Physical = physical; }
        }

        /// <summary>A package as <see cref="Scope"/> needs it (PackageInfo is main-thread only).</summary>
        internal readonly struct Package
        {
            public readonly string Name, ResolvedPath;
            public readonly bool ProjectOwned;
            public Package(string name, string resolvedPath, bool projectOwned) { Name = name; ResolvedPath = resolvedPath; ProjectOwned = projectOwned; }
        }

        /// <summary>List the installed packages on the main thread. Embedded and local ones are the project's own code.</summary>
        internal static List<Package> InstalledPackages() =>
            UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages()
                .Where(p => !string.IsNullOrEmpty(p.resolvedPath))
                .Select(p => new Package(p.name, p.resolvedPath,
                    p.source == UnityEditor.PackageManager.PackageSource.Embedded || p.source == UnityEditor.PackageManager.PackageSource.Local))
                .ToList();

        /// <summary>Resolve a pathGlob to the folders to read and a path filter.</summary>
        /// <remarks>No glob means Assets/ and every package the project owns. "Packages/name/..." means that package, and anything else is under Assets/.</remarks>
        internal static (List<Root> roots, Func<string, bool> filter, string error) Scope(string pathGlob, string assetsFolder, IReadOnlyList<Package> packages)
        {
            if (string.IsNullOrWhiteSpace(pathGlob))
            {
                var roots = new List<Root> { new Root("Assets", assetsFolder) };
                roots.AddRange(packages.Where(p => p.ProjectOwned).OrderBy(p => p.Name, StringComparer.Ordinal)
                    .Select(p => new Root("Packages/" + p.Name, p.ResolvedPath)));
                return (roots, null, null);
            }

            var glob = pathGlob.Replace('\\', '/').Trim('/');
            var segments = glob.Split('/');
            Root baseRoot;
            int baseSegments;
            if (string.Equals(segments[0], "Packages", StringComparison.OrdinalIgnoreCase))
            {
                if (segments.Length < 2 || IsGlob(segments[1]))
                    return (null, null, "Name the package: Packages/<package name>/… (a path under Packages/ searches that package).");
                var package = packages.FirstOrDefault(p => string.Equals(p.Name, segments[1], StringComparison.OrdinalIgnoreCase));
                if (package.Name == null)
                    return (null, null, $"No package named '{segments[1]}' is installed in this project.");
                segments[0] = "Packages";
                segments[1] = package.Name;
                baseRoot = new Root("Packages/" + package.Name, package.ResolvedPath);
                baseSegments = 2;
            }
            else
            {
                // A path without Assets/ in front is read as under it.
                if (!string.Equals(segments[0], "Assets", StringComparison.OrdinalIgnoreCase))
                    segments = new[] { "Assets" }.Concat(segments).ToArray();
                segments[0] = "Assets";
                baseRoot = new Root("Assets", assetsFolder);
                baseSegments = 1;
            }
            glob = string.Join("/", segments);

            var literal = segments.TakeWhile(s => !IsGlob(s)).ToList();
            var walkDisplay = string.Join("/", literal);
            var walkPhysical = literal.Count > baseSegments
                ? Path.Combine(baseRoot.Physical, Path.Combine(literal.Skip(baseSegments).ToArray()))
                : baseRoot.Physical;

            if (literal.Count == segments.Length)
            {
                if (Directory.Exists(walkPhysical)) return (new List<Root> { new Root(walkDisplay, walkPhysical) }, null, null);
                if (File.Exists(walkPhysical) && literal.Count > baseSegments)
                    return (new List<Root> { new Root(string.Join("/", literal.Take(literal.Count - 1)), Path.GetDirectoryName(walkPhysical)) },
                        p => string.Equals(p, glob, StringComparison.OrdinalIgnoreCase), null);
                return (null, null, $"There is no file or folder at '{glob}'.");
            }
            if (!Directory.Exists(walkPhysical))
                return (null, null, $"There is no folder at '{walkDisplay}'.");
            var matcher = GlobToRegex(glob);
            return (new List<Root> { new Root(walkDisplay, walkPhysical) }, p => matcher.IsMatch(p), null);
        }

        static bool IsGlob(string segment) => segment.IndexOfAny(new[] { '*', '?', '[' }) >= 0;

        /// <summary>Convert a path glob with *, ** and ? to an anchored, case insensitive regex.</summary>
        internal static Regex GlobToRegex(string glob)
        {
            var sb = new StringBuilder("^");
            for (int i = 0; i < glob.Length; i++)
            {
                char c = glob[i];
                if (c == '*')
                {
                    if (i + 1 < glob.Length && glob[i + 1] == '*')
                    {
                        sb.Append(".*");
                        i++;
                        // Swallow a trailing slash after ** so "Scripts/**" matches "Scripts/x".
                        if (i + 1 < glob.Length && glob[i + 1] == '/') i++;
                    }
                    else
                    {
                        sb.Append("[^/]*");
                    }
                }
                else if (c == '?')
                {
                    sb.Append("[^/]");
                }
                else
                {
                    sb.Append(Regex.Escape(c.ToString()));
                }
            }
            sb.Append('$');
            return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        /// <summary>What to look for. A literal <see cref="Query"/> unless <see cref="Regex"/> is set.</summary>
        internal sealed class Spec
        {
            public string Query;
            public Regex Regex;
            public StringComparison Comparison = StringComparison.OrdinalIgnoreCase;
            public HashSet<string> Extensions;
            public int ContextLines;
        }

        internal sealed class Hit
        {
            public string Path;
            public int Line, Column;
            public string Text;
            public List<(int line, string text)> Context;
        }

        /// <summary>Find every matching line under the roots, one hit per line, in path order.</summary>
        /// <remarks>Folders starting with '.' and junctions below a root are skipped so the walk cannot loop. It uses no Unity API.</remarks>
        internal static (List<Hit> hits, int filesSearched) Scan(IReadOnlyList<Root> roots, Func<string, bool> filter, Spec spec, CancellationToken ct)
        {
            var files = new List<(string display, string physical)>();
            foreach (var root in roots) Collect(root, filter, spec.Extensions, files, ct);
            files.Sort((a, b) => string.Compare(a.display, b.display, StringComparison.OrdinalIgnoreCase));

            var perFile = new List<Hit>[files.Count];
            try
            {
                Parallel.For(0, files.Count, new ParallelOptions { CancellationToken = ct }, i => perFile[i] = SearchFile(files[i].display, files[i].physical, spec));
            }
            catch (AggregateException ex) when (ex.InnerException is RegexMatchTimeoutException timeout)
            {
                throw timeout;
            }
            var hits = new List<Hit>();
            foreach (var list in perFile)
                if (list != null) hits.AddRange(list);
            return (hits, files.Count);
        }

        static void Collect(Root root, Func<string, bool> filter, HashSet<string> extensions, List<(string, string)> into, CancellationToken ct)
        {
            var pending = new Stack<(DirectoryInfo dir, string display)>();
            pending.Push((new DirectoryInfo(root.Physical), root.Display));
            while (pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var (dir, display) = pending.Pop();
                try
                {
                    foreach (var file in dir.EnumerateFiles())
                    {
                        var ext = file.Extension.TrimStart('.');
                        if (!extensions.Contains(ext) || file.Length > MaxFileBytes) continue;
                        var path = display + "/" + file.Name;
                        if (filter == null || filter(path)) into.Add((path, file.FullName));
                    }
                    foreach (var sub in dir.EnumerateDirectories())
                    {
                        if (sub.Name.StartsWith(".", StringComparison.Ordinal)) continue;
                        if ((sub.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        pending.Push((sub, display + "/" + sub.Name));
                    }
                }
                catch (IOException) { /* a folder vanished or is locked during the walk */ }
                catch (UnauthorizedAccessException) { }
            }
        }

        static List<Hit> SearchFile(string display, string physical, Spec spec)
        {
            NoteReadThread();
            string text;
            try { text = File.ReadAllText(physical); }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }

            List<Hit> hits = null;
            string[] lines = null;
            if (spec.Regex == null)
            {
                // The whole text is searched, and only a line holding a match is cut out of it.
                var at = text.IndexOf(spec.Query, spec.Comparison);
                int line = 1, lineStart = 0, counted = 0;
                while (at >= 0)
                {
                    for (; counted < at; counted++)
                        if (text[counted] == '\n') { line++; lineStart = counted + 1; }
                    var lineEnd = text.IndexOf('\n', at);
                    if (lineEnd < 0) lineEnd = text.Length;
                    (hits ??= new List<Hit>()).Add(new Hit
                    {
                        Path = display, Line = line, Column = at - lineStart + 1,
                        Text = text.Substring(lineStart, lineEnd - lineStart).TrimEnd('\r'),
                    });
                    if (lineEnd >= text.Length) break;
                    at = text.IndexOf(spec.Query, lineEnd + 1, spec.Comparison);
                }
            }
            else
            {
                // A pattern is matched a line at a time, so ^ and $ keep meaning a line's ends.
                lines = Lines(text);
                for (var i = 0; i < lines.Length; i++)
                {
                    var m = spec.Regex.Match(lines[i]);
                    if (m.Success) (hits ??= new List<Hit>()).Add(new Hit { Path = display, Line = i + 1, Column = m.Index + 1, Text = lines[i] });
                }
            }
            if (hits != null && spec.ContextLines > 0)
            {
                lines ??= Lines(text);
                foreach (var hit in hits)
                {
                    hit.Context = new List<(int, string)>();
                    for (var k = Math.Max(1, hit.Line - spec.ContextLines); k <= Math.Min(lines.Length, hit.Line + spec.ContextLines); k++)
                        hit.Context.Add((k, lines[k - 1]));
                }
            }
            return hits;
        }

        static string[] Lines(string text)
        {
            var lines = text.Split('\n');
            var count = lines.Length > 0 && lines[lines.Length - 1].Length == 0 && text.Length > 0 ? lines.Length - 1 : lines.Length;
            var result = new string[count];
            for (var i = 0; i < count; i++) result[i] = lines[i].TrimEnd('\r');
            return result;
        }
    }
}
