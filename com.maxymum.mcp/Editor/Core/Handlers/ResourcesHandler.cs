// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Threading.Tasks;
using Maxymum.Mcp;
using Maxymum.Mcp.Core.JsonRpc;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Threading;
using Newtonsoft.Json.Linq;

namespace Maxymum.Mcp.Core.Handlers
{
    /// <summary>Serves the context providers as MCP resources at unity-context://{id}. Subscriptions and templates are unsupported.</summary>
    internal sealed class ResourcesHandler
    {
        internal const string UriScheme = "unity-context://";

        public void Register(JsonRpcRouter router)
        {
            router.RegisterRequest("resources/list", HandleList);
            router.RegisterRequest("resources/read", HandleRead);
            // There are no templates, but an empty list serves a client better than method not found.
            router.RegisterRequest("resources/templates/list", (id, _) =>
                Task.FromResult(JsonRpcResponse.Success(id, new JObject { ["resourceTemplates"] = new JArray() })));
        }

        private Task<JsonRpcResponse> HandleList(JToken id, JObject @params)
        {
            var resources = new JArray();
            foreach (var provider in ContextRegistry.Listed)
            {
                resources.Add(new JObject
                {
                    ["uri"] = UriScheme + provider.Id,
                    ["name"] = provider.DisplayName,
                    ["description"] = provider.Description
                });
            }

            var result = new JObject { ["resources"] = resources };
            return Task.FromResult(JsonRpcResponse.Success(id, result));
        }

        private async Task<JsonRpcResponse> HandleRead(JToken id, JObject @params)
        {
            var uri = @params?["uri"]?.Value<string>();
            if (string.IsNullOrEmpty(uri))
            {
                return JsonRpcResponse.Failure(id, JsonRpcError.InvalidParams,
                    "Missing resource uri");
            }

            if (!uri.StartsWith(UriScheme, StringComparison.Ordinal))
            {
                return JsonRpcResponse.Failure(id, JsonRpcError.InvalidParams,
                    $"Unsupported resource uri '{uri}'. Expected scheme '{UriScheme}'.");
            }

            var providerId = uri.Substring(UriScheme.Length);
            var provider = ContextRegistry.FindListed(providerId);
            if (provider == null)
            {
                return JsonRpcResponse.Failure(id, JsonRpcError.InvalidParams,
                    $"Unknown resource: {uri}");
            }

            // Providers read Unity API, which throws off the main thread, and requests arrive on a pool thread.
            var contextResult = await MainThreadDispatcher.InvokeAsync(() => provider.Invoke());
            var contents = new JArray();

            if (contextResult != null && !string.IsNullOrEmpty(contextResult.Text))
            {
                contents.Add(new JObject
                {
                    ["uri"] = uri,
                    ["mimeType"] = "text/plain",
                    ["text"] = contextResult.Text
                });
            }

            if (contextResult?.Images != null)
            {
                foreach (var image in contextResult.Images)
                {
                    if (image.Bytes == null || image.Bytes.Length == 0) continue;
                    var content = McpContent.ImageContent(image.Bytes, image.MimeType);
                    contents.Add(new JObject
                    {
                        ["uri"] = uri,
                        ["mimeType"] = content.MimeType,
                        ["blob"] = content.Data
                    });
                }
            }

            var result = new JObject { ["contents"] = contents };
            return JsonRpcResponse.Success(id, result);
        }
    }
}
