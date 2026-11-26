// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;

namespace Maxymum.Mcp
{
    /// <summary>
    /// Replaces the class name segment in the tool names and groups derived for this class.
    /// With [McpToolGroup("audio")], an unnamed method becomes audio_{MethodName}, and every method without
    /// its own Group joins the audio group, even one with an explicit name.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class McpToolGroupAttribute : Attribute
    {
        public string Value { get; }

        public McpToolGroupAttribute(string value)
        {
            Value = value;
        }
    }
}
