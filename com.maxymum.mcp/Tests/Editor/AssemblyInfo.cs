// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Runtime.CompilerServices;

// The optional package test assemblies use the internal ToolPosture for their own tool posture baselines.
[assembly: InternalsVisibleTo("com.maxymum.mcp.Editor.Tests.Addressables")]
[assembly: InternalsVisibleTo("com.maxymum.mcp.Editor.Tests.Input")]
[assembly: InternalsVisibleTo("com.maxymum.mcp.Editor.Tests.Sprite2D")]
[assembly: InternalsVisibleTo("com.maxymum.mcp.Editor.Tests.UI")]
