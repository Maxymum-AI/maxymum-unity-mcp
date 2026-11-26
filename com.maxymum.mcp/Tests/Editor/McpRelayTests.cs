// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Maxymum.Mcp.Relay;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Covers the relay's decisions against a scripted editor. Most tests guard one rule, that a call the editor
    /// may have run is never sent twice unless the server marked the tool read only. The relay runs on its own
    /// threads, so every test waits for the answer it expects.
    /// </summary>
    [TestFixture]
    public class McpRelayTests
    {
        private const string Url = "http://127.0.0.1:3100/mcp/p";

        /// <summary>Stands in for the editor as the relay sees it, with an availability and a scripted answer per POST.</summary>
        private sealed class FakeEditor : IRelayHttp
        {
            public volatile UnityAvailability Availability = UnityAvailability.Running;
            public string Port = "3100";
            /// <summary>The HTTP status an initialize gets. Anything but 200 opens no session.</summary>
            public int InitializeStatus = 200;
            public readonly List<string> Posts = new List<string>();
            public readonly HashSet<string> Sessions = new HashSet<string>();
            /// <summary>How each call to a tool goes, by tool name and attempt. The default answers it.</summary>
            public Func<string, int, PostKind> CallBehaviour = (tool, attempt) => PostKind.Answered;
            /// <summary>
            /// The editor's answer to each outcome question. Null stands for an editor without that method, which
            /// answers with a JSON-RPC error.
            /// </summary>
            public Func<int, Dictionary<string, object>> Outcome;
            /// <summary>Every outcome question, as the session it was asked on and the call id it asked about.</summary>
            public readonly List<(string session, string requestId)> OutcomeAsks = new List<(string, string)>();
            private readonly Dictionary<string, int> _attempts = new Dictionary<string, int>();
            private int _sessionCounter;

            public (UnityAvailability, RelayEndpoint) Probe() =>
                (Availability, Availability == UnityAvailability.Running || Availability == UnityAvailability.Reloading
                    ? new RelayEndpoint { State = "running", Port = int.Parse(Port), Path = "/mcp/p" }
                    : null);

            public PostOutcome Post(string url, string body, string sessionId, string authToken, Action<string> onMessage, CancellationToken ct)
            {
                if (Availability != UnityAvailability.Running) return PostOutcome.NotSent("refused");
                var msg = RelayJson.Parse(body);
                var method = RelayJson.GetString(msg, "method");
                var id = RelayJson.Get(msg, "id");

                if (method == "initialize")
                {
                    if (InitializeStatus != 200) return new PostOutcome { Kind = PostKind.Answered, Status = InitializeStatus };
                    var sid = "s" + Interlocked.Increment(ref _sessionCounter);
                    lock (Sessions) Sessions.Add(sid);
                    onMessage(Answer(id, new Dictionary<string, object>
                    {
                        ["protocolVersion"] = RelayJson.GetString(RelayJson.Get(msg, "params"), "protocolVersion"),
                        ["serverInfo"] = new Dictionary<string, object> { ["name"] = "fake" },
                    }));
                    return new PostOutcome { Kind = PostKind.Answered, Status = 200, SessionId = sid };
                }
                lock (Sessions)
                    if (!Sessions.Contains(sessionId)) return new PostOutcome { Kind = PostKind.Answered, Status = 404 };
                // Counted only once the session is known, because a request refused with 404 never ran.
                lock (Posts) Posts.Add(method + (method == "tools/call" ? ":" + RelayJson.GetString(RelayJson.Get(msg, "params"), "name") : ""));
                if (id == null) return new PostOutcome { Kind = PostKind.Answered, Status = 202 };

                if (method == McpRelay.OutcomeMethod)
                {
                    int ask;
                    lock (OutcomeAsks)
                    {
                        OutcomeAsks.Add((sessionId, McpRelay.IdKey(RelayJson.Get(RelayJson.Get(msg, "params"), "requestId"))));
                        ask = OutcomeAsks.Count;
                    }
                    var reply = Outcome?.Invoke(ask);
                    onMessage(reply != null
                        ? Answer(id, reply)
                        : RelayJson.Serialize(new Dictionary<string, object>
                        {
                            ["jsonrpc"] = "2.0", ["id"] = id,
                            ["error"] = new Dictionary<string, object> { ["code"] = -32601, ["message"] = "Method not found" },
                        }));
                    return new PostOutcome { Kind = PostKind.Answered, Status = 200 };
                }

                if (method == "tools/list")
                {
                    onMessage(Answer(id, new Dictionary<string, object>
                    {
                        ["tools"] = new List<object>
                        {
                            Tool("read_thing", true),
                            Tool("write_thing", false),
                        },
                    }));
                    return new PostOutcome { Kind = PostKind.Answered, Status = 200 };
                }

                var tool = RelayJson.GetString(RelayJson.Get(msg, "params"), "name") ?? method;
                int attempt;
                lock (_attempts) { _attempts.TryGetValue(tool, out attempt); _attempts[tool] = ++attempt; }
                var kind = CallBehaviour(tool, attempt);
                if (kind == PostKind.DroppedAfterSend) return PostOutcome.Dropped("reload");
                if (kind == PostKind.NotSent) return PostOutcome.NotSent("refused");
                onMessage(Answer(id, new Dictionary<string, object>
                {
                    ["content"] = new List<object> { new Dictionary<string, object> { ["type"] = "text", ["text"] = "ran " + tool } },
                }));
                return new PostOutcome { Kind = PostKind.Answered, Status = 200 };
            }

            public void ForgetSessions() { lock (Sessions) Sessions.Clear(); }

            public int ReadEventStream(string url, string sessionId, string authToken, Action onOpen, Action<string> onMessage, CancellationToken ct)
            {
                // There are no events. Hold the stream for a moment so the loop does not spin.
                ct.WaitHandle.WaitOne(200);
                return 200;
            }

            public void Delete(string url, string sessionId, string authToken) { }

            public int Count(string entry) { lock (Posts) return Posts.Count(p => p == entry); }

            private static Dictionary<string, object> Tool(string name, bool readOnly) => new Dictionary<string, object>
            {
                ["name"] = name,
                ["annotations"] = new Dictionary<string, object> { ["readOnlyHint"] = readOnly },
            };

            private static string Answer(object id, object result) => RelayJson.Serialize(new Dictionary<string, object>
            {
                ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result,
            });
        }

        private FakeEditor _editor;
        private McpRelay _relay;
        private readonly List<string> _toClient = new List<string>();

        [SetUp]
        public void SetUp()
        {
            _editor = new FakeEditor();
            _toClient.Clear();
            _relay = NewRelay(initializeCachePath: null);
        }

        private McpRelay NewRelay(string initializeCachePath)
        {
            var options = new RelayOptions
            {
                ProjectRoot = null,
                ReloadWaitMs = 4000,
                AbsentWaitMs = 600,
                UnreachableWaitMs = 600,
                InitializeWaitMs = 1000,
                ListWaitMs = 1000,
                PollMs = 20,
                ProgressEveryMs = 100,
                InitializeCachePath = initializeCachePath,
            };
            return new McpRelay(options, _editor, _editor.Probe, line => { lock (_toClient) _toClient.Add(line); }, null);
        }

        [TearDown]
        public void TearDown() => _relay.Shutdown();

        private void Send(string json) => _relay.HandleClientLine(json);

        private void Initialize()
        {
            Send("{\"jsonrpc\":\"2.0\",\"id\":0,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\",\"capabilities\":{}}}");
            Answer(0);
            Send("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
        }

        private void ListTools()
        {
            Send("{\"jsonrpc\":\"2.0\",\"id\":\"list\",\"method\":\"tools/list\"}");
            Answer("list");
        }

        private void Call(int id, string tool) =>
            Send("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool +
                 "\",\"arguments\":{},\"_meta\":{\"progressToken\":" + id + "}}}");

        /// <summary>Waits for the client to receive the answer to <paramref name="id"/>.</summary>
        private Dictionary<string, object> Answer(object id, int timeoutMs = 5000)
        {
            var key = McpRelay.IdKey(id is int i ? new JsonNumber(i.ToString()) : id);
            var end = Environment.TickCount + timeoutMs;
            while (Environment.TickCount < end)
            {
                lock (_toClient)
                {
                    foreach (var line in _toClient)
                    {
                        var m = RelayJson.AsObject(RelayJson.Parse(line));
                        if (m.ContainsKey("id") && !m.ContainsKey("method") && McpRelay.IdKey(m["id"]) == key) return m;
                    }
                }
                Thread.Sleep(10);
            }
            Assert.Fail("No answer to " + key + " within " + timeoutMs + "ms. Sent to the client: " + string.Join(" | ", _toClient));
            return null;
        }

        private static string Text(Dictionary<string, object> answer) =>
            RelayJson.GetString(((List<object>)RelayJson.Get(RelayJson.Get(answer, "result"), "content"))[0], "text");

        private static bool IsToolError(Dictionary<string, object> answer) =>
            RelayJson.Get(RelayJson.Get(answer, "result"), "isError") is bool b && b;

        [Test]
        public void AWriteCutOffMidCall_IsNotSentAgain_AndSaysItMayHaveRun()
        {
            Initialize();
            ListTools();
            _editor.CallBehaviour = (tool, attempt) => attempt == 1 ? PostKind.DroppedAfterSend : PostKind.Answered;

            Call(1, "write_thing");
            var answer = Answer(1);

            Assert.IsTrue(IsToolError(answer), "the client must not read this as a success");
            StringAssert.Contains("may have finished", Text(answer));
            Thread.Sleep(200);
            Assert.AreEqual(1, _editor.Count("tools/call:write_thing"), "a call that may have run is never sent twice");
        }

        [Test]
        public void AWriteCutOffMidCall_IsAnsweredWithItsRealResult_WhenTheEditorKnowsIt()
        {
            Initialize();
            ListTools();
            _editor.CallBehaviour = (tool, attempt) => attempt == 1 ? PostKind.DroppedAfterSend : PostKind.Answered;
            _editor.Outcome = _ => Reply("finished", "AssetDatabase refreshed");

            Call(11, "write_thing");
            var answer = Answer(11);

            Assert.AreEqual("AssetDatabase refreshed", Text(answer), "the tool's own result, kept by the editor");
            Assert.IsFalse(IsToolError(answer));
            Thread.Sleep(200);
            Assert.AreEqual(1, _editor.Count("tools/call:write_thing"), "recovering a call never runs it again");
            lock (_editor.OutcomeAsks)
            {
                Assert.AreEqual(1, _editor.OutcomeAsks.Count);
                Assert.AreEqual("11", _editor.OutcomeAsks[0].requestId, "asked about the call the client made");
                Assert.AreEqual("s1", _editor.OutcomeAsks[0].session, "on the session the call was made on");
            }
        }

        [Test]
        public void AWriteCutOffMidCall_SaysItMayHaveRun_WhenTheEditorCannotTell()
        {
            Initialize();
            ListTools();
            _editor.CallBehaviour = (tool, attempt) => attempt == 1 ? PostKind.DroppedAfterSend : PostKind.Answered;
            _editor.Outcome = _ => new Dictionary<string, object> { ["status"] = "unknown", ["reason"] = "no handler" };

            Call(12, "write_thing");
            var answer = Answer(12);

            Assert.IsTrue(IsToolError(answer));
            StringAssert.Contains("may have finished", Text(answer));
            Thread.Sleep(200);
            Assert.AreEqual(1, _editor.Count("tools/call:write_thing"));
            lock (_editor.OutcomeAsks) Assert.AreEqual(1, _editor.OutcomeAsks.Count, "asked once, then told the client");
        }

        [Test]
        public void ACallStillRunningInTheEditor_IsWaitedFor_ThenAnswered()
        {
            Initialize();
            ListTools();
            _editor.CallBehaviour = (tool, attempt) => attempt == 1 ? PostKind.DroppedAfterSend : PostKind.Answered;
            _editor.Outcome = ask => ask < 3
                ? new Dictionary<string, object> { ["status"] = "running" }
                : Reply("finished", "done at last");

            Call(13, "write_thing");

            Assert.AreEqual("done at last", Text(Answer(13)));
            Assert.AreEqual(1, _editor.Count("tools/call:write_thing"));
        }

        [Test]
        public void ACallTheEditorNeverStarted_IsSentAgain_AndAnsweredForReal()
        {
            Initialize();
            ListTools();
            _editor.CallBehaviour = (tool, attempt) => attempt == 1 ? PostKind.DroppedAfterSend : PostKind.Answered;
            _editor.Outcome = _ => new Dictionary<string, object> { ["status"] = "notRun", ["reason"] = "queued behind the reload" };

            Call(15, "write_thing");
            var answer = Answer(15);

            Assert.AreEqual("ran write_thing", Text(answer), "it never ran, so sending it again is its first run");
            Assert.IsFalse(IsToolError(answer));
            Thread.Sleep(200);
            Assert.AreEqual(2, _editor.Count("tools/call:write_thing"), "the cut-off attempt that did nothing, then the real one");
        }

        [Test]
        public void ACallThatNeverStartsReloadAfterReload_IsSentAFewTimes_ThenAnsweredHonestly()
        {
            Initialize();
            ListTools();
            _editor.CallBehaviour = (tool, attempt) => PostKind.DroppedAfterSend;
            _editor.Outcome = _ => new Dictionary<string, object> { ["status"] = "notRun" };

            Call(16, "write_thing");
            var answer = Answer(16, 10000);

            Assert.IsTrue(IsToolError(answer));
            StringAssert.Contains("may have finished", Text(answer));
            Assert.AreEqual(4, _editor.Count("tools/call:write_thing"), "the first send and three more, then it stops");
        }

        [Test]
        public void AnEditorWithoutTheOutcomeMethod_StillGetsTheHonestAnswer()
        {
            Initialize();
            ListTools();
            _editor.CallBehaviour = (tool, attempt) => attempt == 1 ? PostKind.DroppedAfterSend : PostKind.Answered;
            _editor.Outcome = null; // answers "method not found"

            Call(14, "write_thing");
            var answer = Answer(14);

            Assert.IsTrue(IsToolError(answer));
            StringAssert.Contains("may have finished", Text(answer));
        }

        private static Dictionary<string, object> Reply(string status, string text) => new Dictionary<string, object>
        {
            ["status"] = status,
            ["result"] = new Dictionary<string, object>
            {
                ["content"] = new List<object> { new Dictionary<string, object> { ["type"] = "text", ["text"] = text } },
            },
        };

        [Test]
        public void AReadOnlyCallCutOffMidCall_IsAskedAgain()
        {
            Initialize();
            ListTools(); // where the relay learns read_thing is read-only
            _editor.CallBehaviour = (tool, attempt) => attempt == 1 ? PostKind.DroppedAfterSend : PostKind.Answered;

            Call(2, "read_thing");
            var answer = Answer(2);

            Assert.AreEqual("ran read_thing", Text(answer));
            Assert.AreEqual(2, _editor.Count("tools/call:read_thing"));
        }

        [Test]
        public void AToolTheRelayHasNotSeenListed_IsTreatedAsAWrite()
        {
            Initialize(); // without tools/list nothing is known to be read only
            _editor.CallBehaviour = (tool, attempt) => attempt == 1 ? PostKind.DroppedAfterSend : PostKind.Answered;

            Call(3, "read_thing");
            var answer = Answer(3);

            Assert.IsTrue(IsToolError(answer));
            Assert.AreEqual(1, _editor.Count("tools/call:read_thing"));
        }

        [Test]
        public void ACallSentDuringAReload_IsHeld_AndSentOnceWhenTheEditorIsBack()
        {
            Initialize();
            _editor.Availability = UnityAvailability.Reloading;

            Call(4, "write_thing");
            Thread.Sleep(400); // several progress intervals
            Assert.AreEqual(0, _editor.Count("tools/call:write_thing"), "nothing is sent while the editor is away");
            _editor.Port = "3101"; // and it comes back somewhere else
            _editor.Availability = UnityAvailability.Running;

            Assert.AreEqual("ran write_thing", Text(Answer(4)));
            Assert.AreEqual(1, _editor.Count("tools/call:write_thing"));
            lock (_toClient)
                Assert.IsTrue(_toClient.Any(l => l.Contains("notifications/progress")),
                    "progress notifications keep the client's idle timer from expiring while it waits");
        }

        [Test]
        public void ARefusedConnection_IsSentAgain_BecauseTheEditorNeverSawIt()
        {
            Initialize();
            _editor.CallBehaviour = (tool, attempt) => attempt == 1 ? PostKind.NotSent : PostKind.Answered;

            Call(5, "write_thing");

            Assert.AreEqual("ran write_thing", Text(Answer(5)));
        }

        [Test]
        public void ASessionTheEditorForgot_IsReopened_AndTheCallGoesThrough()
        {
            Initialize();
            _editor.ForgetSessions(); // an editor restart

            Call(6, "write_thing");

            Assert.AreEqual("ran write_thing", Text(Answer(6)));
            Assert.AreEqual(1, _editor.Count("tools/call:write_thing"), "a 404 means refused, not run: sent once more only");
            lock (_toClient)
                Assert.IsTrue(_toClient.Any(l => l.Contains("notifications/tools/list_changed")),
                    "a new session is a rebuilt server: the client lists tools again");
        }

        [Test]
        public void AServerListedAsRunningThatNeverTakesTheCall_FailsItAfterAWait()
        {
            Initialize();
            ListTools();
            _editor.CallBehaviour = (tool, attempt) => PostKind.NotSent;

            Call(11, "write_thing");
            var answer = Answer(11, 4000);

            Assert.IsTrue(IsToolError(answer));
            StringAssert.Contains("does not answer", Text(answer));
            StringAssert.Contains("did not run", Text(answer));
        }

        [Test]
        public void AServerThatRefusesTheRelay_FailsTheCallAtOnce_WithTheReason()
        {
            _editor.InitializeStatus = 401;
            Send("{\"jsonrpc\":\"2.0\",\"id\":0,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\"}}");
            Answer(0);
            Send("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
            var start = Environment.TickCount;

            Call(12, "write_thing");
            var answer = Answer(12, 4000);

            Assert.IsTrue(IsToolError(answer));
            StringAssert.Contains("HTTP 401", Text(answer));
            Assert.Less(Environment.TickCount - start, 500, "a refusal is not waited out");
            Assert.AreEqual(0, _editor.Count("tools/call:write_thing"));
        }

        [Test]
        public void AClientStartedBeforeUnity_GetsTheEditorsLastInitializeResult()
        {
            var cache = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "maxymum-relay-init-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var first = NewRelay(cache);
                first.HandleClientLine("{\"jsonrpc\":\"2.0\",\"id\":0,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\"}}");
                Answer(0);
                first.Shutdown();
                lock (_toClient) _toClient.Clear();

                _editor.Availability = UnityAvailability.NotRunning;
                var second = NewRelay(cache);
                second.HandleClientLine("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\"}}");
                var result = RelayJson.Get(Answer(1), "result");
                second.Shutdown();

                Assert.AreEqual("fake", RelayJson.GetString(RelayJson.Get(result, "serverInfo"), "name"),
                    "the editor's own answer, not one the relay made up");
                Assert.AreEqual(true, RelayJson.Get(RelayJson.Get(RelayJson.Get(result, "capabilities"), "tools"), "listChanged"));
            }
            finally
            {
                try { System.IO.File.Delete(cache); } catch { }
            }
        }

        [Test]
        public void WithNoEditor_InitializeAndListsAreAnsweredAtOnce()
        {
            _editor.Availability = UnityAvailability.NotRunning;
            var start = Environment.TickCount;

            Send("{\"jsonrpc\":\"2.0\",\"id\":0,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-03-26\"}}");
            var init = Answer(0);
            Send("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
            Send("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}");
            var list = Answer(1);

            Assert.AreEqual("2025-03-26", RelayJson.GetString(RelayJson.Get(init, "result"), "protocolVersion"));
            Assert.AreEqual(0, ((List<object>)RelayJson.Get(RelayJson.Get(list, "result"), "tools")).Count);
            Assert.Less(Environment.TickCount - start, 3000, "a client starting before Unity must not hang");

            _editor.Availability = UnityAvailability.Running; // Unity opens
            var end = Environment.TickCount + 5000;
            while (Environment.TickCount < end)
            {
                lock (_toClient) if (_toClient.Any(l => l.Contains("notifications/tools/list_changed"))) return;
                Thread.Sleep(20);
            }
            Assert.Fail("the client was never told tools appeared");
        }

        [Test]
        public void WithNoEditor_ACallFailsWithASentence_AfterAShortWait()
        {
            Initialize();
            _editor.Availability = UnityAvailability.NotRunning;

            Call(7, "write_thing");
            var answer = Answer(7, 4000);

            Assert.IsTrue(IsToolError(answer));
            StringAssert.Contains("not running", Text(answer));
            Assert.AreEqual(0, _editor.Count("tools/call:write_thing"));
        }

        [Test]
        public void ACallTheClientCancelsWhileHeld_IsNeitherSentNorAnswered()
        {
            Initialize();
            _editor.Availability = UnityAvailability.Reloading;

            Call(8, "write_thing");
            Thread.Sleep(100);
            Send("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/cancelled\",\"params\":{\"requestId\":8}}");
            Thread.Sleep(100);
            _editor.Availability = UnityAvailability.Running;
            Thread.Sleep(300);

            Assert.AreEqual(0, _editor.Count("tools/call:write_thing"));
            lock (_toClient)
                Assert.IsFalse(_toClient.Any(l => l.Contains("\"id\":8") && !l.Contains("progress")),
                    "a cancelled request gets no answer");
        }

        [Test]
        public void Json_RoundTripsNumbersAndUnicodeExactly()
        {
            const string text = "{\"id\":12345678901234567890,\"f\":1.50,\"s\":\"h\\u00e9\\n\\\"q\\\"\",\"a\":[true,null,{}]}";
            var again = RelayJson.Serialize(RelayJson.Parse(text));
            Assert.AreEqual("{\"id\":12345678901234567890,\"f\":1.50,\"s\":\"hé\\n\\\"q\\\"\",\"a\":[true,null,{}]}", again);
            var oneLine = RelayJson.ToSingleLine("{\"a\":\n1\r\n}");
            Assert.IsFalse(oneLine.Contains("\n") || oneLine.Contains("\r"), "stdio is one message per line");
            Assert.AreEqual("{\"a\":1}", RelayJson.Serialize(RelayJson.Parse(oneLine)));
        }

        [Test]
        public void Sse_JoinsDataLines_AndDropsKeepAlives()
        {
            var got = new List<string>();
            var parser = new SseParser(got.Add);
            foreach (var line in new[] { ": keep-alive", "", "data: {\"a\":", "data: 1}", "", "event: other", "data: x", "", "data: {}" })
                parser.Line(line);
            parser.End();
            CollectionAssert.AreEqual(new[] { "{\"a\":\n1}", "{}" }, got);
        }

        [Test]
        public void Endpoint_ClassifiesWhatTheEditorWrote()
        {
            Func<int, bool> alive = pid => pid == 1;
            RelayEndpoint E(string state, int pid = 1) => new RelayEndpoint { State = state, Port = 3100, Path = "/mcp/p", Pid = pid };

            Assert.AreEqual(UnityAvailability.Running, RelayEndpoint.Classify(E("running"), alive));
            Assert.AreEqual(UnityAvailability.Reloading, RelayEndpoint.Classify(E("reloading"), alive));
            Assert.AreEqual(UnityAvailability.Stopped, RelayEndpoint.Classify(E("stopped"), alive));
            Assert.AreEqual(UnityAvailability.NotRunning, RelayEndpoint.Classify(E("running", pid: 2), alive),
                "a file left by a crashed editor names a process that is gone");
            Assert.AreEqual(UnityAvailability.Reloading, RelayEndpoint.Classify(null, alive),
                "a file read mid-write is not a missing editor");
            var newer = E("running");
            newer.Version = RelayEndpoint.FormatVersion + 1;
            Assert.AreEqual(UnityAvailability.NewerEditor, RelayEndpoint.Classify(newer, alive),
                "a relay older than the editor says so and does not guess at the format");

            var parsed = RelayEndpoint.Parse(E("running").Serialize());
            Assert.AreEqual(3100, parsed.Port);
            Assert.AreEqual("/mcp/p", parsed.Path);
            Assert.AreEqual(Url, parsed.Url);
        }
    }
}
