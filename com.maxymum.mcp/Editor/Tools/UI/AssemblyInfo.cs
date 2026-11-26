// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Runtime.CompilerServices;

// The UI test assembly needs internals because UITools is internal.
[assembly: InternalsVisibleTo("com.maxymum.mcp.Editor.Tests.UI")]

// play_click_element in the Input assembly uses UiGeometry to find its target on screen.
[assembly: InternalsVisibleTo("com.maxymum.mcp.Tools.Input")]
