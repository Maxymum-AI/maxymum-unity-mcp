// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Newtonsoft.Json.Linq;

namespace Maxymum.Mcp.Core.JsonRpc
{
    internal sealed class JsonRpcResponse
    {
        public string Jsonrpc => "2.0";
        public JToken Id { get; set; }
        public JToken Result { get; set; }
        public JsonRpcError Error { get; set; }

        public static JsonRpcResponse Success(JToken id, JToken result)
        {
            return new JsonRpcResponse { Id = id, Result = result };
        }

        public static JsonRpcResponse Failure(JToken id, int code, string message)
        {
            return new JsonRpcResponse
            {
                Id = id,
                Error = new JsonRpcError { Code = code, Message = message }
            };
        }
    }

    internal sealed class JsonRpcError
    {
        public int Code { get; set; }
        public string Message { get; set; }

        public const int ParseError = -32700;
        public const int InvalidRequest = -32600;
        public const int MethodNotFound = -32601;
        public const int InvalidParams = -32602;
        public const int InternalError = -32603;
    }

    internal sealed class JsonRpcNotification
    {
        public string Jsonrpc => "2.0";
        public string Method { get; set; }
        public JObject Params { get; set; }

        public static JsonRpcNotification Create(string method, JObject @params = null)
        {
            return new JsonRpcNotification { Method = method, Params = @params };
        }
    }
}
