// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Threading;
using Maxymum.Mcp.Core.JsonRpc;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>
    /// Records what became of each tool call that can change the project, and keeps the records across a
    /// domain reload. The relay asks for a record after a reload cut its connection, because it never sends
    /// such a call twice.
    /// </summary>
    /// <remarks>
    /// A record is keyed by MCP session id and JSON-RPC request id, so a session can ask only about its own
    /// calls. Records live in memory and go to SessionState in beforeAssemblyReload. They are written on
    /// request threads, and SessionState is a main thread API. Nothing here runs a tool.
    /// </remarks>
    [NoAutoStaticsCleanup]
    internal static class TransportCallRecords
    {
        /// <summary>The JSON-RPC method a client asks with. Its params hold the call's id as requestId.</summary>
        public const string OutcomeMethod = Maxymum.Mcp.Relay.McpRelay.OutcomeMethod;

        /// <summary>The call finished, and the answer the server produced comes with the status.</summary>
        public const string StatusFinished = "finished";

        /// <summary>The call is still running in this domain.</summary>
        public const string StatusRunning = "running";

        /// <summary>A reload ended the call before its tool body started, so the client may send it again.</summary>
        public const string StatusNotRun = "notRun";

        /// <summary>The editor cannot tell what the call did.</summary>
        public const string StatusUnknown = "unknown";

        private const string SessionStateKey = "MaxymumMcp_TransportCallRecords";

        /// <summary>
        /// How long a record is kept after its call ended. The relay waits at most five minutes for the
        /// editor before it asks.
        /// </summary>
        internal static readonly TimeSpan KeepAfterEnd = TimeSpan.FromMinutes(10);

        private sealed class Record
        {
            public string Key;
            public string Tool;
            public string Domain;
            // ToolsHandler handed the call to its tool, past the precheck and the approval gate.
            public bool Handed;
            // The dispatcher queued the call for the main thread.
            public bool Queued;
            // The dispatcher started the tool body.
            public bool Ran;
            public bool Finished;
            public bool Interrupted;
            public string ResultJson;
            public string ErrorJson;
            public DateTime EndedUtc;
        }

        private static readonly object s_lock = new object();
        private static List<Record> s_records = new List<Record>();
        private static readonly AsyncLocal<string> s_current = new AsyncLocal<string>();
        private static bool s_restored;

        // A record with another domain id belongs to a call that a domain unload ended.
        private static readonly string s_domainId = Guid.NewGuid().ToString("N");
        private static string s_domainOverrideForTests;
        internal static string DomainId => s_domainOverrideForTests ?? s_domainId;

        // Not a static constructor, because Begin can touch this class first from a request thread.
        [InitializeOnLoadMethod]
        private static void Install()
        {
            EnsureRestored();
            AssemblyReloadEvents.beforeAssemblyReload -= Save;
            AssemblyReloadEvents.beforeAssemblyReload += Save;
        }

        /// <summary>The key of the recorded call running in this async flow, or null.</summary>
        internal static string CurrentKey => s_current.Value;

        internal static string KeyOf(string sessionId, JToken requestId)
        {
            if (string.IsNullOrEmpty(sessionId) || requestId == null || requestId.Type == JTokenType.Null) return null;
            // The JSON spelling keeps the number 5 and the string "5" apart.
            return sessionId + "\u001F" + requestId.ToString(Formatting.None);
        }

        /// <summary>Start a record for a call and make it current for this async flow.</summary>
        internal static string Begin(string sessionId, JToken requestId, string toolName)
        {
            var key = KeyOf(sessionId, requestId);
            if (key == null) return null;
            var now = DateTime.UtcNow;
            lock (s_lock)
            {
                Prune(now);
                // A client that reuses an id has finished with the earlier call.
                s_records.RemoveAll(r => r.Key == key);
                s_records.Add(new Record { Key = key, Tool = toolName, Domain = DomainId });
            }
            s_current.Value = key;
            return key;
        }

        /// <summary>Record the answer the server produced for a call.</summary>
        internal static void Finish(string key, JsonRpcResponse response)
        {
            if (key == null) return;
            string resultJson = null, errorJson = null;
            if (response?.Error != null)
            {
                var error = new JObject { ["code"] = response.Error.Code, ["message"] = response.Error.Message };
                errorJson = error.ToString(Formatting.None);
            }
            else
            {
                resultJson = response?.Result?.ToString(Formatting.None);
            }
            lock (s_lock)
            {
                var r = Find(key);
                if (r == null || r.Finished || r.Interrupted) return;
                r.Finished = true;
                r.ResultJson = resultJson;
                r.ErrorJson = errorJson;
                r.EndedUtc = DateTime.UtcNow;
            }
        }

        /// <summary>
        /// Mark a call as cancelled because its connection closed or the server shut down. The cancelled
        /// result the server then writes is not what the call did, so it is never kept as the answer.
        /// </summary>
        internal static void Interrupt(string key)
        {
            if (key == null) return;
            lock (s_lock)
            {
                var r = Find(key);
                if (r == null || r.Finished || r.Interrupted) return;
                r.Interrupted = true;
                r.EndedUtc = DateTime.UtcNow;
            }
        }

        /// <summary>Drop the record of a call that left the handler without an answer.</summary>
        internal static void Abandon(string key)
        {
            if (key == null) return;
            lock (s_lock)
            {
                var r = Find(key);
                if (r != null && !r.Finished) s_records.Remove(r);
            }
        }

        /// <summary>Make <paramref name="key"/> current on the main thread hop and restore the earlier key on dispose.</summary>
        internal static IDisposable Push(string key)
        {
            var previous = s_current.Value;
            s_current.Value = key;
            return new Restore(previous);
        }

        private sealed class Restore : IDisposable
        {
            private readonly string _previous;
            private bool _disposed;
            public Restore(string previous) => _previous = previous;
            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                s_current.Value = _previous;
            }
        }

        /// <summary>
        /// Mark a call as handed to its tool. The precheck and the approval gate before this point change
        /// nothing, so a call that never got here did nothing.
        /// </summary>
        internal static void NoteHandedOver(string key) => Mark(key, r => r.Handed = true);

        /// <summary>Mark a call as queued for the main thread. Only a queued call can be reported as not run.</summary>
        internal static void NoteQueued(string key) => Mark(key, r => r.Queued = true);

        /// <summary>
        /// Mark a call's tool body as started. This runs on the main thread, where a reload also runs, so a
        /// later domain can trust it.
        /// </summary>
        internal static void NoteRan(string key) => Mark(key, r => r.Ran = true);

        private static void Mark(string key, Action<Record> set)
        {
            if (key == null) return;
            lock (s_lock)
            {
                var r = Find(key);
                if (r != null && !r.Finished) set(r);
            }
        }

        /// <summary>Report what became of a call, without running its tool.</summary>
        internal static JObject Outcome(string sessionId, JToken requestId)
        {
            EnsureRestored();
            var key = KeyOf(sessionId, requestId);
            lock (s_lock)
            {
                var r = key == null ? null : Find(key);
                if (r == null) return Unknown(null, "This editor has no record of that call.");
                if (r.Finished) return FinishedAnswer(r);
                if (r.Domain == DomainId)
                {
                    return r.Interrupted
                        ? Unknown(r.Tool, "The call was stopped before it finished, when its connection closed.")
                        : new JObject { ["status"] = StatusRunning, ["tool"] = r.Tool };
                }
                // A call waiting in the approval gate or in the dispatcher queue did nothing before the reload.
                if (!r.Ran && (!r.Handed || r.Queued))
                    return new JObject
                    {
                        ["status"] = StatusNotRun,
                        ["tool"] = r.Tool,
                        ["reason"] = "Unity reloaded its scripts before the call started, so it did not run.",
                    };
                return Unknown(r.Tool, "Unity reloaded its scripts while the call was in progress, and the tool cannot report what it did.");
            }
        }

        private static JObject FinishedAnswer(Record r)
        {
            var answer = new JObject { ["status"] = StatusFinished, ["tool"] = r.Tool };
            if (r.ErrorJson != null) answer["error"] = ParseToken(r.ErrorJson);
            else answer["result"] = ParseToken(r.ResultJson) ?? new JObject();
            return answer;
        }

        private static JObject Unknown(string tool, string reason) => new JObject
        {
            ["status"] = StatusUnknown,
            ["tool"] = tool,
            ["reason"] = reason,
        };

        private static void Save()
        {
            try
            {
                EnsureRestored();
                var now = DateTime.UtcNow;
                var array = new JArray();
                lock (s_lock)
                {
                    foreach (var r in s_records)
                    {
                        // The unload ends a call still running here, so its keep time starts now.
                        if (!r.Finished && !r.Interrupted && r.Domain == DomainId) r.EndedUtc = now;
                    }
                    Prune(now);
                    foreach (var r in s_records) array.Add(ToJson(r));
                }
                if (array.Count == 0) SessionState.EraseString(SessionStateKey);
                else SessionState.SetString(SessionStateKey, array.ToString(Formatting.None));
            }
            catch (Exception ex)
            {
                // Losing the records costs one vague answer. It must not stop the reload.
                Debug.LogWarning($"[Maxymum MCP] Could not keep the record of tool calls across the reload: {ex.Message}");
            }
        }

        private static void EnsureRestored()
        {
            lock (s_lock)
            {
                if (s_restored) return;
                s_restored = true;
            }
            var raw = SessionState.GetString(SessionStateKey, null);
            if (string.IsNullOrEmpty(raw)) return;
            try
            {
                var array = JArray.Parse(raw);
                lock (s_lock)
                {
                    foreach (var token in array)
                    {
                        var r = FromJson(token as JObject);
                        if (r != null && Find(r.Key) == null) s_records.Add(r);
                    }
                    Prune(DateTime.UtcNow);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Maxymum MCP] Could not read the record of tool calls from before the reload: {ex.Message}");
            }
        }

        private static JObject ToJson(Record r) => new JObject
        {
            ["key"] = r.Key,
            ["tool"] = r.Tool,
            ["domain"] = r.Domain,
            ["handed"] = r.Handed,
            ["queued"] = r.Queued,
            ["ran"] = r.Ran,
            ["finished"] = r.Finished,
            ["interrupted"] = r.Interrupted,
            ["result"] = r.ResultJson,
            ["error"] = r.ErrorJson,
            ["ended"] = r.EndedUtc.Ticks,
        };

        private static Record FromJson(JObject o)
        {
            var key = o?["key"]?.Value<string>();
            if (string.IsNullOrEmpty(key)) return null;
            return new Record
            {
                Key = key,
                Tool = o["tool"]?.Value<string>(),
                Domain = o["domain"]?.Value<string>(),
                // A record without the field reads as handed over, so it is never reported as not run.
                Handed = o["handed"]?.Value<bool>() ?? true,
                Queued = o["queued"]?.Value<bool>() ?? false,
                Ran = o["ran"]?.Value<bool>() ?? false,
                Finished = o["finished"]?.Value<bool>() ?? false,
                Interrupted = o["interrupted"]?.Value<bool>() ?? false,
                ResultJson = o["result"]?.Value<string>(),
                ErrorJson = o["error"]?.Value<string>(),
                EndedUtc = new DateTime(o["ended"]?.Value<long>() ?? 0, DateTimeKind.Utc),
            };
        }

        private static Record Find(string key)
        {
            for (var i = s_records.Count - 1; i >= 0; i--)
                if (s_records[i].Key == key) return s_records[i];
            return null;
        }

        /// <summary>Drop records whose call ended longer ago than <see cref="KeepAfterEnd"/>. A call still running in this domain stays.</summary>
        private static void Prune(DateTime now)
        {
            s_records.RemoveAll(r =>
                (r.Finished || r.Interrupted || r.Domain != DomainId)
                && r.EndedUtc != default
                && now - r.EndedUtc > KeepAfterEnd);
        }

        private static JToken ParseToken(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            try { return JToken.Parse(json); }
            catch (JsonException) { return null; }
        }

        /// <summary>Pretend another domain is loaded, which is what a reload looks like to the records.</summary>
        internal static void SetDomainForTests(string domain) => s_domainOverrideForTests = domain;

        /// <summary>Give a test an empty store and restore the editor's own store on dispose.</summary>
        internal static IDisposable IsolateForTests()
        {
            EnsureRestored();
            List<Record> saved;
            lock (s_lock)
            {
                saved = s_records;
                s_records = new List<Record>();
            }
            var savedCurrent = s_current.Value;
            s_current.Value = null;
            return new Isolation(saved, savedCurrent);
        }

        private sealed class Isolation : IDisposable
        {
            private readonly List<Record> _saved;
            private readonly string _savedCurrent;
            private bool _disposed;
            public Isolation(List<Record> saved, string savedCurrent) { _saved = saved; _savedCurrent = savedCurrent; }
            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                lock (s_lock) s_records = _saved;
                s_domainOverrideForTests = null;
                s_current.Value = _savedCurrent;
            }
        }

        internal static int CountForTests { get { lock (s_lock) return s_records.Count; } }
    }
}
