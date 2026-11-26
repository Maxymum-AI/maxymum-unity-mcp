// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;

namespace Maxymum.Mcp
{
    /// <summary>
    /// Describes a tool parameter in the JSON schema the model reads.
    /// The text is sent on every API call, so drop articles, filler and whatever the parameter name and
    /// type already say. Keep concrete examples and value ranges, because the model picks values from them.
    /// </summary>
    [AttributeUsage(AttributeTargets.Parameter, AllowMultiple = false)]
    public sealed class McpDescriptionAttribute : Attribute
    {
        public string Description { get; }

        public McpDescriptionAttribute(string description)
        {
            Description = description;
        }
    }
}
