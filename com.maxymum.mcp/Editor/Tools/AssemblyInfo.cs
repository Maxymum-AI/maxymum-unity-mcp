// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("com.maxymum.mcp.Editor.Tests")]

// The gated sub-assemblies reuse helpers internal to this assembly. Each compiles only when its optional Unity package is installed.
[assembly: InternalsVisibleTo("com.maxymum.mcp.Tools.Input")]

[assembly: InternalsVisibleTo("com.maxymum.mcp.Tools.Sprite2D")]

[assembly: InternalsVisibleTo("com.maxymum.mcp.Tools.Addressables")]

// Their test assemblies also need these internals, because some of their tests cover tool classes in this assembly.
[assembly: InternalsVisibleTo("com.maxymum.mcp.Editor.Tests.Input")]
[assembly: InternalsVisibleTo("com.maxymum.mcp.Editor.Tests.Sprite2D")]
[assembly: InternalsVisibleTo("com.maxymum.mcp.Editor.Tests.Addressables")]

[assembly: InternalsVisibleTo("com.maxymum.mcp.Tools.UI")]
[assembly: InternalsVisibleTo("com.maxymum.mcp.Editor.Tests.UI")]
