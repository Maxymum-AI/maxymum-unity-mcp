// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// The git tools against a real repository: a scratch one under the system temp folder, with
    /// the "project" in a subfolder so project-relative paths are exercised, and a file outside it.
    /// Never inside Assets/, so nothing here imports. The pure rules (.meta pairing, status and
    /// blame parsing) are tested without git.
    /// </summary>
    [TestFixture]
    public class GitToolsRepoTests : ToolTestBase
    {
        string _repo, _project;

        // Pure rules

        [Test]
        public void NeedsMeta_FollowsUnitysImportRules()
        {
            Assert.IsTrue(GitTools.NeedsMeta("Assets/Scripts/Player.cs"));
            Assert.IsTrue(GitTools.NeedsMeta("Assets/Scripts"));
            Assert.IsTrue(GitTools.NeedsMeta("Packages/com.studio.tools/Runtime/A.cs"), "embedded package content");
            Assert.IsFalse(GitTools.NeedsMeta("Assets"), "Assets itself has no .meta");
            Assert.IsFalse(GitTools.NeedsMeta("Packages/com.studio.tools"), "a package folder has no .meta");
            Assert.IsFalse(GitTools.NeedsMeta("Packages/manifest.json"));
            Assert.IsFalse(GitTools.NeedsMeta("Assets/.hidden/x.cs"), "hidden segments are skipped");
            Assert.IsFalse(GitTools.NeedsMeta("Assets/Samples~/x.cs"), "~ segments are skipped");
            Assert.IsFalse(GitTools.NeedsMeta("Assets/cvs/x.cs"));
            Assert.IsFalse(GitTools.NeedsMeta("Assets/x.tmp"));
            Assert.IsFalse(GitTools.NeedsMeta("ProjectSettings/TagManager.asset"));
        }

        [Test]
        public void MetaIssues_FindsEachWayAnAssetAndItsMetaDrift()
        {
            var tracked = new[]
            {
                "Assets/ok.cs", "Assets/ok.cs.meta",
                "Assets/noMeta.cs",                      // .meta untracked (on disk)
                "Assets/lostMeta.cs",                    // .meta nowhere
                "Assets/orphan.png.meta",                // asset gone
                "Assets/untrackedAsset.png.meta",        // asset on disk, not added
                "Assets/deleted.cs", "Assets/deleted.cs.meta", // asset deleted on disk only
                "Assets/Folder.meta", "Assets/Folder/in.cs", "Assets/Folder/in.cs.meta",
                "Assets/Empty.meta",                     // folder on disk with nothing tracked
                "Assets/Samples~/x.cs",                  // Unity skips folders ending in ~
            };
            var files = new HashSet<string> { "Assets/ok.cs", "Assets/ok.cs.meta", "Assets/noMeta.cs", "Assets/noMeta.cs.meta",
                "Assets/lostMeta.cs", "Assets/untrackedAsset.png", "Assets/untrackedAsset.png.meta", "Assets/deleted.cs.meta",
                "Assets/Folder/in.cs", "Assets/Folder/in.cs.meta", "Assets/Empty.meta" };
            var dirs = new HashSet<string> { "Assets/Folder", "Assets/Empty" };

            var issues = GitTools.MetaIssues(tracked, files.Contains, dirs.Contains)
                .ToDictionary(i => i.Path, i => i);

            Assert.AreEqual(GitTools.MetaIssueKind.MetaNotTracked, issues["Assets/noMeta.cs"].Kind);
            Assert.IsTrue(issues["Assets/noMeta.cs"].OtherOnDisk);
            Assert.AreEqual(GitTools.MetaIssueKind.MetaNotTracked, issues["Assets/lostMeta.cs"].Kind);
            Assert.IsFalse(issues["Assets/lostMeta.cs"].OtherOnDisk);
            Assert.AreEqual(GitTools.MetaIssueKind.AssetNotTracked, issues["Assets/orphan.png"].Kind);
            Assert.IsFalse(issues["Assets/orphan.png"].OtherOnDisk);
            Assert.AreEqual(GitTools.MetaIssueKind.AssetNotTracked, issues["Assets/untrackedAsset.png"].Kind);
            Assert.IsTrue(issues["Assets/untrackedAsset.png"].OtherOnDisk);
            Assert.AreEqual(GitTools.MetaIssueKind.DeletedAssetKeptMeta, issues["Assets/deleted.cs"].Kind);
            Assert.AreEqual(GitTools.MetaIssueKind.FolderOnlyByMeta, issues["Assets/Empty"].Kind);
            CollectionAssert.AreEquivalent(
                new[] { "Assets/noMeta.cs", "Assets/lostMeta.cs", "Assets/orphan.png", "Assets/untrackedAsset.png", "Assets/deleted.cs", "Assets/Empty" },
                issues.Keys, "nothing else: a folder with tracked files, a skipped path and a whole pair are fine");
        }

        [Test]
        public void MetaIssues_AFolderWithTrackedFilesNeedsItsOwnMetaTracked()
        {
            // `git add Assets/Scripts` skips Assets/Scripts.meta, which sits beside the folder.
            var tracked = new[]
            {
                "Assets/Scripts/Player.cs", "Assets/Scripts/Player.cs.meta",   // Scripts.meta on disk, not added
                "Assets/Art/Sub/a.png", "Assets/Art/Sub/a.png.meta",           // neither Art.meta nor Sub.meta anywhere
                "Assets/Kept.meta", "Assets/Kept/k.cs", "Assets/Kept/k.cs.meta", // folder and its .meta both tracked
                "Packages/com.studio.tools/Runtime.meta",
                "Packages/com.studio.tools/Runtime/A.cs", "Packages/com.studio.tools/Runtime/A.cs.meta",
            };
            var files = new HashSet<string>(tracked) { "Assets/Scripts.meta" };
            var issues = GitTools.MetaIssues(tracked, files.Contains, p => false).ToDictionary(i => i.Path, i => i);

            CollectionAssert.AreEquivalent(new[] { "Assets/Scripts", "Assets/Art", "Assets/Art/Sub" }, issues.Keys,
                "Assets itself and a package's own folder need no .meta; a folder with its .meta tracked is fine");
            Assert.AreEqual(GitTools.MetaIssueKind.MetaNotTracked, issues["Assets/Scripts"].Kind);
            Assert.IsTrue(issues["Assets/Scripts"].IsFolder);
            Assert.IsTrue(issues["Assets/Scripts"].OtherOnDisk);
            StringAssert.Contains("beside the folder", issues["Assets/Scripts"].Fix());
            Assert.IsFalse(issues["Assets/Art/Sub"].OtherOnDisk);
        }

        [Test]
        public void MetaIssues_ASubmoduleUnderAssetsIsAFolderNotADeletedAsset()
        {
            // ls-files lists a submodule as one gitlink path, which is a folder on disk. That is not a deleted asset.
            var tracked = new[] { "Assets/Plugins.meta", "Assets/Plugins/Lib", "Assets/Plugins/Lib.meta" };
            var files = new HashSet<string> { "Assets/Plugins.meta", "Assets/Plugins/Lib.meta" };
            var dirs = new HashSet<string> { "Assets/Plugins", "Assets/Plugins/Lib" };

            CollectionAssert.IsEmpty(GitTools.MetaIssues(tracked, files.Contains, dirs.Contains).Select(i => i.Kind + " " + i.Path),
                "a submodule with its folder .meta tracked is the correct setup");

            // Gone from disk altogether, it is still reported.
            dirs.Remove("Assets/Plugins/Lib");
            var gone = GitTools.MetaIssues(tracked, files.Contains, dirs.Contains);
            Assert.AreEqual(1, gone.Count, string.Join(", ", gone.Select(i => i.Kind + " " + i.Path)));
            Assert.AreEqual(GitTools.MetaIssueKind.DeletedAssetKeptMeta, gone[0].Kind);
            Assert.AreEqual("Assets/Plugins/Lib", gone[0].Path);
        }

        [Test]
        public void ChunkArguments_KeepsEachCommandLineShort_AndLosesNothing()
        {
            var args = Enumerable.Range(0, 100).Select(i => "\"Assets/some/long/folder/name/file" + i + ".png.meta\"").ToList();
            var chunks = GitTools.ChunkArguments(args, 500);
            Assert.Greater(chunks.Count, 1);
            Assert.IsTrue(chunks.All(c => string.Join(" ", c).Length <= 500));
            CollectionAssert.AreEqual(args, chunks.SelectMany(c => c).ToList(), "every argument, in order");
            Assert.AreEqual(0, GitTools.ChunkArguments(new string[0], 500).Count, "nothing to check runs nothing");
            Assert.AreEqual(1, GitTools.ChunkArguments(new[] { new string('x', 900) }, 500).Count,
                "an argument longer than the limit still gets its own chunk");
        }

        [Test]
        public void ParseStatus_ReadsBranchRenamesAndProjectRelativePaths()
        {
            var z = "## main...origin/main [ahead 2, behind 1]\0 M proj/Assets/a.cs\0R  proj/Assets/new.cs\0proj/Assets/old.cs\0?? outside.txt\0";
            var s = GitTools.ParseStatus(z, "proj");
            Assert.AreEqual("main", s.Branch);
            Assert.AreEqual("origin/main", s.Upstream);
            Assert.AreEqual(2, s.Ahead);
            Assert.AreEqual(1, s.Behind);
            Assert.AreEqual(3, s.Changes.Count);
            Assert.AreEqual("Assets/a.cs", s.Changes[0].Path);
            Assert.AreEqual("Assets/new.cs", s.Changes[1].Path);
            Assert.AreEqual("Assets/old.cs", s.Changes[1].OriginalPath);
            Assert.AreEqual("../outside.txt", s.Changes[2].Path);
            Assert.AreEqual("master", GitTools.ParseStatus("## No commits yet on master\0", "").Branch);

            // A HEAD naming no branch makes git print a bare "## " fused onto the first entry.
            var fused = GitTools.ParseStatus("## ?? .claude/\0?? Assets/\0", "");
            Assert.IsNull(fused.Branch);
            CollectionAssert.AreEqual(new[] { ".claude/", "Assets/" }, fused.Changes.Select(c => c.Path).ToList());

            // With nothing to list, only the bare header and a newline remain.
            var bare = GitTools.ParseStatus("## \n", "");
            Assert.IsNull(bare.Branch);
            Assert.AreEqual(0, bare.Changes.Count);
        }

        [Test]
        public void ParseStatus_AWorkTreeRenameCarriesItsOriginalPath()
        {
            // After `git add -N` on a moved file, the rename source follows as its own NUL field.
            var s = GitTools.ParseStatus("## main\0 R proj/Assets/new.cs\0proj/Assets/old.cs\0\n", "proj");
            Assert.AreEqual(1, s.Changes.Count, "the rename source is not an entry of its own");
            Assert.AreEqual(" ", s.Changes[0].Index);
            Assert.AreEqual("R", s.Changes[0].Worktree);
            Assert.AreEqual("Assets/new.cs", s.Changes[0].Path);
            Assert.AreEqual("Assets/old.cs", s.Changes[0].OriginalPath);
        }

        [Test]
        public void ParseStatus_AnUnbornBranchWithAnUpstreamIsNamedWithoutTheNoCommitsPrefix()
        {
            // A clone of an empty remote has no commit yet but has an upstream.
            var s = GitTools.ParseStatus("## No commits yet on main...origin/main [gone]\0?? a.txt\0\n", "");
            Assert.AreEqual("main", s.Branch);
            Assert.AreEqual("origin/main", s.Upstream);
            Assert.AreEqual(0, s.Ahead);
            Assert.AreEqual(0, s.Behind);
            Assert.AreEqual(1, s.Changes.Count);
            Assert.AreEqual("a.txt", s.Changes[0].Path);
        }

        [Test]
        public void ProjectRelative_ClimbsOutOfNestedFolders()
        {
            Assert.AreEqual("Assets/x.cs", GitTools.ProjectRelative("Assets/x.cs", ""));
            Assert.AreEqual("Assets/x.cs", GitTools.ProjectRelative("a/b/Assets/x.cs", "a/b"));
            Assert.AreEqual("../../README.md", GitTools.ProjectRelative("README.md", "a/b"));
        }

        [Test]
        public void IsSafePath_RefusesOnlyWhatBreaksTheArgument()
        {
            Assert.IsTrue(GitArgs.IsSafePath(null));
            Assert.IsTrue(GitArgs.IsSafePath("Assets/My Folder/a b.cs"), "spaces are fine inside a quoted argument");
            Assert.IsFalse(GitArgs.IsSafePath("--output=x"));
            Assert.IsFalse(GitArgs.IsSafePath("Assets/a\"b"));
            Assert.IsFalse(GitArgs.IsSafePath("Assets/a\nb"));
        }

        // Against a real repository

        [SetUp]
        public void MakeRepo()
        {
            if (!GitCheckpointStore.IsGitAvailable) Assert.Ignore("git not on PATH");
            _repo = Path.Combine(Path.GetTempPath(), "MaxymumGitToolsTests_" + System.Guid.NewGuid().ToString("N"));
            _project = Path.Combine(_repo, "proj");
            Directory.CreateDirectory(Path.Combine(_project, "Assets"));
            Git(_repo, "init -q");
            Write("proj/Assets/a.cs", "line one\nline two\nline three\n");
            Write("proj/Assets/a.cs.meta", "guid: 1\n");
            Write("proj/Assets/noMeta.txt", "x\n");
            Write("proj/Assets/orphan.png.meta", "guid: 2\n");
            Write("outside.txt", "not in the project\n");
            Git(_repo, "add -A");
            Commit("first");
            GitTools.ProjectRootOverrideForTests = _project;
        }

        [TearDown]
        public void DeleteRepo()
        {
            GitTools.ProjectRootOverrideForTests = null;
            if (_repo == null || !Directory.Exists(_repo)) return;
            // git writes its objects read only, which Directory.Delete refuses on Windows.
            foreach (var f in Directory.GetFiles(_repo, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_repo, true);
        }

        [Test]
        public async Task Status_IsScopedToTheProjectWithProjectRelativePaths_AndPages()
        {
            Write("proj/Assets/a.cs", "changed\n");
            Write("proj/Assets/new.txt", "new\n");
            Write("outside.txt", "changed too\n");

            var scoped = Body(await GitTools.Status());
            Assert.AreEqual(2, scoped["totalCount"].Value<int>(), scoped.ToString());
            CollectionAssert.AreEquivalent(new[] { "Assets/a.cs", "Assets/new.txt" },
                scoped["changes"].Select(c => c["path"].Value<string>()));

            var all = Body(await GitTools.Status(projectOnly: false));
            CollectionAssert.Contains(all["changes"].Select(c => c["path"].Value<string>()).ToList(), "../outside.txt");

            var page = Body(await GitTools.Status(limit: 1));
            Assert.AreEqual(1, page["changes"].Count());
            Assert.IsTrue(page["truncated"].Value<bool>());
        }

        // git_log pages with an offset. git_diff and git_show read on past their cut and can list only
        // the changed files.
        static Task<McpToolResult> Call(string method, JObject args) =>
            InvokeAsync(typeof(GitTools).GetMethod(method), args);

        [Test]
        public async Task TheLogIsPaged()
        {
            Write("proj/Assets/a.cs", "second\n"); Git(_repo, "add -A"); Commit("second");
            Write("proj/Assets/a.cs", "third\n"); Git(_repo, "add -A"); Commit("third");

            var result = await Call(nameof(GitTools.Log), new JObject { ["limit"] = 1, ["offset"] = 1 });
            AssertSuccess(result);
            var body = ParseJson(result);
            Assert.AreEqual(3, body["totalCount"]?.Value<int>(), body.ToString());
            Assert.AreEqual("second", body["commits"]?[0]?["subject"]?.Value<string>(), body.ToString());
            Assert.AreEqual(true, body["truncated"]?.Value<bool>(), body.ToString());
        }

        [Test]
        public async Task ADiffIsReadOnPastItsCut_AndCanListOnlyTheFiles()
        {
            Write("proj/Assets/a.cs", "changed\n");
            var full = ParseJson(await Call(nameof(GitTools.Diff), new JObject()))["diff"].Value<string>();

            var rest = await Call(nameof(GitTools.Diff), new JObject { ["charOffset"] = 10 });
            AssertSuccess(rest);
            Assert.AreEqual(full.Substring(10), ParseJson(rest)["diff"]?.Value<string>());

            var files = await Call(nameof(GitTools.Diff), new JObject { ["filesOnly"] = true });
            AssertSuccess(files);
            var list = ParseJson(files)["files"] as JArray;
            Assert.IsNotNull(list, files.Content[0].Text);
            Assert.AreEqual("Assets/a.cs", list.Single()["path"]?.Value<string>());
            Assert.AreEqual("M", list.Single()["status"]?.Value<string>());

            var shown = await Call(nameof(GitTools.Show), new JObject { ["filesOnly"] = true });
            AssertSuccess(shown);
            var shownFiles = (ParseJson(shown)["files"] as JArray)?.Select(f => f["path"]?.Value<string>()).ToList();
            CollectionAssert.Contains(shownFiles, "Assets/a.cs", shown.Content[0].Text);
        }

        [Test]
        public async Task APathEndingInABackslashStillMatches()
        {
            // A trailing backslash must not escape the closing quote.
            Write("proj/Assets/a.cs", "changed\n");
            var forward = Body(await GitTools.Status(path: "Assets/"));
            var backslash = Body(await GitTools.Status(path: "Assets\\"));
            Assert.AreEqual(1, forward["totalCount"].Value<int>(), forward.ToString());
            Assert.AreEqual(forward["totalCount"].Value<int>(), backslash["totalCount"].Value<int>(), backslash.ToString());
            Assert.AreEqual(1, Body(await GitTools.Log(path: "Assets\\"))["totalCount"].Value<int>());
        }

        [Test]
        public async Task ShowFile_ReturnsTheCommittedContent_AndALineRange()
        {
            Write("proj/Assets/a.cs", "rewritten\n");
            var head = Body(await GitTools.ShowFile("Assets/a.cs"));
            Assert.AreEqual("line one\nline two\nline three\n", head["content"].Value<string>());
            Assert.AreEqual(3, head["totalLines"].Value<int>());

            var range = Body(await GitTools.ShowFile("Assets/a.cs", startLine: 2, endLine: 3));
            Assert.AreEqual("line two\nline three", range["content"].Value<string>());

            var missing = await GitTools.ShowFile("Assets/never.cs");
            Assert.IsTrue(missing is McpToolResult r && r.IsError, "a file not at that revision is an error");
            StringAssert.Contains("NotFound", ((McpToolResult)missing).Content[0].Text);
        }

        [Test]
        public async Task Diff_BetweenTwoRevisions_AndAgainstARevision()
        {
            Write("proj/Assets/a.cs", "line one\nline 2\nline three\n");
            Git(_repo, "add -A");
            Commit("second");
            Write("proj/Assets/a.cs", "line one\nline 2\nline 3\n");

            var between = Body(await GitTools.Diff(path: "Assets/a.cs", revision: "HEAD~1", toRevision: "HEAD"));
            StringAssert.Contains("+line 2", between["diff"].Value<string>());
            StringAssert.DoesNotContain("+line 3", between["diff"].Value<string>(), "the working tree is not in a two-revision diff");

            var vsWorkingTree = Body(await GitTools.Diff(path: "Assets/a.cs", revision: "HEAD~1"));
            StringAssert.Contains("+line 3", vsWorkingTree["diff"].Value<string>());

            var bad = await GitTools.Diff(toRevision: "HEAD");
            Assert.IsTrue(bad is McpToolResult rb && rb.IsError, "toRevision alone is refused");
        }

        [Test]
        public async Task Diff_AndShow_KeepALineEndingOnlyChangeVisible()
        {
            // The diff keeps each line's own ending, so a CRLF to LF change stays visible.
            Git(_repo, "config core.autocrlf false");
            Write("proj/Assets/crlf.txt", "foo\r\nbar\r\n");
            Git(_repo, "add -A");
            Commit("crlf");
            Write("proj/Assets/crlf.txt", "foo\nbar\n");

            var diff = Body(await GitTools.Diff(path: "Assets/crlf.txt"))["diff"].Value<string>();
            StringAssert.Contains("-foo\r\n", diff, "the removed line keeps its CR");
            StringAssert.Contains("+foo\n", diff);
            StringAssert.DoesNotContain("+foo\r", diff, "the added line has none");

            Git(_repo, "add -A");
            Commit("normalize");
            var show = Body(await GitTools.Show("HEAD"))["output"].Value<string>();
            StringAssert.Contains("-foo\r\n", show, "a committed normalisation shows the same way");

            Write("proj/Assets/crlf.txt", "foo\nb\rar\n");
            var lone = Body(await GitTools.Diff(path: "Assets/crlf.txt"))["diff"].Value<string>();
            var hunk = lone.Substring(lone.IndexOf("@@", System.StringComparison.Ordinal));
            foreach (var line in hunk.Split('\n').Skip(1).Where(l => l.Length > 0))
                Assert.IsTrue(" +-\\".IndexOf(line[0]) >= 0, "a lone CR stays inside its line: " + lone);
        }

        [Test]
        public async Task Blame_OverARange_ReturnsOneEntryPerLine()
        {
            var one = Body(await GitTools.BlameLine("Assets/a.cs", 2));
            Assert.AreEqual("line two", one["content"].Value<string>());

            var range = Body(await GitTools.BlameLine("Assets/a.cs", 1, endLine: 3));
            var lines = (JArray)range["lines"];
            Assert.AreEqual(3, lines.Count);
            Assert.AreEqual("line three", lines[2]["content"].Value<string>());
            Assert.AreEqual(3, lines[2]["line"].Value<int>());
        }

        [Test]
        public async Task CheckMeta_ReportsTheRepositorysDrift()
        {
            var body = Body(await GitTools.CheckMeta());
            var byPath = body["issues"].ToDictionary(i => i["path"].Value<string>(), i => i["kind"].Value<string>());
            Assert.AreEqual("MetaNotTracked", byPath["Assets/noMeta.txt"], body.ToString());
            Assert.AreEqual("AssetNotTracked", byPath["Assets/orphan.png"], body.ToString());
            Assert.AreEqual(2, body["totalCount"].Value<int>(), "a.cs and its .meta are a whole pair: " + body);
        }

        [Test]
        public async Task CheckMeta_ASubmoduleWithItsFolderMetaTrackedIsNotReported()
        {
            // A submodule gitlink (mode 160000). update-index accepts any commit id, so no second repo is needed.
            Git(_repo, "update-index --add --cacheinfo 160000,0123456789abcdef0123456789abcdef01234567,proj/Assets/Lib");
            Directory.CreateDirectory(Path.Combine(_project, "Assets", "Lib"));
            Write("proj/Assets/Lib.meta", "guid: 3\n");
            Git(_repo, "add proj/Assets/Lib.meta");

            var body = Body(await GitTools.CheckMeta());
            CollectionAssert.DoesNotContain(body["issues"].Select(i => i["path"].Value<string>()).ToList(), "Assets/Lib", body.ToString());
            Assert.AreEqual(2, body["totalCount"].Value<int>(), "only the base repository's two issues: " + body);
        }

        // Helpers

        void Write(string repoRelative, string text) =>
            File.WriteAllText(Path.Combine(_repo, repoRelative.Replace('/', Path.DirectorySeparatorChar)), text);

        void Commit(string message) =>
            Git(_repo, $"-c user.name=test -c user.email=test@example.com commit -q -m \"{message}\"");

        static void Git(string dir, string args)
        {
            var r = ChildProcess.Run(new ProcessStartInfo { FileName = "git", Arguments = args, WorkingDirectory = dir }, 30_000, "git (test)");
            Assert.AreEqual(0, r.ExitCode, $"git {args} failed: {r.StdErr}");
        }

        static JObject Body(object result)
        {
            if (result is McpToolResult r)
            {
                Assert.IsFalse(r.IsError, "tool failed: " + r.Content[0].Text);
                return JObject.Parse(r.Content[0].Text);
            }
            return JObject.FromObject(result);
        }
    }
}
