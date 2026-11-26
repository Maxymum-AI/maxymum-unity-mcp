// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace Maxymum.Mcp.Core.Server
{
    /// <summary>
    /// Queues the messages a request sends its client before the response, so the transport writes
    /// them as events on that request's own response stream. MCP asks for messages about a request
    /// to travel there, and some clients only read them there.
    /// </summary>
    internal sealed class RequestStream
    {
        private readonly ConcurrentQueue<string> _messages = new ConcurrentQueue<string>();
        private readonly SemaphoreSlim _queued = new SemaphoreSlim(0);
        private volatile bool _completed;

        public RequestStream(string sessionId)
        {
            SessionId = sessionId;
        }

        /// <summary>The session the request arrived on.</summary>
        public string SessionId { get; }

        /// <summary>Queue a message for the response stream while the response is still open.</summary>
        public bool TryEnqueue(string json)
        {
            if (_completed) return false;
            _messages.Enqueue(json);
            _queued.Release();
            return true;
        }

        /// <summary>Wait until a message is queued.</summary>
        public Task WaitForMessageAsync(CancellationToken ct) => _queued.WaitAsync(ct);

        /// <summary>Take the next queued message.</summary>
        public bool TryDequeue(out string json) => _messages.TryDequeue(out json);

        /// <summary>Stop taking messages, because the response is complete.</summary>
        public void Complete() => _completed = true;
    }
}
