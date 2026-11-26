// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using System.Linq;
using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class EditorLogReaderTests
    {
        string _tempFile;

        [SetUp]
        public void SetUp()
        {
            _tempFile = Path.GetTempFileName();
        }

        [TearDown]
        public void TearDown()
        {
            if (File.Exists(_tempFile)) File.Delete(_tempFile);
        }

        [Test]
        public void Tail_ReturnsLastNLines()
        {
            File.WriteAllLines(_tempFile, Enumerable.Range(1, 500).Select(i => $"line {i}"));

            var text = EditorLogReader.Tail(_tempFile, lines: 10);

            Assert.IsNotNull(text);
            var lines = text.Split('\n').Where(l => l.Length > 0).ToArray();
            Assert.LessOrEqual(lines.Length, 10);
            Assert.AreEqual("line 500", lines[lines.Length - 1]);
            Assert.AreEqual("line 491", lines[0]);
        }

        [Test]
        public void Tail_RespectsByteCap()
        {
            File.WriteAllLines(_tempFile, Enumerable.Range(1, 1000).Select(i => $"line {i}"));

            // A cap far below the file size still returns the newest lines and drops the cut first line.
            var text = EditorLogReader.Tail(_tempFile, lines: 2000, byteCap: 100);

            Assert.IsNotNull(text);
            var lines = text.Split('\n').Where(l => l.Length > 0).ToArray();
            Assert.Less(lines.Length, 20);
            Assert.AreEqual("line 1000", lines[lines.Length - 1]);
            StringAssert.StartsWith("line ", lines[0]);
        }

        [Test]
        public void Tail_MissingFile_ReturnsNull()
        {
            Assert.IsNull(EditorLogReader.Tail(_tempFile + ".does_not_exist", lines: 10));
        }

        [Test]
        public void GetEditorLogPath_ReturnsNonEmpty()
        {
            Assert.IsFalse(string.IsNullOrEmpty(EditorLogReader.GetEditorLogPath()));
        }
    }
}
