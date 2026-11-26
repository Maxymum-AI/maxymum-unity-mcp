// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Linq;
using System.Threading.Tasks;
using Maxymum.Mcp.Core.JsonRpc;
using Maxymum.Mcp.Editor.Unity.Skills;
using Maxymum.Mcp.Editor.Unity.Threading;
using Newtonsoft.Json.Linq;

namespace Maxymum.Mcp.Core.Handlers
{
    /// <summary>Serves the project's installed skills as MCP prompts, each returned as one user message.</summary>
    internal sealed class PromptsHandler
    {
        public void Register(JsonRpcRouter router)
        {
            router.RegisterRequest("prompts/list", HandleList);
            router.RegisterRequest("prompts/get", HandleGet);
        }

        // SkillManager resolves the skills folder through Application.dataPath, which is main
        // thread only, and a request arrives on the HTTP listener's pool thread.
        static Task<System.Collections.Generic.List<SkillInfo>> Skills() =>
            MainThreadDispatcher.InvokeAsync(SkillManager.ScanAll);

        private async Task<JsonRpcResponse> HandleList(JToken id, JObject @params)
        {
            var prompts = new JArray();
            foreach (var skill in (await Skills().ConfigureAwait(false)).OrderBy(s => s.Name, StringComparer.Ordinal))
                prompts.Add(new JObject { ["name"] = skill.Name, ["description"] = skill.Description });
            return JsonRpcResponse.Success(id, new JObject { ["prompts"] = prompts });
        }

        private async Task<JsonRpcResponse> HandleGet(JToken id, JObject @params)
        {
            var name = @params?["name"]?.Value<string>();
            var skill = string.IsNullOrWhiteSpace(name) ? null
                : (await Skills().ConfigureAwait(false)).FirstOrDefault(s => string.Equals(s.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
            if (skill == null)
                return JsonRpcResponse.Failure(id, JsonRpcError.InvalidParams,
                    $"There is no prompt called '{name}'. prompts/list names the ones this project has.");

            return JsonRpcResponse.Success(id, new JObject
            {
                ["description"] = skill.Description,
                ["messages"] = new JArray(new JObject
                {
                    ["role"] = "user",
                    ["content"] = new JObject { ["type"] = "text", ["text"] = skill.Body },
                }),
            });
        }
    }
}
