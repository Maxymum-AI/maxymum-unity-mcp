// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace Maxymum.Mcp.Core.Registration
{
    internal sealed class CoreToolRegistration
    {
        public string Name { get; }
        public string Description { get; }
        public JObject InputSchema { get; }
        public Func<JObject, CancellationToken, Task<McpToolResult>> Handler { get; }
        public bool RequiresApproval { get; }
        /// <summary>
        /// When false, the approval question never offers to always allow this tool. Not
        /// advertised to clients.
        /// </summary>
        public bool AllowAlwaysAllow { get; }
        /// <summary>
        /// One Unity Undo reverts the tool's whole effect, so it can run without asking while always allow
        /// undoable tools is on. Only meaningful when RequiresApproval and AllowAlwaysAllow are true.
        /// </summary>
        public bool Undoable { get; }
        /// <summary>JSON Schema for the tool's result. Null unless the tool declares one.</summary>
        public JObject OutputSchema { get; set; }

        /// <summary>Whether the tool modifies state, which readOnlyHint reports.</summary>
        public McpToolEffect Effect { get; set; } = McpToolEffect.FromApproval;

        /// <summary>Check that runs before approval and must change nothing. An error result stops the call.</summary>
        public Func<JObject, CancellationToken, Task<McpToolResult>> PrecheckHandler { get; }

        public CoreToolRegistration(string name, string description, JObject inputSchema, Func<JObject, CancellationToken, Task<McpToolResult>> handler, bool requiresApproval = false, bool allowAlwaysAllow = true, Func<JObject, CancellationToken, Task<McpToolResult>> precheckHandler = null, bool undoable = false)
        {
            Name = name;
            Description = description;
            InputSchema = inputSchema;
            Handler = handler;
            RequiresApproval = requiresApproval;
            AllowAlwaysAllow = allowAlwaysAllow;
            PrecheckHandler = precheckHandler;
            Undoable = undoable;
        }
    }
}
