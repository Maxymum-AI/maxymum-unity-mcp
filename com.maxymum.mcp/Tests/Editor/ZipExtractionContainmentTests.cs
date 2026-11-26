// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using System.IO.Compression;
using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// web_unzip writes nothing outside the destination and reports what it skipped.
    /// A string prefix check lets …/out accept the sibling …/outside, the usual zip slip bypass.
    /// </summary>
    [TestFixture]
    [NoAutoStaticsCleanup]
    public partial class ZipExtractionContainmentTests
    {
        private string _root;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(McpPaths.Temp("ZipContainmentTests"), Path.GetRandomFileName());
            Directory.CreateDirectory(_root);
        }

        [TearDown]
        public void TearDown()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
            catch { /* a locked temp file must not fail the test that already passed */ }
        }

        /// <summary>Builds a zip whose entries are written verbatim, traversal and all.</summary>
        private string MakeZip(params string[] entryNames)
        {
            var zipPath = Path.Combine(_root, "payload.zip");
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                foreach (var name in entryNames)
                    using (var w = new StreamWriter(zip.CreateEntry(name).Open()))
                        w.Write("payload");
            return zipPath;
        }

        [Test]
        public void ASiblingDirectoryPrefixDoesNotCountAsInside()
        {
            var dest = Path.Combine(_root, "out");
            var sibling = Path.Combine(_root, "outside");
            Directory.CreateDirectory(dest);
            Directory.CreateDirectory(sibling);

            // "../outside/evil.txt" resolves to a sibling that shares the destination's first four characters.
            var zip = MakeZip("safe.txt", "../outside/evil.txt");

            var result = Maxymum.Mcp.Tools.WebTools.Unzip(zip, dest);

            Assert.IsFalse(File.Exists(Path.Combine(sibling, "evil.txt")),
                "an entry escaped the destination into a sibling directory whose name starts the "
                + "same way — the containment check is comparing a bare string prefix");
            Assert.IsTrue(File.Exists(Path.Combine(dest, "safe.txt")),
                "the legitimate entry was not extracted, so this test would pass for the wrong reason");

            var text = Newtonsoft.Json.JsonConvert.SerializeObject(result);
            StringAssert.Contains("blockedCount", text,
                "the escape was blocked but not reported: the caller sees a file count and cannot "
                + "tell that part of the archive was skipped");
        }

        [Test]
        public void AnOrdinaryArchiveExtractsWithNoBlockedReport()
        {
            // Catches a guard that blocks everything.
            var dest = Path.Combine(_root, "plain");
            Directory.CreateDirectory(dest);
            var zip = MakeZip("a.txt", "nested/b.txt");

            var result = Maxymum.Mcp.Tools.WebTools.Unzip(zip, dest);

            Assert.IsTrue(File.Exists(Path.Combine(dest, "a.txt")));
            Assert.IsTrue(File.Exists(Path.Combine(dest, "nested", "b.txt")));

            var text = Newtonsoft.Json.JsonConvert.SerializeObject(result);
            StringAssert.DoesNotContain("blockedCount", text,
                "a normal archive reported blocked entries, so the guard is rejecting legitimate "
                + "paths — most likely the separator comparison is off by one");
        }
    }
}
