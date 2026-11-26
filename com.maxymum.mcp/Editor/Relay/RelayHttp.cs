// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace Maxymum.Mcp.Relay
{
    /// <summary>How a POST to the editor ended. The distinction that matters is whether the editor may have run it.</summary>
    internal enum PostKind
    {
        /// <summary>No connection was made, so the editor never saw the request. Always safe to send again.</summary>
        NotSent,
        /// <summary>The editor answered with an HTTP status (see <see cref="PostOutcome.Status"/>).</summary>
        Answered,
        /// <summary>The request went out and the connection died before the answer was complete. It may have run.</summary>
        DroppedAfterSend,
    }

    internal sealed class PostOutcome
    {
        public PostKind Kind;
        public int Status;
        public string SessionId;
        public string ErrorBody;
        public string Detail;

        public static PostOutcome NotSent(string detail) => new PostOutcome { Kind = PostKind.NotSent, Detail = detail };
        public static PostOutcome Dropped(string detail) => new PostOutcome { Kind = PostKind.DroppedAfterSend, Detail = detail };
    }

    /// <summary>The relay's view of HTTP, so its decisions can be tested without an editor.</summary>
    internal interface IRelayHttp
    {
        /// <summary>
        /// POST one JSON-RPC message. Each message the editor sends back goes to <paramref name="onMessage"/> as it
        /// arrives, whether it is a plain JSON body or an event of an SSE response.
        /// </summary>
        PostOutcome Post(string url, string body, string sessionId, string authToken, Action<string> onMessage, CancellationToken ct);

        /// <summary>
        /// Hold the session's GET event stream open until it ends, handing each event to <paramref name="onMessage"/>.
        /// Returns the HTTP status of the answer, or 0 when no connection was made.
        /// </summary>
        int ReadEventStream(string url, string sessionId, string authToken, Action onOpen, Action<string> onMessage, CancellationToken ct);

        void Delete(string url, string sessionId, string authToken);
    }

    /// <summary>Implements the relay's HTTP with HttpWebRequest, which the Mono inside every supported Unity runs without extra files.</summary>
    internal sealed class RelayHttp : IRelayHttp
    {
        static RelayHttp()
        {
            // Mono allows two connections per host by default. The event stream and one call would leave every
            // other call queued behind them.
            ServicePointManager.DefaultConnectionLimit = 256;
            // A POST would otherwise wait for "100 Continue", which the editor's listener does not send promptly.
            ServicePointManager.Expect100Continue = false;
        }

        private static HttpWebRequest Create(string url, string method, string sessionId, string authToken)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            // A fresh connection per call. A reused one that the editor closed during a reload would fail after
            // the request was handed over, and could not be told apart from a call that ran.
            req.KeepAlive = false;
            req.Proxy = null;
            req.Timeout = Timeout.Infinite;
            req.ReadWriteTimeout = Timeout.Infinite;
            req.UserAgent = "maxymum-mcp-relay";
            if (!string.IsNullOrEmpty(sessionId)) req.Headers["Mcp-Session-Id"] = sessionId;
            if (!string.IsNullOrEmpty(authToken)) req.Headers["Authorization"] = "Bearer " + authToken;
            return req;
        }

        public PostOutcome Post(string url, string body, string sessionId, string authToken, Action<string> onMessage, CancellationToken ct)
        {
            HttpWebRequest req;
            try { req = Create(url, "POST", sessionId, authToken); }
            catch (Exception ex) { return PostOutcome.NotSent(ex.Message); }
            req.ContentType = "application/json";
            req.Accept = "application/json, text/event-stream";
            var bytes = new UTF8Encoding(false).GetBytes(body);
            req.ContentLength = bytes.Length;

            using (ct.Register(() => { try { req.Abort(); } catch { } }))
            {
                try
                {
                    using (var rs = req.GetRequestStream())
                        rs.Write(bytes, 0, bytes.Length);
                }
                catch (Exception ex)
                {
                    // The connection was refused or never completed, so the editor has not seen a byte.
                    return PostOutcome.NotSent(ex.Message);
                }

                HttpWebResponse resp;
                try { resp = (HttpWebResponse)req.GetResponse(); }
                catch (WebException wex) when (wex.Response is HttpWebResponse error)
                {
                    using (error)
                        return new PostOutcome { Kind = PostKind.Answered, Status = (int)error.StatusCode, ErrorBody = ReadAll(error) };
                }
                catch (Exception ex) { return PostOutcome.Dropped(ex.Message); }

                using (resp)
                {
                    var outcome = new PostOutcome
                    {
                        Kind = PostKind.Answered,
                        Status = (int)resp.StatusCode,
                        SessionId = resp.Headers["Mcp-Session-Id"],
                    };
                    try
                    {
                        if ((resp.ContentType ?? "").StartsWith("text/event-stream", StringComparison.OrdinalIgnoreCase))
                        {
                            using (var stream = resp.GetResponseStream())
                                ReadSse(stream, onMessage);
                        }
                        else
                        {
                            var text = ReadAll(resp);
                            if (!string.IsNullOrWhiteSpace(text)) onMessage(text);
                        }
                    }
                    catch (Exception ex)
                    {
                        return PostOutcome.Dropped(ex.Message);
                    }
                    return outcome;
                }
            }
        }

        public int ReadEventStream(string url, string sessionId, string authToken, Action onOpen, Action<string> onMessage, CancellationToken ct)
        {
            HttpWebRequest req;
            try { req = Create(url, "GET", sessionId, authToken); }
            catch { return 0; }
            req.Accept = "text/event-stream";
            using (ct.Register(() => { try { req.Abort(); } catch { } }))
            {
                HttpWebResponse resp;
                try { resp = (HttpWebResponse)req.GetResponse(); }
                catch (WebException wex) when (wex.Response is HttpWebResponse error)
                {
                    using (error) return (int)error.StatusCode;
                }
                catch { return 0; }

                using (resp)
                {
                    var status = (int)resp.StatusCode;
                    if (status != 200) return status;
                    onOpen?.Invoke();
                    try
                    {
                        using (var stream = resp.GetResponseStream())
                            ReadSse(stream, onMessage);
                    }
                    catch { }
                    return status;
                }
            }
        }

        public void Delete(string url, string sessionId, string authToken)
        {
            try
            {
                var req = Create(url, "DELETE", sessionId, authToken);
                req.Timeout = 1000;
                using (req.GetResponse()) { }
            }
            catch { }
        }

        private static string ReadAll(HttpWebResponse resp)
        {
            try
            {
                using (var stream = resp.GetResponseStream())
                using (var reader = new StreamReader(stream, new UTF8Encoding(false)))
                    return reader.ReadToEnd();
            }
            catch { return ""; }
        }

        /// <summary>Read SSE until the stream ends and hand each <c>message</c> event's data to <paramref name="onMessage"/>.</summary>
        internal static void ReadSse(Stream stream, Action<string> onMessage)
        {
            using (var reader = new StreamReader(stream, new UTF8Encoding(false)))
            {
                var parser = new SseParser(onMessage);
                string line;
                while ((line = reader.ReadLine()) != null) parser.Line(line);
                parser.End();
            }
        }
    }

    /// <summary>Parses server-sent events one line at a time. It drops comment lines and joins data lines.</summary>
    internal sealed class SseParser
    {
        private readonly Action<string> _onMessage;
        private readonly StringBuilder _data = new StringBuilder();
        private string _event;
        private bool _hasData;

        public SseParser(Action<string> onMessage) { _onMessage = onMessage; }

        public void Line(string line)
        {
            if (line.Length == 0) { Dispatch(); return; }
            if (line[0] == ':') return;
            var colon = line.IndexOf(':');
            var field = colon < 0 ? line : line.Substring(0, colon);
            var value = colon < 0 ? "" : line.Substring(colon + 1);
            if (value.StartsWith(" ", StringComparison.Ordinal)) value = value.Substring(1);
            switch (field)
            {
                case "data":
                    if (_hasData) _data.Append('\n');
                    _data.Append(value);
                    _hasData = true;
                    break;
                case "event":
                    _event = value;
                    break;
            }
        }

        public void End() => Dispatch();

        private void Dispatch()
        {
            if (_hasData && (string.IsNullOrEmpty(_event) || _event == "message"))
            {
                var data = _data.ToString();
                if (data.Trim().Length > 0) _onMessage(data);
            }
            _data.Length = 0;
            _hasData = false;
            _event = null;
        }
    }
}
