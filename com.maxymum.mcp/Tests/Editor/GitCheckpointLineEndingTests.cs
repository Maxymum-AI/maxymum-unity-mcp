// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using System.Linq;
using System.Text;
using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks a restore returns the checkpoint's exact bytes, line endings included. Git for Windows sets core.autocrlf true, and a converting restore leaves the project modified.
    /// SetUp writes core.autocrlf=true into the store config so every machine has the hazard.
    /// Stores from older versions hold CRLF files as LF blobs. Their files are backdated so git does not reread them as racily clean.
    /// </summary>
    [TestFixture]
    [NoAutoStaticsCleanup]
    public partial class GitCheckpointLineEndingTests
    {
        static readonly string[] TrackedDirs = { "Assets", "ProjectSettings", "Packages" };

        const string Lf = "fileFormatVersion: 2\nguid: 0123456789abcdef0123456789abcdef\n";
        const string Crlf = "public class A\r\n{\r\n    int x;\r\n}\r\n";
        const string Mixed = "line one\r\nline two\nline three\r\n";

        string _root;
        IDisposable _scope;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "mcp-checkpoint-eol-" + Guid.NewGuid().ToString("N"));
            foreach (var d in TrackedDirs)
            {
                Directory.CreateDirectory(Path.Combine(_root, d));
                File.WriteAllText(Path.Combine(_root, d, ".gitkeep"), "");
            }

            _scope = GitCheckpointStore.RedirectForTests(_root);
            if (!GitCheckpointStore.IsGitAvailable)
                Assert.Ignore("git not on PATH — the product disables checkpoints in this state too.");
            Assert.IsTrue(GitCheckpointStore.EnsureInitialized(), "temp checkpoint repo should initialize");

            // Git for Windows' default, set in the store so the machine's setup does not matter. The store's command line must beat it.
            File.AppendAllText(Path.Combine(GitCheckpointStore.RepoRootForTests, ".git", "config"),
                "[core]\n\tautocrlf = true\n");
        }

        [TearDown]
        public void TearDown()
        {
            _scope?.Dispose();
            _scope = null;

            try
            {
                if (_root == null || !Directory.Exists(_root)) return;
                foreach (var f in Directory.GetFiles(_root, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
                }
                Directory.Delete(_root, recursive: true);
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning($"[tests] could not delete temp checkpoint repo: {ex.Message}");
            }
            _root = null;
        }

        string Asset(string name) => Path.Combine(_root, "Assets", name);

        void Write(string name, string text) => File.WriteAllBytes(Asset(name), Encoding.ASCII.GetBytes(text));

        void Backdate(params string[] names)
        {
            foreach (var n in names) File.SetLastWriteTimeUtc(Asset(n), DateTime.UtcNow.AddHours(-1));
        }

        string Checkpoint(string message)
        {
            var hash = GitCheckpointStore.CreateCommit(message);
            Assert.IsNotNull(hash, "CreateCommit should return a hash");
            return hash;
        }

        string OldStyleCheckpoint(string message)
        {
            var hash = GitCheckpointStore.CreateLegacyCommitForTests(message);
            Assert.IsNotNull(hash, "an old-style checkpoint should be created");
            return hash;
        }

        string Blob(string rev, string name) => GitCheckpointStore.BlobIdForTests(rev, "Assets/" + name);

        void AssertBytes(string expected, string name, string because)
        {
            var actual = File.ReadAllBytes(Asset(name));
            var want = Encoding.ASCII.GetBytes(expected);
            if (actual.SequenceEqual(want)) return;
            Assert.Fail($"{because}\n  checkpointed: {Show(want)}\n  restored:     {Show(actual)}");
        }

        static string Show(byte[] bytes) =>
            Encoding.ASCII.GetString(bytes).Replace("\r", "\\r").Replace("\n", "\\n");

        // Restores

        [Test]
        public void AnLfFileComesBackAsLf()
        {
            Write("lf.meta", Lf);
            var hash = Checkpoint("cp");
            Write("lf.meta", "edited by the AI\n");

            Assert.IsTrue(GitCheckpointStore.Restore(hash, out _), "Restore should report success");

            AssertBytes(Lf, "lf.meta",
                "the restore changed the line endings of an LF file. That is core.autocrlf reaching the "
                + "store, and every .meta, scene and asset Unity writes is LF.");
        }

        [Test]
        public void ACrlfFileComesBackAsCrlf()
        {
            Write("crlf.cs", Crlf);
            var hash = Checkpoint("cp");
            Write("crlf.cs", "edited by the AI\r\n");

            Assert.IsTrue(GitCheckpointStore.Restore(hash, out _));

            AssertBytes(Crlf, "crlf.cs", "the restore changed the line endings of a CRLF file");
        }

        [Test]
        public void AFileWithMixedLineEndingsComesBackUnchanged()
        {
            Write("mixed.txt", Mixed);
            var hash = Checkpoint("cp");
            Write("mixed.txt", "edited by the AI\n");

            Assert.IsTrue(GitCheckpointStore.Restore(hash, out _));

            AssertBytes(Mixed, "mixed.txt",
                "a file with mixed line endings came back with different ones; git's conversion makes "
                + "every line CRLF on the way out");
        }

        [Test]
        public void FilesDeletedAfterTheCheckpointComeBackByteForByte()
        {
            Write("lf.meta", Lf);
            Write("crlf.cs", Crlf);
            var hash = Checkpoint("cp");
            File.Delete(Asset("lf.meta"));
            File.Delete(Asset("crlf.cs"));

            Assert.IsTrue(GitCheckpointStore.Restore(hash, out _));

            AssertBytes(Lf, "lf.meta", "a deleted LF file was recreated with different line endings");
            AssertBytes(Crlf, "crlf.cs", "a deleted CRLF file was recreated with different line endings");
        }

        [Test]
        public void TheProjectsOwnGitattributesCannotTurnConversionBackOn()
        {
            // The store's work tree is the project root, so git reads its .gitattributes. eol=crlf converts on every platform.
            File.WriteAllText(Path.Combine(_root, ".gitattributes"), "* text=auto eol=crlf\n");
            Write("lf.meta", Lf);
            Write("mixed.txt", Mixed);
            var hash = Checkpoint("cp");
            Write("lf.meta", "edited by the AI\n");
            Write("mixed.txt", "edited by the AI\n");

            Assert.IsTrue(GitCheckpointStore.Restore(hash, out _));

            AssertBytes(Lf, "lf.meta",
                "the project's own .gitattributes turned line-ending conversion back on. -c "
                + "core.autocrlf=false cannot outrank an attribute; only the store's info/attributes can.");
            AssertBytes(Mixed, "mixed.txt", "the project's own .gitattributes rewrote a mixed file");
        }

        // Stores from an earlier version

        [Test]
        public void AStoreFromAnOlderVersionIsRenormalisedByItsNextCheckpoint()
        {
            Write("a.cs", Crlf);
            Write("twin.cs", Crlf.Replace("\r\n", "\n"));   // a.cs's text in LF, as the old rules stored it
            Backdate("a.cs", "twin.cs");
            var old = OldStyleCheckpoint("older version");
            Assert.AreEqual(Blob(old, "twin.cs"), Blob(old, "a.cs"),
                "precondition: the old rules stored the CRLF file as LF. Without that there is no stale "
                + "blob to find, and this test proves nothing.");

            var fresh = Checkpoint("current version, nothing touched");

            Assert.AreNotEqual(Blob(fresh, "twin.cs"), Blob(fresh, "a.cs"),
                "the CRLF file nobody touched still has the LF blob the old rules made. Git re-reads a "
                + "file only when it changed, so switching the rules is not enough: the index has to be "
                + "renormalised once.");

            Write("a.cs", "edited by the AI\r\n");
            Assert.IsTrue(GitCheckpointStore.Restore(fresh, out _));
            AssertBytes(Crlf, "a.cs", "a checkpoint taken by the current version restored a CRLF file with other line endings");
        }

        [Test]
        public void ACheckpointFromAnOlderVersionRestoresItsLineEndings()
        {
            Write("untouched.cs", Crlf);
            Write("edited.cs", Crlf);
            Write("twin.cs", Crlf.Replace("\r\n", "\n"));
            Backdate("untouched.cs", "edited.cs", "twin.cs");
            var old = OldStyleCheckpoint("older version");
            Checkpoint("current version");   // renormalises, so untouched.cs gets its exact blob

            Write("edited.cs", "edited by the AI\r\n");
            Assert.IsTrue(GitCheckpointStore.Restore(old, out _));

            AssertBytes(Crlf, "untouched.cs",
                "restoring a checkpoint from an older version rewrote a CRLF file nobody touched. That "
                + "checkpoint holds the LF blob the old rules made, the exact rules cannot see that the "
                + "two agree, and so every CRLF file in the project came back as LF.");
            AssertBytes(Crlf, "edited.cs",
                "a checkpoint from an older version did not restore an edited CRLF file");

            var after = Checkpoint("after restoring the old one");
            Assert.AreNotEqual(Blob(after, "twin.cs"), Blob(after, "untouched.cs"),
                "the old-rules restore left its LF blobs in the store's index, so the next checkpoint "
                + "carried them. It has to work on a copy of the index.");
        }

        [Test]
        public void ADiffAgainstACheckpointFromAnOlderVersionListsOnlyRealChanges()
        {
            Write("untouched.cs", Crlf);
            Write("edited.cs", Crlf);
            Backdate("untouched.cs", "edited.cs");
            var old = OldStyleCheckpoint("older version");
            Checkpoint("current version");

            Write("edited.cs", Crlf.Replace("int x;", "int y;"));

            var diff = GitCheckpointStore.DiffWorkingTree(old, nameOnly: true);
            Assert.IsTrue(diff.Ok, "diff should succeed: " + diff.Error);
            var listed = diff.Entries.Select(e => e.Path).ToArray();

            CollectionAssert.DoesNotContain(listed, "Assets/untouched.cs",
                "a CRLF file nobody touched is listed as changed since a checkpoint from an older version, "
                + "which stored it as LF. Its restore leaves that file alone, so its preview must too.");
            CollectionAssert.Contains(listed, "Assets/edited.cs", "and a real change must still be listed");
        }
    }
}
