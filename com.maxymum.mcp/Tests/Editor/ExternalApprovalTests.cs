// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// The rules of approval for MCP clients, without HTTP or a client. They cover when a call runs
    /// unasked, which calls a batch is judged by, the question sent through elicitation, and how an
    /// answer is read.
    /// </summary>
    [TestFixture]
    public class ExternalApprovalTests
    {
        [SetUp] public void Clear() => ExternalApproval.ResetForTests();
        [TearDown] public void ClearAfter() => ExternalApproval.ResetForTests();

        static ToolCallGateRequest Call(string tool = "gameobject_destroy", string args = "{\"gameObjectPath\":\"A\"}",
            string clientName = "test-client") =>
            new ToolCallGateRequest(tool, JObject.Parse(args), "session-1", clientName);

        static ToolCallGateRequest Batch(string callsJson) =>
            new ToolCallGateRequest(McpToolNames.BatchExecute, JObject.Parse("{\"calls\":" + callsJson + "}"),
                "session-1", "test-client");

        // gameobject_find needs no approval, no_such_tool is not on the server, everything else needs it.
        static bool? Registry(string name) =>
            name == "gameobject_find" ? false : name == "no_such_tool" ? (bool?)null : true;

        static List<string> Names(List<ToolCallGateRequest> steps) => steps.ConvertAll(s => s.ToolName);

        static McpElicitationResult Accept(JObject content) => new McpElicitationResult { Action = "accept", Content = content };

        // What runs unasked

        [Test]
        public void Decide_AllowsWhatRunsUnasked_AndAsksAboutTheRest()
        {
            Assert.AreEqual(ExternalApproval.Verdict.Ask, ExternalApproval.Decide("script_create", false, false, true),
                "all grants false must mean ask");
            Assert.AreEqual(ExternalApproval.Verdict.Allow, ExternalApproval.Decide("gameobject_destroy", false, true, true),
                "an undoable tool runs while always allow undoable tools is on");
            Assert.AreEqual(ExternalApproval.Verdict.Ask, ExternalApproval.Decide("gameobject_destroy", false, false, true),
                "and is asked about while it is off");
            Assert.AreEqual(ExternalApproval.Verdict.Allow, ExternalApproval.Decide("script_create", true, false, true),
                "a tool the project always allows runs");
        }

        [TestCase("asset_refresh")]
        [TestCase("play_tap_key")]
        [TestCase("play_press_key")]
        [TestCase("editor_step")]
        public void Decide_AllowsApprovalFreeTools_EvenWhenTheClientCannotAsk(string tool)
        {
            Assert.AreEqual(ExternalApproval.Verdict.Allow, ExternalApproval.Decide(tool, false, false, true));
            Assert.AreEqual(ExternalApproval.Verdict.Allow, ExternalApproval.Decide(tool, false, false, false),
                tool + " never needs a question, so a client without elicitation still runs it");
        }

        [Test]
        public void Decide_ReturnsCannotAsk_WhenTheClientCannotAsk()
        {
            Assert.AreEqual(ExternalApproval.Verdict.CannotAsk, ExternalApproval.Decide("script_create", false, false, false),
                "a client without elicitation must be refused, never allowed unasked");
            Assert.AreEqual(ExternalApproval.Verdict.Allow, ExternalApproval.Decide("script_create", true, false, false),
                "a grant still lets the call run on a client that cannot ask");
        }

        [Test]
        public void CannotAsk_And_NotApproved_AreErrors()
        {
            var cannot = ExternalApproval.CannotAsk("script_create", null);
            Assert.IsTrue(cannot.IsError);
            StringAssert.Contains("script_create", cannot.Content[0].Text);
            StringAssert.Contains("elicitation", cannot.Content[0].Text);

            var refused = ExternalApproval.NotApproved("script_evaluate", McpToolNames.BatchExecute, "the user declined it");
            Assert.IsTrue(refused.IsError);
            StringAssert.Contains("Step 'script_evaluate' of " + McpToolNames.BatchExecute, refused.Content[0].Text);
            StringAssert.Contains("the user declined it", refused.Content[0].Text);
        }

        // The question

        [Test]
        public void BuildQuestion_UsesOnlyTheSchemaKeysEveryClientAccepts()
        {
            // Some clients reject any other key and cancel the question without showing it.
            var questions = new[]
            {
                ExternalApproval.BuildQuestion(Call(), canAlwaysAllow: true),
                ExternalApproval.BuildQuestion(Call("asset_delete", "{\"path\":\"Assets\"}"), canAlwaysAllow: true),
            };
            var allowedField = new HashSet<string> { "type", "title", "description", "default" };
            foreach (var question in questions)
            {
                CollectionAssert.AreEquivalent(new[] { "type", "properties", "required" },
                    question.Schema.Properties().Select(p => p.Name));
                Assert.AreEqual("object", question.Schema["type"].Value<string>());
                foreach (var field in ((JObject)question.Schema["properties"]).Properties())
                {
                    var extra = ((JObject)field.Value).Properties().Select(p => p.Name).Where(n => !allowedField.Contains(n)).ToList();
                    CollectionAssert.IsEmpty(extra, $"field '{field.Name}' holds a key some clients reject");
                }
            }
        }

        [Test]
        public void BuildQuestion_MessageNamesTheClient_TheTool_AndTheArguments()
        {
            var message = ExternalApproval.BuildQuestion(Call(), canAlwaysAllow: true).Message;
            StringAssert.StartsWith(Maxymum.Mcp.Core.Types.McpServerConfig.DefaultTitle + ":", message,
                "the person sees which server is asking");
            StringAssert.Contains("test-client", message);
            StringAssert.Contains("gameobject_destroy", message);
            StringAssert.Contains("gameObjectPath=A", message);

            var unnamed = ExternalApproval.BuildQuestion(Call(clientName: null), canAlwaysAllow: true).Message;
            StringAssert.Contains("an MCP client", unnamed, "a client that sent no name is still named something");
        }

        [Test]
        public void BuildQuestion_OffersAlwaysAllow_OnlyWhenTheToolPermitsIt()
        {
            var offered = ExternalApproval.BuildQuestion(Call(), canAlwaysAllow: true);
            Assert.IsNotNull(offered.Schema["properties"][ExternalApproval.AlwaysAllowField]);
            Assert.IsNotNull(offered.Schema["properties"][ExternalApproval.AllowField]);
            CollectionAssert.AreEqual(new[] { ExternalApproval.AllowField },
                offered.Schema["required"].Values<string>().ToArray(), "only allow is required");
            Assert.IsNull(offered.TypedWord);

            var withheld = ExternalApproval.BuildQuestion(Call(), canAlwaysAllow: false);
            Assert.IsNull(withheld.Schema["properties"][ExternalApproval.AlwaysAllowField],
                "a tool that forbids always allow must not be offered it");
            Assert.IsNotNull(withheld.Schema["properties"][ExternalApproval.AllowField]);
        }

        [TestCase("Assets")]
        [TestCase("Assets/")]
        [TestCase("assets")]
        public void BuildQuestion_DeletingTheWholeAssetsFolder_AsksForTheTypedWord(string path)
        {
            var question = ExternalApproval.BuildQuestion(Call("asset_delete", "{\"path\":\"" + path + "\"}"), canAlwaysAllow: true);
            Assert.AreEqual("DELETE", question.TypedWord);
            Assert.AreEqual(DestructiveConfirmation.TypedConfirmationWord, question.TypedWord);
            Assert.IsNotNull(question.Schema["properties"][ExternalApproval.ConfirmField]);
            CollectionAssert.Contains(question.Schema["required"].Values<string>().ToArray(), ExternalApproval.ConfirmField);
            StringAssert.Contains("ENTIRE PROJECT", question.Message);
        }

        [TestCase("asset_delete", "Assets/Materials/A.mat")]
        [TestCase("asset_delete", "Assets Backup")]
        [TestCase("script_create", "Assets")]
        public void BuildQuestion_AnyOtherCall_AsksForNoTypedWord(string tool, string path)
        {
            var question = ExternalApproval.BuildQuestion(Call(tool, "{\"path\":\"" + path + "\"}"), canAlwaysAllow: true);
            Assert.IsNull(question.TypedWord);
            Assert.IsNull(question.Schema["properties"][ExternalApproval.ConfirmField]);
            StringAssert.DoesNotContain("ENTIRE PROJECT", question.Message);
        }

        [Test]
        public void DescribeArguments_WritesPairs_AndCutsLongValues()
        {
            Assert.AreEqual("", ExternalApproval.DescribeArguments(null));
            Assert.AreEqual("", ExternalApproval.DescribeArguments(new JObject()));
            Assert.AreEqual("path=Assets/A.cs, count=3",
                ExternalApproval.DescribeArguments(new JObject { ["path"] = "Assets/A.cs", ["count"] = 3 }));
            var cut = ExternalApproval.DescribeArguments(new JObject { ["code"] = new string('x', 500) });
            Assert.Less(cut.Length, 200, "a long value must be cut to a readable length");
            StringAssert.EndsWith("…", cut);
        }

        // The answer

        static IEnumerable<TestCaseData> Refusals()
        {
            yield return new TestCaseData(new object[] { null }).SetName("ReadAnswer_Refuses_NoAnswer");
            yield return new TestCaseData(new McpElicitationResult { Action = "decline" }).SetName("ReadAnswer_Refuses_Decline");
            yield return new TestCaseData(new McpElicitationResult { Action = "cancel" }).SetName("ReadAnswer_Refuses_Cancel");
            yield return new TestCaseData(new McpElicitationResult { Action = "error", Content = new JObject { ["code"] = -1 } })
                .SetName("ReadAnswer_Refuses_Error");
            yield return new TestCaseData(new McpElicitationResult { Action = "accept" })
                .SetName("ReadAnswer_Refuses_AcceptWithNoContent");
            yield return new TestCaseData(Accept(new JObject { ["allow"] = false }))
                .SetName("ReadAnswer_Refuses_AcceptWithAllowFalse");
            yield return new TestCaseData(Accept(new JObject { ["allow"] = "true" }))
                .SetName("ReadAnswer_Refuses_AcceptWithAllowAsText");
            yield return new TestCaseData(Accept(new JObject { ["alwaysAllowInProject"] = true }))
                .SetName("ReadAnswer_Refuses_AcceptWithOnlyTheAlwaysAllowBox");
        }

        [TestCaseSource(nameof(Refusals))]
        public void ReadAnswer_RefusesAnythingButAnAcceptThatAllows(McpElicitationResult answer)
        {
            var decision = ExternalApproval.ReadAnswer(answer, canAlwaysAllow: true, typedWord: null);
            Assert.IsFalse(decision.Allow);
            Assert.IsFalse(decision.AlwaysAllow, "a refused call must never be added to the always allow list");
            Assert.IsFalse(string.IsNullOrEmpty(decision.Reason), "a refusal says why");
        }

        [Test]
        public void ReadAnswer_AllowsAnAcceptWithAllowTrue()
        {
            var decision = ExternalApproval.ReadAnswer(Accept(new JObject { ["allow"] = true }), canAlwaysAllow: true, typedWord: null);
            Assert.IsTrue(decision.Allow);
            Assert.IsFalse(decision.AlwaysAllow, "the box was not ticked");
            Assert.IsNull(decision.Reason);
        }

        [Test]
        public void ReadAnswer_AlwaysAllows_OnlyWhenOfferedAndTicked()
        {
            var ticked = new JObject { ["allow"] = true, ["alwaysAllowInProject"] = true };
            Assert.IsTrue(ExternalApproval.ReadAnswer(Accept(ticked), canAlwaysAllow: true, typedWord: null).AlwaysAllow);

            var notOffered = ExternalApproval.ReadAnswer(Accept(ticked), canAlwaysAllow: false, typedWord: null);
            Assert.IsTrue(notOffered.Allow);
            Assert.IsFalse(notOffered.AlwaysAllow, "a box the tool forbids must be ignored even when a client sends it");

            var unticked = new JObject { ["allow"] = true, ["alwaysAllowInProject"] = false };
            Assert.IsFalse(ExternalApproval.ReadAnswer(Accept(unticked), canAlwaysAllow: true, typedWord: null).AlwaysAllow);

            var asText = new JObject { ["allow"] = true, ["alwaysAllowInProject"] = "true" };
            Assert.IsFalse(ExternalApproval.ReadAnswer(Accept(asText), canAlwaysAllow: true, typedWord: null).AlwaysAllow);
        }

        [Test]
        public void ReadAnswer_WithATypedWord_AllowsOnlyThatWord()
        {
            const string word = DestructiveConfirmation.TypedConfirmationWord;
            Assert.IsFalse(ExternalApproval.ReadAnswer(Accept(new JObject { ["allow"] = true }), true, word).Allow,
                "a missing word refuses");
            Assert.IsFalse(ExternalApproval.ReadAnswer(Accept(new JObject { ["allow"] = true, ["confirm"] = "delete" }), true, word).Allow,
                "the word is compared exactly");
            Assert.IsFalse(ExternalApproval.ReadAnswer(Accept(new JObject { ["allow"] = false, ["confirm"] = word }), true, word).Allow,
                "the word alone does not allow");
            Assert.IsTrue(ExternalApproval.ReadAnswer(Accept(new JObject { ["allow"] = true, ["confirm"] = word }), true, word).Allow);
            Assert.IsTrue(ExternalApproval.ReadAnswer(Accept(new JObject { ["allow"] = true, ["confirm"] = " " + word + " " }), true, word).Allow,
                "surrounding spaces are forgiven");
        }

        // The quiet gap checkpoint

        [Test]
        public void LastWriteTimes_RoundTripThroughTheirStoredForm()
        {
            // Stored in SessionState so a domain reload does not make a busy client look quiet.
            var times = new Dictionary<string, System.DateTime>
            {
                ["00000000000000000000000000000001"] = new System.DateTime(2000, 1, 1, 12, 0, 0, System.DateTimeKind.Utc),
                ["00000000000000000000000000000002"] = new System.DateTime(2000, 1, 1, 11, 0, 0, System.DateTimeKind.Utc),
            };
            var back = ExternalApproval.ParseLastCalls(ExternalApproval.FormatLastCalls(times));
            CollectionAssert.AreEquivalent(times, back);
            CollectionAssert.IsEmpty(ExternalApproval.ParseLastCalls(""));
            CollectionAssert.IsEmpty(ExternalApproval.ParseLastCalls("garbage;also=notanumber"));
        }

        [Test]
        public async System.Threading.Tasks.Task ACheckpointThatComesBackAsAnError_IsReported()
        {
            // A failed snapshot must be logged, or the write runs with no snapshot and nobody knows.
            UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Warning,
                new System.Text.RegularExpressions.Regex(@"^\[Maxymum MCP\] Could not take a snapshot before gameobject_create: .*was not created"));
            await ExternalApproval.AwaitCheckpointAsync(
                System.Threading.Tasks.Task.FromResult<object>(
                    McpToolResult.Error("Checkpoint _external_x was not created: the store is busy", kind: "Conflict")),
                "gameobject_create");
        }

        [Test]
        public void ExternalCheckpointNames_AreAutoCheckpoints_AndTagSafe()
        {
            var name = GitCheckpointStore.NewAutoExternalName("claude code/2.1");
            Assert.IsTrue(GitCheckpointStore.IsAutoCheckpointName(name), "must be pruned like the other auto checkpoints");
            StringAssert.StartsWith("_external_claude-code-2-1_", name);
        }

        // Batch steps
        // batch_execute runs its steps past the gate, so the gate judges each step. Judging only the name would let one always allow run any tool unasked.

        [Test]
        public void ABatchIsJudgedByItsSteps_NeverByItsOwnName()
        {
            var steps = ExternalApproval.StepsToJudge(Batch(
                "[{\"name\":\"script_evaluate\",\"arguments\":{\"code\":\"x\"}}," +
                "{\"name\":\"gameobject_find\",\"arguments\":{}}," +      // needs no approval
                "{\"name\":\"no_such_tool\"}," +                          // unknown, so asked and fail closed
                "{\"arguments\":{}}]"), Registry);                        // no name, so the batch reports it

            CollectionAssert.AreEqual(new[] { "script_evaluate", "no_such_tool" }, Names(steps));
            Assert.AreEqual("x", steps[0].Arguments["code"].Value<string>());
            Assert.AreEqual("session-1", steps[0].SessionId);
            Assert.AreEqual("test-client", steps[0].ClientName);

            var single = Call();
            CollectionAssert.AreEqual(new[] { single }, ExternalApproval.StepsToJudge(single, Registry), "any other tool is judged as itself");
        }

        [Test]
        public void AStringEncodedBatch_IsJudgedByItsSteps_AsTheBinderReadsIt()
        {
            // The binder parses a string "calls" into an array. A gate reading only arrays would ask nothing.
            var asString = new JObject
            {
                ["calls"] = "[{\"name\":\"script_evaluate\",\"arguments\":{\"code\":\"x\"}}]"
            };
            var batch = new ToolCallGateRequest(McpToolNames.BatchExecute, asString, "session-1", "test-client");
            var steps = ExternalApproval.StepsToJudge(batch, Registry);
            CollectionAssert.AreEqual(new[] { "script_evaluate" }, Names(steps));
        }

        [Test]
        public void ABatchInsideABatch_IsOneStep_NeverOpened()
        {
            // The batch refuses it as nested before anything runs, so its steps need no question.
            var steps = ExternalApproval.StepsToJudge(Batch("[" +
                "{\"name\":\"batch_execute\",\"arguments\":{\"calls\":[" +
                "{\"name\":\"script_evaluate\",\"arguments\":{\"code\":\"x\"}}," +
                "{\"name\":\"asset_delete\",\"arguments\":{\"path\":\"Assets/A.mat\"}}]}}," +
                "{\"name\":\"gameobject_find\",\"arguments\":{}}]"), Registry);

            CollectionAssert.AreEqual(new[] { "batch_execute" }, Names(steps));
        }

        [Test]
        public void BatchCalls_ReadsCallsExactlyAsTheBinderBindsThem()
        {
            Assert.AreEqual(1, UnityToolRegistration.BatchCalls(JObject.Parse("{\"calls\":[{\"name\":\"a\"}]}")).Count);
            Assert.AreEqual(1, UnityToolRegistration.BatchCalls(new JObject { ["calls"] = " [{\"name\":\"a\"}]" }).Count,
                "a JSON string is parsed, leading whitespace and all");
            Assert.IsNull(UnityToolRegistration.BatchCalls(new JObject { ["calls"] = "not json [" }));
            Assert.IsNull(UnityToolRegistration.BatchCalls(new JObject { ["calls"] = "{\"name\":\"a\"}" }),
                "an object is not a list of steps, and the batch refuses it");
            Assert.IsNull(UnityToolRegistration.BatchCalls(new JObject()));
        }

        [Test]
        public void BatchExecute_CanNeverBeAlwaysAllowed()
        {
            // A grant on the batch would cover whatever it runs. It has no approval of its own.
            Assert.IsFalse(ToolApprovalPolicy.CanAlwaysAllowTool(McpToolNames.BatchExecute));
        }
    }
}
