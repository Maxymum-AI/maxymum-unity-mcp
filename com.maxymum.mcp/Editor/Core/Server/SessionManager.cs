// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Maxymum.Mcp.Core.Server
{
    internal sealed class SseConnection
    {
        public Stream Stream { get; }
        public CancellationTokenSource Cts { get; }
        public volatile bool IsOpen;
        private int _eventId;

        public SseConnection(Stream stream, CancellationTokenSource cts)
        {
            Stream = stream;
            Cts = cts;
            IsOpen = true;
        }

        public string NextEventId()
        {
            return Interlocked.Increment(ref _eventId).ToString();
        }

        private readonly SemaphoreSlim _writeLock = new SemaphoreSlim(1, 1);

        /// <summary>Write one event under a lock, so concurrent senders never interleave and ids stay in order.</summary>
        public async Task WriteEventAsync(string json)
        {
            await _writeLock.WaitAsync(Cts.Token).ConfigureAwait(false);
            try
            {
                await SseWriter.WriteEventAsync(Stream, json, NextEventId(), Cts.Token).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }
        }
    }

    internal sealed class SessionState
    {
        public string Id { get; }
        public DateTime CreatedAt { get; }
        public string ClientName { get; set; }
        public string ClientVersion { get; set; }

        /// <summary>Minimum log level the client asked for. Null sends everything.</summary>
        public McpLogLevel? MinLogLevel { get; set; }

        /// <summary>The client declared the elicitation capability in initialize.</summary>
        public bool ClientDeclaredElicitation { get; set; }

        private readonly List<SseConnection> _sseConnections = new List<SseConnection>();
        private readonly object _lock = new object();

        public SessionState(string id)
        {
            Id = id;
            CreatedAt = DateTime.UtcNow;
        }

        public SessionState(string id, DateTime createdAt)
        {
            Id = id;
            CreatedAt = createdAt;
        }

        public void AddConnection(SseConnection conn)
        {
            lock (_lock)
            {
                _sseConnections.Add(conn);
            }
        }

        public List<SseConnection> GetOpenConnections()
        {
            lock (_lock)
            {
                _sseConnections.RemoveAll(c => !c.IsOpen);
                return new List<SseConnection>(_sseConnections);
            }
        }

        public void CloseAll()
        {
            lock (_lock)
            {
                foreach (var conn in _sseConnections)
                {
                    conn.IsOpen = false;
                    try { conn.Cts.Cancel(); }
                    catch (ObjectDisposedException) { }
                    try { conn.Cts.Dispose(); }
                    catch (ObjectDisposedException) { }
                }
                _sseConnections.Clear();
            }
        }
    }

    internal sealed class SessionManager
    {
        private readonly ConcurrentDictionary<string, SessionState> _sessions =
            new ConcurrentDictionary<string, SessionState>();

        /// <summary>Create the session for an <c>initialize</c>.</summary>
        public SessionState CreateSession()
        {
            var id = Guid.NewGuid().ToString("N");
            var session = new SessionState(id);

            _sessions[id] = session;
            return session;
        }

        /// <summary>Reinsert a session captured before a domain reload, so the client keeps its session id.</summary>
        public SessionState RestoreSession(string id, string clientName, string clientVersion, DateTime createdAt)
        {
            if (string.IsNullOrEmpty(id)) return null;
            var session = new SessionState(id, createdAt)
            {
                ClientName = clientName,
                ClientVersion = clientVersion,
            };
            _sessions[id] = session;
            return session;
        }

        public SessionState GetSession(string sessionId)
        {
            if (sessionId != null && _sessions.TryGetValue(sessionId, out var session))
                return session;
            return null;
        }

        public void RemoveSession(string sessionId)
        {
            if (_sessions.TryRemove(sessionId, out var session))
                session.CloseAll();
        }

        public IEnumerable<SessionState> GetAllSessions()
        {
            return _sessions.Values;
        }

        public void Clear()
        {
            foreach (var session in _sessions.Values)
            {
                session.CloseAll();
            }
            _sessions.Clear();
        }
    }
}
