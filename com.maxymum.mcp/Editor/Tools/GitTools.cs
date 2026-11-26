// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Maxymum.Mcp;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    /// <summary>
    /// Read the user's own Git repository by running the git binary on PATH in the project folder.
    /// Paths going in and out are relative to the project folder, which may sit below the repository root.
    /// </summary>
    [McpToolGroup("Git")]
    // Only the test seam below is static state, and a test sets and clears it around itself.
    [NoAutoStaticsCleanup]
    internal static class GitTools
    {
        // The %x1f and %x1e format separators, which never occur in a commit message.
        private const char Unit = '\u001f';
        private const char Record = '\u001e';

        // Long enough for status on a big repository, short enough that git stuck on a lock or
        // credential helper cannot hold the call forever.
        private const int GitTimeoutMs = 30_000;
        private const int MaxOutputChars = 100_000;

        /// <summary>Project folder the tools use in tests.</summary>
        internal static string ProjectRootOverrideForTests;

        // Tools

        [McpTool("Current branch, upstream, ahead/behind, and changed files (staged, unstaged, untracked), sorted by path " +
                 "and paged. Paths are relative to the project folder. Read-only.")]
        public static async Task<object> Status(
            [McpDescription("Only changes inside the project folder. False includes the whole repository " +
                            "when the project sits inside a larger one; those paths start with ../.")] bool projectOnly = true,
            [McpDescription("File or folder to limit the status to, relative to the project folder.")] string path = null,
            [McpDescription("Changes to skip, for paging.")] [McpRange(0, 1_000_000)] int offset = 0,
            [McpDescription("Changes to return.")] [McpRange(1, 1000)] int limit = 200)
        {
            if (!TryEnsureGitRepo(out var projectRoot, out var err)) return err;
            if (!GitArgs.IsSafePath(path)) return UnsafePath(path);

            var scope = !string.IsNullOrEmpty(path) ? QuotePath(path) : (projectOnly ? "." : null);
            var args = "status --porcelain=v1 -b -z" + (scope != null ? " -- " + scope : "");
            var (exitCode, stdout, stderr) = await RunGit(projectRoot, args).ConfigureAwait(false);
            if (exitCode != 0) return Failed("git status", exitCode, stderr);

            var prefix = await RepoPrefix(projectRoot).ConfigureAwait(false);
            var parsed = ParseStatus(stdout, prefix);
            var page = parsed.Changes.OrderBy(c => c.Path, System.StringComparer.Ordinal).Skip(offset).Take(limit)
                .Select(c => c.OriginalPath != null
                    ? (object)new { index = c.Index, worktree = c.Worktree, status = StatusLabel(c.Index[0], c.Worktree[0]), path = c.Path, originalPath = c.OriginalPath }
                    : new { index = c.Index, worktree = c.Worktree, status = StatusLabel(c.Index[0], c.Worktree[0]), path = c.Path })
                .ToList();

            return new
            {
                branch = parsed.Branch,
                upstream = parsed.Upstream,
                ahead = parsed.Ahead,
                behind = parsed.Behind,
                totalCount = parsed.Changes.Count,
                offset,
                truncated = offset + page.Count < parsed.Changes.Count,
                changes = page
            };
        }

        [McpTool("Return commits, newest first, as structured entries (sha, short sha, author, date, subject). Paged: totalCount/truncated say whether older ones exist; offset/limit walk them. Read-only.")]
        public static async Task<object> Log(
            [McpDescription("Commits to return")] [McpRange(1, 200)] int limit = 20,
            [McpDescription("Newer commits to skip, for paging")] [McpRange(0, int.MaxValue)] int offset = 0,
            [McpDescription("Restrict to commits touching this path (file or directory), relative to the project folder.")] string path = null,
            [McpDescription("Branch/ref.")] string revision = "HEAD")
        {
            if (!TryEnsureGitRepo(out var projectRoot, out var err)) return err;
            if (!GitArgs.IsSafeRef(revision)) return UnsafeRef(nameof(revision), revision);
            if (!GitArgs.IsSafePath(path)) return UnsafePath(path);

            const string format = "--pretty=format:%H%x1f%h%x1f%an%x1f%ae%x1f%aI%x1f%s%x1e";
            var pathArgs = string.IsNullOrEmpty(path) ? "" : " -- " + QuotePath(path);
            var args = $"log --skip={offset} -n {limit} {format} {revision}" + pathArgs;

            var (exitCode, stdout, stderr) = await RunGit(projectRoot, args).ConfigureAwait(false);
            if (exitCode != 0) return Failed("git log", exitCode, stderr);

            var commits = new List<object>();
            foreach (var record in stdout.Split(Record))
            {
                var trimmed = record.Trim('\n', '\r', ' ');
                if (string.IsNullOrEmpty(trimmed)) continue;
                var parts = trimmed.Split(Unit);
                if (parts.Length < 6) continue;
                commits.Add(new
                {
                    sha = parts[0],
                    shortSha = parts[1],
                    author = parts[2],
                    email = parts[3],
                    date = parts[4],
                    subject = parts[5]
                });
            }

            var (countExit, countOut, _) = await RunGit(projectRoot, $"rev-list --count {revision}" + pathArgs).ConfigureAwait(false);
            int total = countExit == 0 && int.TryParse(countOut.Trim(), out var n) ? n : offset + commits.Count;
            return new
            {
                totalCount = total,
                returned = commits.Count,
                offset,
                truncated = offset + commits.Count < total,
                commits
            };
        }

        [McpTool("List branches and tags so the agent can discover the revision names that git_log / git_show / git_diff accept. Returns the current branch plus local branch and tag names; set includeRemotes=true to also list remote-tracking branches. Read-only.")]
        public static async Task<object> ListRefs(
            [McpDescription("Also include remote-tracking branches (e.g. origin/main).")] bool includeRemotes = false)
        {
            if (!TryEnsureGitRepo(out var projectRoot, out var err)) return err;

            string currentBranch = null;
            var (headExit, headOut, _) = await RunGit(projectRoot, "rev-parse --abbrev-ref HEAD").ConfigureAwait(false);
            if (headExit == 0)
            {
                var head = headOut.Trim();
                // A detached HEAD reports the literal "HEAD", which is not a branch name.
                currentBranch = head == "HEAD" || head.Length == 0 ? null : head;
            }

            // %(refname:short) gives the bare name that Log, Show and Diff accept.
            var (branchExit, branchOut, branchErr) = await RunGit(projectRoot,
                "for-each-ref --format=%(refname:short) refs/heads/").ConfigureAwait(false);
            if (branchExit != 0) return Failed("git for-each-ref", branchExit, branchErr);

            var (tagExit, tagOut, tagErr) = await RunGit(projectRoot,
                "for-each-ref --format=%(refname:short) refs/tags/").ConfigureAwait(false);
            if (tagExit != 0) return Failed("git for-each-ref", tagExit, tagErr);

            var branches = SplitRefs(branchOut);
            var tags = SplitRefs(tagOut);

            if (!includeRemotes)
                return new { currentBranch, branches, tags };

            var (remoteExit, remoteOut, remoteErr) = await RunGit(projectRoot,
                "for-each-ref --format=%(refname:short) refs/remotes/").ConfigureAwait(false);
            if (remoteExit != 0) return Failed("git for-each-ref", remoteExit, remoteErr);

            return new { currentBranch, branches, tags, remotes = SplitRefs(remoteOut) };
        }

        [McpTool("Return a unified diff. With no revision: unstaged changes (staged=true for the index against HEAD). With " +
                 "revision: the working tree (or, staged=true, the index) against that revision. With revision and " +
                 "toRevision: between the two. Restrict to a path to keep output small. Truncated at ~100KB.")]
        public static async Task<object> Diff(
            [McpDescription("File or directory to diff, relative to the project folder. Omit for the whole repository.")] string path = null,
            [McpDescription("Use the staging area: the index against HEAD, or against revision when given.")] bool staged = false,
            [McpDescription("Context lines around each hunk")] [McpRange(0, 20)] int contextLines = 3,
            [McpDescription("Revision to diff against (sha, branch, tag, HEAD~2). Omit for the index.")] string revision = null,
            [McpDescription("Second revision: diff revision against this one instead of against the working tree.")] string toRevision = null,
            [McpDescription("Only list the changed files with their status (M, A, D, R…), no patch")] bool filesOnly = false,
            [McpDescription("Characters of the patch to skip: pass nextCharOffset to read on past a cut")] [McpRange(0, int.MaxValue)] int charOffset = 0)
        {
            if (!TryEnsureGitRepo(out var projectRoot, out var err)) return err;
            if (!GitArgs.IsSafeRef(revision)) return UnsafeRef(nameof(revision), revision);
            if (!GitArgs.IsSafeRef(toRevision)) return UnsafeRef(nameof(toRevision), toRevision);
            if (!GitArgs.IsSafePath(path)) return UnsafePath(path);
            if (!string.IsNullOrEmpty(toRevision) && string.IsNullOrEmpty(revision))
                return ToolError.InvalidArgument(nameof(toRevision), toRevision, hint: "toRevision needs revision: it is the second end of a diff between two revisions.");
            if (!string.IsNullOrEmpty(toRevision) && staged)
                return ToolError.InvalidArgument(nameof(staged), staged, hint: "a diff between two revisions has no staging area; leave staged false.");

            var refs = (staged ? " --cached" : "")
                + (string.IsNullOrEmpty(revision) ? "" : " " + revision)
                + (string.IsNullOrEmpty(toRevision) ? "" : " " + toRevision)
                + (string.IsNullOrEmpty(path) ? "" : " -- " + QuotePath(path));

            if (filesOnly)
            {
                var (filesExit, filesOut, filesErr) = await RunGit(projectRoot, "diff --name-status --relative" + refs).ConfigureAwait(false);
                if (filesExit != 0) return Failed("git diff", filesExit, filesErr);
                var files = ParseNameStatus(filesOut);
                return new { staged, path, revision, toRevision, totalCount = files.Count, files };
            }

            var (exitCode, stdout, stderr) = await RunGitPatch(projectRoot, "diff", $"-U{contextLines}" + refs).ConfigureAwait(false);
            if (exitCode != 0) return Failed("git diff", exitCode, stderr);

            var chunk = Chunk(stdout, charOffset);
            return new
            {
                staged,
                path,
                revision,
                toRevision,
                lengthChars = stdout.Length,
                charOffset = chunk.Offset,
                truncated = chunk.Truncated,
                nextCharOffset = chunk.Truncated ? chunk.Offset + chunk.Text.Length : (int?)null,
                diff = chunk.Text
            };
        }

        [McpTool("Return metadata and unified diff for a single commit. Defaults to HEAD.")]
        public static async Task<object> Show(
            [McpDescription("Commit ref: sha, branch, tag, HEAD, HEAD~1.")] string revision = "HEAD",
            [McpDescription("Omit diff body; return only metadata.")] bool metadataOnly = false,
            [McpDescription("Context lines around each hunk")] [McpRange(0, 20)] int contextLines = 3,
            [McpDescription("Only list the files the commit changed, with their status (M, A, D, R…), no patch")] bool filesOnly = false,
            [McpDescription("Characters of the output to skip: pass nextCharOffset to read on past a cut")] [McpRange(0, int.MaxValue)] int charOffset = 0)
        {
            if (!TryEnsureGitRepo(out var projectRoot, out var err)) return err;
            if (!GitArgs.IsSafeRef(revision)) return UnsafeRef(nameof(revision), revision);

            if (filesOnly)
            {
                var (filesExit, filesOut, filesErr) = await RunGit(projectRoot, $"show --name-status --relative --pretty=format: {revision}").ConfigureAwait(false);
                if (filesExit != 0) return Failed("git show", filesExit, filesErr);
                var files = ParseNameStatus(filesOut);
                return new { revision, totalCount = files.Count, files };
            }

            // Only the patch needs its line endings kept.
            var (exitCode, stdout, stderr) = metadataOnly
                ? await RunGit(projectRoot, $"show --no-patch --pretty=format:%H%x1f%an%x1f%ae%x1f%aI%x1f%P%x1f%s%x1f%b {revision}").ConfigureAwait(false)
                : await RunGitPatch(projectRoot, "show", $"-U{contextLines} {revision}").ConfigureAwait(false);
            if (exitCode != 0) return Failed("git show", exitCode, stderr);

            if (metadataOnly)
            {
                var parts = stdout.TrimEnd().Split(Unit);
                if (parts.Length < 7)
                    return ToolError.Conflict("Unexpected git show output", hint: stdout);
                return new
                {
                    sha = parts[0],
                    author = parts[1],
                    email = parts[2],
                    date = parts[3],
                    parents = parts[4].Split(' ').Where(s => s.Length > 0).ToArray(),
                    subject = parts[5],
                    body = parts[6]
                };
            }

            var chunk = Chunk(stdout, charOffset);
            return new
            {
                revision,
                lengthChars = stdout.Length,
                charOffset = chunk.Offset,
                truncated = chunk.Truncated,
                nextCharOffset = chunk.Truncated ? chunk.Offset + chunk.Text.Length : (int?)null,
                output = chunk.Text
            };
        }

        // Return one MaxOutputChars slice from charOffset, so long output can be read in pieces.
        private static (string Text, int Offset, bool Truncated) Chunk(string all, int charOffset)
        {
            var offset = System.Math.Min(System.Math.Max(0, charOffset), all.Length);
            var length = System.Math.Min(MaxOutputChars, all.Length - offset);
            return (all.Substring(offset, length), offset, offset + length < all.Length);
        }

        // "M<tab>path" and "R100<tab>old<tab>new" lines from --name-status.
        private static List<object> ParseNameStatus(string text)
        {
            var files = new List<object>();
            foreach (var line in text.Split('\n'))
            {
                var parts = line.TrimEnd('\r').Split('\t');
                if (parts.Length < 2 || parts[0].Length == 0) continue;
                var status = parts[0].Substring(0, 1);
                files.Add(parts.Length >= 3
                    ? (object)new { status, path = parts[2], oldPath = parts[1] }
                    : new { status, path = parts[1] });
            }
            return files;
        }

        [McpTool("A file's content as it was at a revision (\"what did this script look like before?\"), optionally a line " +
                 "range. Line endings come back as \\n whatever the file uses. A binary file is reported by size, not " +
                 "dumped. Truncated at ~100KB. Read-only.")]
        public static async Task<object> ShowFile(
            [McpDescription("File path relative to the project folder.")] string path,
            [McpDescription("Commit ref: sha, branch, tag, HEAD, HEAD~1.")] string revision = "HEAD",
            [McpDescription("First line to return (1-based). 0 = from the start.")] [McpRange(0, 10_000_000)] int startLine = 0,
            [McpDescription("Last line to return (inclusive). 0 = to the end.")] [McpRange(0, 10_000_000)] int endLine = 0)
        {
            if (string.IsNullOrEmpty(path))
                return ToolError.InvalidArgument(nameof(path), path, hint: "provide a file path relative to the project folder.");
            if (!TryEnsureGitRepo(out var projectRoot, out var err)) return err;
            if (!GitArgs.IsSafeRef(revision)) return UnsafeRef(nameof(revision), revision);
            if (!GitArgs.IsSafePath(path)) return UnsafePath(path);
            if (endLine > 0 && startLine > endLine)
                return ToolError.InvalidArgument(nameof(endLine), endLine, hint: "endLine must be at least startLine.");

            // "rev:./path" resolves against the working directory, which is the project folder.
            var spec = revision + ":./" + path.Replace('\\', '/').TrimStart('/');
            var (exitCode, stdout, stderr) = await RunGit(projectRoot, "show " + Quote(spec)).ConfigureAwait(false);
            if (exitCode != 0)
            {
                if (stderr.Contains("does not exist") || stderr.Contains("exists on disk, but not in"))
                    return ToolError.NotFound($"File at {revision}", path,
                        hint: "git_log with this path lists the revisions that have it; a renamed file has its old name there.");
                return Failed("git show", exitCode, stderr);
            }

            if (stdout.IndexOf('\0') >= 0)
                return new { path, revision, binary = true, lengthChars = stdout.Length, note = "Binary file: content not returned." };

            var lines = stdout.Split('\n');
            int totalLines = stdout.EndsWith("\n") ? lines.Length - 1 : lines.Length;
            string content = stdout;
            if (startLine > 0 || endLine > 0)
            {
                int from = System.Math.Max(1, startLine), to = endLine > 0 ? System.Math.Min(endLine, totalLines) : totalLines;
                content = from > to ? "" : string.Join("\n", lines.Skip(from - 1).Take(to - from + 1));
            }
            var truncated = content.Length > MaxOutputChars;
            return new
            {
                path,
                revision,
                totalLines,
                startLine,
                endLine,
                truncated,
                content = truncated ? content.Substring(0, MaxOutputChars) + "\n... (content truncated)" : content
            };
        }

        [McpTool("Blame (sha, author, date, summary, content) for a file line, or for each line of a range with endLine. " +
                 "Useful to find which commit last touched some lines.")]
        public static async Task<object> BlameLine(
            [McpDescription("File path relative to the project folder")] string path,
            [McpDescription("1-based line number")] int line,
            [McpDescription("Last line of a range (inclusive, at most 500 lines). 0 = just line.")] [McpRange(0, 10_000_000)] int endLine = 0)
        {
            if (string.IsNullOrEmpty(path))
                return ToolError.InvalidArgument("path", path, hint: "provide a file path relative to the project root.");
            if (line < 1)
                return ToolError.InvalidArgument("line", line, hint: "must be >= 1");
            if (endLine != 0 && endLine < line)
                return ToolError.InvalidArgument(nameof(endLine), endLine, hint: "endLine must be at least line, or 0 for one line.");
            if (endLine - line >= 500)
                return ToolError.InvalidArgument(nameof(endLine), endLine, hint: "at most 500 lines per call; page through a longer range.");
            if (!TryEnsureGitRepo(out var projectRoot, out var err)) return err;
            if (!GitArgs.IsSafePath(path)) return UnsafePath(path);

            var last = endLine > 0 ? endLine : line;
            var (exitCode, stdout, stderr) = await RunGit(projectRoot, $"blame -L {line},{last} --line-porcelain -- {QuotePath(path)}").ConfigureAwait(false);
            if (exitCode != 0) return Failed("git blame", exitCode, stderr);

            var entries = ParseLinePorcelain(stdout);
            if (entries.Count == 0) return ToolError.Conflict("Unexpected git blame output", hint: stdout);
            var first = entries[0];
            if (endLine <= line)
                return new
                {
                    path, line, sha = first.Sha, shortSha = Short(first.Sha), author = first.Author, email = first.Email,
                    unixTime = first.Time, summary = first.Summary, content = first.Content
                };
            return new
            {
                path,
                line,
                endLine,
                lines = entries.Select((e, i) => new
                {
                    line = line + i, sha = e.Sha, shortSha = Short(e.Sha), author = e.Author, email = e.Email,
                    unixTime = e.Time, summary = e.Summary, content = e.Content
                }).ToList()
            };
        }

        [McpTool("Unity assets and their .meta files out of step in git, the mistake that breaks references for everyone " +
                 "else: an asset tracked without its .meta (says whether the .meta is untracked, ignored or missing), a " +
                 ".meta tracked without its asset, an asset deleted on disk while its .meta stays, and a folder kept only " +
                 "by its .meta (git does not keep empty folders, so Unity on another machine deletes that .meta). Covers " +
                 "Assets/ and embedded packages. Paged. Read-only.")]
        public static async Task<object> CheckMeta(
            [McpDescription("Issues to skip, for paging.")] [McpRange(0, 1_000_000)] int offset = 0,
            [McpDescription("Issues to return.")] [McpRange(1, 1000)] int limit = 200)
        {
            if (!TryEnsureGitRepo(out var projectRoot, out var err)) return err;

            var (lsExit, lsOut, lsErr) = await RunGit(projectRoot, "ls-files -z -- Assets Packages").ConfigureAwait(false);
            if (lsExit != 0) return Failed("git ls-files", lsExit, lsErr);
            // The line reader leaves a newline after the last entry.
            var tracked = lsOut.Split('\0').Select(p => p.Trim('\n')).Where(p => p.Length > 0).ToList();

            var issues = MetaIssues(tracked, p => File.Exists(Path.Combine(projectRoot, p)),
                p => Directory.Exists(Path.Combine(projectRoot, p)));

            // Ask check-ignore about this page's untracked .meta files only, chunked under the Windows
            // command line limit. A failed run reads as nothing ignored.
            var page = issues.Skip(offset).Take(limit).ToList();
            var untrackedMetas = page.Where(i => i.Kind == MetaIssueKind.MetaNotTracked && i.OtherOnDisk)
                .Select(i => i.Path + ".meta").ToList();
            var ignored = new HashSet<string>(System.StringComparer.Ordinal);
            foreach (var chunk in ChunkArguments(untrackedMetas.Select(QuotePath), MaxArgumentChars))
            {
                var (_, ignoredOut, _) = await RunGit(projectRoot, "check-ignore -- " + string.Join(" ", chunk)).ConfigureAwait(false);
                foreach (var l in ignoredOut.Split('\n'))
                    if (l.Trim().Length > 0) ignored.Add(l.Trim().Replace('\\', '/'));
            }
            foreach (var i in page)
                if (i.Kind == MetaIssueKind.MetaNotTracked && ignored.Contains(i.Path + ".meta")) i.MetaIgnored = true;

            return new
            {
                totalCount = issues.Count,
                offset,
                truncated = offset + page.Count < issues.Count,
                trackedFiles = tracked.Count,
                issues = page.Select(i => new { kind = i.KindName, path = i.Path, detail = i.Detail(), fix = i.Fix() }).ToList()
            };
        }

        // .meta rules

        internal enum MetaIssueKind { MetaNotTracked, AssetNotTracked, DeletedAssetKeptMeta, FolderOnlyByMeta }

        internal sealed class MetaIssue
        {
            public MetaIssueKind Kind;
            /// <summary>The asset (never the .meta), relative to the project folder.</summary>
            public string Path;
            /// <summary>The untracked half, the .meta or the asset, exists on disk.</summary>
            public bool OtherOnDisk;
            public bool MetaIgnored;
            /// <summary>A folder with tracked files, rather than a tracked file (MetaNotTracked only).</summary>
            public bool IsFolder;

            public string KindName => Kind.ToString();

            public string Detail()
            {
                if (IsFolder && Kind == MetaIssueKind.MetaNotTracked)
                    return MetaIgnored ? "Folder with tracked files; its .meta (beside the folder) is on disk but ignored by .gitignore."
                        : OtherOnDisk ? "Folder with tracked files; its .meta (beside the folder) is on disk but not tracked."
                        : "Folder with tracked files and no .meta at all.";
                switch (Kind)
                {
                    case MetaIssueKind.MetaNotTracked:
                        return MetaIgnored ? "Tracked asset; its .meta is on disk but ignored by .gitignore."
                            : OtherOnDisk ? "Tracked asset; its .meta is on disk but not tracked."
                            : "Tracked asset with no .meta at all.";
                    case MetaIssueKind.AssetNotTracked:
                        return OtherOnDisk ? "Tracked .meta; the asset is on disk but not tracked."
                            : "Tracked .meta for an asset that no longer exists.";
                    case MetaIssueKind.DeletedAssetKeptMeta:
                        return "The asset was deleted on disk; its .meta is still there.";
                    default:
                        return "A folder that holds no tracked files, kept in git only by its .meta.";
                }
            }

            public string Fix()
            {
                if (IsFolder && Kind == MetaIssueKind.MetaNotTracked)
                    return MetaIgnored ? "Stop ignoring .meta files in .gitignore, then git add the folder's .meta."
                        : OtherOnDisk ? "git add the folder's .meta: it sits beside the folder, so adding the folder does not add it."
                        : "Let Unity import the folder to create its .meta, then add it.";
                switch (Kind)
                {
                    case MetaIssueKind.MetaNotTracked:
                        return MetaIgnored ? "Stop ignoring .meta files in .gitignore, then git add the .meta."
                            : OtherOnDisk ? "git add the .meta with its asset."
                            : "Let Unity import the asset to create the .meta, then add it — a NEW .meta gets a new GUID, so check nothing referenced the old one.";
                    case MetaIssueKind.AssetNotTracked:
                        return OtherOnDisk ? "git add the asset with its .meta." : "git rm the leftover .meta.";
                    case MetaIssueKind.DeletedAssetKeptMeta:
                        return "Delete the .meta too (Unity does so when the asset is deleted inside the editor), or restore the asset.";
                    default:
                        return "Put a tracked file in the folder, or delete the folder and its .meta.";
                }
            }
        }

        /// <summary>Find .meta issues from the tracked paths and what is on disk. Disk checks are passed in so tests need no repository.</summary>
        internal static List<MetaIssue> MetaIssues(IEnumerable<string> trackedPaths,
            System.Func<string, bool> fileExists, System.Func<string, bool> directoryExists)
        {
            var tracked = new HashSet<string>(trackedPaths.Select(p => p.Replace('\\', '/')), System.StringComparer.Ordinal);
            // Every folder holding a tracked file, so a folder .meta can be told from an orphan.
            var trackedFolders = new HashSet<string>(System.StringComparer.Ordinal);
            foreach (var p in tracked)
                for (int slash = p.LastIndexOf('/'); slash > 0; slash = p.LastIndexOf('/', slash - 1))
                    if (!trackedFolders.Add(p.Substring(0, slash))) break;

            var issues = new List<MetaIssue>();
            foreach (var p in tracked.OrderBy(x => x, System.StringComparer.Ordinal))
            {
                if (p.EndsWith(".meta", System.StringComparison.Ordinal))
                {
                    var asset = p.Substring(0, p.Length - 5);
                    if (!NeedsMeta(asset) || tracked.Contains(asset)) continue;
                    if (trackedFolders.Contains(asset)) continue;
                    if (directoryExists(asset))
                        issues.Add(new MetaIssue { Kind = MetaIssueKind.FolderOnlyByMeta, Path = asset });
                    else
                        issues.Add(new MetaIssue { Kind = MetaIssueKind.AssetNotTracked, Path = asset, OtherOnDisk = fileExists(asset) });
                }
                else
                {
                    if (!NeedsMeta(p) || tracked.Contains(p + ".meta")) continue;
                    issues.Add(new MetaIssue { Kind = MetaIssueKind.MetaNotTracked, Path = p, OtherOnDisk = fileExists(p + ".meta") });
                }
            }

            // Git never lists folders, and adding a folder leaves out the .meta beside it.
            foreach (var folder in trackedFolders)
            {
                if (!NeedsMeta(folder) || tracked.Contains(folder + ".meta")) continue;
                issues.Add(new MetaIssue { Kind = MetaIssueKind.MetaNotTracked, Path = folder, IsFolder = true,
                    OtherOnDisk = fileExists(folder + ".meta") });
            }

            // The asset is gone from disk while both stay tracked. A folder at a tracked path is a
            // submodule, and its .meta is the folder's own.
            foreach (var p in tracked)
            {
                if (p.EndsWith(".meta", System.StringComparison.Ordinal) || !NeedsMeta(p)) continue;
                if (tracked.Contains(p + ".meta") && !fileExists(p) && !directoryExists(p) && fileExists(p + ".meta"))
                    issues.Add(new MetaIssue { Kind = MetaIssueKind.DeletedAssetKeptMeta, Path = p });
            }
            return issues.OrderBy(i => i.Path, System.StringComparer.Ordinal).ThenBy(i => i.Kind).ToList();
        }

        /// <summary>Tell whether Unity gives <paramref name="path"/> a .meta, following its import skip rules for Assets/ and embedded packages.</summary>
        internal static bool NeedsMeta(string path)
        {
            var segments = path.Replace('\\', '/').Split('/');
            if (segments.Length < 2) return false;
            if (segments[0] == "Assets") { }
            else if (segments[0] == "Packages") { if (segments.Length < 3) return false; }
            else return false;
            foreach (var s in segments.Skip(1))
            {
                if (s.Length == 0 || s[0] == '.' || s.EndsWith("~", System.StringComparison.Ordinal)) return false;
                if (string.Equals(s, "cvs", System.StringComparison.OrdinalIgnoreCase)) return false;
            }
            return !path.EndsWith(".tmp", System.StringComparison.OrdinalIgnoreCase);
        }

        // Parsing

        internal sealed class StatusEntry
        {
            public string Index, Worktree, Path, OriginalPath;
        }

        internal sealed class ParsedStatus
        {
            public string Branch, Upstream;
            public int Ahead, Behind;
            public readonly List<StatusEntry> Changes = new List<StatusEntry>();
        }

        /// <summary>
        /// Parse git status --porcelain=v1 -b -z output into project relative paths.
        /// A rename or copy in either column is followed by its original path as the next entry.
        /// <paramref name="repoPrefix"/> is the project folder's path inside the repository.
        /// </summary>
        internal static ParsedStatus ParseStatus(string stdout, string repoPrefix)
        {
            var result = new ParsedStatus();
            var entries = stdout.Split('\0');
            for (int i = 0; i < entries.Length; i++)
            {
                var e = entries[i];
                if (e.Length == 0) continue;
                if (e.StartsWith("## ", System.StringComparison.Ordinal))
                {
                    var rest = e.Substring(3);
                    // With no branch, git fuses a bare "## " onto the first entry. A branch name holds
                    // no space, so an "XY path" shape is that entry.
                    if (!LooksLikeEntry(rest))
                    {
                        ParseBranch(rest, result);
                        continue;
                    }
                    e = rest;
                }
                if (e.Length < 4) continue;
                var entry = new StatusEntry { Index = e[0].ToString(), Worktree = e[1].ToString(), Path = ProjectRelative(e.Substring(3), repoPrefix) };
                // Check both columns, since git add -N on a moved file gives " R" plus a source field.
                if ((e[0] == 'R' || e[0] == 'C' || e[1] == 'R' || e[1] == 'C') && i + 1 < entries.Length)
                    entry.OriginalPath = ProjectRelative(entries[++i], repoPrefix);
                result.Changes.Add(entry);
            }
            return result;
        }

        static bool LooksLikeEntry(string s) =>
            s.Length >= 4 && s[2] == ' ' && " MADRCU?!".IndexOf(s[0]) >= 0 && " MADRCU?!".IndexOf(s[1]) >= 0;

        static void ParseBranch(string rest, ParsedStatus result)
        {
            // With no branch and no changes, only the line reader's newline follows "## ".
            rest = rest.Trim();
            if (rest.Length == 0) return;
            var bracket = rest.IndexOf(" [", System.StringComparison.Ordinal);
            var head = bracket >= 0 ? rest.Substring(0, bracket) : rest;
            // Before the first commit git prints "No commits yet on main...origin/main [gone]".
            const string unborn = "No commits yet on ";
            if (head.StartsWith(unborn, System.StringComparison.Ordinal)) head = head.Substring(unborn.Length);
            var sep = head.IndexOf("...", System.StringComparison.Ordinal);
            if (sep >= 0) { result.Branch = head.Substring(0, sep); result.Upstream = head.Substring(sep + 3); }
            else result.Branch = head;
            if (bracket < 0) return;
            foreach (var part in rest.Substring(bracket + 2).TrimEnd(']').Split(','))
            {
                var p = part.Trim();
                if (p.StartsWith("ahead ", System.StringComparison.Ordinal)) int.TryParse(p.Substring(6), out result.Ahead);
                else if (p.StartsWith("behind ", System.StringComparison.Ordinal)) int.TryParse(p.Substring(7), out result.Behind);
            }
        }

        /// <summary>Make a repository path relative to the project folder, climbing out with ../ where needed.</summary>
        internal static string ProjectRelative(string repoPath, string repoPrefix)
        {
            repoPath = repoPath.Replace('\\', '/');
            if (string.IsNullOrEmpty(repoPrefix)) return repoPath;
            var prefix = repoPrefix.TrimEnd('/') + "/";
            if (repoPath.StartsWith(prefix, System.StringComparison.Ordinal)) return repoPath.Substring(prefix.Length);
            var up = string.Concat(Enumerable.Repeat("../", prefix.Split(new[] { '/' }, System.StringSplitOptions.RemoveEmptyEntries).Length));
            return up + repoPath;
        }

        internal sealed class BlameEntry
        {
            public string Sha, Author, Email, Summary, Content;
            public long Time;
        }

        /// <summary>Parse git blame --line-porcelain output, where every line carries its full header and then the line after a tab.</summary>
        internal static List<BlameEntry> ParseLinePorcelain(string stdout)
        {
            var list = new List<BlameEntry>();
            BlameEntry cur = null;
            foreach (var raw in stdout.Split('\n'))
            {
                var l = raw.TrimEnd('\r');
                if (cur == null)
                {
                    if (l.Length < 40) continue;
                    var space = l.IndexOf(' ');
                    cur = new BlameEntry { Sha = space < 0 ? l : l.Substring(0, space) };
                    continue;
                }
                if (l.StartsWith("\t", System.StringComparison.Ordinal)) { cur.Content = l.Substring(1); list.Add(cur); cur = null; }
                else if (l.StartsWith("author ", System.StringComparison.Ordinal)) cur.Author = l.Substring(7);
                else if (l.StartsWith("author-mail ", System.StringComparison.Ordinal)) cur.Email = l.Substring(12).Trim('<', '>');
                else if (l.StartsWith("author-time ", System.StringComparison.Ordinal)) long.TryParse(l.Substring(12), out cur.Time);
                else if (l.StartsWith("summary ", System.StringComparison.Ordinal)) cur.Summary = l.Substring(8);
            }
            return list;
        }

        // Helpers

        private static bool TryEnsureGitRepo(out string projectRoot, out McpToolResult err)
        {
            projectRoot = ProjectRootOverrideForTests ?? Path.GetDirectoryName(Application.dataPath);
            err = null;

            var dir = projectRoot;
            while (!string.IsNullOrEmpty(dir))
            {
                var gitPath = Path.Combine(dir, ".git");
                if (Directory.Exists(gitPath) || File.Exists(gitPath)) return true;
                var parent = Path.GetDirectoryName(dir);
                if (parent == dir) break;
                dir = parent;
            }

            err = ToolError.Conflict("Not a git repository",
                hint: "no .git folder found at or above the project root.");
            return false;
        }

        /// <summary>Read the project folder's path inside the repository.</summary>
        private static async Task<string> RepoPrefix(string projectRoot)
        {
            var (exit, stdout, _) = await RunGit(projectRoot, "rev-parse --show-prefix").ConfigureAwait(false);
            return exit == 0 ? stdout.Trim().TrimEnd('/') : "";
        }

        /// <summary>Run one git command on a pool thread. core.quotepath=off keeps non ASCII paths readable.</summary>
        private static Task<(int exitCode, string stdout, string stderr)> RunGit(string workingDir, string args)
        {
            return Task.Run(() =>
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "git",
                    Arguments = "-c core.quotepath=off " + args,
                    WorkingDirectory = workingDir,
                    StandardOutputEncoding = System.Text.Encoding.UTF8,
                    StandardErrorEncoding = System.Text.Encoding.UTF8
                };
                ChildProcess.Result r;
                try { r = ChildProcess.Run(psi, GitTimeoutMs, "git " + args.Split(' ')[0]); }
                catch (System.ComponentModel.Win32Exception ex)
                {
                    return (-1, "", "git could not be started (" + ex.Message + "); is it installed and on PATH?");
                }
                if (r.TimedOut) return (-1, r.StdOut ?? "", $"git did not answer within {GitTimeoutMs / 1000}s and was stopped.");
                if (r.Stopped) return (-1, r.StdOut ?? "", "The editor is reloading scripts; call again once it has finished.");
                // ChildProcess loses line endings anyway, so normalise to \n. RunGitPatch keeps them.
                return (r.ExitCode, (r.StdOut ?? "").Replace("\r\n", "\n"), r.StdErr ?? "");
            });
        }

        /// <summary>
        /// Run a diff or show that writes its patch to a scratch file, so line endings survive byte for byte.
        /// The line reader would blur CRLF changes and split lines at a lone CR. A blob still goes to stdout, so stdout is appended.
        /// </summary>
        private static async Task<(int exitCode, string stdout, string stderr)> RunGitPatch(string workingDir, string subcommand, string args)
        {
            var file = McpPaths.EnsureDirFor(McpPaths.Temp("git", System.Guid.NewGuid().ToString("N") + ".patch"));
            try
            {
                var (exitCode, stdout, stderr) = await RunGit(workingDir, $"{subcommand} --output={QuotePath(file)} {args}").ConfigureAwait(false);
                if (exitCode != 0) return (exitCode, stdout, stderr);
                var patch = File.Exists(file) ? File.ReadAllText(file, System.Text.Encoding.UTF8) : "";
                return (exitCode, patch + stdout, stderr);
            }
            finally
            {
                try { if (File.Exists(file)) File.Delete(file); } catch { /* a stray patch in Temp/ is inert */ }
            }
        }

        private static McpToolResult Failed(string what, int exitCode, string stderr)
            => ToolError.Conflict($"{what} failed" + (exitCode >= 0 ? $" (exit {exitCode})" : ""), hint: stderr);

        private static McpToolResult UnsafeRef(string name, string value)
            => ToolError.InvalidArgument(name, value,
                hint: "Use a plain git ref or sha (e.g. HEAD, HEAD~3, main, a commit hash). Leading '-', whitespace, and quotes are not allowed.");

        private static McpToolResult UnsafePath(string path)
            => ToolError.InvalidArgument("path", path,
                hint: "A path relative to the project folder, without quotes or control characters, not starting with '-'.");

        private static string Quote(string value) => "\"" + value + "\"";

        /// <summary>Quote a path as one argument with forward slashes. A trailing backslash would otherwise escape the closing quote on Windows.</summary>
        internal static string QuotePath(string path) => Quote(path.Replace('\\', '/'));

        // Leaves room for git's own arguments under the Windows command line limit of 32,767 characters.
        internal const int MaxArgumentChars = 8000;

        /// <summary>Group arguments so each space joined group fits in <paramref name="maxChars"/>. A longer argument gets a group of its own.</summary>
        internal static List<List<string>> ChunkArguments(IEnumerable<string> arguments, int maxChars)
        {
            var chunks = new List<List<string>>();
            List<string> current = null;
            int length = 0;
            foreach (var a in arguments)
            {
                if (current == null || (current.Count > 0 && length + 1 + a.Length > maxChars))
                {
                    current = new List<string>();
                    chunks.Add(current);
                    length = 0;
                }
                length += (current.Count > 0 ? 1 : 0) + a.Length;
                current.Add(a);
            }
            return chunks;
        }

        private static string Short(string sha) => sha != null && sha.Length >= 7 ? sha.Substring(0, 7) : sha;

        private static string[] SplitRefs(string output)
        {
            if (string.IsNullOrEmpty(output)) return new string[0];
            return output
                .Split('\n')
                .Select(l => l.TrimEnd('\r').Trim())
                .Where(l => l.Length > 0)
                .ToArray();
        }

        private static string StatusLabel(char index, char worktree)
        {
            if (index == '?' && worktree == '?') return "untracked";
            if (index == '!' && worktree == '!') return "ignored";
            var labels = new List<string>();
            if (index != ' ') labels.Add($"index:{Describe(index)}");
            if (worktree != ' ') labels.Add($"worktree:{Describe(worktree)}");
            return string.Join("|", labels);
        }

        private static string Describe(char c)
        {
            switch (c)
            {
                case 'M': return "modified";
                case 'A': return "added";
                case 'D': return "deleted";
                case 'R': return "renamed";
                case 'C': return "copied";
                case 'U': return "unmerged";
                default: return c.ToString();
            }
        }
    }

    /// <summary>
    /// Check values put into git arguments against argument injection.
    /// git runs without a shell, so the risks are a leading dash read as an option, whitespace splitting an argument, and a quote ending one early.
    /// Only clearly unsafe shapes are refused, so ordinary refs pass.
    /// </summary>
    internal static class GitArgs
    {
        /// <summary>Tell whether <paramref name="revision"/> is safe in a git command line. An empty ref is safe because git uses its default.</summary>
        public static bool IsSafeRef(string revision)
        {
            if (string.IsNullOrEmpty(revision)) return true;
            if (revision[0] == '-') return false; // option injection such as --output= or -O
            foreach (var c in revision)
            {
                if (char.IsWhiteSpace(c)) return false; // argument splitting
                if (char.IsControl(c)) return false;
                if (c == '"') return false;             // breaks the quoting, and no refname holds one
            }
            return true;
        }

        /// <summary>Tell whether <paramref name="path"/> is safe inside a quoted argument. Spaces are allowed because the argument is quoted.</summary>
        public static bool IsSafePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return true;
            if (path[0] == '-') return false;
            foreach (var c in path)
                if (c == '"' || char.IsControl(c)) return false;
            return true;
        }
    }
}
