// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Runtime.CompilerServices;

// Some tools need framework internals such as MainThreadDispatcher and the tool registry.
[assembly: InternalsVisibleTo("com.maxymum.mcp.Tools")]

[assembly: InternalsVisibleTo("com.maxymum.mcp.Editor.Tests")]

// These compile only when their optional Unity package is installed, so a missing entry fails only then.
[assembly: InternalsVisibleTo("com.maxymum.mcp.Tools.Addressables")]
[assembly: InternalsVisibleTo("com.maxymum.mcp.Tools.Input")]
[assembly: InternalsVisibleTo("com.maxymum.mcp.Tools.Sprite2D")]
[assembly: InternalsVisibleTo("com.maxymum.mcp.Tools.UI")]

[assembly: InternalsVisibleTo("com.maxymum.mcp.Editor.Tests.Addressables")]
[assembly: InternalsVisibleTo("com.maxymum.mcp.Editor.Tests.Input")]
[assembly: InternalsVisibleTo("com.maxymum.mcp.Editor.Tests.Sprite2D")]
[assembly: InternalsVisibleTo("com.maxymum.mcp.Editor.Tests.UI")]
