// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using Maxymum.Mcp.Tools;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>The perforce tools read p4 -ztag -Mj output. Each record below has the shape p4 sends for a project in a workspace subfolder, mixed separators in clientFile included.</summary>
    [TestFixture]
    public class PerforceToolsTests
    {
        const string ProjectRoot = @"C:\p4\ws\UnityProj";

        const string StatusOut =
            "{\"action\":\"delete\",\"change\":\"default\",\"clientFile\":\"C:/p4/ws\\\\UnityProj\\\\Assets\\\\Materials\\\\Mat.mat\",\"depotFile\":\"//depot/UnityProj/Assets/Materials/Mat.mat\",\"localFile\":\"Assets\\\\Materials\\\\Mat.mat\",\"type\":\"text\",\"workRev\":\"1\"}\n" +
            "{\"action\":\"edit\",\"change\":\"3\",\"clientFile\":\"C:/p4/ws\\\\UnityProj\\\\Assets\\\\Scripts\\\\Player.cs\",\"depotFile\":\"//depot/UnityProj/Assets/Scripts/Player.cs\",\"localFile\":\"Assets\\\\Scripts\\\\Player.cs\",\"type\":\"text\",\"workRev\":\"2\"}\n" +
            "{\"action\":\"add\",\"clientFile\":\"C:/p4/ws\\\\UnityProj\\\\Assets\\\\Scripts\\\\Enemy.cs.meta\",\"depotFile\":\"//depot/UnityProj/Assets/Scripts/Enemy.cs.meta\",\"localFile\":\"Assets\\\\Scripts\\\\Enemy.cs.meta\",\"type\":\"text\",\"workRev\":\"1\"}\n" +
            "{\"code0\":554768759,\"data\":\"Packages/... - no such file(s).\\n\",\"fmt0\":\"[%argc% - no|No] such file(s).\",\"generic\":17,\"severity\":2,\"severityformat\":\"warning\"}\n";

        [Test]
        public void Records_AreReadOneJsonObjectPerLine_WithErrorsAndWarningsApart()
        {
            var parsed = PerforceTools.ParseRecords(StatusOut);
            Assert.AreEqual(3, parsed.Records.Count, "three file records");
            Assert.AreEqual(1, parsed.Warnings.Count, "'no such file(s)' is a warning, not a failure");
            Assert.IsNull(parsed.Error);

            var failed = PerforceTools.ParseRecords(
                "{\"code0\":807672853,\"data\":\"Perforce password (P4PASSWD) invalid or unset.\\n\",\"generic\":36,\"severity\":3,\"severityformat\":\"error\"}\n");
            StringAssert.Contains("P4PASSWD", failed.Error, "a severity-3 record is the command's error");
        }

        [Test]
        public void StatusEntries_AreProjectRelative_SortedByPath_AndSayWhetherTheFileIsOpened()
        {
            var entries = PerforceTools.StatusEntries(PerforceTools.ParseRecords(StatusOut).Records, ProjectRoot);
            CollectionAssert.AreEqual(
                new[] { "Assets/Materials/Mat.mat", "Assets/Scripts/Enemy.cs.meta", "Assets/Scripts/Player.cs" },
                entries.Select(e => e.Path).ToArray());
            var player = entries.Single(e => e.Path == "Assets/Scripts/Player.cs");
            Assert.IsTrue(player.Opened);
            Assert.AreEqual("3", player.Change);
            Assert.AreEqual("edit", player.Action);
            var meta = entries.Single(e => e.Path == "Assets/Scripts/Enemy.cs.meta");
            Assert.IsFalse(meta.Opened, "no change field: p4 reports it as something to reconcile, not an opened file");
        }

        [Test]
        public void TheConnection_ComesFromUnitysPerforceSettings_OnlyInPerforceMode()
        {
            Assert.AreEqual("-p \"localhost:1666\" -u \"dev\" -c \"dev-ws\"",
                PerforceTools.ConnectionArgs(PerforceTools.ConnectionFromSettings("Perforce", "localhost:1666", "dev", "dev-ws")));
            Assert.AreEqual("-p \"ssl:p4:1666\"",
                PerforceTools.ConnectionArgs(PerforceTools.ConnectionFromSettings("Perforce", "ssl:p4:1666", "", null)),
                "an empty setting is left to p4's own P4USER / P4CLIENT");
            Assert.AreEqual("",
                PerforceTools.ConnectionArgs(PerforceTools.ConnectionFromSettings("Visible Meta Files", "localhost:1666", "u", "w")),
                "outside Perforce mode p4 resolves its own connection (environment, P4CONFIG, p4 set)");
        }

        [TestCase("#head", true)]
        [TestCase("#3", true)]
        [TestCase("@12", true)]
        [TestCase("@release_1.2", true)]
        [TestCase("#have", true)]
        [TestCase("3", false)]
        [TestCase("-x", false)]
        [TestCase("#a b", false)]
        [TestCase("@\"x", false)]
        [TestCase("", false)]
        public void Revisions_ArePerforceSpecifiersOnly(string revision, bool safe)
        {
            Assert.AreEqual(safe, PerforceTools.IsSafeRevision(revision));
        }

        /// <summary>
        /// An edit saved with LF in a workspace synced as CRLF makes p4 diff -du list every line as
        /// removed and re-added. -dul shows only the edited lines.
        /// </summary>
        [Test]
        public void TheDiffCommand_ComparesWhatWasAskedFor_AndCanIgnoreLineEndings()
        {
            Assert.AreEqual("diff -du \"Assets/...\"", PerforceTools.DiffArgs("Assets/...", null, null, false));
            Assert.AreEqual("diff -dul \"Assets/A.cs#3\"", PerforceTools.DiffArgs("Assets/A.cs", "#3", null, true));
            Assert.AreEqual("diff2 -du \"Assets/A.cs#1\" \"Assets/A.cs@12\"", PerforceTools.DiffArgs("Assets/A.cs", "#1", "@12", false));
        }

        /// <summary>
        /// p4's own client error is a heading line ending in ':' with the reason
        /// on the next line, and Mono's Win32Exception for a missing executable carries the command
        /// line and hundreds of NUL characters.
        /// </summary>
        [Test]
        public void Failures_ReadAsOneUsefulLine()
        {
            Assert.AreEqual("Perforce client error: Connect to server failed; check $P4PORT.",
                PerforceTools.FailureSummary("Perforce client error:\n\tConnect to server failed; check $P4PORT.\n\tTCP connect to localhost:1999 failed.\n"));
            Assert.AreEqual("Perforce password (P4PASSWD) invalid or unset.",
                PerforceTools.FailureSummary("Perforce password (P4PASSWD) invalid or unset.\n"));

            var notFound = PerforceTools.StartFailure(@"C:\nowhere\p4.exe", nativeErrorCode: 2,
                "ApplicationName='C:\\nowhere\\p4.exe', Native error= The system cannot find the file specified.\r\n\0\0\0\0");
            StringAssert.Contains("not found", notFound);
            StringAssert.Contains(@"C:\nowhere\p4.exe", notFound);
            Assert.AreEqual(-1, notFound.IndexOf('\0'), "no NUL characters reach the model");
            StringAssert.DoesNotContain("ApplicationName", notFound, "nor the process start's internals");
        }

        [Test]
        public void Annotate_GivesEachLineItsChange_UserAndContent()
        {
            const string annotate =
                "{\"action\":\"edit\",\"change\":\"2\",\"depotFile\":\"//depot/UnityProj/Assets/Scripts/Player.cs\",\"rev\":\"2\",\"time\":\"1790853839\",\"type\":\"text\"}\n" +
                "{\"client\":\"dev-ws\",\"data\":\"using UnityEngine;\\r\\n\",\"lower\":\"1\",\"time\":\"2026/10/01 13:23:59\",\"upper\":\"2\",\"user\":\"dev\"}\n" +
                "{\"client\":\"dev-ws\",\"data\":\"    public float speed = 7.5f;\\r\\n\",\"lower\":\"2\",\"time\":\"2026/10/01 13:24:10\",\"upper\":\"2\",\"user\":\"someone\"}\n";
            var lines = PerforceTools.AnnotateLines(PerforceTools.ParseRecords(annotate).Records);
            Assert.AreEqual(2, lines.Count, "the header record is not a line");
            Assert.AreEqual(1, lines[0].Line);
            Assert.AreEqual("1", lines[0].Change, "the change that introduced the line (lower)");
            Assert.AreEqual("using UnityEngine;", lines[0].Content, "line ending stripped");
            Assert.AreEqual("someone", lines[1].User);
        }

        /// <summary>
        /// annotate prints a local date, while log and describe give UTC from the change's epoch.
        /// Each line takes its change's time from <c>changes</c>, so one change reads the same in
        /// every tool. A line whose change is not listed keeps what annotate said.
        /// </summary>
        [Test]
        public void AnnotatedLines_TakeTheirChangesUtcTime()
        {
            const string annotate =
                "{\"action\":\"edit\",\"change\":\"8\",\"depotFile\":\"//depot/UnityProj/Assets/Scripts/Untracked.cs\",\"rev\":\"2\",\"time\":\"1790863493\",\"type\":\"text\"}\n" +
                "{\"client\":\"dev-ws\",\"data\":\"public class Untracked { }\\r\\n\",\"lower\":\"6\",\"time\":\"2026/10/01 15:10:33\",\"upper\":\"8\",\"user\":\"dev\"}\n" +
                "{\"client\":\"dev-ws\",\"data\":\"// second revision\\r\\n\",\"lower\":\"8\",\"time\":\"2026/10/01 16:04:53\",\"upper\":\"8\",\"user\":\"dev\"}\n";
            const string changes =
                "{\"change\":\"8\",\"changeType\":\"public\",\"client\":\"dev-ws\",\"desc\":\"Second revision, for annotate times\",\"path\":\"//depot/UnityProj/Assets/Scripts/*\",\"status\":\"submitted\",\"time\":\"1790863493\",\"user\":\"dev\"}\n" +
                "{\"change\":\"6\",\"changeType\":\"public\",\"client\":\"dev-ws\",\"desc\":\"Add Untracked.cs\\n\",\"path\":\"//depot/UnityProj/Assets/Scripts/*\",\"status\":\"submitted\",\"time\":\"1790860233\",\"user\":\"dev\"}\n";
            var lines = PerforceTools.AnnotateLines(PerforceTools.ParseRecords(annotate).Records);
            PerforceTools.UseChangeTimes(lines, PerforceTools.ChangeEntries(PerforceTools.ParseRecords(changes).Records));
            Assert.AreEqual("2026-10-01T13:10:33Z", lines[0].Time);
            Assert.AreEqual("2026-10-01T14:04:53Z", lines[1].Time);

            var unlisted = PerforceTools.AnnotateLines(PerforceTools.ParseRecords(annotate).Records);
            PerforceTools.UseChangeTimes(unlisted, PerforceTools.ChangeEntries(PerforceTools.ParseRecords("").Records));
            Assert.AreEqual("2026/10/01 15:10:33", unlisted[0].Time, "nothing to take it from: annotate's own time stays");
        }

        [Test]
        public void Print_JoinsTheDataRecords_AndKnowsABinaryFile()
        {
            const string print =
                "{\"action\":\"add\",\"change\":\"1\",\"dataSize\":\"212\",\"depotFile\":\"//depot/UnityProj/Assets/Scripts/Player.cs\",\"fileSize\":\"212\",\"rev\":\"1\",\"time\":\"1790853839\",\"type\":\"text\"}\n" +
                "{\"data\":\"using UnityEngine;\\n\\npublic class Player\"}\n" +
                "{\"data\":\" : MonoBehaviour { }\\n\"}\n" +
                "{\"data\":\"\"}\n";
            var file = PerforceTools.PrintedFile(PerforceTools.ParseRecords(print).Records);
            Assert.AreEqual("using UnityEngine;\n\npublic class Player : MonoBehaviour { }\n", file.Content);
            Assert.AreEqual("1", file.Revision);
            Assert.IsFalse(file.Binary);

            var binary = PerforceTools.PrintedFile(PerforceTools.ParseRecords(
                "{\"action\":\"add\",\"change\":\"4\",\"depotFile\":\"//depot/UnityProj/Assets/tex.png\",\"fileSize\":\"300\",\"rev\":\"1\",\"type\":\"binary\"}\n{\"data\":\"x\"}\n").Records);
            Assert.IsTrue(binary.Binary);
            Assert.AreEqual(300, binary.Size);
        }

        [Test]
        public void Changes_AreStructuredEntriesWithAnIsoTime()
        {
            const string changes =
                "{\"change\":\"2\",\"changeType\":\"public\",\"client\":\"dev-ws\",\"desc\":\"Faster player, note about jumping\",\"path\":\"//depot/UnityProj/Assets/Scripts/*\",\"status\":\"submitted\",\"time\":\"1790853839\",\"user\":\"dev\"}\n";
            var entry = PerforceTools.ChangeEntries(PerforceTools.ParseRecords(changes).Records).Single();
            Assert.AreEqual("2", entry.Change);
            Assert.AreEqual("dev", entry.User);
            Assert.AreEqual("Faster player, note about jumping", entry.Description);
            Assert.AreEqual("2026-10-01T11:23:59Z", entry.Time, "the change's epoch as UTC");
        }

        /// <summary>A Perforce file is tracked when it is at head and not opened for delete, or opened for add. A .meta left after a delete and an add without its .meta are the two mistakes.</summary>
        [Test]
        public void CheckMeta_ReadsTheDepotAsGitToolsReadsTheIndex()
        {
            const string fstat =
                "{\"clientFile\":\"C:/p4/ws\\\\UnityProj\\\\Assets\\\\Materials.meta\",\"headAction\":\"add\"}\n" +
                "{\"action\":\"delete\",\"clientFile\":\"C:/p4/ws\\\\UnityProj\\\\Assets\\\\Materials\\\\Mat.mat\",\"headAction\":\"add\"}\n" +
                "{\"clientFile\":\"C:/p4/ws\\\\UnityProj\\\\Assets\\\\Materials\\\\Mat.mat.meta\",\"headAction\":\"add\"}\n" +
                "{\"action\":\"add\",\"clientFile\":\"C:/p4/ws\\\\UnityProj\\\\Assets\\\\Scripts\\\\Enemy.cs\"}\n" +
                "{\"clientFile\":\"C:/p4/ws\\\\UnityProj\\\\Assets\\\\Old.cs\",\"headAction\":\"delete\"}\n";
            var tracked = PerforceTools.TrackedPaths(PerforceTools.ParseRecords(fstat).Records, ProjectRoot);
            CollectionAssert.AreEquivalent(
                new[] { "Assets/Materials.meta", "Assets/Materials/Mat.mat.meta", "Assets/Scripts/Enemy.cs" }, tracked,
                "opened for delete, and deleted at head, are not tracked; opened for add is");

            StringAssert.Contains("p4 add", PerforceTools.MetaFix(GitTools.MetaIssueKind.MetaNotTracked, isFolder: false, otherOnDisk: true, ignored: false));
            StringAssert.Contains("p4 delete", PerforceTools.MetaFix(GitTools.MetaIssueKind.AssetNotTracked, isFolder: false, otherOnDisk: false, ignored: false));
            StringAssert.DoesNotContain("git", PerforceTools.MetaDetail(GitTools.MetaIssueKind.FolderOnlyByMeta, isFolder: false, otherOnDisk: false, ignored: false));
        }

        /// <summary>p4 cannot add a .meta that P4IGNORE matches, so the issue says it is ignored. p4 ignores -i prints plain lines even under -Mj, with the workspace path half in each separator.</summary>
        [Test]
        public void AnIgnoredMeta_IsNamedAsIgnored_SoTheFixIsNotAnAddThatFails()
        {
            var ignored = PerforceTools.IgnoredPaths(
                "C:/p4/ws/UnityProj\\Assets/Scripts/Enemy.cs.meta ignored\n" +
                "C:/p4/ws/UnityProj\\Library/x.bin ignored\n", ProjectRoot);
            CollectionAssert.AreEquivalent(new[] { "Assets/Scripts/Enemy.cs.meta", "Library/x.bin" }, ignored);

            StringAssert.Contains("P4IGNORE", PerforceTools.MetaDetail(GitTools.MetaIssueKind.MetaNotTracked, isFolder: false, otherOnDisk: true, ignored: true));
            var fix = PerforceTools.MetaFix(GitTools.MetaIssueKind.MetaNotTracked, isFolder: false, otherOnDisk: true, ignored: true);
            StringAssert.Contains("P4IGNORE", fix);
            StringAssert.StartsWith("Stop ignoring", fix);
        }

        /// <summary>With no P4IGNORE, p4 status lists Library, Temp, Logs and UserSettings as files to add, and a real Library holds tens of thousands. So the disk scan keeps to the folders Unity versions, while opened files cover the whole project.</summary>
        [Test]
        public void TheDiskScan_KeepsToTheFoldersUnityVersions_UnlessAPathIsGiven()
        {
            var scope = PerforceTools.UnopenedScanScope(ProjectRoot, null);
            StringAssert.Contains("\"Assets/...\"", scope);
            StringAssert.Contains("\"Packages/...\"", scope);
            StringAssert.Contains("\"ProjectSettings/...\"", scope);
            StringAssert.DoesNotContain("Library", scope);
            Assert.AreEqual("\"Library/x.bin\"", PerforceTools.UnopenedScanScope(ProjectRoot, "Library/x.bin"),
                "a path asked for is scanned as asked");
        }

        [Test]
        public void StatusEntries_ListAFileOnce_WhenItIsBothOpenedAndScanned()
        {
            var records = PerforceTools.ParseRecords(StatusOut + StatusOut.Replace("\"change\":\"3\",", "")).Records;
            var entries = PerforceTools.StatusEntries(records, ProjectRoot);
            Assert.AreEqual(3, entries.Count, "the same files twice");
            Assert.IsTrue(entries.Single(e => e.Path == "Assets/Scripts/Player.cs").Opened, "the opened record wins");
        }

        /// <summary>
        /// -C auto makes a non-Unicode server refuse every command ("Unicode clients require a unicode enabled server"), so a charset is
        /// passed only when p4 info says the server is Unicode, and then utf8, which is how the
        /// output is read.
        /// </summary>
        [Test]
        public void TheCharset_IsUtf8_OnlyForAUnicodeServer()
        {
            Assert.AreEqual("-C utf8", PerforceTools.CharsetArgs(Newtonsoft.Json.Linq.JObject.Parse("{\"clientName\":\"*unknown*\",\"unicode\":\"enabled\"}")));
            Assert.AreEqual("", PerforceTools.CharsetArgs(Newtonsoft.Json.Linq.JObject.Parse("{\"clientName\":\"dev-ws\",\"serverServices\":\"standard\"}")));
        }

        /// <summary>describe under -ztag gives the change and its files as indexed fields and no diff.</summary>
        [Test]
        public void Describe_ReadsTheChangeAndItsIndexedFiles()
        {
            const string shelved =
                "{\"action0\":\"edit\",\"change\":\"5\",\"changeType\":\"public\",\"client\":\"other-ws\",\"depotFile0\":\"//depot/UnityProj/Assets/Scripts/Player.cs\",\"desc\":\"Other dev: tweak player (shelved for review)\\n\",\"digest0\":\"0618AE434414917535061584C3309583\",\"fileSize0\":\"243\",\"rev0\":\"2\",\"shelved\":\"\",\"status\":\"pending\",\"time\":\"1790856265\",\"type0\":\"text\",\"user\":\"other\"}\n";
            var change = PerforceTools.DescribeChange(PerforceTools.ParseRecords(shelved).Records);
            Assert.AreEqual("5", change.Change);
            Assert.AreEqual("other", change.User);
            Assert.AreEqual("pending", change.Status);
            Assert.IsTrue(change.Shelved);
            Assert.AreEqual("Other dev: tweak player (shelved for review)", change.Description);
            var file = change.Files.Single();
            Assert.AreEqual("//depot/UnityProj/Assets/Scripts/Player.cs", file.DepotFile);
            Assert.AreEqual("2", file.Revision);
            Assert.AreEqual("edit", file.Action);

            Assert.IsNull(PerforceTools.DescribeChange(PerforceTools.ParseRecords(
                "{\"code0\":554768749,\"data\":\"99 - no such changelist.\\n\",\"generic\":17,\"severity\":2,\"severityformat\":\"warning\"}\n").Records),
                "an unknown change has no record");
        }

        [Test]
        public void Describe_TakesTheDiffFromThePlainOutput()
        {
            const string plain =
                "Change 2 by dev@dev-ws on 2026/10/01 13:23:59\n\n\tFaster player, note about jumping\n\n" +
                "Affected files ...\n\n... //depot/UnityProj/Assets/Scripts/Player.cs#2 edit\n\nDifferences ...\n\n" +
                "==== //depot/UnityProj/Assets/Scripts/Player.cs#2 (text) ====\n\n@@ -10,3 +10,4 @@\n     }\n }\n     // jump later\n+    // jump later\n";
            var diff = PerforceTools.DescribeDiff(plain);
            StringAssert.StartsWith("==== //depot/UnityProj/Assets/Scripts/Player.cs#2 (text) ====", diff);
            StringAssert.EndsWith("+    // jump later\n", diff);
            Assert.AreEqual("", PerforceTools.DescribeDiff("Change 3 by u@c on 2026/10/01 *pending*\n\n\tNo files\n"));
        }

        /// <summary>Reads opened -a, since fstat -Oa scans every file and hits MaxResults on a big depot. A lock shows as ourLock on the holder's record, and the project path comes from the depot path through p4 where.</summary>
        [Test]
        public void OthersOpen_SaysWhoHasEachFile_AndWhoHoldsTheLock()
        {
            const string opened =
                "{\"action\":\"delete\",\"change\":\"default\",\"client\":\"dev-ws\",\"clientFile\":\"//dev-ws/UnityProj/Assets/Materials/Mat.mat\",\"depotFile\":\"//depot/UnityProj/Assets/Materials/Mat.mat\",\"haveRev\":\"1\",\"rev\":\"1\",\"type\":\"text\",\"user\":\"dev\"}\n" +
                "{\"action\":\"edit\",\"change\":\"3\",\"client\":\"dev-ws\",\"clientFile\":\"//dev-ws/UnityProj/Assets/Scripts/Player.cs\",\"depotFile\":\"//depot/UnityProj/Assets/Scripts/Player.cs\",\"haveRev\":\"2\",\"rev\":\"2\",\"type\":\"text\",\"user\":\"dev\"}\n" +
                "{\"action\":\"edit\",\"change\":\"default\",\"client\":\"other-ws\",\"clientFile\":\"//other-ws/UnityProj/Assets/Materials/Mat.mat.meta\",\"depotFile\":\"//depot/UnityProj/Assets/Materials/Mat.mat.meta\",\"haveRev\":\"1\",\"ourLock\":\"\",\"rev\":\"1\",\"type\":\"text\",\"user\":\"other\"}\n" +
                "{\"action\":\"edit\",\"change\":\"5\",\"client\":\"other-ws\",\"clientFile\":\"//other-ws/UnityProj/Assets/Scripts/Player.cs\",\"depotFile\":\"//depot/UnityProj/Assets/Scripts/Player.cs\",\"haveRev\":\"2\",\"rev\":\"2\",\"type\":\"text\",\"user\":\"other\"}\n" +
                "{\"action\":\"edit\",\"change\":\"9\",\"client\":\"remote-ws\",\"clientFile\":\"//remote-ws/Elsewhere/x.txt\",\"depotFile\":\"//depot/Elsewhere/x.txt\",\"rev\":\"1\",\"type\":\"text\",\"user\":\"remote\"}\n";
            const string where = "{\"clientFile\":\"//dev-ws/UnityProj/...\",\"depotFile\":\"//depot/UnityProj/...\",\"path\":\"C:/p4/ws\\\\UnityProj\\\\...\"}\n";
            var prefix = PerforceTools.ProjectDepotPrefix(PerforceTools.ParseRecords(where).Records);
            Assert.AreEqual("//depot/UnityProj", prefix);

            var files = PerforceTools.OthersOpen(PerforceTools.ParseRecords(opened).Records, "dev-ws", prefix);
            Assert.AreEqual(3, files.Count, "files only this workspace has open are not listed; one outside the project still is");
            var far = files.Single(f => f.DepotFile == "//depot/Elsewhere/x.txt");
            Assert.IsNull(far.Path, "outside the project's mapping there is no project path");
            var meta = files.Single(f => f.Path == "Assets/Materials/Mat.mat.meta");
            Assert.AreEqual("other@other-ws", meta.LockedBy);
            var opener = meta.OpenedBy.Single();
            Assert.AreEqual("other", opener.User);
            Assert.AreEqual("other-ws", opener.Client);
            Assert.AreEqual("edit", opener.Action);
            Assert.AreEqual("default", opener.Change);
            var player = files.Single(f => f.Path == "Assets/Scripts/Player.cs");
            Assert.IsNull(player.LockedBy);
            Assert.AreEqual("edit", player.MyAction, "also opened here, in change 3");
            Assert.AreEqual("5", player.OpenedBy.Single().Change);
        }

        /// <summary>
        /// p4 takes its current directory from PWD when that is set, before the process's own
        /// (a Unity started from a shell in another folder would resolve "..." there, "not under
        /// client's root"). Output is read as Latin-1, which keeps every byte, because each line is
        /// decoded as what its bytes are (UTF-8 or the ANSI code page, see DecodeOutput).
        /// </summary>
        [Test]
        public void EveryP4Run_StartsInTheProjectFolder_AndKeepsTheOutputsBytes()
        {
            var psi = PerforceTools.StartInfo("p4.exe", @"C:\Proj", "-ztag -Mj info");
            Assert.AreEqual(@"C:\Proj", psi.EnvironmentVariables["PWD"]);
            Assert.AreEqual(@"C:\Proj", psi.WorkingDirectory);
            Assert.AreEqual("iso-8859-1", psi.StandardOutputEncoding?.WebName);
        }

        /// <summary>A Unicode server under -C utf8 sends UTF-8. A non Unicode server can hold a name in the ANSI code page or in UTF-8, depending on which client stored it. So each line is UTF-8 when its bytes are and ANSI otherwise.</summary>
        [Test]
        public void Output_IsDecodedAsTheServerStoresNames()
        {
            var latin1 = System.Text.Encoding.GetEncoding("iso-8859-1");
            var cp1252 = System.Text.Encoding.GetEncoding(1252);
            string Raw(params byte[] bytes) => latin1.GetString(bytes);
            Assert.AreEqual("Ün", PerforceTools.DecodeOutput(Raw(0xC3, 0x9C, 0x6E), cp1252));
            Assert.AreEqual("Café", PerforceTools.DecodeOutput(Raw(0x43, 0x61, 0x66, 0xE9), cp1252));
            Assert.AreEqual("Café", PerforceTools.DecodeOutput(Raw(0x43, 0x61, 0x66, 0xC3, 0xA9), cp1252),
                "UTF-8 from a non-Unicode server (all of p4's JSON, and the names Unity's provider stores) stays UTF-8");
            Assert.AreEqual("Café\nCafé\n",
                PerforceTools.DecodeOutput(Raw(0x43, 0x61, 0x66, 0xE9, 0x0A, 0x43, 0x61, 0x66, 0xC3, 0xA9, 0x0A), cp1252),
                "each line is read on its own, since one server holds names in both encodings");
            Assert.AreEqual("Ün", PerforceTools.DecodeOutput(Raw(0xC3, 0x9C, 0x6E), ansi: null),
                "off Windows there is no ANSI code page to apply: names are UTF-8");
        }

        /// <summary>A name p4 JSON could not carry comes back with U+FFFD and matches nothing when sent back, so the tools refuse it with the reason.</summary>
        [Test]
        public void APathHoldingAReplacementCharacter_IsRefusedWithTheReason()
        {
            var exe = PerforceTools.ExecutableOverrideForTests;
            PerforceTools.ExecutableOverrideForTests = @"C:\NoSuchFolder\p4.exe";
            try
            {
                var result = PerforceTools.Status(path: "Assets/Scripts/Caf\uFFFD.cs").GetAwaiter().GetResult() as McpToolResult;
                Assert.IsNotNull(result, "a refusal, not a status");
                Assert.IsTrue(result.IsError);
                StringAssert.Contains("not UTF-8", result.Content[0].Text);
            }
            finally { PerforceTools.ExecutableOverrideForTests = exe; }
        }

        /// <summary>
        /// Windows hands p4 its command line in the ANSI code page (Ünïcödé arrives as
        /// DC 6E EF 63 F6 64 E9 and a Unicode server answers "No Translation for parameter"), so on
        /// a Unicode server a non-ASCII file argument goes through a UTF-8 argument file (-x), which
        /// prints the file correctly. A non-Unicode server keeps names as Windows sent
        /// them, so there the command line is right.
        /// </summary>
        [Test]
        public void NonAsciiFileArguments_ReachAUnicodeServerThroughAnArgumentFile()
        {
            Assert.AreEqual("print -q \"Assets/A.cs#head\"",
                PerforceTools.CommandLine("print -q", new[] { "Assets/A.cs#head" }, unicodeServer: true, out var none));
            Assert.IsNull(none);

            Assert.AreEqual("print -q",
                PerforceTools.CommandLine("print -q", new[] { "Assets/Ünïcödé.cs#head", "Assets/B.cs" }, unicodeServer: true, out var lines));
            Assert.AreEqual("Assets/Ünïcödé.cs#head\nAssets/B.cs\n", lines);

            Assert.AreEqual("print -q \"Assets/Café.cs#head\"",
                PerforceTools.CommandLine("print -q", new[] { "Assets/Café.cs#head" }, unicodeServer: false, out var stillNone));
            Assert.IsNull(stillNone);
        }

        /// <summary>An untrusted SSL server answers every command with this, until p4 trust.</summary>
        [Test]
        public void AnUntrustedSslServer_IsExplained_NotTrustedForTheUser()
        {
            var hint = PerforceTools.FailureHint(
                "The authenticity of '127.0.0.1:1668' can't be established,\nthis may be your first attempt to connect to this P4PORT.\n" +
                "The fingerprint for the key sent to your client is\nAA:BB:CC:DD:EE:FF:00:11:22:33:44:55:66:77:88:99:AA:BB:CC:DD\n" +
                "To allow connection use the 'p4 trust' command.\n");
            StringAssert.Contains("p4 trust", hint);
            StringAssert.Contains("fingerprint", hint);
            StringAssert.Contains("Not logged in", PerforceTools.FailureHint("Perforce password (P4PASSWD) invalid or unset."));
        }

        [Test]
        public void APendingChange_SaysWhetherItHasShelvedFiles()
        {
            const string pending =
                "{\"change\":\"5\",\"changeType\":\"public\",\"client\":\"other-ws\",\"desc\":\"Other dev: tweak player (shelved for review)\\n\",\"shelved\":\"\",\"status\":\"pending\",\"time\":\"1790856265\",\"user\":\"other\"}\n" +
                "{\"change\":\"3\",\"changeType\":\"public\",\"client\":\"dev-ws\",\"desc\":\"Jumping work in progress\\n\",\"status\":\"pending\",\"time\":\"1790853839\",\"user\":\"dev\"}\n";
            var changes = PerforceTools.ChangeEntries(PerforceTools.ParseRecords(pending).Records);
            Assert.IsTrue(changes.Single(c => c.Change == "5").Shelved);
            Assert.IsFalse(changes.Single(c => c.Change == "3").Shelved);
        }

        /// <summary>describe -du of a pending change that is not read from its shelf has no diff to give.</summary>
        [Test]
        public void DescribingAPendingChange_SaysWhereItsEditsAre()
        {
            var pending = new PerforceTools.DescribedChange { Change = "3", Status = "pending" };
            StringAssert.Contains("perforce_diff", PerforceTools.DescribeNote(pending, shelvedRequested: false));
            Assert.IsNull(PerforceTools.DescribeNote(pending, shelvedRequested: true));
            Assert.IsNull(PerforceTools.DescribeNote(new PerforceTools.DescribedChange { Change = "2", Status = "submitted" }, shelvedRequested: false));
        }
    }
}
