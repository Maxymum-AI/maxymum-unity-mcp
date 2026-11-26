// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using NUnit.Framework;
using UnityEngine;
using Line = Maxymum.Mcp.Tools.EvalLogOutput.Line;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Covers the bound on script_evaluate's log output. Output under the budget comes back unchanged.
    /// </summary>
    [TestFixture]
    public class EvalLogOutputTests : ToolTestBase
    {
        static List<Line> Logs(int count, int width = 200)
            => Enumerable.Range(0, count)
                .Select(i => new Line(EvalLogOutput.LogTag, "stress line " + i + " " + new string('x', width)))
                .ToList();

        [Test]
        public void OutputUnderTheBudget_IsTheLinesJoined_Unchanged()
        {
            var lines = new List<Line>
            {
                new Line(EvalLogOutput.LogTag, "hello"),
                new Line(EvalLogOutput.WarningTag, "careful"),
                new Line(EvalLogOutput.ErrorTag, "NullReferenceException: Object reference not set"),
            };

            var bounded = EvalLogOutput.Bound(lines);

            Assert.AreEqual("[LOG] hello\n[WRN] careful\n[ERR] NullReferenceException: Object reference not set", bounded.Text);
            Assert.AreEqual(0, bounded.OmittedLines);
        }

        [Test]
        public void NoLines_IsAnEmptyString()
        {
            var bounded = EvalLogOutput.Bound(new List<Line>());
            Assert.AreEqual("", bounded.Text);
            Assert.AreEqual(0, bounded.OmittedLines);
        }

        [Test]
        public void AFewLinesOfOutput_FitWithRoomToSpare()
        {
            // The budget must sit far above a few lines, or ordinary snippets would start losing lines.
            Assert.Greater(EvalLogOutput.Budget, 321 * 20);
        }

        [Test]
        public void AThousandLines_KeepTheFirstAndLast_AndSayHowManyWereLeftOut()
        {
            var lines = Logs(1000);

            var bounded = EvalLogOutput.Bound(lines);

            Assert.Less(bounded.Text.Length, EvalLogOutput.Budget + 1000, "the bounded output is not small");
            StringAssert.StartsWith(lines[0].ToString(), bounded.Text);
            StringAssert.EndsWith(lines[999].ToString(), bounded.Text);
            Assert.Greater(bounded.OmittedLines, 900);
            Assert.AreEqual(1000, bounded.TotalLines);
            StringAssert.Contains("[... " + bounded.OmittedLines + " lines left out here (" + bounded.OmittedLines + " log lines)", bounded.Text);

            var kept = bounded.Text.Split('\n').Count(l => l.StartsWith("[LOG] stress line"));
            Assert.AreEqual(1000, kept + bounded.OmittedLines, "every line is either shown or counted");
        }

        [Test]
        public void ErrorsInTheGap_AreKept_InOrder()
        {
            var lines = Logs(1000);
            lines[400] = new Line(EvalLogOutput.ErrorTag, "first error");
            lines[600] = new Line(EvalLogOutput.ErrorTag, "Exception: second");
            lines[500] = new Line(EvalLogOutput.WarningTag, "a warning");

            var text = EvalLogOutput.Bound(lines).Text;

            var first = text.IndexOf("[ERR] first error");
            var second = text.IndexOf("[ERR] Exception: second");
            Assert.Greater(first, 0, "an error from the gap was dropped");
            Assert.Greater(second, first, "the errors from the gap are out of order");
            StringAssert.Contains("1 warning, 2 errors); all 2 errors are shown below", text);
        }

        [Test]
        public void MoreErrorsThanFit_AreCounted_NeverDroppedSilently()
        {
            var lines = Logs(1000);
            for (int i = 100; i < 900; i++)
                lines[i] = new Line(EvalLogOutput.ErrorTag, "error " + i + " " + new string('e', 100));

            var bounded = EvalLogOutput.Bound(lines);

            var gapErrors = bounded.Text.Split('\n').Count(l => l.StartsWith("[ERR] error"));
            Assert.Greater(gapErrors, 0);
            Assert.Less(bounded.Text.Length, EvalLogOutput.Budget + EvalLogOutput.GapErrorChars + 1000);
            StringAssert.Contains("800 errors); the first", bounded.Text);
            StringAssert.Contains("of the 800 errors are shown below", bounded.Text);
        }

        [Test]
        public void AFewVeryLongLines_AreShortened_NotLeftOut()
        {
            var lines = new List<Line>
            {
                new Line(EvalLogOutput.LogTag, new string('a', 20000)),
                new Line(EvalLogOutput.LogTag, "short"),
            };

            var bounded = EvalLogOutput.Bound(lines);

            Assert.AreEqual(0, bounded.OmittedLines);
            StringAssert.Contains("more characters]", bounded.Text);
            StringAssert.EndsWith("[LOG] short", bounded.Text);
            Assert.Less(bounded.Text.Length, EvalLogOutput.Budget);
        }

        [Test]
        public void AnAssertIsAnError()
        {
            Assert.AreEqual(EvalLogOutput.ErrorTag, EvalTools.TagOf(LogType.Assert));
            Assert.AreEqual(EvalLogOutput.ErrorTag, EvalTools.TagOf(LogType.Exception));
            Assert.AreEqual(EvalLogOutput.WarningTag, EvalTools.TagOf(LogType.Warning));
            Assert.AreEqual(EvalLogOutput.LogTag, EvalTools.TagOf(LogType.Log));
        }

        // Awaited and never .Result, because the evaluation hops to the main thread this test runs on.
        [Test]
        public async Task AThousandLineSnippet_ReturnsASmallResult_ThatSaysWhatWasLeftOut()
        {
            var result = await EvalTools.Evaluate(
                "for (int i = 0; i < 1000; i++) Debug.Log(\"stress line \" + i + \" \" + new string('x', 200));\n" +
                "return \"logged\";");

            Assert.IsFalse(result.IsError, result.Content[0].Text);
            var text = result.Content[0].Text;
            Assert.Less(text.Length, 12000, "the result is not small: " + text.Length + " characters");

            var payload = ParseJson(result);
            Assert.AreEqual(1000, (int)payload["outputLines"]);
            var leftOut = (int)payload["outputLinesLeftOut"];
            Assert.Greater(leftOut, 900);
            var output = (string)payload["output"];
            StringAssert.StartsWith("[LOG] stress line 0 ", output);
            StringAssert.EndsWith("[LOG] stress line 999 " + new string('x', 200), output);
            StringAssert.Contains(leftOut + " lines left out here", output);
            StringAssert.Contains("logged", (string)payload["result"]);
        }

        [Test]
        public async Task AnOrdinarySnippet_ReturnsItsOutputUnchanged()
        {
            var result = await EvalTools.Evaluate(
                "Debug.Log(\"eval output check\"); Debug.LogWarning(\"eval warning check\"); return 2;");

            Assert.IsFalse(result.IsError, result.Content[0].Text);
            var payload = ParseJson(result);
            Assert.AreEqual("[LOG] eval output check\n[WRN] eval warning check", (string)payload["output"]);
            Assert.IsNull(payload["outputLines"], "an output under the bound carries no count fields");
            Assert.IsNull(payload["outputLinesLeftOut"]);
            Assert.AreEqual("2", (string)payload["result"]);
        }
    }
}
