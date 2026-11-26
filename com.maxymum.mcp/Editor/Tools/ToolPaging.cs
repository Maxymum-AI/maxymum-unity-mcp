// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Linq;

namespace Maxymum.Mcp.Tools
{
    /// <summary>
    /// One page of a list that grows with the project.
    /// Every paged tool takes <c>offset</c>/<c>limit</c> and answers <c>totalCount</c>,
    /// <c>returned</c>, <c>offset</c> and <c>truncated</c> beside its list, so a caller always knows
    /// whether there is more and how to get it. The list must be in a stable order before paging.
    /// </summary>
    internal readonly struct ToolPage<T>
    {
        public readonly List<T> Items;
        public readonly int TotalCount;
        public readonly int Offset;

        public ToolPage(IReadOnlyCollection<T> all, int offset, int limit)
        {
            Offset = offset < 0 ? 0 : offset;
            TotalCount = all.Count;
            Items = all.Skip(Offset).Take(limit < 0 ? 0 : limit).ToList();
        }

        public int Returned => Items.Count;
        public bool Truncated => Offset + Items.Count < TotalCount;
    }

    internal static class ToolPaging
    {
        public static ToolPage<T> Page<T>(IReadOnlyCollection<T> all, int offset, int limit) => new ToolPage<T>(all, offset, limit);
    }
}
