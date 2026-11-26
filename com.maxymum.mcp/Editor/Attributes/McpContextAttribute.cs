// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;

namespace Maxymum.Mcp
{
    /// <summary>
    /// Marks a static parameterless method as a context provider, read through mcp_get_context or as an
    /// MCP resource. It returns a string or McpContextResult, and null or empty means nothing to give.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
    public sealed class McpContextAttribute : Attribute
    {
        /// <summary>Stable wire id in lowercase, with hyphens or underscores.</summary>
        public string Id { get; }

        /// <summary>Human readable name that clients see (e.g. "Selection").</summary>
        public string DisplayName { get; }

        /// <summary>Optional longer description that clients see.</summary>
        public string Description { get; set; }

        /// <summary>Marks this context as one a client should fetch by default. mcp_list_contexts reports it as defaultEnabled.</summary>
        public bool DefaultEnabled { get; set; }

        public McpContextAttribute(string id, string displayName)
        {
            Id = id;
            DisplayName = displayName;
        }
    }
}
