// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using System.Linq;
using System.Text;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks script_read is bounded and says when it cut a file. An unbounded read can fill the context with no error.
    /// A silent cut is worse, since the model may write back only what it saw and delete the tail. So every test asserts a partial answer never passes for a whole one.
    /// </summary>
    [TestFixture]
    public class ScriptReadSizeCapTests
    {
        private string _dir;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            // The project Temp folder, which Unity does not import. script_read reads only this project and its packages.
            _dir = Maxymum.Mcp.Editor.Unity.McpPaths.Temp("ScriptReadTests_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(_dir);
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
            catch (IOException) { /* scratch cleanup must never fail a suite */ }
        }

        private string Write(string name, string content)
        {
            var path = Path.Combine(_dir, name);
            File.WriteAllText(path, content);
            return path;
        }

        /// <summary>Write a file of lineCount numbered lines of about 40 chars each.</summary>
        private string WriteLines(string name, int lineCount, string newline = "\n")
        {
            var sb = new StringBuilder();
            for (int i = 1; i <= lineCount; i++)
            {
                if (i > 1) sb.Append(newline);
                sb.Append("line ").Append(i).Append(' ').Append(new string('x', 30));
            }
            return Write(name, sb.ToString());
        }

        private static string AsText(object result)
        {
            Assert.IsInstanceOf<string>(result,
                "script_read stopped returning a bare string. The return SHAPE is load-bearing: a "
                + "string is encoded as prose, while an object would be TOON-encoded and arrive as "
                + "source code escaped into a single quoted scalar.");
            return (string)result;
        }

        // Unchanged behaviour

        /// <summary>The common case comes back with no header, footer or wrapper.</summary>
        [Test]
        public void AFileUnderTheCapComesBackExactly()
        {
            var body = "using System;\r\nclass A { }\r\n";
            var path = Write("small.cs", body);

            Assert.AreEqual(body, AsText(ScriptTools.Read(path)),
                "a small file no longer round-trips byte for byte. Line endings and trailing "
                + "newlines are part of the file; normalising them here would make script_update "
                + "from a read rewrite the whole file's endings.");
        }

        [Test]
        public void AMissingFileIsStillFileNotFound()
        {
            var r = ScriptTools.Read(Path.Combine(_dir, "nope_xyz.cs"));
            var body = JObject.Parse(((McpToolResult)r).Content[0].Text);
            Assert.AreEqual("FileNotFound", body["kind"]?.Value<string>());
        }

        // The cap

        [Test]
        public void AFileOverTheCapIsCutAndSaysSo()
        {
            var path = WriteLines("big.cs", 4000);           // ~160 KB
            var text = AsText(ScriptTools.Read(path));

            StringAssert.Contains("script_read: PARTIAL", text,
                "an over-cap read no longer announces that it is partial. Silent truncation is "
                + "worse than an unbounded read: the model cannot tell, and the next "
                + "script_update writes back the fragment.");
            StringAssert.Contains("NOT the whole file", text);
            StringAssert.Contains("Do not script_update", text);
        }

        [Test]
        public void TheCutLandsOnALineBoundary()
        {
            var path = WriteLines("boundary.cs", 4000);
            var text = AsText(ScriptTools.Read(path));

            var bodyEnd = text.IndexOf("\n\n===== script_read: PARTIAL", StringComparison.Ordinal);
            Assert.Greater(bodyEnd, 0, "the notice marker moved — re-point this test.");
            var body = text.Substring(0, bodyEnd);

            var original = File.ReadAllText(path);
            StringAssert.StartsWith(body, original,
                "the returned body is no longer a PREFIX of the file. Whatever else a partial read "
                + "is, it has to be a real, contiguous piece of the real file.");
            Assert.IsTrue(original[body.Length] == '\n',
                "the cut is mid-line. It must land on a line boundary, or the continuation line "
                + "number names a line the caller has already half-seen.");
        }

        /// <summary>Following the tool's continuation must yield the whole file, with nothing dropped or repeated.</summary>
        [Test]
        public void FollowingTheContinuationLineReproducesTheFileExactly()
        {
            var path = WriteLines("continue.cs", 5000);       // ~200 KB, needs 4+ reads
            var original = File.ReadAllText(path);

            var assembled = new StringBuilder();
            var start = 1;
            for (int guard = 0; guard < 20; guard++)
            {
                var text = AsText(ScriptTools.Read(path, start));
                var at = text.IndexOf("\n\n===== script_read: PARTIAL", StringComparison.Ordinal);
                if (at < 0) { if (assembled.Length > 0) assembled.Append('\n'); assembled.Append(text); break; }

                if (assembled.Length > 0) assembled.Append('\n');
                assembled.Append(text.Substring(0, at));

                // The last chunk carries no continuation line, so the loop ends.
                var marker = "startLine: ";
                var m = text.IndexOf(marker, StringComparison.Ordinal);
                if (m < 0) break;
                var next = int.Parse(new string(text.Substring(m + marker.Length)
                                                   .TakeWhile(char.IsDigit).ToArray()));
                Assert.Greater(next, start, "the continuation line did not advance — this would loop forever.");
                start = next;
            }

            Assert.AreEqual(original, assembled.ToString(),
                "reading the file through its own continuation instructions does not reproduce it. "
                + "A bound that cannot be walked past is a capability loss, not a budget.");
        }

        [Test]
        public void ASingleOversizeLineIsCutAndTheLossIsStated()
        {
            var path = Write("oneline.cs", new string('z', ScriptTools.MaxReadChars + 5000));
            var text = AsText(ScriptTools.Read(path));

            StringAssert.Contains("mid-line", text,
                "a line longer than the whole cap is cut mid-line, and the tool must say that "
                + "rather than implying a clean boundary — the remainder of that line is otherwise "
                + "unreachable with no indication it existed.");
            StringAssert.Contains("NOT the whole file", text);
        }

        // The window

        [Test]
        public void MaxLinesReturnsExactlyThatManyLines()
        {
            var path = WriteLines("window.cs", 200);
            var text = AsText(ScriptTools.Read(path, 10, 5));

            var body = text.Substring(0, text.IndexOf("\n\n===== script_read: PARTIAL", StringComparison.Ordinal));
            var lines = body.Split('\n');
            Assert.AreEqual(5, lines.Length);
            StringAssert.StartsWith("line 10 ", lines[0], "startLine is 1-based.");
            StringAssert.StartsWith("line 14 ", lines[4]);
        }

        [Test]
        public void AWindowCoveringTheWholeFileCarriesNoNotice()
        {
            var path = WriteLines("exact.cs", 12);
            var text = AsText(ScriptTools.Read(path, 1, 12));

            Assert.AreEqual(File.ReadAllText(path), text,
                "a window that happens to cover the whole file is a complete read and must not be "
                + "labelled partial — a false 'NOT the whole file' teaches the model to ignore the "
                + "line that matters.");
        }

        [Test]
        public void CrlfSurvivesAWindowedRead()
        {
            var path = WriteLines("crlf.cs", 40, "\r\n");
            var text = AsText(ScriptTools.Read(path, 1, 3));
            var body = text.Substring(0, text.IndexOf("\n\n===== script_read: PARTIAL", StringComparison.Ordinal));

            StringAssert.StartsWith(body, File.ReadAllText(path),
                "a windowed read no longer returns the file's real bytes. Splitting on '\\n' and "
                + "rejoining with '\\n' is an exact inverse — the '\\r' rides on its own element — "
                + "and anything that normalises here corrupts a CRLF file on the way back out.");
        }

        [Test]
        public void StartLineBeyondTheEndIsAnErrorNotAnEmptySuccess()
        {
            var path = WriteLines("short.cs", 10);
            var r = ScriptTools.Read(path, 500);

            var res = r as McpToolResult;
            Assert.IsNotNull(res, "past-EOF must be an error. Returning empty text reads exactly "
                + "like an empty file, and the model concludes the code is gone.");
            var body = JObject.Parse(res.Content[0].Text);
            Assert.AreEqual("InvalidArgument", body["kind"]?.Value<string>());
            StringAssert.Contains("10 lines", body["hint"]?.Value<string>() ?? "",
                "the error should say how many lines there actually are, or the caller cannot "
                + "correct itself without another round-trip.");
        }

        [Test]
        public void StartLineZeroIsRejected()
        {
            var path = WriteLines("zero.cs", 10);
            var res = ScriptTools.Read(path, 0) as McpToolResult;
            Assert.IsNotNull(res, "lines are 1-based; a 0 is a caller bug and must not silently "
                + "mean 'from the top'.");
        }

        // The number itself

        /// <summary>Lowering this fails nothing at runtime, only the model's reasoning. The value covers the 99th percentile of .cs files.</summary>
        [Test]
        public void TheCapIsFiftyThousandChars()
        {
            Assert.AreEqual(50_000, ScriptTools.MaxReadChars,
                "the read cap changed. 50,000 chars returns the 99th percentile of real .cs files "
                + "whole, and matches uitoolkit_get_uss so there is one number rather than two.");
        }
    }
}
