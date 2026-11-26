// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;
using O = Maxymum.Mcp.Editor.Unity.CallRollback.Outcome;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks when CallRollback.Decide reverts a failed call. Undo records carry no owner, so only
    /// records made in the call's body with nothing since belong to the call.
    /// </summary>
    [TestFixture]
    public class CallRollbackDecisionTests
    {
        static CallRollback.Facts F(bool inBody = false, bool afterBody = false, bool groupMoved = false,
            bool otherCall = false, bool world = false, bool readOnly = false, bool known = true, bool waited = true) =>
            new CallRollback.Facts
            {
                Known = known, RecordedInBody = inBody, RecordedAfterBody = afterBody, GroupMoved = groupMoved,
                OtherCallStarted = otherCall, WorldChanged = world, ReadOnly = readOnly, Waited = waited,
            };

        [Test] public void NothingRecorded_SaysNothing() => Assert.AreEqual(O.Nothing, CallRollback.Decide(F()));
        [Test] public void UnreadableLists_SayNothingAndRevertNothing() => Assert.AreEqual(O.Nothing, CallRollback.Decide(F(inBody: true, known: false)));
        [Test] public void OnlyTheBodyRecorded_IsUndone() => Assert.AreEqual(O.Undone, CallRollback.Decide(F(inBody: true)));
        [Test] public void ARecordAfterTheBody_KeepsEverything() => Assert.AreEqual(O.KeptMixed, CallRollback.Decide(F(inBody: true, afterBody: true)));
        [Test] public void AMovedGroup_KeepsEverything_EvenWhenTheListReadsTheSame() => Assert.AreEqual(O.KeptDisturbed, CallRollback.Decide(F(inBody: true, groupMoved: true)));
        [Test] public void AnotherCall_KeepsEverything() => Assert.AreEqual(O.KeptDisturbed, CallRollback.Decide(F(inBody: true, otherCall: true)));
        [Test] public void APlayModeOrSceneChange_KeepsEverything() => Assert.AreEqual(O.KeptDisturbed, CallRollback.Decide(F(inBody: true, world: true)));
        [Test] public void RecordsOnlyAfterTheBody_AreNotClaimedAsTheCalls() => Assert.AreEqual(O.KeptUnknown, CallRollback.Decide(F(afterBody: true)));
        // A read only call opens no undo group, so reverting would undo the previous call's work.
        [Test] public void AReadOnlyTool_NeverReverts() => Assert.AreEqual(O.Nothing, CallRollback.Decide(F(inBody: true, readOnly: true)));
        // Nothing ran between the body and the decision, so the note must not say the call waited.
        [Test] public void APlayModeChangeSeenInTheBody_GetsItsOwnNote() => Assert.AreEqual(O.KeptPlayModeChanging, CallRollback.Decide(F(inBody: true, world: true, waited: false)));
        [Test] public void AReadOnlyTool_IsNeverToldAboutOthersRecords() => Assert.AreEqual(O.Nothing, CallRollback.Decide(F(afterBody: true, readOnly: true)));

        static string HintAfter(O outcome) => Newtonsoft.Json.Linq.JObject.Parse(CallRollback.WithNote(
            ToolError.InvalidArgument("Bad.", hint: "Nothing was changed."), outcome).Content[0].Text)["hint"].ToString();

        [Test]
        public void AnUnknownNote_IsNotAddedToAHintThatSaysNothingChanged()
        {
            Assert.AreEqual("Nothing was changed.", HintAfter(O.KeptUnknown));
        }

        // The call did record during its body, so the tool's sentence is the false one there, and
        // hiding the note would hide the true one.
        [Test]
        public void AnOwnNote_IsAddedEvenWhenTheHintSaysNothingChanged()
        {
            StringAssert.Contains(CallRollback.KeptDisturbedNote, HintAfter(O.KeptDisturbed));
            StringAssert.Contains(CallRollback.KeptMixedNote, HintAfter(O.KeptMixed));
        }
    }
}
