// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading;
using Newtonsoft.Json.Linq;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Core.Server
{
    // A play mode change does not end a request in progress, so automatic statics cleanup must not reset this context.
    [NoAutoStaticsCleanup]
    public static partial class McpContext
    {
        private static readonly AsyncLocal<string> s_sessionId = new AsyncLocal<string>();
        private static readonly AsyncLocal<string> s_clientName = new AsyncLocal<string>();
        private static readonly AsyncLocal<string> s_clientVersion = new AsyncLocal<string>();
        private static readonly AsyncLocal<JToken> s_progressToken = new AsyncLocal<JToken>();
        private static readonly AsyncLocal<CancellationToken> s_connectionClosed = new AsyncLocal<CancellationToken>();
        private static readonly AsyncLocal<RequestStream> s_requestStream = new AsyncLocal<RequestStream>();

        public static string SessionId => s_sessionId.Value;
        public static string ClientName => s_clientName.Value;
        public static string ClientVersion => s_clientVersion.Value;

        /// <summary>The client's progress token for this tools/call, kept as a JToken so notifications echo its JSON type.</summary>
        public static JToken ProgressToken => s_progressToken.Value;

        /// <summary>
        /// Fires when the HTTP connection carrying this request closes, so its work can stop. It never fires
        /// for calls that did not arrive over HTTP. A hang up shows only on the next write, so a streamed reply
        /// notices within one keepalive and a plain JSON reply never does.
        /// </summary>
        internal static CancellationToken ConnectionClosed => s_connectionClosed.Value;

        /// <summary>
        /// The response stream of the request in progress, for messages that belong to it, such as
        /// an approval question or a progress notification. Null when the client cannot take an
        /// event stream on its POST.
        /// </summary>
        internal static RequestStream RequestStream => s_requestStream.Value;

        internal static void SetSessionId(string sessionId)
        {
            s_sessionId.Value = sessionId;
        }

        internal static void SetClientInfo(string clientName, string clientVersion)
        {
            s_clientName.Value = clientName;
            s_clientVersion.Value = clientVersion;
        }

        internal static void SetProgressToken(JToken token)
        {
            s_progressToken.Value = token;
        }

        internal static void SetRequestStream(RequestStream requestStream)
        {
            s_requestStream.Value = requestStream;
        }

        /// <summary>
        /// Set a request's context for a synchronous stretch on a thread the request does not own, and restore
        /// it on dispose. The main thread hop runs in EditorApplication.update, where a plain set would leak
        /// into every later callback. An async tool body keeps the values it captured.
        /// </summary>
        internal static System.IDisposable PushRequest(string sessionId, string clientName, string clientVersion,
            JToken progressToken, RequestStream requestStream)
        {
            var restore = new RequestScope(s_sessionId.Value, s_clientName.Value, s_clientVersion.Value,
                s_progressToken.Value, s_requestStream.Value);
            s_sessionId.Value = sessionId;
            s_clientName.Value = clientName;
            s_clientVersion.Value = clientVersion;
            s_progressToken.Value = progressToken;
            s_requestStream.Value = requestStream;
            return restore;
        }

        private sealed class RequestScope : System.IDisposable
        {
            private readonly string _sessionId, _clientName, _clientVersion;
            private readonly JToken _progressToken;
            private readonly RequestStream _requestStream;
            private bool _disposed;

            public RequestScope(string sessionId, string clientName, string clientVersion, JToken progressToken,
                RequestStream requestStream)
            {
                _sessionId = sessionId; _clientName = clientName; _clientVersion = clientVersion;
                _progressToken = progressToken; _requestStream = requestStream;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                s_sessionId.Value = _sessionId;
                s_clientName.Value = _clientName;
                s_clientVersion.Value = _clientVersion;
                s_progressToken.Value = _progressToken;
                s_requestStream.Value = _requestStream;
            }
        }

        internal static void SetConnectionClosed(CancellationToken token)
        {
            s_connectionClosed.Value = token;
        }
    }
}
