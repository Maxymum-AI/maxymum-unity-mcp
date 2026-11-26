// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks the rewriter that injects a stop check into script_evaluate loops, since nothing can preempt a snippet on the main thread.
    /// It must guard every real loop and leave alone anything that only looks like one. A misparse fails loudly as a compile error, but changed behaviour would not.
    /// </summary>
    [TestFixture]
    public class EvalLoopGuardTests
    {
        private static string Guarded(string code, out int count) => EvalLoopGuard.Instrument(code, out count);

        private static string Guarded(string code)
        {
            return EvalLoopGuard.Instrument(code, out _);
        }

        // Loops that hang an editor

        [Test]
        public void WhileTrue_IsGuarded()
        {
            var outp = Guarded("while (true) { Step(); }", out var n);

            Assert.AreEqual(1, n);
            StringAssert.Contains(EvalLoopGuard.TickCall, outp);
            // The original condition keeps its parentheses, so a || b cannot become Tick() && a || b.
            StringAssert.Contains("(true)", outp);
        }

        [Test]
        public void ForWithNoClauses_IsGuarded()
        {
            // for (;;) has an empty condition, so the guard becomes the whole condition.
            var outp = Guarded("for (;;) { Step(); }", out var n);

            Assert.AreEqual(1, n);
            StringAssert.Contains(EvalLoopGuard.TickCall, outp);
            StringAssert.DoesNotContain("&&", outp, "there is no original condition to AND with");
        }

        [Test]
        public void ABracelessBody_IsGuarded_BecauseOnlyTheConditionIsTouched()
        {
            // The guard goes in the condition because this loop has no body to insert into.
            var outp = Guarded("while (Waiting()) Poll();", out var n);

            Assert.AreEqual(1, n);
            StringAssert.Contains("Poll();", outp);
            StringAssert.Contains("(Waiting())", outp);
        }

        [Test]
        public void ADoWhile_IsGuarded()
        {
            var outp = Guarded("do { Step(); } while (Again());", out var n);
            Assert.AreEqual(1, n);
            StringAssert.Contains(EvalLoopGuard.TickCall, outp);
        }

        [Test]
        public void EveryLoopInASnippetIsGuarded()
        {
            Guarded("while (a) { for (int i = 0; i < 10; i++) { while (b) { } } }", out var n);
            Assert.AreEqual(3, n, "a nested loop hangs the editor exactly as well as a top-level one");
        }

        [Test]
        public void TheForsInitAndIteratorAreLeftAlone()
        {
            var outp = Guarded("for (int i = 0, j = 9; i < j; i++, j--) { }");

            StringAssert.Contains("int i = 0, j = 9;", outp);
            StringAssert.Contains("i++, j--", outp);
            StringAssert.Contains("(i < j)", outp);
        }

        // Things that only look like a loop

        [Test]
        public void AKeywordInsideAStringIsNotALoop()
        {
            // A snippet printing C# source would get the guard spliced into its text.
            const string code = "return \"while (true) { }\";";
            Assert.AreEqual(code, Guarded(code, out var n));
            Assert.AreEqual(0, n);
        }

        [Test]
        public void AKeywordInsideAVerbatimStringIsNotALoop()
        {
            const string code = "return @\"for (;;) { }\";";
            Assert.AreEqual(code, Guarded(code, out var n));
            Assert.AreEqual(0, n);
        }

        [Test]
        public void AKeywordInACommentIsNotALoop()
        {
            const string code = "// while (true) is the shape to avoid\nreturn 1;";
            Assert.AreEqual(code, Guarded(code, out var n));
            Assert.AreEqual(0, n);

            const string block = "/* for (;;) */ return 2;";
            Assert.AreEqual(block, Guarded(block, out var m));
            Assert.AreEqual(0, m);
        }

        [Test]
        public void ForeachIsNotRewritten()
        {
            // foreach has no condition slot. This also checks `foreach` does not match the `for` keyword.
            const string code = "foreach (var go in all) { Debug.Log(go); }";
            Assert.AreEqual(code, Guarded(code, out var n));
            Assert.AreEqual(0, n);
        }

        [Test]
        public void AnIdentifierContainingAKeywordIsNotALoop()
        {
            const string code = "var formatter = 1; var somewhile = 2; return formatter + somewhile;";
            Assert.AreEqual(code, Guarded(code, out var n));
            Assert.AreEqual(0, n);
        }

        [Test]
        public void ASnippetWithNoLoopIsReturnedUNCHANGED()
        {
            // The common inspection snippet must come back byte for byte.
            const string code = "var go = GameObject.Find(\"Player\");\nreturn go == null ? \"none\" : go.name;";
            Assert.AreEqual(code, Guarded(code, out var n));
            Assert.AreEqual(0, n);
        }

        [Test]
        public void AParenInAStringDoesNotUnbalanceTheConditionScan()
        {
            // The close paren is found by scanning, so a literal ')' in the condition must not end it.
            var outp = Guarded("while (s != \")\") { Step(); }", out var n);

            Assert.AreEqual(1, n);
            StringAssert.Contains("(s != \")\")", outp);
            StringAssert.Contains("{ Step(); }", outp);
        }

        [Test]
        public void ALambdaInsideAForHeaderDoesNotSplitTheClauses()
        {
            // A ; separates clauses only at depth zero.
            var outp = Guarded("for (var f = new System.Func<int>(() => 1); f() < 3; ) { }", out var n);

            Assert.AreEqual(1, n);
            StringAssert.Contains("(f() < 3)", outp);
        }

        // The guard

        [Test]
        public void TickIsTransparentWhenNothingHasAskedItToStop()
        {
            EvalGuard.Disarm();
            Assert.IsTrue(EvalGuard.Tick(),
                "returning true is what makes `Tick() && (cond)` mean exactly what `cond` meant");
        }

        [Test]
        public void TickThrowsOnceStopped_AndCarriesTheReason()
        {
            try
            {
                EvalGuard.Arm();
                EvalGuard.Stop("ran past its 15s limit");
                var ex = Assert.Throws<EvalCancelledException>(() => EvalGuard.Tick());
                StringAssert.Contains("15s", ex.Message,
                    "the reason is the whole message the user sees; a bare 'cancelled' explains nothing");
            }
            finally
            {
                EvalGuard.Disarm();
            }
        }

        [Test]
        public void ArmClearsAPreviousStop()
        {
            // Runs share one flag across the process, so a stop left set would cancel the next snippet at once.
            EvalGuard.Arm();
            EvalGuard.Stop("an earlier run");
            EvalGuard.Arm();

            Assert.IsTrue(EvalGuard.Tick());
            EvalGuard.Disarm();
        }

        /// <summary>When only foreach loops ran, the result names which loops take the stop check instead of saying the snippet has no loop.</summary>
        [Test]
        public void AStopThatReachedNoGuardedLoop_SaysWhichLoopsAreGuarded()
        {
            Guarded("foreach (var go in all) { Busy(go); }", out var count);
            Assert.AreEqual(0, count, "precondition: foreach is not guarded");

            var text = EvalTools.StillRunningResult("did not finish within 15s", count).Content[0].Text;
            StringAssert.DoesNotContain("has no loop", text);
            StringAssert.Contains("while", text);
            StringAssert.Contains("foreach", text);
            StringAssert.Contains("IS STILL RUNNING", text, "the result still says the snippet is running");
        }

        [Test]
        public void TheInjectedCallIsFullyQualified()
        {
            // global:: stops the call binding to a snippet's own EvalGuard, which could make it uninterruptible.
            StringAssert.StartsWith("global::", EvalLoopGuard.TickCall);
        }
    }
}
