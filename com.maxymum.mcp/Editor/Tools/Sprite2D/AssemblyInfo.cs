// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Runtime.CompilerServices;

// The test assembly needs internals access because this tool class is internal. This assembly compiles only when com.unity.2d.sprite is present.
[assembly: InternalsVisibleTo("com.maxymum.mcp.Editor.Tests.Sprite2D")]
