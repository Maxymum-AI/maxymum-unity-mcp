// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;

namespace Maxymum.Mcp
{
    /// <summary>
    /// Declares an inclusive numeric range on a tool parameter, sent as the schema's minimum and maximum.
    /// Unity's RangeAttribute only targets fields, so parameters need this one.
    /// </summary>
    [AttributeUsage(AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
    public sealed class McpRangeAttribute : Attribute
    {
        public double Min { get; }
        public double Max { get; }

        public McpRangeAttribute(float min, float max) { Min = min; Max = max; }
        public McpRangeAttribute(int min, int max) { Min = min; Max = max; }
        public McpRangeAttribute(double min, double max) { Min = min; Max = max; }
    }
}
