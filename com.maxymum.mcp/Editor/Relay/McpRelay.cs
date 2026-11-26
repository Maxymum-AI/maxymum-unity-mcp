// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace Maxymum.Mcp.Relay
{
    internal sealed class RelayOptions
    {
        public string ProjectRoot;
        /// <summary>How long a call waits while the editor reloads scripts. A reload normally takes seconds.</summary>
        public int ReloadWaitMs = 5 * 60 * 1000;
        /// <summary>How long a call waits when no editor has the project open, in case one is just starting.</summary>
        public int AbsentWaitMs = 15 * 1000;
        /// <summary>How long the client's initialize waits for the editor before the relay answers it itself.</summary>
        public int InitializeWaitMs = 10 * 1000;
        /// <summary>How long a list request (tools, resources, prompts) waits during a reload before answering empty.</summary>
        public int ListWaitMs = 20 * 1000;
        /// <summary>How long a call waits when the editor is listed as running but its server takes no request.</summary>
        public int UnreachableWaitMs = 60 * 1000;
        /// <summary>The file that keeps the editor's last initialize result, or null to keep none.</summary>
        public string InitializeCachePath;
        public int PollMs = 250;
        /// <summary>How often a waiting call sends a progress notification, which keeps the client's idle timer from expiring.</summary>
        public int ProgressEveryMs = 10 * 1000;
    }

    /// <summary>
    /// Serves MCP over stdio and forwards to the editor's HTTP server. It keeps the client connected through
    /// a domain reload, a moved port and an editor restart.
    /// </summary>
    /// <remarks>
    /// A client never reconnects a stdio server, so this process must not exit while stdin is open. A request
    /// the editor never received is held and sent when the editor is back. A request the editor may have run is
    /// never sent twice unless the tool is read only. For such a call the relay asks <see cref="OutcomeMethod"/>.
    /// </remarks>
    internal sealed class McpRelay
    {
        public const string Version = "3";

        /// <summary>The method the relay asks with after a reload cut a call that may have run. Asking never runs the tool.</summary>
        public const string OutcomeMethod = "maxymum/callOutcome";

        /// <summary>How many extra times a call the editor reports as never started is sent, reload after reload.</summary>
        private const int MaxNotRunResends = 3;

        private readonly RelayOptions _options;
        private readonly IRelayHttp _http;
        private readonly Func<(UnityAvailability availability, RelayEndpoint endpoint)> _probe;
        private readonly Action<string> _toClient;
        private readonly Action<string> _log;
        private readonly CancellationTokenSource _shutdown = new CancellationTokenSource();

        private readonly object _gate = new object();
        private readonly object _initGate = new object();
        private readonly object _writeGate = new object();

        // The upstream session. _gate guards it, and _initGate makes sure only one initialize runs.
        private string _sessionId;
        private string _sessionUrl;
        private int _sessionEpoch;
        private object _clientInitParams;
        private bool _clientInitialized;
        private bool _owesListChanged;
        private int _initCounter;
        // Why the editor refused the relay's last initialize, or null. Guarded by _gate.
        private string _initRefusal;

        private readonly Dictionary<string, Pending> _pending = new Dictionary<string, Pending>(StringComparer.Ordinal);
        private readonly HashSet<string> _readOnlyTools = new HashSet<string>(StringComparer.Ordinal);
        private Thread _eventThread;

        private sealed class Pending
        {
            public object Id;
            public volatile bool Cancelled;
            public readonly CancellationTokenSource Wait = new CancellationTokenSource();
            public volatile bool Upstream;
        }

        public McpRelay(RelayOptions options, IRelayHttp http,
            Func<(UnityAvailability availability, RelayEndpoint endpoint)> probe,
            Action<string> toClient, Action<string> log)
        {
            _options = options;
            _http = http;
            _probe = probe;
            _toClient = toClient;
            _log = log ?? (_ => { });
        }

        /// <summary>Build the probe a real relay uses, which reads the endpoint file and checks that its editor lives.</summary>
        public static Func<(UnityAvailability, RelayEndpoint)> FileProbe(string projectRoot) => () =>
        {
            var availability = RelayEndpoint.Read(projectRoot, RelayEndpoint.ProcessAlive, out var endpoint);
            return (availability, endpoint);
        };

        /// <summary>Handle one line from the client. Requests are served on their own threads, so this returns at once.</summary>
        public void HandleClientLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            if (!RelayJson.TryParse(line, out var parsed))
            {
                WriteToClient(ErrorResponse(null, -32700, "Parse error: the relay could not read that message as JSON."));
                return;
            }

            if (parsed is List<object> batch)
            {
                // Clients on the 2025 protocols do not batch, so each element is answered on its own.
                foreach (var item in batch) Dispatch(item, RelayJson.Serialize(item));
                return;
            }
            Dispatch(parsed, line);
        }

        private void Dispatch(object message, string raw)
        {
            var obj = RelayJson.AsObject(message);
            if (obj == null)
            {
                WriteToClient(ErrorResponse(null, -32600, "Invalid request."));
                return;
            }

            var method = RelayJson.GetString(obj, "method");
            var hasId = obj.ContainsKey("id");
            var id = RelayJson.Get(obj, "id");

            if (method == null)
            {
                // A response to a request the editor sent the client (an elicitation, say).
                StartThread("reply", () => ForwardBestEffort(raw));
                return;
            }

            if (!hasId)
            {
                HandleClientNotification(method, obj, raw);
                return;
            }

            if (method == "initialize")
            {
                StartThread("initialize", () => HandleInitialize(id, obj));
                return;
            }

            StartThread(method, () => Forward(id, method, obj, raw));
        }

        private void HandleClientNotification(string method, Dictionary<string, object> obj, string raw)
        {
            if (method == "notifications/initialized")
            {
                lock (_gate) _clientInitialized = true;
                EnsureEventThread();
                return; // the relay sends its own to the editor when it opens a session there
            }

            if (method == "notifications/cancelled")
            {
                var target = RelayJson.Get(RelayJson.Get(obj, "params"), "requestId");
                Pending p = null;
                if (target != null) lock (_gate) _pending.TryGetValue(IdKey(target), out p);
                if (p != null)
                {
                    p.Cancelled = true;
                    try { p.Wait.Cancel(); } catch { }
                    if (!p.Upstream) return; // the editor never saw it
                }
            }

            StartThread("notify", () => ForwardBestEffort(raw));
        }

        public void Shutdown()
        {
            string sid, url;
            lock (_gate) { sid = _sessionId; url = _sessionUrl; }
            try { _shutdown.Cancel(); } catch { }
            if (sid != null && url != null)
            {
                try { _http.Delete(url, sid, ReadAuthToken()); } catch { }
            }

            // Let the threads unwind before the process exits. A thread still blocked when Main returns makes
            // Mono print an abort_threads line to stdout, which is the protocol channel.
            List<Thread> threads;
            lock (_threads) threads = new List<Thread>(_threads);
            Thread eventThread;
            lock (_gate) eventThread = _eventThread;
            if (eventThread != null) threads.Add(eventThread);
            var deadline = Environment.TickCount + 3000;
            foreach (var t in threads)
            {
                var left = Remaining(deadline);
                if (left <= 0) break;
                try { t.Join(left); } catch { }
            }
        }

        private void HandleInitialize(object id, Dictionary<string, object> request)
        {
            var @params = RelayJson.Get(request, "params");
            lock (_gate) _clientInitParams = @params;

            var (availability, _) = _probe();
            var waitMs = availability == UnityAvailability.NotRunning || availability == UnityAvailability.Stopped
                         || availability == UnityAvailability.NewerEditor
                ? Math.Min(_options.InitializeWaitMs, 1500)
                : _options.InitializeWaitMs;

            object result;
            if (EnsureSession(waitMs, null, CancellationToken.None, out var upstreamResult))
            {
                result = upstreamResult;
            }
            else
            {
                // No editor yet. Answer as the server would with no tools, and tell the client to list again when
                // one appears. A client must not hang at startup waiting for Unity to open.
                lock (_gate) _owesListChanged = true;
                var requestedVersion = RelayJson.GetString(@params, "protocolVersion");
                result = CachedInitializeResult(requestedVersion) ?? OfflineInitializeResult(requestedVersion, availability);
            }

            WriteToClient(RelayJson.Serialize(new Dictionary<string, object>
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["result"] = result,
            }));
        }

        internal static object OfflineInitializeResult(string requestedVersion, UnityAvailability availability)
        {
            var version = requestedVersion == "2025-06-18" || requestedVersion == "2025-03-26" ? requestedVersion : "2025-06-18";
            return new Dictionary<string, object>
            {
                ["protocolVersion"] = version,
                ["capabilities"] = new Dictionary<string, object>
                {
                    ["tools"] = new Dictionary<string, object> { ["listChanged"] = true },
                    ["resources"] = new Dictionary<string, object> { ["listChanged"] = false },
                    ["prompts"] = new Dictionary<string, object> { ["listChanged"] = false },
                    ["logging"] = new Dictionary<string, object>(),
                },
                ["serverInfo"] = new Dictionary<string, object> { ["name"] = "maxymum-unity", ["version"] = "relay-" + Version },
                ["instructions"] = UnavailableSentence(availability, callRan: false) +
                                   " Its tools appear here as soon as the editor's MCP server is reachable.",
            };
        }

        /// <summary>
        /// Read the editor's last initialize result, so a client started before Unity still gets the server's own
        /// instructions and capabilities. A result kept for another protocol version is not used.
        /// </summary>
        private object CachedInitializeResult(string requestedVersion)
        {
            var path = _options.InitializeCachePath;
            if (path == null) return null;
            try
            {
                if (!File.Exists(path) || !RelayJson.TryParse(File.ReadAllText(path), out var parsed)) return null;
                var result = RelayJson.AsObject(parsed);
                if (result == null || RelayJson.GetString(result, "protocolVersion") != requestedVersion) return null;
                // The client must act on the list_changed it gets when the editor opens.
                var capabilities = RelayJson.AsObject(RelayJson.Get(result, "capabilities")) ?? new Dictionary<string, object>();
                capabilities["tools"] = new Dictionary<string, object> { ["listChanged"] = true };
                result["capabilities"] = capabilities;
                return result;
            }
            catch (Exception ex)
            {
                _log("the kept initialize result could not be read: " + ex.Message);
                return null;
            }
        }

        private void KeepInitializeResult(object result)
        {
            var path = _options.InitializeCachePath;
            if (path == null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                // Written under another name and moved, so another relay never reads half of it.
                var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(temp, RelayJson.Serialize(result));
                if (File.Exists(path)) File.Delete(path);
                File.Move(temp, path);
            }
            catch (Exception ex)
            {
                _log("the initialize result could not be kept: " + ex.Message);
            }
        }

        /// <summary>
        /// Open a session on the editor's server when the relay has none, waiting up to <paramref name="waitMs"/>
        /// for the editor. The session opens with the client's own initialize parameters, so the server knows
        /// which client it serves.
        /// </summary>
        private bool EnsureSession(int waitMs, object progressToken, CancellationToken ct, out object initializeResult)
        {
            initializeResult = null;
            lock (_gate)
            {
                if (_sessionId != null && _cachedInitResult != null) { initializeResult = _cachedInitResult; return true; }
            }

            var deadline = Environment.TickCount + waitMs;
            lock (_initGate)
            {
                while (true)
                {
                    lock (_gate)
                    {
                        if (_sessionId != null) { initializeResult = _cachedInitResult; return true; }
                    }
                    if (ct.IsCancellationRequested || _shutdown.IsCancellationRequested) return false;

                    var (availability, endpoint) = _probe();
                    if (availability == UnityAvailability.Running && TryInitialize(endpoint, out initializeResult))
                        return true;

                    // A refused initialize fails the same way on a retry, so the caller answers at once.
                    lock (_gate) { if (_initRefusal != null) return false; }
                    if (Remaining(deadline) <= 0) return false;
                    Sleep(ct);
                }
            }
        }

        private object _cachedInitResult;

        private bool TryInitialize(RelayEndpoint endpoint, out object result)
        {
            result = null;
            object clientParams;
            lock (_gate) clientParams = _clientInitParams;
            if (clientParams == null) return false; // nothing to open a session for until the client initializes

            var initId = "maxymum-relay-init-" + Interlocked.Increment(ref _initCounter).ToString(CultureInfo.InvariantCulture);
            var body = RelayJson.Serialize(new Dictionary<string, object>
            {
                ["jsonrpc"] = "2.0",
                ["id"] = initId,
                ["method"] = "initialize",
                ["params"] = clientParams,
            });

            object initResult = null;
            var token = ReadAuthToken();
            var outcome = _http.Post(endpoint.Url, body, null, token, msg =>
            {
                if (RelayJson.TryParse(msg, out var m) && IdKey(RelayJson.Get(m, "id")) == IdKey(initId))
                    initResult = RelayJson.Get(m, "result");
            }, _shutdown.Token);

            if (outcome.Kind != PostKind.Answered || outcome.Status != 200 || initResult == null || string.IsNullOrEmpty(outcome.SessionId))
            {
                _log("initialize at " + endpoint.Url + " did not open a session (" + Describe(outcome) + ")");
                var refused = outcome.Kind == PostKind.Answered && (outcome.Status == 401 || outcome.Status == 403);
                lock (_gate) _initRefusal = refused ? "HTTP " + outcome.Status.ToString(CultureInfo.InvariantCulture) : null;
                return false;
            }

            _http.Post(endpoint.Url, "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}",
                outcome.SessionId, token, _ => { }, _shutdown.Token);

            bool owed;
            lock (_gate)
            {
                var reopened = _sessionEpoch > 0;
                _sessionId = outcome.SessionId;
                _sessionUrl = endpoint.Url;
                _sessionEpoch++;
                _cachedInitResult = initResult;
                _initRefusal = null;
                owed = _owesListChanged || reopened;
                _owesListChanged = false;
            }
            _log("session " + outcome.SessionId + " open at " + endpoint.Url);
            KeepInitializeResult(initResult);
            EnsureEventThread();
            // A new session means a new or rebuilt server, whose tools may differ from the ones the client listed.
            if (owed) NotifyListChanged();
            result = initResult;
            return true;
        }

        private void InvalidateSession(int epoch)
        {
            lock (_gate)
            {
                if (_sessionEpoch != epoch || _sessionId == null) return;
                _log("session " + _sessionId + " is no longer known to the editor; a new one will be opened");
                _sessionId = null;
                _cachedInitResult = null;
            }
        }

        private void NotifyListChanged()
        {
            WriteToClient("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/tools/list_changed\"}");
        }

        private void EnsureEventThread()
        {
            lock (_gate)
            {
                if (_eventThread != null || !_clientInitialized) return;
                _eventThread = new Thread(EventLoop) { IsBackground = true, Name = "maxymum-relay-events" };
                _eventThread.Start();
            }
        }

        /// <summary>
        /// Keep the session's GET stream open, where the editor sends progress, log lines and its own requests.
        /// The stream closes with the server. When it opens again the client is told to list tools again, since
        /// a recompile can add or remove them.
        /// </summary>
        private void EventLoop()
        {
            var hadStream = false;
            while (!_shutdown.IsCancellationRequested)
            {
                if (!EnsureSession(0, null, _shutdown.Token, out _))
                {
                    WaitForAvailability(_shutdown.Token);
                    Sleep(_shutdown.Token, 1000); // the editor refused the session, so do not spin on it
                    continue;
                }

                string sid, url;
                int epoch;
                lock (_gate) { sid = _sessionId; url = _sessionUrl; epoch = _sessionEpoch; }
                if (sid == null) continue;

                // The endpoint may have moved while the session survived, since a session outlives a reload and a port
                // may not. Follow the file and keep the session.
                var (availability, endpoint) = _probe();
                if (availability == UnityAvailability.Running && endpoint.Url != url)
                {
                    lock (_gate) { if (_sessionEpoch == epoch) _sessionUrl = endpoint.Url; }
                    url = endpoint.Url;
                }
                if (availability != UnityAvailability.Running)
                {
                    WaitForAvailability(_shutdown.Token);
                    continue;
                }

                var opened = false;
                var status = _http.ReadEventStream(url, sid, ReadAuthToken(), () =>
                {
                    opened = true;
                    if (hadStream) NotifyListChanged();
                    hadStream = true;
                }, msg => WriteToClient(RelayJson.ToSingleLine(msg)), _shutdown.Token);

                if (status == 404) InvalidateSession(epoch);
                if (!opened) Sleep(_shutdown.Token, 500);
            }
        }

        private void WaitForAvailability(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && _probe().availability != UnityAvailability.Running)
                Sleep(ct, 500);
        }

        private void Forward(object id, string method, Dictionary<string, object> request, string raw)
        {
            var key = IdKey(id);
            var pending = new Pending { Id = id };
            lock (_gate) _pending[key] = pending;
            try
            {
                ForwardCore(id, key, method, request, raw, pending);
            }
            catch (Exception ex)
            {
                _log("forwarding " + method + " failed: " + ex);
                if (!pending.Cancelled)
                    WriteToClient(ErrorResponse(id, -32603, "The Maxymum relay failed while forwarding this request: " + ex.Message));
            }
            finally
            {
                lock (_gate) _pending.Remove(key);
            }
        }

        private void ForwardCore(object id, string key, string method, Dictionary<string, object> request, string raw, Pending pending)
        {
            var @params = RelayJson.Get(request, "params");
            var progressToken = RelayJson.Get(RelayJson.Get(@params, "_meta"), "progressToken");
            var toolName = method == "tools/call" ? RelayJson.GetString(@params, "name") : null;
            var waiter = new Waiter(this, progressToken, pending.Wait.Token);
            var authRetried = false;
            var sessionRetries = 0;
            var notRunResends = 0; // a call caught by reload after reload is sent at most MaxNotRunResends extra times
            int? unreachableSince = null; // when the server first took no request while listed as running

            while (true)
            {
                if (pending.Cancelled) return;

                // A reload or a closed editor has its own wait, so the unreachable clock starts again after one.
                if (_probe().availability != UnityAvailability.Running) unreachableSince = null;
                var reach = waiter.WaitForEditor(method);
                if (pending.Cancelled) return;
                if (reach != UnityAvailability.Running)
                {
                    if (TryAnswerLocally(id, method, reach)) return;
                    WriteToClient(UnavailableResponse(id, method, reach, callRan: false));
                    return;
                }

                if (!EnsureSession(_options.PollMs * 8, null, pending.Wait.Token, out _))
                {
                    if (GaveUpOnUnreachable(id, method, waiter, ref unreachableSince)) return;
                    continue; // the editor went away again between the probe and the initialize
                }

                string sid, url;
                int epoch;
                lock (_gate) { sid = _sessionId; url = _sessionUrl; epoch = _sessionEpoch; }
                if (sid == null) continue;

                var answered = false;
                pending.Upstream = true;
                var outcome = _http.Post(url, raw, sid, ReadAuthToken(), msg =>
                {
                    if (!RelayJson.TryParse(msg, out var m)) return;
                    var isOurAnswer = RelayJson.Get(m, "method") == null && IdKey(RelayJson.Get(m, "id")) == key;
                    if (isOurAnswer)
                    {
                        answered = true;
                        if (method == "tools/list") NoteReadOnlyTools(m);
                    }
                    WriteToClient(RelayJson.ToSingleLine(msg));
                }, _shutdown.Token);
                if (outcome.Kind != PostKind.NotSent) unreachableSince = null;

                switch (outcome.Kind)
                {
                    case PostKind.NotSent:
                        pending.Upstream = false;
                        _log(method + " not delivered (" + outcome.Detail + "); waiting for the editor");
                        if (GaveUpOnUnreachable(id, method, waiter, ref unreachableSince)) return;
                        waiter.Pause();
                        continue;

                    case PostKind.Answered:
                        if (answered) return;
                        if (outcome.Status == 404 && sessionRetries++ < 3)
                        {
                            // The editor does not know the session because it restarted. The request was refused, so it did not run.
                            pending.Upstream = false;
                            InvalidateSession(epoch);
                            continue;
                        }
                        if (outcome.Status == 401 && !authRetried)
                        {
                            authRetried = true; // ReadAuthToken reads a regenerated token fresh
                            pending.Upstream = false;
                            continue;
                        }
                        if (outcome.Status >= 200 && outcome.Status < 300)
                        {
                            // The stream ended without the answer, so the server went away during the call.
                            goto case PostKind.DroppedAfterSend;
                        }
                        WriteToClient(ErrorResponse(id, -32603,
                            "Unity's MCP server answered HTTP " + outcome.Status.ToString(CultureInfo.InvariantCulture) +
                            (string.IsNullOrWhiteSpace(outcome.ErrorBody) ? "." : ": " + outcome.ErrorBody.Trim())));
                        return;

                    case PostKind.DroppedAfterSend:
                        if (pending.Cancelled) return;
                        _log(method + (toolName != null ? " " + toolName : "") + " lost its connection mid-call (" + outcome.Detail + ")");
                        if (IsSafeToResend(method, toolName))
                        {
                            waiter.Pause();
                            continue; // nothing it did needs undoing, so asking again is the recovery
                        }
                        // It may have run. Wait for the editor, so the answer can say whether it is back, and then ask it
                        // what became of the call.
                        var back = waiter.WaitForEditor(method) == UnityAvailability.Running;
                        if (pending.Cancelled) return;
                        if (back && method == "tools/call")
                        {
                            var outcomeAnswer = AskOutcome(id, sid, waiter, pending, out var notRun);
                            if (pending.Cancelled) return;
                            if (notRun && notRunResends++ < MaxNotRunResends)
                            {
                                // The editor queued the call and unloaded before the body started. It did nothing, so sending it
                                // again is the same as sending it the first time.
                                _log(toolName + " did not run before the reload; sending it again");
                                waiter.Pause();
                                continue;
                            }
                            if (outcomeAnswer != null)
                            {
                                WriteToClient(outcomeAnswer);
                                return;
                            }
                        }
                        WriteToClient(InterruptedResponse(id, method, toolName, back));
                        return;
                }
            }
        }

        /// <summary>
        /// Answer a request the editor never took once the server has been unreachable for too long. Returns true
        /// when it answered. Without this limit a stale endpoint file or a refused session holds the call forever.
        /// </summary>
        private bool GaveUpOnUnreachable(object id, string method, Waiter waiter, ref int? since)
        {
            if (_shutdown.IsCancellationRequested) return true;
            var now = Environment.TickCount;
            if (since == null) since = now;
            string refusal;
            lock (_gate) refusal = _initRefusal;
            var isList = method.EndsWith("/list", StringComparison.Ordinal) || method == "ping";
            var limit = isList ? _options.ListWaitMs : _options.UnreachableWaitMs;
            if (refusal == null && now - since.Value < limit)
            {
                waiter.KeepAlive("Waiting for Unity's MCP server to answer.");
                return false;
            }

            _log(method + " given up: the server " + (refusal != null ? "refused the relay (" + refusal + ")" : "does not answer"));
            if (TryAnswerLocally(id, method, UnityAvailability.Running)) return true;
            var text = refusal != null
                ? "Unity's MCP server refused the relay (" + refusal + "), so the call did not run. Reload the Unity editor."
                : "Unity's MCP server is listed as running but does not answer, so the call did not run. Reload or restart the Unity editor.";
            WriteToClient(method == "tools/call"
                ? ToolErrorResponse(id, text + " Call the tool again once Unity is ready.")
                : ErrorResponse(id, -32603, text));
            return true;
        }

        /// <summary>
        /// Ask the editor what became of a call whose connection died after it was sent, on the session it was
        /// sent on. Returns the line to send the client, and null means the editor cannot tell. Asking is safe to
        /// repeat, so a question another reload cut off is asked again. A call still running is asked about until
        /// it ends.
        /// </summary>
        private string AskOutcome(object id, string sessionId, Waiter waiter, Pending pending, out bool notRun)
        {
            // Set when the editor says the call was queued and the reload came before its body started.
            notRun = false;
            if (sessionId == null) return null;
            var deadline = Environment.TickCount + _options.ReloadWaitMs;
            while (!pending.Cancelled && !_shutdown.IsCancellationRequested)
            {
                if (waiter.WaitForEditor("tools/call") != UnityAvailability.Running) return null;
                if (pending.Cancelled) return null;
                var (_, endpoint) = _probe();
                if (endpoint == null) return null;

                var askId = "maxymum-relay-outcome-" + Interlocked.Increment(ref _initCounter).ToString(CultureInfo.InvariantCulture);
                var body = RelayJson.Serialize(new Dictionary<string, object>
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = askId,
                    ["method"] = OutcomeMethod,
                    ["params"] = new Dictionary<string, object> { ["requestId"] = id },
                });
                object answer = null;
                var outcome = _http.Post(endpoint.Url, body, sessionId, ReadAuthToken(), msg =>
                {
                    if (RelayJson.TryParse(msg, out var m) && IdKey(RelayJson.Get(m, "id")) == IdKey(askId)) answer = m;
                }, _shutdown.Token);

                if (answer == null)
                {
                    // The question was not delivered or was cut off again, so ask once the editor is back. Any other
                    // failure means the editor cannot tell.
                    if ((outcome.Kind == PostKind.NotSent || outcome.Kind == PostKind.DroppedAfterSend) && Remaining(deadline) > 0)
                    {
                        waiter.Pause();
                        continue;
                    }
                    return null;
                }

                // An editor without this method answers with a JSON-RPC error, which has no status.
                var reply = RelayJson.Get(answer, "result");
                var status = RelayJson.GetString(reply, "status");
                var reason = RelayJson.GetString(reply, "reason");
                _log("asked what became of call " + IdKey(id) + ": " + (status ?? "no answer") + (reason != null ? " (" + reason + ")" : ""));
                switch (status)
                {
                    case "finished":
                        var response = new Dictionary<string, object> { ["jsonrpc"] = "2.0", ["id"] = id };
                        var error = RelayJson.Get(reply, "error");
                        if (error != null) response["error"] = error;
                        else response["result"] = RelayJson.Get(reply, "result") ?? new Dictionary<string, object>();
                        return RelayJson.Serialize(response);

                    case "notRun":
                        notRun = true;
                        return null;

                    case "running":
                        // The connection died and the call did not, so wait for the call to end.
                        if (Remaining(deadline) <= 0) return null;
                        waiter.KeepAlive("Waiting for Unity to finish the call.");
                        Sleep(pending.Wait.Token);
                        continue;

                    default:
                        return null;
                }
            }
            return null;
        }

        /// <summary>Check whether a request may be sent again after its connection died. Only a request that changes nothing may.</summary>
        internal bool IsSafeToResend(string method, string toolName)
        {
            switch (method)
            {
                case "tools/list":
                case "resources/list":
                case "resources/templates/list":
                case "resources/read":
                case "prompts/list":
                case "prompts/get":
                case "ping":
                case "completion/complete":
                case "logging/setLevel":
                    return true;
                case "tools/call":
                    if (toolName == null) return false;
                    lock (_gate) return _readOnlyTools.Contains(toolName);
                default:
                    return false;
            }
        }

        /// <summary>Remember which tools the server marks read only, from the tools/list answers that pass through.</summary>
        internal void NoteReadOnlyTools(object response)
        {
            var tools = RelayJson.Get(RelayJson.Get(response, "result"), "tools") as List<object>;
            if (tools == null) return;
            lock (_gate)
            {
                foreach (var t in tools)
                {
                    var name = RelayJson.GetString(t, "name");
                    if (name == null) continue;
                    var readOnly = RelayJson.Get(RelayJson.Get(t, "annotations"), "readOnlyHint") is bool b && b;
                    if (readOnly) _readOnlyTools.Add(name);
                    else _readOnlyTools.Remove(name);
                }
            }
        }

        /// <summary>Answer a list request with an empty list when no editor is there, so a client that starts first is not held up.</summary>
        private bool TryAnswerLocally(object id, string method, UnityAvailability availability)
        {
            object result;
            switch (method)
            {
                case "tools/list": result = new Dictionary<string, object> { ["tools"] = new List<object>() }; break;
                case "resources/list": result = new Dictionary<string, object> { ["resources"] = new List<object>() }; break;
                case "resources/templates/list": result = new Dictionary<string, object> { ["resourceTemplates"] = new List<object>() }; break;
                case "prompts/list": result = new Dictionary<string, object> { ["prompts"] = new List<object>() }; break;
                case "ping": result = new Dictionary<string, object>(); break;
                case "logging/setLevel": result = new Dictionary<string, object>(); break;
                default: return false;
            }
            if (method.EndsWith("/list", StringComparison.Ordinal)) lock (_gate) _owesListChanged = true;
            _log(method + " answered by the relay: the editor is " + availability);
            WriteToClient(RelayJson.Serialize(new Dictionary<string, object> { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }));
            return true;
        }

        private void ForwardBestEffort(string raw)
        {
            var deadline = Environment.TickCount + 30 * 1000;
            while (!_shutdown.IsCancellationRequested)
            {
                string sid, url;
                lock (_gate) { sid = _sessionId; url = _sessionUrl; }
                if (sid != null)
                {
                    var outcome = _http.Post(url, raw, sid, ReadAuthToken(), msg => WriteToClient(RelayJson.ToSingleLine(msg)), _shutdown.Token);
                    if (outcome.Kind != PostKind.NotSent) return;
                }
                if (Remaining(deadline) <= 0) return;
                Sleep(_shutdown.Token, 500);
            }
        }

        /// <summary>
        /// Waits for the editor on behalf of one request and tells the client it is still alive meanwhile. The
        /// time allowed depends on why the editor is away. A reload always ends, and an editor that is not open
        /// may never come.
        /// </summary>
        private sealed class Waiter
        {
            private readonly McpRelay _relay;
            private readonly object _progressToken;
            private readonly CancellationToken _ct;
            private int _progressCount;
            private int _lastProgress = Environment.TickCount;
            private bool _pause;

            public Waiter(McpRelay relay, object progressToken, CancellationToken ct)
            {
                _relay = relay;
                _progressToken = progressToken;
                _ct = ct;
            }

            /// <summary>Make the next wait start with one poll interval, because the editor just refused or dropped the request.</summary>
            public void Pause() => _pause = true;

            /// <summary>Send a progress notification when one is due, while the relay waits on something other than the editor.</summary>
            public void KeepAlive(string message)
            {
                var now = Environment.TickCount;
                if (_progressToken == null || now - _lastProgress < _relay._options.ProgressEveryMs) return;
                _lastProgress = now;
                _progressCount++;
                _relay.SendProgress(_progressToken, _progressCount, message);
            }

            public UnityAvailability WaitForEditor(string method)
            {
                var o = _relay._options;
                var isList = method.EndsWith("/list", StringComparison.Ordinal) || method == "ping";
                var start = Environment.TickCount;
                int? absentSince = null;
                if (_pause) { _pause = false; _relay.Sleep(_ct); }

                while (true)
                {
                    var (availability, _) = _relay._probe();
                    if (availability == UnityAvailability.Running) return availability;
                    if (availability == UnityAvailability.NewerEditor) return availability; // waiting cannot fix it
                    if (_ct.IsCancellationRequested || _relay._shutdown.IsCancellationRequested) return availability;

                    var now = Environment.TickCount;
                    if (availability == UnityAvailability.NotRunning || availability == UnityAvailability.Stopped)
                    {
                        if (isList) return availability; // answered empty at once
                        if (absentSince == null) absentSince = now;
                        if (now - absentSince.Value >= o.AbsentWaitMs) return availability;
                    }
                    else
                    {
                        absentSince = null;
                        var limit = isList ? o.ListWaitMs : o.ReloadWaitMs;
                        if (now - start >= limit) return availability;
                    }

                    if (_progressToken != null && now - _lastProgress >= o.ProgressEveryMs)
                    {
                        _lastProgress = now;
                        _progressCount++;
                        _relay.SendProgress(_progressToken, _progressCount, WaitingSentence(availability));
                    }
                    _relay.Sleep(_ct);
                }
            }
        }

        internal static string WaitingSentence(UnityAvailability availability)
        {
            switch (availability)
            {
                case UnityAvailability.NotRunning: return "Waiting for Unity to open this project.";
                case UnityAvailability.Stopped: return "Waiting for the MCP server in Unity to be started.";
                default: return "Waiting for Unity to finish reloading scripts.";
            }
        }

        private void SendProgress(object token, int count, string message)
        {
            // Tiny values, so any progress the editor reports for the same call afterwards is still an increase.
            WriteToClient(RelayJson.Serialize(new Dictionary<string, object>
            {
                ["jsonrpc"] = "2.0",
                ["method"] = "notifications/progress",
                ["params"] = new Dictionary<string, object>
                {
                    ["progressToken"] = token,
                    ["progress"] = new JsonNumber((count * 0.001).ToString("0.###", CultureInfo.InvariantCulture)),
                    ["message"] = message,
                },
            }));
        }

        internal static string UnavailableSentence(UnityAvailability availability, bool callRan)
        {
            var didNot = callRan ? "" : ", so the call did not run";
            switch (availability)
            {
                case UnityAvailability.NotRunning:
                    return "Unity is not running with this project open" + didNot +
                           ". Open the project in Unity; its MCP server starts with the editor.";
                case UnityAvailability.NewerEditor:
                    return "This MCP relay is older than the Unity package it talks to" + didNot +
                           ". Restart your MCP client so it starts the current relay.";
                case UnityAvailability.Stopped:
                    return "The MCP server in Unity is stopped" + didNot +
                           ". Check the Unity Console for a failed start, and that _autoStart is 1 in ProjectSettings/McpServerSettings.asset.";
                default:
                    return "Unity has been reloading for several minutes and is not answering" + didNot +
                           ". Check the editor for an open dialog or a long import.";
            }
        }

        internal static string UnavailableResponse(object id, string method, UnityAvailability availability, bool callRan)
        {
            var text = UnavailableSentence(availability, callRan);
            if (method == "tools/call") return ToolErrorResponse(id, text + " Call the tool again once Unity is ready.");
            return ErrorResponse(id, -32603, text);
        }

        internal static string InterruptedResponse(object id, string method, string toolName, bool editorBack)
        {
            var what = toolName != null ? "'" + toolName + "'" : method;
            var text = "Unity reloaded its scripts (or closed) while " + what + " was running, so its answer was lost. " +
                       "It may have finished: check the project's current state before running it again. " +
                       (editorBack
                           ? "The connection to Unity is back."
                           : "Unity has not come back yet.");
            if (method == "tools/call") return ToolErrorResponse(id, text);
            return ErrorResponse(id, -32603, text);
        }

        private static string ToolErrorResponse(object id, string text) =>
            RelayJson.Serialize(new Dictionary<string, object>
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["result"] = new Dictionary<string, object>
                {
                    ["content"] = new List<object>
                    {
                        new Dictionary<string, object> { ["type"] = "text", ["text"] = text },
                    },
                    ["isError"] = true,
                },
            });

        internal static string ErrorResponse(object id, int code, string message) =>
            RelayJson.Serialize(new Dictionary<string, object>
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["error"] = new Dictionary<string, object> { ["code"] = code, ["message"] = message },
            });

        private void WriteToClient(string line)
        {
            lock (_writeGate)
            {
                try { _toClient(line); }
                catch (Exception ex) { _log("writing to the client failed: " + ex.Message); }
            }
        }

        private string ReadAuthToken()
        {
            if (_options.ProjectRoot == null) return null;
            try
            {
                var (_, endpoint) = _probe();
                if (endpoint == null || !endpoint.Auth) return null;
                var path = RelayEndpoint.AuthTokenPath(_options.ProjectRoot);
                return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
            }
            catch { return null; }
        }

        internal static string IdKey(object id) => id == null ? "null" : RelayJson.Serialize(id);

        private static string Describe(PostOutcome o) =>
            o.Kind == PostKind.Answered ? "HTTP " + o.Status.ToString(CultureInfo.InvariantCulture) : o.Kind + ": " + o.Detail;

        private readonly List<Thread> _threads = new List<Thread>();

        private void StartThread(string name, Action body)
        {
            var t = new Thread(() =>
            {
                try { body(); }
                catch (Exception ex) { _log(name + " crashed: " + ex); }
                finally { lock (_threads) _threads.Remove(Thread.CurrentThread); }
            }) { IsBackground = true, Name = "maxymum-relay-" + name };
            lock (_threads) _threads.Add(t);
            t.Start();
        }

        private static int Remaining(int deadline) => deadline - Environment.TickCount;

        private void Sleep(CancellationToken ct, int ms = -1)
        {
            var wait = ms < 0 ? _options.PollMs : ms;
            try
            {
                // Wakes on the request's own cancellation and on shutdown alike.
                if (ct.CanBeCanceled) WaitHandle.WaitAny(new[] { ct.WaitHandle, _shutdown.Token.WaitHandle }, wait);
                else _shutdown.Token.WaitHandle.WaitOne(wait);
            }
            catch (ObjectDisposedException) { Thread.Sleep(wait); }
        }
    }
}
