// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using Maxymum.Mcp.Core.JsonRpc;
using Newtonsoft.Json.Linq;

namespace Maxymum.Mcp.Core.Handlers
{
    internal static class PingHandler
    {
        public static void Register(JsonRpcRouter router)
        {
            router.RegisterRequest("ping", HandlePing);
        }

        private static Task<JsonRpcResponse> HandlePing(JToken id, JObject @params)
        {
            return Task.FromResult(JsonRpcResponse.Success(id, new JObject()));
        }
    }
}
