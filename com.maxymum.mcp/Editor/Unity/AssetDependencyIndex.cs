// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.IO;
using Maxymum.Mcp.Core;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Cache of every asset's direct dependencies, checked against Unity on every query.</summary>
    /// <remarks>Each query compares Unity's dependency hash per asset and rereads only where it moved. Dependencies are stored as GUIDs and resolved through <c>GetAllAssetPaths</c>, since a move keeps the referrer's hash and <c>GUIDToAssetPath</c> still answers for deleted assets. A returning GUID keeps its referrer's hash, so any new GUID bumps the generation and older entries are read again. If the check throws, the index rebuilds once, and a second failure reaches the caller.</remarks>
    [NoAutoStaticsCleanup]
    internal static class AssetDependencyIndex
    {
        sealed class Entry
        {
            public Hash128 Hash;
            public string[] Guids;      // dependencies that are project assets
            public string[] FixedPaths; // dependencies GetAllAssetPaths does not list (built-in resources)
            public int Generation;
        }

        /// <summary>Counts from the last query's check, for tests.</summary>
        internal struct Pass
        {
            public int Checked, Recomputed, Removed;
            public bool Recovered;
        }

        sealed class Snapshot
        {
            public Dictionary<string, string> PathOf;
            public List<(string guid, string path, Entry entry)> InRoots;
        }

        static readonly Dictionary<string, Entry> s_entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        static HashSet<string> s_seen;
        static int s_generation;

        internal static Pass LastPass { get; private set; }

        /// <summary>Runs during each check. A test makes it throw to exercise recovery.</summary>
        internal static Action ValidateHookForTests;

        // Kept across a domain reload

        /// <summary>Bump when the file layout changes. A file in another format is ignored.</summary>
        const int FileFormat = 1;

        /// <summary>Test override for the saved index file.</summary>
        internal static string FilePathOverrideForTests;
        static string FilePath => FilePathOverrideForTests ?? McpPaths.Temp("asset-dependency-index.bin");
        static bool s_loadAttempted;

        /// <summary>Save the index before each domain reload.</summary>
        /// <remarks>Temp survives reloads but not restarts. The next query checks loaded entries like any other, so a missed or stale save costs a reread, never a wrong answer.</remarks>
        [InitializeOnLoadMethod]
        static void SaveBeforeEachReload() => AssemblyReloadEvents.beforeAssemblyReload += Save;

        internal static void Save()
        {
            if (s_seen == null) return;
            try
            {
                var path = FilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var written = path + ".writing";
                using (var w = new BinaryWriter(File.Create(written)))
                {
                    w.Write(FileFormat);
                    w.Write(s_generation);
                    w.Write(s_seen.Count);
                    foreach (var guid in s_seen) w.Write(guid);
                    w.Write(s_entries.Count);
                    foreach (var pair in s_entries)
                    {
                        w.Write(pair.Key);
                        w.Write(pair.Value.Hash.ToString());
                        w.Write(pair.Value.Generation);
                        WriteStrings(w, pair.Value.Guids);
                        WriteStrings(w, pair.Value.FixedPaths);
                    }
                }
                if (File.Exists(path)) File.Delete(path);
                File.Move(written, path);
            }
            catch (Exception ex)
            {
                McpLogger.Warn($"[Maxymum MCP] Could not save the asset dependency index for the reload (it will be rebuilt): {ex.Message}");
            }
        }

        /// <summary>Load the saved index once per domain, on the first query.</summary>
        /// <remarks>Commits only when the whole file reads cleanly.</remarks>
        static void LoadSaved()
        {
            s_loadAttempted = true;
            var path = FilePath;
            if (!File.Exists(path)) return;
            try
            {
                using (var r = new BinaryReader(File.OpenRead(path)))
                {
                    if (r.ReadInt32() != FileFormat) return;
                    var generation = r.ReadInt32();
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    for (int i = 0, n = r.ReadInt32(); i < n; i++) seen.Add(r.ReadString());
                    var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
                    for (int i = 0, n = r.ReadInt32(); i < n; i++)
                    {
                        var guid = r.ReadString();
                        entries[guid] = new Entry
                        {
                            Hash = Hash128.Parse(r.ReadString()),
                            Generation = r.ReadInt32(),
                            Guids = ReadStrings(r),
                            FixedPaths = ReadStrings(r),
                        };
                    }
                    s_entries.Clear();
                    foreach (var pair in entries) s_entries[pair.Key] = pair.Value;
                    s_seen = seen;
                    s_generation = generation;
                }
            }
            catch (Exception ex)
            {
                Reset();
                McpLogger.Warn($"[Maxymum MCP] The saved asset dependency index could not be read (it will be rebuilt): {ex.Message}");
            }
        }

        static void WriteStrings(BinaryWriter w, string[] values)
        {
            w.Write(values.Length);
            foreach (var value in values) w.Write(value);
        }

        static string[] ReadStrings(BinaryReader r)
        {
            var count = r.ReadInt32();
            if (count < 0 || count > 1_000_000) throw new InvalidDataException("bad length " + count);
            var values = new string[count];
            for (var i = 0; i < count; i++) values[i] = r.ReadString();
            return values;
        }

        /// <summary>Reset to the state a domain reload leaves, empty with the saved file unread.</summary>
        internal static void ResetForTests()
        {
            Reset();
            s_loadAttempted = false;
        }

        static void Reset()
        {
            s_entries.Clear();
            s_seen = null;
            s_generation = 0;
        }

        /// <summary>List the project's own asset roots, <c>Assets</c> and each embedded or local package.</summary>
        /// <remarks>Installed packages are left out because they cannot reference this project's assets.</remarks>
        internal static IReadOnlyList<string> ProjectRoots()
        {
            var packages = new List<string>();
            foreach (var p in UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages())
                if (p.source == PackageSource.Embedded || p.source == PackageSource.Local)
                    packages.Add("Packages/" + p.name);
            packages.Sort(StringComparer.Ordinal);
            var roots = new List<string> { "Assets" };
            roots.AddRange(packages);
            return roots;
        }

        /// <summary>List <see cref="ProjectRoots"/> plus the installed package that holds <paramref name="path"/>, if any.</summary>
        internal static IReadOnlyList<string> ProjectRootsFor(string path)
        {
            var roots = (List<string>)ProjectRoots();
            var parts = (path ?? "").Split('/');
            if (parts.Length >= 2 && parts[0] == "Packages" && parts[1].Length > 0)
            {
                var root = "Packages/" + parts[1];
                if (!roots.Contains(root)) roots.Add(root);
            }
            return roots;
        }

        /// <summary>List every direct dependency edge under <paramref name="roots"/>, as paths.</summary>
        internal static List<(string from, string to)> Edges(IReadOnlyList<string> roots)
        {
            var snapshot = Check(roots);
            var edges = new List<(string, string)>();
            foreach (var (_, path, entry) in snapshot.InRoots)
            {
                foreach (var guid in entry.Guids)
                    if (snapshot.PathOf.TryGetValue(guid, out var to)) edges.Add((path, to));
                foreach (var to in entry.FixedPaths) edges.Add((path, to));
            }
            return edges;
        }

        /// <summary>List the assets under <paramref name="roots"/> that directly reference any target, sorted. Targets never count as referrers.</summary>
        internal static List<string> ReferrersOf(ICollection<string> targetPaths, IReadOnlyList<string> roots)
        {
            var snapshot = Check(roots);
            var targets = new HashSet<string>(StringComparer.Ordinal);
            foreach (var path in targetPaths)
            {
                var guid = AssetDatabase.AssetPathToGUID(path);
                if (!string.IsNullOrEmpty(guid) && snapshot.PathOf.ContainsKey(guid)) targets.Add(guid);
            }

            var referrers = new List<string>();
            if (targets.Count == 0) return referrers;
            foreach (var (guid, path, entry) in snapshot.InRoots)
            {
                if (targets.Contains(guid)) continue;
                foreach (var dependency in entry.Guids)
                {
                    if (!targets.Contains(dependency)) continue;
                    referrers.Add(path);
                    break;
                }
            }
            referrers.Sort(StringComparer.Ordinal);
            return referrers;
        }

        /// <summary>Collect every asset that an asset under <paramref name="roots"/> references directly.</summary>
        internal static HashSet<string> ReferencedFrom(IReadOnlyList<string> roots)
        {
            var referenced = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (_, to) in Edges(roots)) referenced.Add(to);
            return referenced;
        }

        static Snapshot Check(IReadOnlyList<string> roots)
        {
            try
            {
                return CheckOnce(roots, recovered: false);
            }
            catch (Exception ex)
            {
                McpLogger.Warn($"[Maxymum MCP] Checking the asset dependency index failed, so it is being built again: {ex.Message}");
                Reset();
                return CheckOnce(roots, recovered: true);
            }
        }

        static Snapshot CheckOnce(IReadOnlyList<string> roots, bool recovered)
        {
            if (s_seen == null && !s_loadAttempted) LoadSaved();
            var paths = AssetDatabase.GetAllAssetPaths();
            var pathOf = new Dictionary<string, string>(paths.Length, StringComparer.Ordinal);
            var guidOf = new Dictionary<string, string>(paths.Length, StringComparer.Ordinal);
            foreach (var path in paths)
            {
                var guid = AssetDatabase.AssetPathToGUID(path);
                if (string.IsNullOrEmpty(guid)) continue;
                pathOf[guid] = path;
                guidOf[path] = guid;
            }

            // A new GUID may be one an entry lost while it was missing, which no hash shows. Reread older entries.
            var appeared = s_seen == null;
            if (!appeared)
                foreach (var guid in pathOf.Keys)
                    if (!s_seen.Contains(guid)) { appeared = true; break; }
            if (appeared) s_generation++;
            s_seen = new HashSet<string>(pathOf.Keys, StringComparer.Ordinal);

            ValidateHookForTests?.Invoke();

            var pass = new Pass { Recovered = recovered };
            var inRoots = new List<(string, string, Entry)>();
            foreach (var path in paths)
            {
                if (!UnderAny(path, roots) || !guidOf.TryGetValue(path, out var guid)) continue;
                pass.Checked++;
                var hash = AssetDatabase.GetAssetDependencyHash(path);
                if (!s_entries.TryGetValue(guid, out var entry) || !hash.isValid || entry.Hash != hash || entry.Generation < s_generation)
                {
                    entry = Read(path, hash, guidOf);
                    s_entries[guid] = entry;
                    pass.Recomputed++;
                }
                inRoots.Add((guid, path, entry));
            }

            List<string> gone = null;
            foreach (var guid in s_entries.Keys)
                if (!pathOf.ContainsKey(guid)) (gone ??= new List<string>()).Add(guid);
            if (gone != null)
                foreach (var guid in gone) s_entries.Remove(guid);
            pass.Removed = gone?.Count ?? 0;

            LastPass = pass;
            return new Snapshot { PathOf = pathOf, InRoots = inRoots };
        }

        static Entry Read(string path, Hash128 hash, Dictionary<string, string> guidOf)
        {
            var guids = new List<string>();
            List<string> fixedPaths = null;
            foreach (var dependency in AssetDatabase.GetDependencies(path, false))
            {
                if (dependency == path) continue;
                if (guidOf.TryGetValue(dependency, out var guid)) guids.Add(guid);
                else (fixedPaths ??= new List<string>()).Add(dependency);
            }
            return new Entry
            {
                Hash = hash,
                Guids = guids.ToArray(),
                FixedPaths = fixedPaths?.ToArray() ?? Array.Empty<string>(),
                Generation = s_generation,
            };
        }

        static bool UnderAny(string path, IReadOnlyList<string> roots)
        {
            for (var i = 0; i < roots.Count; i++)
                if (McpPaths.IsUnderAssetFolder(path, roots[i])) return true;
            return false;
        }
    }
}
