// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    internal static partial class ProfilerTools
    {
        // Memory snapshot reading
        // A .snap can run to gigabytes, so every call opens it, answers one question and closes it. PackedMemorySnapshot.Load reads only the columns a query touches, so opening it per call is cheap.
        // PackedMemorySnapshot is obsolete but the only public reader of the format, and it reads the version 19 files current captures write. If Unity removes it, gate this file with a versionDefine.

        public enum MemorySnapshotView { Summary, Types, Objects, Areas, Roots }
        public enum MemorySnapshotSort { Bytes, Count, Name }

        internal const int MaxSnapshotPage = 500;

        [McpTool("Read a memory snapshot (.snap) one question at a time — it is never returned whole. " +
                 "view=summary (default): totals and the 5 biggest native types and areas. " +
                 "view=types: native objects grouped by type. view=objects: individual native objects (textures, meshes, …); " +
                 "type narrows to one native type. view=areas: tracked native memory by area (Managers, Objects, …). " +
                 "view=roots: that memory by owner. search filters rows by name (case-insensitive substring); " +
                 "page with offset/limit, totalCount/truncated say whether more rows exist. " +
                 "comparePath = an EARLIER snapshot: types/areas/summary then show what grew or shrank since it.")]
        public static object ReadMemorySnapshot(
            [McpDescription(".snap path, absolute or relative to the project root (captures default to MemoryCaptures/).")] string path,
            [McpDescription("What to list")] MemorySnapshotView view = MemorySnapshotView.Summary,
            [McpDescription("Case-insensitive substring over the row's name (type, object, area or owner).")] string search = null,
            [McpDescription("view=objects only: exact native type name, e.g. 'Texture2D'.")] string type = null,
            [McpDescription("Sort order; with comparePath, Bytes sorts by the size of the change.")] MemorySnapshotSort sortBy = MemorySnapshotSort.Bytes,
            [McpDescription("Rows to skip (pagination)")] int offset = 0,
            [McpDescription("Max rows to return")] [McpRange(1, MaxSnapshotPage)] int limit = 50,
            [McpDescription("An EARLIER .snap to diff against (views summary, types, areas).")] string comparePath = null,
            [McpDescription("view=summary only: also total the managed heap. Reads every heap section — seconds on a large snapshot.")] bool managedHeap = false)
        {
            if (offset < 0)
                return ToolError.InvalidArgument("offset", offset, hint: "offset counts rows to skip, so it must be 0 or more.");
            if (limit < 1 || limit > MaxSnapshotPage)
                return ToolError.InvalidArgument("limit", limit, hint: $"limit must be 1–{MaxSnapshotPage}; page with offset instead.");
            if (comparePath != null && (view == MemorySnapshotView.Objects || view == MemorySnapshotView.Roots))
                return ToolError.InvalidArgument($"comparePath works with views summary, types and areas, not {view.ToString().ToLowerInvariant()}.",
                    hint: "objects and owners cannot be matched one-to-one across two captures; compare types or areas, then list objects of the type that grew.");
            if (type != null && view != MemorySnapshotView.Objects)
                return ToolError.InvalidArgument("type narrows view=objects only.", hint: "use search to filter other views by name.");

            var current = LoadSnapshotTables(path, out var error);
            if (current == null) return error;
            SnapshotTables baseline = null;
            if (comparePath != null)
            {
                baseline = LoadSnapshotTables(comparePath, out error);
                if (baseline == null) return error;
            }

            switch (view)
            {
                case MemorySnapshotView.Types:
                    return baseline == null
                        ? (object)Page(TypeRows(current), r => r.type, search, sortBy, offset, limit)
                        : Page(Deltas(TypeTotals(baseline), TypeTotals(current)), r => r.name, search, sortBy, offset, limit, TypeDelta);
                case MemorySnapshotView.Areas:
                    return baseline == null
                        ? (object)Page(AreaRows(current), r => r.area, search, sortBy, offset, limit)
                        : Page(Deltas(AreaTotals(baseline), AreaTotals(current)), r => r.name, search, sortBy, offset, limit, AreaDelta);
                case MemorySnapshotView.Objects:
                {
                    var rows = ObjectRows(current, type);
                    if (rows == null)
                        return ToolError.NotFound("native type", type,
                            hint: "type is the exact native type name as view=types lists it, e.g. 'Texture2D'.");
                    return Page(rows, r => r.name, search, sortBy, offset, limit);
                }
                case MemorySnapshotView.Roots:
                    return Page(RootRows(current), r => r.area + " " + r.owner, search, sortBy, offset, limit);
                default:
                    return Summary(current, baseline, managedHeap ? path : null);
            }
        }

        // Reading

        /// <summary>The columns every view is built from, read once per call.</summary>
        internal sealed class SnapshotTables
        {
            public string Path;
            public DateTime RecordedUtc;
            public uint FormatVersion;
            public string CaptureFlags;
            public string Description;
            public string[] ObjectNames = new string[0];
            public long[] ObjectBytes = new long[0];
            public int[] ObjectTypes = new int[0];
            public bool[] ObjectIsAsset = new bool[0];
            public string[] TypeNames = new string[0];
            public string[] RootAreas = new string[0];
            public string[] RootOwners = new string[0];
            public long[] RootBytes = new long[0];
            public long GcHandles, ManagedTypes, NativeAllocations, ManagedHeapSections;
        }

        internal static string ResolveSnapshotPath(string path) =>
            System.IO.Path.IsPathRooted(path)
                ? path
                : System.IO.Path.GetFullPath(System.IO.Path.Combine(McpPaths.ProjectRoot, path));

        static SnapshotTables LoadSnapshotTables(string path, out McpToolResult error)
        {
            error = null;
            if (string.IsNullOrEmpty(path))
            {
                error = ToolError.InvalidArgument("path", path, hint: "give the .snap path profiler_take_memory_snapshot returned.");
                return null;
            }
            var resolved = ResolveSnapshotPath(path);
            if (!System.IO.File.Exists(resolved))
            {
                error = ToolError.FileNotFound(resolved);
                return null;
            }
#pragma warning disable 618 // the only public reader of the format; see the header comment
            UnityEditor.Profiling.Memory.Experimental.PackedMemorySnapshot snapshot;
            try { snapshot = UnityEditor.Profiling.Memory.Experimental.PackedMemorySnapshot.Load(resolved); }
            catch (Exception e)
            {
                // A non snapshot file throws "Corrupted head signature", a truncated one "Corrupted tail signature".
                error = McpToolResult.Error($"Could not read '{resolved}' as a memory snapshot: {e.Message}", kind: "LoadFailed");
                return null;
            }
            if (snapshot == null)
            {
                error = McpToolResult.Error($"Could not read '{resolved}' as a memory snapshot.", kind: "LoadFailed");
                return null;
            }
            try
            {
                var t = new SnapshotTables
                {
                    Path = resolved,
                    RecordedUtc = snapshot.recordDate.ToUniversalTime(),
                    FormatVersion = snapshot.version,
                    CaptureFlags = snapshot.captureFlags.ToString(),
                    Description = snapshot.metadata?.Description,
                    GcHandles = snapshot.gcHandles.GetNumEntries(),
                    ManagedTypes = snapshot.typeDescriptions.GetNumEntries(),
                    NativeAllocations = snapshot.nativeAllocations.GetNumEntries(),
                    ManagedHeapSections = snapshot.managedHeapSections.GetNumEntries(),
                };

                var objects = snapshot.nativeObjects;
                uint n = objects.GetNumEntries();
                t.ObjectNames = Read(objects.objectName, n);
                t.ObjectBytes = Array.ConvertAll(Read(objects.size, n), v => (long)v);
                t.ObjectTypes = Read(objects.nativeTypeArrayIndex, n);
                t.ObjectIsAsset = Array.ConvertAll(Read(objects.flags, n),
                    f => (f & UnityEditor.Profiling.Memory.Experimental.ObjectFlags.IsPersistent) != 0);
                t.TypeNames = Read(snapshot.nativeTypes.typeName, snapshot.nativeTypes.GetNumEntries());

                var roots = snapshot.nativeRootReferences;
                uint r = roots.GetNumEntries();
                t.RootAreas = Read(roots.areaName, r);
                t.RootOwners = Read(roots.objectName, r);
                t.RootBytes = Array.ConvertAll(Read(roots.accumulatedSize, r), v => (long)v);
                return t;
            }
            finally { snapshot.Dispose(); }
        }

        static T[] Read<T>(UnityEditor.Profiling.Memory.Experimental.ArrayEntries<T> column, uint count)
        {
            var values = new T[count];
            if (count > 0) column.GetEntries(0, count, ref values);
            return values;
        }

        /// <summary>Sum the managed heap. It is separate because copying every section takes seconds on a large heap.</summary>
        static (long sections, long bytes) ReadManagedHeap(string path)
        {
            var snapshot = UnityEditor.Profiling.Memory.Experimental.PackedMemorySnapshot.Load(ResolveSnapshotPath(path));
            try
            {
                var sections = snapshot.managedHeapSections;
                uint n = sections.GetNumEntries();
                long total = 0;
                var one = new byte[1][];
                for (uint i = 0; i < n; i++)
                {
                    sections.bytes.GetEntries(i, 1, ref one);
                    total += one[0]?.LongLength ?? 0;
                }
                return (n, total);
            }
            finally { snapshot.Dispose(); }
        }
#pragma warning restore 618

        // Rows

        internal static string TypeNameOf(SnapshotTables t, int index) =>
            index >= 0 && index < t.TypeNames.Length ? t.TypeNames[index] : "(unknown type)";

        internal static Dictionary<string, (long count, long bytes)> TypeTotals(SnapshotTables t)
        {
            var totals = new Dictionary<string, (long count, long bytes)>();
            for (int i = 0; i < t.ObjectBytes.Length; i++)
            {
                var name = TypeNameOf(t, t.ObjectTypes[i]);
                totals.TryGetValue(name, out var e);
                totals[name] = (e.count + 1, e.bytes + t.ObjectBytes[i]);
            }
            return totals;
        }

        internal static Dictionary<string, (long count, long bytes)> AreaTotals(SnapshotTables t)
        {
            var totals = new Dictionary<string, (long count, long bytes)>();
            for (int i = 0; i < t.RootBytes.Length; i++)
            {
                var name = string.IsNullOrEmpty(t.RootAreas[i]) ? "(no area)" : t.RootAreas[i];
                totals.TryGetValue(name, out var e);
                totals[name] = (e.count + 1, e.bytes + t.RootBytes[i]);
            }
            return totals;
        }

        internal sealed class TypeRow : IRankedRow { public string type; public long count, bytes;
            string IRankedRow.SortName => type; long IRankedRow.SortCount => count; long IRankedRow.SortBytes => bytes; }
        internal sealed class AreaRow : IRankedRow { public string area; public long owners, bytes;
            string IRankedRow.SortName => area; long IRankedRow.SortCount => owners; long IRankedRow.SortBytes => bytes; }
        internal sealed class ObjectRow : IRankedRow { public string name, type; public long bytes; public bool asset;
            string IRankedRow.SortName => name; long IRankedRow.SortCount => 1; long IRankedRow.SortBytes => bytes; }
        internal sealed class RootRow : IRankedRow { public string area, owner; public long bytes;
            string IRankedRow.SortName => owner; long IRankedRow.SortCount => 1; long IRankedRow.SortBytes => bytes; }
        internal sealed class DeltaRow : IRankedRow
        {
            public string name;
            public long countBefore, countAfter, countDelta, bytesBefore, bytesAfter, bytesDelta;
            string IRankedRow.SortName => name;
            long IRankedRow.SortCount => Math.Abs(countDelta);
            long IRankedRow.SortBytes => Math.Abs(bytesDelta);
        }

        internal interface IRankedRow { string SortName { get; } long SortCount { get; } long SortBytes { get; } }

        internal static List<TypeRow> TypeRows(SnapshotTables t) =>
            TypeTotals(t).Select(kv => new TypeRow { type = kv.Key, count = kv.Value.count, bytes = kv.Value.bytes }).ToList();

        internal static List<AreaRow> AreaRows(SnapshotTables t) =>
            AreaTotals(t).Select(kv => new AreaRow { area = kv.Key, owners = kv.Value.count, bytes = kv.Value.bytes }).ToList();

        /// <summary>List the objects of one type, or every object when type is null.</summary>
        /// <remarks>A null result means the snapshot has no such type, which differs from no match.</remarks>
        internal static List<ObjectRow> ObjectRows(SnapshotTables t, string type)
        {
            int typeIndex = -1;
            if (type != null)
            {
                typeIndex = Array.FindIndex(t.TypeNames, n => string.Equals(n, type, StringComparison.OrdinalIgnoreCase));
                if (typeIndex < 0) return null;
            }
            var rows = new List<ObjectRow>();
            for (int i = 0; i < t.ObjectBytes.Length; i++)
            {
                if (typeIndex >= 0 && t.ObjectTypes[i] != typeIndex) continue;
                rows.Add(new ObjectRow
                {
                    name = string.IsNullOrEmpty(t.ObjectNames[i]) ? "(unnamed)" : t.ObjectNames[i],
                    type = TypeNameOf(t, t.ObjectTypes[i]),
                    bytes = t.ObjectBytes[i],
                    asset = t.ObjectIsAsset[i],
                });
            }
            return rows;
        }

        internal static List<RootRow> RootRows(SnapshotTables t)
        {
            var rows = new List<RootRow>(t.RootBytes.Length);
            for (int i = 0; i < t.RootBytes.Length; i++)
                rows.Add(new RootRow
                {
                    area = string.IsNullOrEmpty(t.RootAreas[i]) ? "(no area)" : t.RootAreas[i],
                    owner = string.IsNullOrEmpty(t.RootOwners[i]) ? "(unnamed)" : t.RootOwners[i],
                    bytes = t.RootBytes[i],
                });
            return rows;
        }

        /// <summary>List every name whose count or bytes changed between two snapshots. A name only in the earlier one has countAfter 0.</summary>
        internal static List<DeltaRow> Deltas(Dictionary<string, (long count, long bytes)> before,
                                              Dictionary<string, (long count, long bytes)> after)
        {
            var rows = new List<DeltaRow>();
            foreach (var name in before.Keys.Union(after.Keys))
            {
                before.TryGetValue(name, out var b);
                after.TryGetValue(name, out var a);
                if (a.count == b.count && a.bytes == b.bytes) continue;
                rows.Add(new DeltaRow
                {
                    name = name,
                    countBefore = b.count, countAfter = a.count, countDelta = a.count - b.count,
                    bytesBefore = b.bytes, bytesAfter = a.bytes, bytesDelta = a.bytes - b.bytes,
                });
            }
            return rows;
        }

        /// <summary>Shape a compared type row under the type key the uncompared view uses.</summary>
        internal static object TypeDelta(DeltaRow d) => new
        {
            type = d.name, d.countBefore, d.countAfter, d.countDelta, d.bytesBefore, d.bytesAfter, d.bytesDelta,
        };

        /// <summary>Shape a compared area row with the area key and owners counts the uncompared view uses.</summary>
        internal static object AreaDelta(DeltaRow d) => new
        {
            area = d.name, ownersBefore = d.countBefore, ownersAfter = d.countAfter, ownersDelta = d.countDelta,
            d.bytesBefore, d.bytesAfter, d.bytesDelta,
        };

        /// <summary>Return one page of rows, shaped by shape when given.</summary>
        internal static object Page<T>(IEnumerable<T> rows, Func<T, string> searchText, string search,
            MemorySnapshotSort sortBy, int offset, int limit, Func<T, object> shape = null) where T : IRankedRow
        {
            var matching = string.IsNullOrEmpty(search)
                ? rows.ToList()
                : rows.Where(r => (searchText(r) ?? "").IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            // Name ties break every order, so the same query always pages the same way.
            IOrderedEnumerable<T> ordered = sortBy switch
            {
                MemorySnapshotSort.Name => matching.OrderBy(r => r.SortName, StringComparer.OrdinalIgnoreCase),
                MemorySnapshotSort.Count => matching.OrderByDescending(r => r.SortCount).ThenByDescending(r => r.SortBytes),
                _ => matching.OrderByDescending(r => r.SortBytes).ThenByDescending(r => r.SortCount),
            };
            var items = ordered.ThenBy(r => r.SortName, StringComparer.Ordinal).Skip(offset).Take(limit).ToList();
            return new
            {
                totalCount = matching.Count,
                offset,
                returned = items.Count,
                truncated = offset + items.Count < matching.Count,
                items = shape == null ? (object)items : items.Select(shape).ToList(),
            };
        }

        // Summary

        const int SummaryTop = 5;

        static object Summary(SnapshotTables t, SnapshotTables baseline, string managedHeapPath)
        {
            object heap = null;
            if (managedHeapPath != null)
            {
                var (sections, bytes) = ReadManagedHeap(managedHeapPath);
                heap = new { sections, bytes };
            }

            object compare = null;
            if (baseline != null)
            {
                compare = new
                {
                    baselinePath = baseline.Path,
                    baselineRecordedUtc = baseline.RecordedUtc.ToString("o"),
                    nativeObjectsDelta = t.ObjectBytes.Length - baseline.ObjectBytes.Length,
                    nativeObjectBytesDelta = t.ObjectBytes.Sum() - baseline.ObjectBytes.Sum(),
                    trackedNativeBytesDelta = t.RootBytes.Sum() - baseline.RootBytes.Sum(),
                    typesThatChangedMost = Deltas(TypeTotals(baseline), TypeTotals(t))
                        .OrderByDescending(d => Math.Abs(d.bytesDelta)).Take(SummaryTop).Select(TypeDelta).ToList(),
                    areasThatChangedMost = Deltas(AreaTotals(baseline), AreaTotals(t))
                        .OrderByDescending(d => Math.Abs(d.bytesDelta)).Take(SummaryTop).Select(AreaDelta).ToList(),
                };
            }

            return new
            {
                path = t.Path,
                recordedUtc = t.RecordedUtc.ToString("o"),
                formatVersion = t.FormatVersion,
                captureFlags = t.CaptureFlags,
                description = string.IsNullOrEmpty(t.Description) ? null : t.Description,
                // Count only types with objects, as view=types lists them. The snapshot also defines types with no instance.
                nativeObjects = new { count = t.ObjectBytes.Length, bytes = t.ObjectBytes.Sum(), types = TypeTotals(t).Count },
                trackedNativeMemory = new { owners = t.RootBytes.Length, bytes = t.RootBytes.Sum() },
                managedHeapSections = t.ManagedHeapSections,
                managedHeap = heap,
                gcHandles = t.GcHandles,
                managedTypes = t.ManagedTypes,
                nativeAllocations = t.NativeAllocations,
                biggestTypes = TypeRows(t).OrderByDescending(r => r.bytes).Take(SummaryTop).ToList(),
                biggestAreas = AreaRows(t).OrderByDescending(r => r.bytes).Take(SummaryTop).ToList(),
                compare,
                note = "Drill in with view=types / objects (type='Texture2D') / areas / roots, search and offset/limit." +
                       (t.RootBytes.Length == 0 ? " No tracked native memory: this capture was taken without native allocations." : ""),
            };
        }
    }
}
