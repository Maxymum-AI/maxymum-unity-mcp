// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Diagnostics;
using System.Threading;
using Maxymum.Mcp.Core.Server;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Progress keepalives from a pool thread for a call that blocks the main thread.</summary>
    /// <remarks>The dispatcher reports only while a call is queued, so a long blocking body sends nothing and a client idle timeout can end it. One counter covers the whole call, so progress numbers always rise as MCP requires.</remarks>
    internal sealed class BlockingProgress : IDisposable
    {
        readonly Action<int, string> _send;
        readonly Func<TimeSpan, string> _whileBusy;
        readonly Stopwatch _since = Stopwatch.StartNew();
        readonly Timer _timer;
        int _number;
        int _disposed;

        BlockingProgress(Action<int, string> send, Func<TimeSpan, string> whileBusy, TimeSpan every)
        {
            _send = send;
            _whileBusy = whileBusy;
            _timer = send == null ? null : new Timer(_ => Send(_whileBusy(_since.Elapsed)), null, every, every);
        }

        internal static BlockingProgress Start(Action<int, string> send, Func<TimeSpan, string> whileBusy, TimeSpan every) =>
            new BlockingProgress(send, whileBusy, every);

        /// <summary>Create progress for the current MCP call. Call on the main thread, where the request context lives.</summary>
        internal static BlockingProgress ForCurrentCall(string doing)
        {
            var session = McpContext.SessionId;
            var token = McpContext.ProgressToken;
            if (token == null || string.IsNullOrEmpty(session)) return new BlockingProgress(null, null, TimeSpan.Zero);
            return new BlockingProgress((n, message) => _ = McpNotify.ProgressAsync(session, token, n, null, message),
                since => $"{doing}: {(int)since.TotalSeconds}s so far. The editor is busy until it finishes.",
                TimeSpan.FromSeconds(15));
        }

        internal void Report(string message) => Send(message, last: false);

        /// <summary>Send the last report. No keepalive follows it, even one already due.</summary>
        internal void Finish(string message) => Send(message, last: true);

        void Send(string message, bool last = false)
        {
            if (_send == null) return;
            lock (this)   // a keepalive and a report never interleave, and none follows the last
            {
                if (_disposed != 0) return;
                if (last) _disposed = 1;
                try { _send(++_number, message); }
                catch (Exception) { /* a client gone away is not the work's failure */ }
            }
        }

        public void Dispose()
        {
            _timer?.Dispose();
            lock (this) _disposed = 1;
        }
    }
}
