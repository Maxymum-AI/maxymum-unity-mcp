// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Core
{
    // The editor installs these hooks once on load and play mode does not reinstall them, so automatic statics cleanup would stop all MCP logging.
    [NoAutoStaticsCleanup]
    internal static partial class McpLogger
    {
        public static Action<string> Log { get; set; } = _ => { };
        public static Action<string> Warn { get; set; } = _ => { };
        public static Action<string> Error { get; set; } = _ => { };
    }
}
