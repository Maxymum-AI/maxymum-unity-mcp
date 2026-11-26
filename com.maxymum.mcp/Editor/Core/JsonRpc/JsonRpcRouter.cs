// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace Maxymum.Mcp.Core.JsonRpc
{
    internal sealed class JsonRpcRouter
    {
        public delegate Task<JsonRpcResponse> RequestHandler(JToken id, JObject @params);
        public delegate Task NotificationHandler(JObject @params);

        private readonly Dictionary<string, RequestHandler> _requestHandlers = new Dictionary<string, RequestHandler>();
        private readonly Dictionary<string, NotificationHandler> _notificationHandlers = new Dictionary<string, NotificationHandler>();

        public void RegisterRequest(string method, RequestHandler handler)
        {
            _requestHandlers[method] = handler;
        }

        public void RegisterNotification(string method, NotificationHandler handler)
        {
            _notificationHandlers[method] = handler;
        }

        public bool TryGetRequestHandler(string method, out RequestHandler handler)
        {
            return _requestHandlers.TryGetValue(method, out handler);
        }

        public bool TryGetNotificationHandler(string method, out NotificationHandler handler)
        {
            return _notificationHandlers.TryGetValue(method, out handler);
        }
    }
}
