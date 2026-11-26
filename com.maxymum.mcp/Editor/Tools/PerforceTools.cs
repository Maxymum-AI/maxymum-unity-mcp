// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Maxymum.Mcp;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    /// <summary>
    /// Read the user's Perforce workspace through the p4 command line client.
    /// Unity's version control provider cannot read a diff, a past revision or the history, so these tools cover that.
    /// The connection is Unity's Perforce settings while that mode is on, else p4's own. No password is handled here.
    /// Paths in and out are relative to the project folder.
    /// </summary>
    [McpToolGroup("Perforce")]
    // Only the test seams below are static state, and a test sets and clears them around itself.
    [NoAutoStaticsCleanup]
    internal static class PerforceTools
    {
        // p4 status walks the workspace on disk, which is slow on a big project. The limit stops a stuck p4 from holding the call forever.
        private const int P4TimeoutMs = 60_000;
        private const int MaxOutputChars = 100_000;

        /// <summary>Project folder the tools run in under test.</summary>
        internal static string ProjectRootOverrideForTests;
        /// <summary>p4 executable run under test in place of the one on PATH.</summary>
        internal static string ExecutableOverrideForTests;
        /// <summary>Connection used under test in place of Unity's settings.</summary>
        internal static Connection? ConnectionOverrideForTests;

        // Tools

        [McpTool("The workspace's pending work under the project folder: files opened in a changelist (edit, add, delete, " +
                 "move) and, unless includeUnopened is false, files changed on disk that Perforce does not know about " +
                 "(what reconcile would open). The disk scan covers Assets, Packages and ProjectSettings unless a path is " +
                 "given: Library and the other generated folders are left out. Each file says whether it is opened, its " +
                 "changelist and action. Also the connection in use and the pending changelists' descriptions. Sorted by " +
                 "path and paged. Read-only.")]
        public static async Task<object> Status(
            [McpDescription("File or folder to limit the status to, relative to the project folder.")] string path = null,
            [McpDescription("Also list files changed on disk but not opened (p4 status scans the disk, slower on a big " +
                            "project). False lists opened files only.")] bool includeUnopened = true,
            [McpDescription("Files to skip, for paging.")] [McpRange(0, 1_000_000)] int offset = 0,
            [McpDescription("Files to return.")] [McpRange(1, 1000)] int limit = 200)
        {
            var root = ProjectRoot();
            if (!IsSafePath(path)) return UnsafePath(path);
            var (ws, wsError) = await Workspace(root, ConnectionArgs(CurrentConnection())).ConfigureAwait(false);
            if (wsError != null) return wsError;

            // Opened files are a cheap server answer project wide. The slow disk scan keeps to UnopenedScanScope.
            var (opened, openedFail) = await RunJson(root, ws.Session, "fstat -Ro", Files(ScopeSpec(root, path)), "p4 fstat").ConfigureAwait(false);
            if (openedFail != null) return openedFail;
            var records = new List<JObject>(opened.Records);
            if (includeUnopened)
            {
                var (scan, scanFail) = await RunJson(root, ws.Session, "status", UnopenedScanFiles(root, path), "p4 status").ConfigureAwait(false);
                if (scanFail != null) return scanFail;
                records.AddRange(scan.Records);
            }
            var files = StatusEntries(records, root);

            var (pending, _) = await RunJson(root, ws.Session, $"changes -s pending -l -m 100 -c {Quote(ws.Client)}", null, "p4 changes").ConfigureAwait(false);
            var descriptions = pending == null ? new List<ChangeEntry>() : ChangeEntries(pending.Records);
            var page = files.Skip(offset).Take(limit).Select(f => new
            {
                path = f.Path, action = f.Action, opened = f.Opened, change = f.Change, depotFile = f.DepotFile, type = f.Type,
            }).ToList();

            return new
            {
                server = ws.Server,
                user = ws.User,
                client = ws.Client,
                clientRoot = ws.Root,
                totalCount = files.Count,
                openedCount = files.Count(f => f.Opened),
                unopenedCount = files.Count(f => !f.Opened),
                offset,
                truncated = offset + page.Count < files.Count,
                pendingChanges = descriptions.Select(c => new { change = c.Change, description = c.Description, shelved = c.Shelved }).ToList(),
                files = page,
                encodingNote = ws.Session.EncodingNote,
            };
        }

        [McpTool("A unified diff. With no revision: the opened files against the revision they were opened from. With " +
                 "revision: the workspace file(s) against that depot revision. With revision and againstRevision: two depot " +
                 "revisions (p4 diff2). Revisions are Perforce specifiers: #3, #head, #have, @12 (a changelist), @label. " +
                 "Files opened for add or delete have no diff here; perforce_status lists them. Line endings come back as " +
                 "\\n, so a line-ending-only change shows as identical -/+ lines; ignoreLineEndings leaves those out. " +
                 "Truncated at ~100KB. Read-only.")]
        public static async Task<object> Diff(
            [McpDescription("File or folder to diff, relative to the project folder. Default: the whole project.")] string path = null,
            [McpDescription("Depot revision to compare with, e.g. #head, #3, @12.")] string revision = null,
            [McpDescription("A second depot revision: diff revision against this one instead of the workspace.")] string againstRevision = null,
            [McpDescription("Leave out changes that are only line endings (CRLF against LF).")] bool ignoreLineEndings = false)
        {
            var root = ProjectRoot();
            if (!IsSafePath(path)) return UnsafePath(path);
            if (revision != null && !IsSafeRevision(revision)) return UnsafeRevision(nameof(revision), revision);
            if (againstRevision != null && !IsSafeRevision(againstRevision)) return UnsafeRevision(nameof(againstRevision), againstRevision);
            if (againstRevision != null && revision == null)
                return ToolError.InvalidArgument(nameof(againstRevision), againstRevision, hint: "againstRevision needs revision as well.");
            var (ws, wsError) = await Workspace(root, ConnectionArgs(CurrentConnection())).ConfigureAwait(false);
            if (wsError != null) return wsError;

            var (command, files) = DiffCall(ScopeSpec(root, path), revision, againstRevision, ignoreLineEndings);
            var (exit, stdout, stderr) = await RunText(root, ws.Session, command, files, "p4 " + command.Split(' ')[0]).ConfigureAwait(false);
            // These messages with no diff are answers, not failures.
            if (stdout.Trim().Length == 0 && Regex.IsMatch(stderr, "not opened|no such file|no differing files|not on client", RegexOptions.IgnoreCase))
                return new { patch = "", truncated = false, note = stderr.Trim() };
            if (exit != 0 && stdout.Trim().Length == 0) return Failed("p4 diff", stderr);

            var truncated = stdout.Length > MaxOutputChars;
            return new { patch = truncated ? stdout.Substring(0, MaxOutputChars) + "\n... (diff truncated)" : stdout, truncated };
        }

        [McpTool("A changelist: its description, user, workspace, status and files, with the diff. A submitted change, " +
                 "or with shelved the files someone shelved on a pending change (for review, say). Truncated at ~100KB. " +
                 "Read-only.")]
        public static async Task<object> Describe(
            [McpDescription("Changelist number.")] [McpRange(1, int.MaxValue)] int change,
            [McpDescription("Read the files shelved on a pending change instead of a submitted change's files.")] bool shelved = false,
            [McpDescription("Include the diff. False returns the description and file list only.")] bool includeDiff = true)
        {
            var root = ProjectRoot();
            var (ws, wsError) = await Workspace(root, ConnectionArgs(CurrentConnection())).ConfigureAwait(false);
            if (wsError != null) return wsError;

            var flag = shelved ? "-S " : "";
            var (parsed, fail) = await RunJson(root, ws.Session, $"describe -s {flag}{change}", null, "p4 describe").ConfigureAwait(false);
            if (fail != null) return fail;
            var described = DescribeChange(parsed.Records);
            if (described == null)
                return ToolError.NotFound("Changelist", change.ToString(),
                    hint: "perforce_log lists submitted changes; perforce_status lists this workspace's pending ones.");

            string diff = null;
            var truncated = false;
            var note = DescribeNote(described, shelved);
            if (includeDiff && note == null)
            {
                // -ztag leaves the diff out of describe, so it is read from the plain output.
                var (_, plain, _) = await RunText(root, ws.Session, $"describe -du {flag}{change}", null, "p4 describe").ConfigureAwait(false);
                diff = DescribeDiff(plain);
                truncated = diff.Length > MaxOutputChars;
                if (truncated) diff = diff.Substring(0, MaxOutputChars) + "\n... (diff truncated)";
            }
            return new
            {
                change = described.Change,
                user = described.User,
                client = described.Client,
                status = described.Status,
                shelved = described.Shelved,
                time = described.Time,
                description = described.Description,
                files = described.Files.Select(f => new { depotFile = f.DepotFile, revision = "#" + f.Revision, action = f.Action, type = f.Type }).ToList(),
                diff,
                truncated,
                note,
                encodingNote = ws.Session.EncodingNote,
            };
        }

        [McpTool("Files under the project that other users or workspaces have opened (checked out): who, the action, the " +
                 "changelist, and who holds the lock. Ask before editing a scene or prefab someone else has open or " +
                 "locked. Reads only the open files, so it stays quick on a big depot. Paged. Read-only.")]
        public static async Task<object> OpenedByOthers(
            [McpDescription("File or folder to limit it to, relative to the project folder. Default: the whole project.")] string path = null,
            [McpDescription("Files to skip, for paging.")] [McpRange(0, 1_000_000)] int offset = 0,
            [McpDescription("Files to return.")] [McpRange(1, 1000)] int limit = 200)
        {
            var root = ProjectRoot();
            if (!IsSafePath(path)) return UnsafePath(path);
            var (ws, wsError) = await Workspace(root, ConnectionArgs(CurrentConnection())).ConfigureAwait(false);
            if (wsError != null) return wsError;

            // opened -a reads only open files, where fstat -Oa reads every file and hits MaxResults on a
            // big depot. where gives the project's depot path.
            var (parsed, fail) = await RunJson(root, ws.Session, "opened -a", Files(ScopeSpec(root, path)), "p4 opened").ConfigureAwait(false);
            if (fail != null) return fail;
            var (where, _) = await RunJson(root, ws.Session, "where", Files("..."), "p4 where").ConfigureAwait(false);
            var files = OthersOpen(parsed.Records, ws.Client, where == null ? null : ProjectDepotPrefix(where.Records));
            var page = files.Skip(offset).Take(limit).Select(f => new
            {
                path = f.Path,
                depotFile = f.DepotFile,
                lockedBy = f.LockedBy,
                openedHere = f.MyAction,
                openedBy = f.OpenedBy.Select(o => new { user = o.User, client = o.Client, action = o.Action, change = o.Change }).ToList(),
            }).ToList();
            return new
            {
                totalCount = files.Count,
                lockedCount = files.Count(f => f.LockedBy != null),
                offset,
                truncated = offset + page.Count < files.Count,
                files = page,
                encodingNote = ws.Session.EncodingNote,
            };
        }

        [McpTool("A file's content at a depot revision (\"what did this script look like before?\"), optionally a line " +
                 "range. A binary file is reported by size, not dumped. Truncated at ~100KB. Read-only.")]
        public static async Task<object> ShowFile(
            [McpDescription("File path relative to the project folder.")] string path,
            [McpDescription("Perforce revision: #head, #have, #3, @12 (a changelist), @label.")] string revision = "#head",
            [McpDescription("First line to return (1-based). 0 = from the start.")] [McpRange(0, 10_000_000)] int startLine = 0,
            [McpDescription("Last line to return (inclusive). 0 = to the end.")] [McpRange(0, 10_000_000)] int endLine = 0)
        {
            if (string.IsNullOrEmpty(path))
                return ToolError.InvalidArgument(nameof(path), path, hint: "provide a file path relative to the project folder.");
            var root = ProjectRoot();
            if (!IsSafePath(path)) return UnsafePath(path);
            if (!IsSafeRevision(revision)) return UnsafeRevision(nameof(revision), revision);
            if (endLine > 0 && startLine > endLine)
                return ToolError.InvalidArgument(nameof(endLine), endLine, hint: "endLine must be at least startLine.");
            var (ws, wsError) = await Workspace(root, ConnectionArgs(CurrentConnection())).ConfigureAwait(false);
            if (wsError != null) return wsError;

            var (parsed, fail) = await RunJson(root, ws.Session, "print", Files(EscapePath(Normalize(path)) + revision), "p4 print").ConfigureAwait(false);
            if (fail != null) return fail;
            var file = PrintedFile(parsed.Records);
            if (file.DepotFile == null)
                return ToolError.NotFound($"File at {revision}", path,
                    hint: "perforce_log with this path lists the changes that have it; a moved file has its old name there.");
            if (file.Binary)
                return new { path, revision = "#" + file.Revision, depotFile = file.DepotFile, type = file.Type, binary = true, size = file.Size, note = "Binary file: content not returned.", encodingNote = ws.Session.EncodingNote };

            var text = (file.Content ?? "").Replace("\r\n", "\n");
            var lines = text.Split('\n');
            int totalLines = text.EndsWith("\n") ? lines.Length - 1 : lines.Length;
            var content = text;
            if (startLine > 0 || endLine > 0)
            {
                int from = Math.Max(1, startLine), to = endLine > 0 ? Math.Min(endLine, totalLines) : totalLines;
                content = from > to ? "" : string.Join("\n", lines.Skip(from - 1).Take(to - from + 1));
            }
            var truncated = content.Length > MaxOutputChars;
            return new
            {
                path,
                revision = "#" + file.Revision,
                depotFile = file.DepotFile,
                type = file.Type,
                totalLines,
                startLine,
                endLine,
                truncated,
                content = truncated ? content.Substring(0, MaxOutputChars) + "\n... (content truncated)" : content,
                encodingNote = ws.Session.EncodingNote,
            };
        }

        [McpTool("Submitted changelists, newest first (change, user, workspace, time, description), for the whole project " +
                 "or one file or folder. Read-only.")]
        public static async Task<object> Log(
            [McpDescription("File or folder relative to the project folder. Default: the whole project.")] string path = null,
            [McpDescription("Changes to return.")] [McpRange(1, 500)] int limit = 20,
            [McpDescription("Read back from this changelist or label instead of the newest, e.g. @120. To page further back, " +
                            "pass the oldest change you have, minus one.")] string revision = null)
        {
            var root = ProjectRoot();
            if (!IsSafePath(path)) return UnsafePath(path);
            if (revision != null && !IsSafeRevision(revision)) return UnsafeRevision(nameof(revision), revision);
            var (ws, wsError) = await Workspace(root, ConnectionArgs(CurrentConnection())).ConfigureAwait(false);
            if (wsError != null) return wsError;

            var (parsed, fail) = await RunJson(root, ws.Session, $"changes -s submitted -l -m {limit}", Files(ScopeSpec(root, path) + (revision ?? "")), "p4 changes").ConfigureAwait(false);
            if (fail != null) return fail;
            var changes = ChangeEntries(parsed.Records);
            return new
            {
                count = changes.Count,
                changes = changes.Select(c => new { change = c.Change, user = c.User, client = c.Client, time = c.Time, description = c.Description }).ToList(),
                encodingNote = ws.Session.EncodingNote,
            };
        }

        [McpTool("Who changed a line (p4 annotate): the changelist that introduced it, its user and time, and the content, " +
                 "for a line or a range with endLine, at a depot revision (default #head; #have for the one this workspace " +
                 "has). Read-only.")]
        public static async Task<object> Annotate(
            [McpDescription("File path relative to the project folder.")] string path,
            [McpDescription("Line number (1-based).")] [McpRange(1, 10_000_000)] int line,
            [McpDescription("Last line of a range (inclusive). 0 = just the one line.")] [McpRange(0, 10_000_000)] int endLine = 0,
            [McpDescription("Perforce revision: #head, #have, #3, @12.")] string revision = "#head")
        {
            if (string.IsNullOrEmpty(path))
                return ToolError.InvalidArgument(nameof(path), path, hint: "provide a file path relative to the project folder.");
            var root = ProjectRoot();
            if (!IsSafePath(path)) return UnsafePath(path);
            if (!IsSafeRevision(revision)) return UnsafeRevision(nameof(revision), revision);
            if (endLine > 0 && endLine < line)
                return ToolError.InvalidArgument(nameof(endLine), endLine, hint: "endLine must be at least line.");
            var (ws, wsError) = await Workspace(root, ConnectionArgs(CurrentConnection())).ConfigureAwait(false);
            if (wsError != null) return wsError;

            var (parsed, fail) = await RunJson(root, ws.Session, "annotate -c -u -q", Files(EscapePath(Normalize(path)) + revision), "p4 annotate").ConfigureAwait(false);
            if (fail != null) return fail;
            var all = AnnotateLines(parsed.Records);
            if (all.Count == 0)
                return ToolError.NotFound($"File at {revision}", path, hint: "perforce_status shows whether it is only opened for add.");
            var last = endLine > 0 ? endLine : line;
            if (line > all.Count)
                return ToolError.InvalidArgument(nameof(line), line, hint: $"the depot file has {all.Count} line(s) at {revision}.");
            var page = all.Where(l => l.Line >= line && l.Line <= last).ToList();

            // Read the page's changes in one changes call, for their UTC times (UseChangeTimes).
            var numbers = page.Select(l => int.TryParse(l.Change, out var n) ? n : 0).Where(n => n > 0).ToList();
            if (numbers.Count > 0)
            {
                var (changes, _) = await RunJson(root, ws.Session, "changes -s submitted",
                    Files($"{EscapePath(Normalize(path))}@{numbers.Min()},@{numbers.Max()}"), "p4 changes").ConfigureAwait(false);
                if (changes != null) UseChangeTimes(page, ChangeEntries(changes.Records));
            }
            return new
            {
                path,
                revision,
                totalLines = all.Count,
                lines = page.Select(l => new { line = l.Line, change = l.Change, user = l.User, time = l.Time, content = l.Content }).ToList(),
                encodingNote = ws.Session.EncodingNote,
            };
        }

        [McpTool("Unity assets and their .meta files out of step in Perforce, the mistake that breaks references for " +
                 "everyone else: an asset in the depot (or opened for add) without its .meta (says when P4IGNORE ignores " +
                 "the .meta), a .meta without its asset (for example an asset opened for delete whose .meta stays), an " +
                 "asset missing on disk while its .meta stays, and a folder kept only by its .meta. Covers Assets/ and " +
                 "embedded packages. Paged. Read-only.")]
        public static async Task<object> CheckMeta(
            [McpDescription("Issues to skip, for paging.")] [McpRange(0, 1_000_000)] int offset = 0,
            [McpDescription("Issues to return.")] [McpRange(1, 1000)] int limit = 200)
        {
            var root = ProjectRoot();
            var (ws, wsError) = await Workspace(root, ConnectionArgs(CurrentConnection())).ConfigureAwait(false);
            if (wsError != null) return wsError;

            // "Packages/... - no such file(s)" is a warning when nothing is embedded, not a failure.
            var (parsed, fail) = await RunJson(root, ws.Session, "fstat -T clientFile,headAction,action", Files("Assets/...", "Packages/..."), "p4 fstat").ConfigureAwait(false);
            if (fail != null) return fail;
            // A name p4's JSON could not carry (ReplacedBytesNote) would read as a missing asset, so it is
            // left out and counted.
            var depotPaths = TrackedPaths(parsed.Records, root);
            var tracked = depotPaths.Where(p => p.IndexOf('\uFFFD') < 0).ToList();
            var issues = GitTools.MetaIssues(tracked, p => File.Exists(Path.Combine(root, p)), p => Directory.Exists(Path.Combine(root, p)));
            var page = issues.Skip(offset).Take(limit).ToList();

            // p4 refuses to add a .meta that P4IGNORE matches, so ask which ones on this page are ignored,
            // chunked under the Windows command line limit.
            var candidates = page.Where(i => i.Kind == GitTools.MetaIssueKind.MetaNotTracked && i.OtherOnDisk)
                .Select(i => EscapePath(i.Path + ".meta")).ToList();
            var ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var chunk in GitTools.ChunkArguments(candidates, GitTools.MaxArgumentChars))
            {
                var (_, stdout, _) = await RunText(root, ws.Session, "ignores -i", chunk, "p4 ignores").ConfigureAwait(false);
                foreach (var p in IgnoredPaths(stdout, root)) ignored.Add(p);
            }
            foreach (var i in page)
                if (i.Kind == GitTools.MetaIssueKind.MetaNotTracked && ignored.Contains(i.Path + ".meta")) i.MetaIgnored = true;

            return new
            {
                totalCount = issues.Count,
                offset,
                truncated = offset + page.Count < issues.Count,
                depotFiles = depotPaths.Count,
                namesNotChecked = tracked.Count < depotPaths.Count ? depotPaths.Count - tracked.Count : (int?)null,
                issues = page.Select(i => new
                {
                    kind = i.KindName,
                    path = i.Path,
                    detail = MetaDetail(i.Kind, i.IsFolder, i.OtherOnDisk, i.MetaIgnored),
                    fix = MetaFix(i.Kind, i.IsFolder, i.OtherOnDisk, i.MetaIgnored),
                }).ToList(),
                encodingNote = ws.Session.EncodingNote,
            };
        }

        // Reading p4's JSON

        internal sealed class Parsed
        {
            public List<JObject> Records = new List<JObject>();
            public List<string> Warnings = new List<string>();
            /// <summary>The first severity-3 (error) message, or null.</summary>
            public string Error;
            /// <summary>Lines that were not JSON, such as p4's own client errors.</summary>
            public List<string> Text = new List<string>();
        }

        /// <summary>Parse p4's JSON output, one object per line. A record with severity is a message, 3 and up an error and 2 a warning.</summary>
        internal static Parsed ParseRecords(string stdout)
        {
            var parsed = new Parsed();
            foreach (var raw in (stdout ?? "").Split('\n'))
            {
                var line = raw.Trim('\r');
                if (line.Trim().Length == 0) continue;
                JObject record = null;
                if (line.TrimStart().StartsWith("{"))
                {
                    try { record = JObject.Parse(line); }
                    catch (Newtonsoft.Json.JsonException) { record = null; }
                }
                if (record == null) { parsed.Text.Add(line); continue; }
                var severity = record["severity"]?.Type == JTokenType.Integer ? record["severity"].Value<int>() : 0;
                if (severity == 0) { parsed.Records.Add(record); continue; }
                var message = (record["data"]?.Value<string>() ?? "").Trim();
                if (severity >= 3) parsed.Error = parsed.Error == null ? message : parsed.Error;
                else if (severity == 2) parsed.Warnings.Add(message);
            }
            return parsed;
        }

        internal sealed class StatusEntry
        {
            public string Path, Action, Change, DepotFile, Type;
            /// <summary>Opened in a changelist. Otherwise p4 status is saying reconcile would open it.</summary>
            public bool Opened;
        }

        /// <summary>List the files of p4 status or p4 fstat -Ro, project relative and sorted.</summary>
        /// <remarks>Only an opened file carries a changelist.</remarks>
        internal static List<StatusEntry> StatusEntries(List<JObject> records, string projectRoot)
        {
            var entries = new List<StatusEntry>();
            foreach (var r in records)
            {
                var local = r["clientFile"]?.Value<string>();
                var path = local != null ? ProjectRelative(local, projectRoot) : Normalize(r["localFile"]?.Value<string>());
                if (string.IsNullOrEmpty(path)) continue;
                entries.Add(new StatusEntry
                {
                    Path = path,
                    Action = r["action"]?.Value<string>(),
                    Change = r["change"]?.Value<string>(),
                    Opened = r["change"] != null,
                    DepotFile = r["depotFile"]?.Value<string>(),
                    Type = r["type"]?.Value<string>(),
                });
            }
            // The opened record wins over the disk scan's, because it carries the changelist.
            return entries.GroupBy(e => e.Path, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.FirstOrDefault(e => e.Opened) ?? g.First())
                .OrderBy(e => e.Path, StringComparer.Ordinal).ToList();
        }

        internal readonly struct Connection
        {
            public readonly string Port, User, Client;
            public Connection(string port, string user, string client) { Port = port; User = user; Client = client; }
        }

        /// <summary>Build the connection from Unity's Perforce settings while that mode is on, else leave it empty for p4 to resolve.</summary>
        internal static Connection ConnectionFromSettings(string mode, string server, string user, string workspace)
            => string.Equals(mode, "Perforce", StringComparison.OrdinalIgnoreCase) ? new Connection(server, user, workspace) : default;

        internal static string ConnectionArgs(Connection connection)
        {
            var parts = new List<string>();
            void Add(string flag, string value)
            {
                // A value containing a quote cannot pass safely as one argument, so p4's own setting applies.
                if (!string.IsNullOrWhiteSpace(value) && value.IndexOf('"') < 0) parts.Add($"{flag} {Quote(value.Trim())}");
            }
            Add("-p", connection.Port);
            Add("-u", connection.User);
            Add("-c", connection.Client);
            return string.Join(" ", parts);
        }

        /// <summary>Build the diff command for a scope.</summary>
        /// <remarks>-dl ignores line endings, or an LF edit in a CRLF workspace shows every line as replaced.</remarks>
        internal static string DiffArgs(string scope, string revision, string againstRevision, bool ignoreLineEndings)
        {
            var (command, files) = DiffCall(scope, revision, againstRevision, ignoreLineEndings);
            return CommandLine(command, files, unicodeServer: false, out _);
        }

        private static (string command, IReadOnlyList<string> files) DiffCall(string scope, string revision, string againstRevision, bool ignoreLineEndings)
        {
            var flags = ignoreLineEndings ? "-dul" : "-du";
            return againstRevision != null ? ("diff2 " + flags, Files(scope + revision, scope + againstRevision))
                : ("diff " + flags, Files(scope + (revision ?? "")));
        }

        // #rev, #head, #have, #none, @change, @label, @2026/10/01:12:00:00. Never a quote, a space or a leading '-'.
        private static readonly Regex s_revision = new Regex(@"^[#@][A-Za-z0-9_.\-/:]+$", RegexOptions.Compiled);

        internal static bool IsSafeRevision(string revision) => !string.IsNullOrEmpty(revision) && s_revision.IsMatch(revision);

        internal sealed class AnnotateLine { public int Line; public string Change, User, Time, Content; }

        /// <summary>Read annotate -c -u records into lines. lower is the changelist that introduced each line.</summary>
        internal static List<AnnotateLine> AnnotateLines(List<JObject> records)
        {
            var lines = new List<AnnotateLine>();
            foreach (var r in records)
            {
                if (r["lower"] == null) continue;
                lines.Add(new AnnotateLine
                {
                    Line = lines.Count + 1,
                    Change = r["lower"]?.Value<string>(),
                    User = r["user"]?.Value<string>(),
                    Time = r["time"]?.Value<string>(),
                    Content = (r["data"]?.Value<string>() ?? "").TrimEnd('\n').TrimEnd('\r'),
                });
            }
            return lines;
        }

        /// <summary>Give each annotated line its change's UTC time so a change reads the same in every tool.</summary>
        /// <remarks>annotate prints local time. A line whose change is missing keeps it.</remarks>
        internal static void UseChangeTimes(List<AnnotateLine> lines, List<ChangeEntry> changes)
        {
            var times = new Dictionary<string, string>();
            foreach (var c in changes)
                if (c.Change != null && c.Time != null) times[c.Change] = c.Time;
            foreach (var l in lines)
                if (l.Change != null && times.TryGetValue(l.Change, out var time)) l.Time = time;
        }

        internal sealed class PrintedFileInfo { public string Content, Revision, Type, DepotFile; public bool Binary; public long Size; }

        /// <summary>Read the header record and the data chunks of p4 print.</summary>
        internal static PrintedFileInfo PrintedFile(List<JObject> records)
        {
            var file = new PrintedFileInfo();
            var content = new System.Text.StringBuilder();
            foreach (var r in records)
            {
                if (r["depotFile"] != null && file.DepotFile == null)
                {
                    file.DepotFile = r["depotFile"].Value<string>();
                    file.Revision = r["rev"]?.Value<string>();
                    file.Type = r["type"]?.Value<string>();
                    long.TryParse(r["fileSize"]?.Value<string>(), out file.Size);
                    continue;
                }
                if (r["data"] != null) content.Append(r["data"].Value<string>());
            }
            file.Content = content.ToString();
            var baseType = (file.Type ?? "").Split('+')[0];
            file.Binary = baseType == "binary" || baseType == "ubinary" || baseType == "apple" || baseType == "resource";
            return file;
        }

        internal sealed class ChangeEntry { public string Change, User, Client, Time, Description; public bool Shelved; }

        internal static List<ChangeEntry> ChangeEntries(List<JObject> records)
        {
            var changes = new List<ChangeEntry>();
            foreach (var r in records)
            {
                if (r["change"] == null) continue;
                var time = IsoTime(r["time"]);
                changes.Add(new ChangeEntry
                {
                    Change = r["change"].Value<string>(),
                    User = r["user"]?.Value<string>(),
                    Client = r["client"]?.Value<string>(),
                    Time = time,
                    Description = (r["desc"]?.Value<string>() ?? "").Trim(),
                    Shelved = r["shelved"] != null,
                });
            }
            return changes;
        }

        /// <summary>List the files the next submit leaves in the depot.</summary>
        /// <remarks>An open action decides first, then the head action, so a file deleted at head is out.</remarks>
        internal static List<string> TrackedPaths(List<JObject> records, string projectRoot)
        {
            var tracked = new List<string>();
            foreach (var r in records)
            {
                var local = r["clientFile"]?.Value<string>();
                if (local == null) continue;
                var action = r["action"]?.Value<string>();
                var head = r["headAction"]?.Value<string>();
                var inDepot = action != null ? !IsDeleteAction(action) : head != null && !IsDeleteAction(head);
                if (inDepot) tracked.Add(ProjectRelative(local, projectRoot));
            }
            return tracked;
        }

        private static bool IsDeleteAction(string action) =>
            action == "delete" || action == "move/delete" || action == "purge" || action == "archive";

        /// <summary>Read the project relative paths from p4 ignores -i, which prints plain text even under -Mj.</summary>
        internal static List<string> IgnoredPaths(string stdout, string projectRoot)
        {
            const string suffix = " ignored";
            var paths = new List<string>();
            foreach (var raw in (stdout ?? "").Split('\n'))
            {
                var line = raw.Trim();
                if (line.EndsWith(suffix, StringComparison.Ordinal))
                    paths.Add(ProjectRelative(line.Substring(0, line.Length - suffix.Length), projectRoot));
            }
            return paths;
        }

        // The folders Unity versions. Library, Temp, Logs, obj and UserSettings are generated, and
        // with no P4IGNORE p4 status lists every file in them as one to add.
        private static readonly string[] s_unityVersionedFolders = { "Assets", "Packages", "ProjectSettings" };

        /// <summary>Build the disk scope of p4 status from the path asked for or the folders Unity versions.</summary>
        internal static string UnopenedScanScope(string root, string path) =>
            string.Join(" ", UnopenedScanFiles(root, path).Select(Quote));

        /// <summary>List the file arguments of the disk scan.</summary>
        internal static IReadOnlyList<string> UnopenedScanFiles(string root, string path) =>
            !string.IsNullOrEmpty(path) ? Files(ScopeSpec(root, path)) : s_unityVersionedFolders.Select(f => f + "/...").ToList();

        /// <summary>Pick -C utf8 for a Unicode server.</summary>
        /// <remarks>-C auto makes a server not in Unicode mode refuse every command.</remarks>
        internal static string CharsetArgs(JObject info) =>
            info?["unicode"]?.Value<string>() == "enabled" ? "-C utf8" : "";

        internal sealed class DescribedFile { public string DepotFile, Revision, Action, Type; }
        internal sealed class DescribedChange { public string Change, User, Client, Status, Time, Description; public bool Shelved; public List<DescribedFile> Files = new List<DescribedFile>(); }

        /// <summary>Read a change and its indexed file fields from describe -s under -ztag.</summary>
        internal static DescribedChange DescribeChange(List<JObject> records)
        {
            var r = records.FirstOrDefault(x => x["change"] != null);
            if (r == null) return null;
            var change = new DescribedChange
            {
                Change = r["change"].Value<string>(),
                User = r["user"]?.Value<string>(),
                Client = r["client"]?.Value<string>(),
                Status = r["status"]?.Value<string>(),
                Shelved = r["shelved"] != null,
                Time = IsoTime(r["time"]),
                Description = (r["desc"]?.Value<string>() ?? "").Trim(),
            };
            for (var i = 0; r["depotFile" + i] != null; i++)
                change.Files.Add(new DescribedFile
                {
                    DepotFile = r["depotFile" + i].Value<string>(),
                    Revision = r["rev" + i]?.Value<string>(),
                    Action = r["action" + i]?.Value<string>(),
                    Type = r["type" + i]?.Value<string>(),
                });
            return change;
        }

        /// <summary>Take the diff after the "Differences ..." line of a plain describe -du.</summary>
        internal static string DescribeDiff(string plain)
        {
            const string marker = "\nDifferences ...\n";
            var text = (plain ?? "").Replace("\r\n", "\n");
            var at = text.IndexOf(marker, StringComparison.Ordinal);
            return at < 0 ? "" : text.Substring(at + marker.Length).TrimStart('\n');
        }

        internal sealed class Opener { public string User, Client, Action, Change; }
        internal sealed class OtherOpenFile { public string Path, DepotFile, MyAction, LockedBy; public List<Opener> OpenedBy = new List<Opener>(); }

        // Latin1 maps every byte to one char and back, so raw output survives until DecodeOutput.
        private static readonly System.Text.Encoding s_latin1 = System.Text.Encoding.GetEncoding("iso-8859-1");

        /// <summary>Build the start info for one p4 run.</summary>
        /// <remarks>PWD is set because p4 prefers it to the process directory. Without it a Unity started elsewhere gets "not under client's root".</remarks>
        internal static ProcessStartInfo StartInfo(string exe, string workingDir, string arguments)
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe, Arguments = arguments, WorkingDirectory = workingDir, UseShellExecute = false,
                StandardOutputEncoding = s_latin1, StandardErrorEncoding = s_latin1,
            };
            psi.EnvironmentVariables["PWD"] = workingDir;
            return psi;
        }

        private static readonly System.Text.Encoding s_strictUtf8 = new System.Text.UTF8Encoding(false, true);

        /// <summary>Decode raw p4 output line by line, as UTF-8 where valid and the ANSI code page otherwise.</summary>
        /// <remarks>A server not in Unicode mode stores a name as its client sent it, so one server can hold both encodings.</remarks>
        internal static string DecodeOutput(string raw, System.Text.Encoding ansi)
        {
            if (string.IsNullOrEmpty(raw)) return raw ?? "";
            var bytes = s_latin1.GetBytes(raw);
            if (ansi == null) return System.Text.Encoding.UTF8.GetString(bytes);
            var text = new System.Text.StringBuilder(raw.Length);
            for (var start = 0; ;)
            {
                var end = Array.IndexOf(bytes, (byte)'\n', start);
                var length = (end < 0 ? bytes.Length : end) - start;
                try { text.Append(s_strictUtf8.GetString(bytes, start, length)); }
                catch (System.Text.DecoderFallbackException) { text.Append(ansi.GetString(bytes, start, length)); }
                if (end < 0) return text.ToString();
                text.Append('\n');
                start = end + 1;
            }
        }

        /// <summary>Note for a result whose p4 JSON held U+FFFD, a name that can be neither shown as stored nor sent back.</summary>
        internal const string ReplacedBytesNote =
            "Some names or text here are not UTF-8 on the server (a server not in Unicode mode keeps a name in the code " +
            "page of the client that added it), and p4's JSON output puts \uFFFD in their place. A path holding \uFFFD " +
            "names no file, so these tools refuse it; P4V shows the name as stored.";

        /// <summary>Check that a path is safe to hand p4 and holds no U+FFFD.</summary>
        private static bool IsSafePath(string path) => GitArgs.IsSafePath(path) && (path == null || path.IndexOf('\uFFFD') < 0);

        /// <summary>Build the command with its file arguments.</summary>
        /// <remarks>Windows passes the command line in the ANSI code page, which a Unicode server rejects. Non ASCII files then go in a UTF-8 argument file for -x.</remarks>
        internal static string CommandLine(string command, IReadOnlyList<string> files, bool unicodeServer, out string argumentFile)
        {
            argumentFile = null;
            if (files == null || files.Count == 0) return command;
            if (unicodeServer && files.Any(f => f.Any(c => c > 127)))
            {
                argumentFile = string.Join("\n", files) + "\n";
                return command;
            }
            return command + " " + string.Join(" ", files.Select(Quote));
        }

        /// <summary>Find the depot path the project folder maps to, without the trailing "/...".</summary>
        /// <remarks>A view that maps the folder in pieces has none, and files then go by depot path alone.</remarks>
        internal static string ProjectDepotPrefix(List<JObject> whereRecords)
        {
            var mapped = whereRecords.FirstOrDefault(r => r["unmap"] == null && r["depotFile"] != null)?["depotFile"]?.Value<string>();
            return mapped != null && mapped.EndsWith("/...", StringComparison.Ordinal) ? mapped.Substring(0, mapped.Length - 4) : null;
        }

        /// <summary>Group opened -a records by file into the other workspaces that have each file open.</summary>
        /// <remarks>A file only this workspace has open is left out. The project path is the depot path below the project's mapping.</remarks>
        internal static List<OtherOpenFile> OthersOpen(List<JObject> openedRecords, string ownClient, string depotPrefix)
        {
            var byFile = new Dictionary<string, OtherOpenFile>(StringComparer.OrdinalIgnoreCase);
            var mine = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in openedRecords)
            {
                var depot = r["depotFile"]?.Value<string>();
                if (depot == null) continue;
                var client = r["client"]?.Value<string>();
                if (string.Equals(client, ownClient, StringComparison.OrdinalIgnoreCase))
                {
                    mine[depot] = r["action"]?.Value<string>();
                    continue;
                }
                if (!byFile.TryGetValue(depot, out var file))
                {
                    var below = depotPrefix != null && depot.StartsWith(depotPrefix + "/", StringComparison.OrdinalIgnoreCase);
                    byFile[depot] = file = new OtherOpenFile { DepotFile = depot, Path = below ? depot.Substring(depotPrefix.Length + 1) : null };
                }
                var user = r["user"]?.Value<string>();
                file.OpenedBy.Add(new Opener { User = user, Client = client, Action = r["action"]?.Value<string>(), Change = r["change"]?.Value<string>() });
                if (r["ourLock"] != null) file.LockedBy = user + "@" + client;
            }
            foreach (var file in byFile.Values)
                if (mine.TryGetValue(file.DepotFile, out var action)) file.MyAction = action;
            return byFile.Values.OrderBy(f => f.Path ?? f.DepotFile, StringComparer.Ordinal).ToList();
        }

        /// <summary>Pick a hint for a p4 failure message.</summary>
        /// <remarks>Trusting an SSL server is left to the person, since only they know the right fingerprint.</remarks>
        internal static string FailureHint(string message)
        {
            message = message ?? "";
            if (message.Contains("p4 trust"))
                return "This SSL server's fingerprint is not trusted on this machine yet. Check the fingerprint with whoever "
                       + "runs the server, then run `p4 trust` once (or accept it in P4V); these tools never trust a server themselves.";
            if (Regex.IsMatch(message, "P4PASSWD|password", RegexOptions.IgnoreCase))
                return "Not logged in to Perforce: log in once with `p4 login` or from P4V. These tools use that ticket and never handle a password.";
            if (message.Contains("Connect to server failed"))
                return "The Perforce server did not answer. Set it in Project Settings > Version Control (mode Perforce), or with P4PORT, a P4CONFIG file or `p4 set`.";
            if (Regex.IsMatch(message, "must create client|Client '.*' unknown", RegexOptions.IgnoreCase))
                return NoWorkspaceHint;
            if (message.StartsWith("p4 could not be started", StringComparison.Ordinal))
                return "Install the Perforce command-line client (P4V installs it too) and put p4 on PATH, or in its default folder (Program Files\\Perforce on Windows).";
            return message.Trim();
        }

        /// <summary>Explain that a pending change read without its shelf has no diff, since its edits live in the owning workspace.</summary>
        internal static string DescribeNote(DescribedChange change, bool shelvedRequested) =>
            change != null && change.Status == "pending" && !shelvedRequested
                ? "A pending change: its edits are in the workspace that has it open, not in the depot. For this workspace's "
                  + "own, perforce_diff shows them; files someone shelved are read with shelved: true."
                : null;

        internal static string MetaDetail(GitTools.MetaIssueKind kind, bool isFolder, bool otherOnDisk, bool ignored)
        {
            switch (kind)
            {
                case GitTools.MetaIssueKind.MetaNotTracked when otherOnDisk && ignored:
                    return (isFolder ? "Folder with files in Perforce; its .meta (beside the folder)" : "Asset in Perforce (or opened for add); its .meta")
                        + " is on disk but ignored by P4IGNORE, so it cannot be added.";
                case GitTools.MetaIssueKind.MetaNotTracked when isFolder:
                    return otherOnDisk ? "Folder with files in Perforce; its .meta (beside the folder) is on disk but not in the depot or opened for add."
                        : "Folder with files in Perforce and no .meta at all.";
                case GitTools.MetaIssueKind.MetaNotTracked:
                    return otherOnDisk ? "Asset in Perforce (or opened for add); its .meta is on disk but not in the depot or opened for add."
                        : "Asset in Perforce (or opened for add) with no .meta at all.";
                case GitTools.MetaIssueKind.AssetNotTracked:
                    return otherOnDisk ? "A .meta in Perforce; the asset is on disk but not in the depot or opened for add."
                        : "A .meta in Perforce for an asset that is deleted or opened for delete.";
                case GitTools.MetaIssueKind.DeletedAssetKeptMeta:
                    return "The asset is in Perforce but missing on disk; its .meta is still there.";
                default:
                    return "A folder that holds no files in Perforce, kept only by its .meta: Perforce keeps no empty folders, so Unity in another workspace deletes that .meta.";
            }
        }

        internal static string MetaFix(GitTools.MetaIssueKind kind, bool isFolder, bool otherOnDisk, bool ignored)
        {
            switch (kind)
            {
                case GitTools.MetaIssueKind.MetaNotTracked when otherOnDisk && ignored:
                    return "Stop ignoring .meta files in the P4IGNORE file, then p4 add the .meta in the same changelist as the asset.";
                case GitTools.MetaIssueKind.MetaNotTracked:
                    return otherOnDisk ? "p4 add the .meta, in the same changelist as the asset" + (isFolder ? " (it sits beside the folder, so adding the folder's files does not add it)." : ".")
                        : "Let Unity import the asset to create its .meta, then p4 add it.";
                case GitTools.MetaIssueKind.AssetNotTracked:
                    return otherOnDisk ? "p4 add the asset, in the same changelist as its .meta."
                        : "p4 delete the .meta too, in the same changelist as the asset's delete.";
                case GitTools.MetaIssueKind.DeletedAssetKeptMeta:
                    return "p4 delete the asset and its .meta together, or p4 sync -f the asset to get it back.";
                default:
                    return "p4 delete the folder's .meta, or add the folder's contents.";
            }
        }

        // Running p4

        private static string ProjectRoot() =>
            !string.IsNullOrEmpty(ProjectRootOverrideForTests) ? ProjectRootOverrideForTests : Path.GetDirectoryName(Application.dataPath);

        /// <summary>Read the current connection on the main thread, where Unity's settings are readable.</summary>
        private static Connection CurrentConnection() =>
            ConnectionOverrideForTests ?? ConnectionFromSettings(VersionControlSettings.mode,
                EditorUserSettings.GetConfigValue("vcPerforceServer"),
                EditorUserSettings.GetConfigValue("vcPerforceUsername"),
                EditorUserSettings.GetConfigValue("vcPerforceWorkspace"));

        /// <summary>Convert p4's epoch seconds to UTC ISO 8601.</summary>
        private static string IsoTime(JToken epoch) =>
            long.TryParse(epoch?.Value<string>(), out var seconds)
                ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture)
                : null;

        /// <summary>How every p4 run of one tool call talks to the server, settled by its p4 info.</summary>
        private sealed class Session
        {
            /// <summary>The connection arguments (Unity's settings), plus -C utf8 for a Unicode server.</summary>
            public string Args = "";
            public bool Unicode;
            /// <summary>Windows ANSI code page for output lines that are not UTF-8. Null off Windows.</summary>
            public System.Text.Encoding Ansi;
            /// <summary>Folder for argument files, resolved on the main thread.</summary>
            public string TempDir;
            /// <summary>Set when JSON this call read held U+FFFD, which adds ReplacedBytesNote to the result.</summary>
            public bool Replaced;
            public string EncodingNote => Replaced ? ReplacedBytesNote : null;
        }

        private sealed class WorkspaceInfo
        {
            public string Server, User, Client, Root;
            public Session Session;
        }

        /// <summary>Resolve the workspace p4 uses for the project folder.</summary>
        /// <remarks>Runs on the main thread up to its first await, where the temp folder is resolved.</remarks>
        private static async Task<(WorkspaceInfo info, McpToolResult error)> Workspace(string root, string conn)
        {
            var probe = new Session { Args = conn, Ansi = AnsiEncoding(), TempDir = McpPaths.Temp("p4") };
            var (parsed, fail) = await RunJson(root, probe, "info", null, "p4 info").ConfigureAwait(false);
            if (fail != null) return (null, fail);
            var r = parsed.Records.FirstOrDefault();
            var unicode = CharsetArgs(r).Length > 0;
            var session = new Session
            {
                Args = string.Join(" ", new[] { conn, unicode ? "-C utf8" : "" }.Where(a => a.Length > 0)),
                Unicode = unicode, Ansi = probe.Ansi, TempDir = probe.TempDir, Replaced = probe.Replaced,
            };
            var info = new WorkspaceInfo
            {
                Server = r?["serverAddress"]?.Value<string>(),
                User = r?["userName"]?.Value<string>(),
                Client = r?["clientName"]?.Value<string>(),
                Root = r?["clientRoot"]?.Value<string>(),
                Session = session,
            };
            if (string.IsNullOrEmpty(info.Client) || info.Client == "*unknown*")
                return (null, ToolError.Conflict("No Perforce workspace for this project",
                    hint: NoWorkspaceHint));
            if (!string.IsNullOrEmpty(info.Root) && info.Root != "null" && !McpPaths.IsUnder(root, info.Root))
                return (null, ToolError.Conflict("The project folder is not inside the Perforce workspace",
                    hint: $"workspace '{info.Client}' has its root at {info.Root}; the project is at {Normalize(root)}. " + NoWorkspaceHint));
            return (info, null);
        }

        private const string NoWorkspaceHint =
            "Set the workspace in Project Settings > Version Control (mode Perforce), or with P4CLIENT, a P4CONFIG file or `p4 set`.";

        private static IReadOnlyList<string> Files(params string[] files) => files;

        private static async Task<(Parsed parsed, McpToolResult error)> RunJson(string root, Session session, string command, IReadOnlyList<string> files, string what)
        {
            var run = Decoded(await RunCore(root, session, command, files, json: true, what).ConfigureAwait(false), session);
            if (run.stdout.IndexOf('\uFFFD') >= 0) session.Replaced = true;
            return Interpret(run, what);
        }

        /// <summary>Run p4 for text output and decode it line by line.</summary>
        private static async Task<(int exitCode, string stdout, string stderr)> RunText(string root, Session session, string command, IReadOnlyList<string> files, string what)
            => Decoded(await RunCore(root, session, command, files, json: false, what).ConfigureAwait(false), session);

        private static (Parsed parsed, McpToolResult error) Interpret((int exitCode, string stdout, string stderr) run, string what)
        {
            var parsed = ParseRecords(run.stdout);
            if (parsed.Error != null) return (parsed, Failed(what, parsed.Error));
            if (run.exitCode != 0 && parsed.Records.Count == 0)
                return (parsed, Failed(what, run.stderr.Trim().Length > 0 ? run.stderr : string.Join("\n", parsed.Text)));
            return (parsed, null);
        }

        private static (int exitCode, string stdout, string stderr) Decoded((int exitCode, string stdout, string stderr, string message) raw, Session session)
            => (raw.exitCode, DecodeOutput(raw.stdout, session.Ansi), raw.message ?? DecodeOutput(raw.stderr, session.Ansi));

        /// <summary>Run p4 once on a pool thread and return its raw Latin1 output.</summary>
        /// <remarks>message holds this code's own explanation when p4 could not start.</remarks>
        private static async Task<(int exitCode, string stdout, string stderr, string message)> RunCore(
            string workingDir, Session session, string command, IReadOnlyList<string> files, bool json, string what)
        {
            var exe = !string.IsNullOrEmpty(ExecutableOverrideForTests) ? ExecutableOverrideForTests : FindP4();
            var line = CommandLine(command, files, session.Unicode, out var argumentFile);
            string argumentPath = null;
            try
            {
                if (argumentFile != null)
                {
                    Directory.CreateDirectory(session.TempDir);
                    argumentPath = Path.Combine(session.TempDir, Guid.NewGuid().ToString("N") + ".args");
                    File.WriteAllText(argumentPath, argumentFile, new System.Text.UTF8Encoding(false));
                }
                var global = string.Join(" ", new[] { json ? "-ztag -Mj" : "", session.Args, argumentPath != null ? "-x " + Quote(argumentPath) : "" }
                    .Where(a => a.Length > 0));
                return await Task.Run(() =>
                {
                    ChildProcess.Result r;
                    try { r = ChildProcess.Run(StartInfo(exe, workingDir, global + " " + line), P4TimeoutMs, what); }
                    catch (System.ComponentModel.Win32Exception ex)
                    {
                        return (-1, "", "", StartFailure(exe, ex.NativeErrorCode, ex.Message));
                    }
                    if (r.TimedOut) return (-1, r.StdOut ?? "", "", $"p4 did not answer within {P4TimeoutMs / 1000}s and was stopped.");
                    if (r.Stopped) return (-1, r.StdOut ?? "", "", "The editor is reloading scripts; call again once it has finished.");
                    return (r.ExitCode, (r.StdOut ?? "").Replace("\r\n", "\n"), r.StdErr ?? "", (string)null);
                }).ConfigureAwait(false);
            }
            finally
            {
                try { if (argumentPath != null && File.Exists(argumentPath)) File.Delete(argumentPath); } catch { /* a stray argument file in Temp/ is inert */ }
            }
        }

        /// <summary>Get the Windows ANSI code page that p4 receives arguments in.</summary>
        private static System.Text.Encoding AnsiEncoding()
        {
            if (!System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows)) return null;
            try { return System.Text.Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.ANSICodePage); }
            catch (Exception) { return null; }
        }

        /// <summary>Locate p4 on PATH or in the Perforce install folders.</summary>
        /// <remarks>Runs on a pool thread, so it asks the runtime for the OS, not Unity.</remarks>
        private static string FindP4()
        {
            var windows = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows);
            var name = windows ? "p4.exe" : "p4";
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                try
                {
                    var candidate = Path.Combine(dir.Trim().Trim('"'), name);
                    if (dir.Trim().Length > 0 && File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException) { /* a malformed PATH entry */ }
            }
            var standard = windows
                ? new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) }
                    .Where(d => !string.IsNullOrEmpty(d)).Select(d => Path.Combine(d, "Perforce", name))
                : new[] { "/usr/local/bin/p4", "/opt/homebrew/bin/p4", "/usr/bin/p4" };
            return standard.FirstOrDefault(File.Exists) ?? name;
        }

        /// <summary>Pick the line of a p4 failure worth showing.</summary>
        /// <remarks>p4 client errors put the reason on the line after a heading, so the two are joined.</remarks>
        internal static string FailureSummary(string message)
        {
            var lines = (message ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            if (lines.Count == 0) return "";
            return lines[0].EndsWith(":") && lines.Count > 1 ? lines[0] + " " + lines[1] : lines[0];
        }

        /// <summary>Explain in one line why p4 did not start.</summary>
        /// <remarks>Mono's Win32Exception message holds the whole command line padded with NUL characters, so it is cleaned and used only when p4 was found.</remarks>
        internal static string StartFailure(string exe, int nativeErrorCode, string exceptionMessage)
        {
            if (nativeErrorCode == 2 || nativeErrorCode == 3)
                return $"p4 could not be started: {exe} was not found.";
            var clean = new string((exceptionMessage ?? "").Where(c => c != '\0').ToArray());
            var native = clean.IndexOf("Native error=", StringComparison.Ordinal);
            if (native >= 0) clean = clean.Substring(native + "Native error=".Length);
            return $"p4 could not be started ({exe}): {FailureSummary(clean)}";
        }

        private static McpToolResult Failed(string what, string message)
        {
            var first = FailureSummary(message);
            return ToolError.Conflict($"{what} failed" + (first.Length > 0 ? ": " + first : ""), hint: FailureHint(message));
        }

        private static McpToolResult UnsafePath(string path)
            => ToolError.InvalidArgument("path", path,
                hint: path != null && path.IndexOf('\uFFFD') >= 0
                    ? "The path holds \uFFFD, which p4's JSON output puts where a name on the server is not UTF-8, so it names " +
                      "no file. Ask for its folder (a log or status of the folder works), or find the file in P4V."
                    : "A path relative to the project folder, without quotes or control characters, not starting with '-'.");

        private static McpToolResult UnsafeRevision(string name, string value)
            => ToolError.InvalidArgument(name, value,
                hint: "A Perforce revision: #head, #have, #3, @12 (a changelist), @label. No spaces or quotes.");

        // Paths

        private static string Normalize(string path) => (path ?? "").Replace('\\', '/').TrimEnd('/');

        /// <summary>Make a p4 local path, which can mix separators, relative to the project folder.</summary>
        internal static string ProjectRelative(string localPath, string projectRoot)
            => McpPaths.RelativeTo(localPath, projectRoot) ?? Normalize(localPath);

        /// <summary>Escape @ # % * so Perforce reads them as plain characters, not revision syntax or wildcards.</summary>
        private static string EscapePath(string path) =>
            (path ?? "").Replace("%", "%25").Replace("@", "%40").Replace("#", "%23").Replace("*", "%2A");

        /// <summary>Build the unquoted file spec for a file, a folder or the whole project.</summary>
        private static string ScopeSpec(string root, string path)
        {
            if (string.IsNullOrEmpty(path)) return "...";
            var p = EscapePath(Normalize(path));
            return Directory.Exists(Path.Combine(root, Normalize(path))) ? p + "/..." : p;
        }

        private static string Quote(string value) => "\"" + value + "\"";
    }
}
