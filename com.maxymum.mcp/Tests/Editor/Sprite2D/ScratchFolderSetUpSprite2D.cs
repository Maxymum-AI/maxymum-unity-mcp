// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using NUnit.Framework;

/// <summary>Prunes the shared scratch root when this assembly's run ends, since a setup fixture covers only its own assembly. It sits in no namespace because a node inside Maxymum.Mcp.Editor.Tests would make the full suite filter match nothing.</summary>
[SetUpFixture]
public class ScratchFolderSetUpSprite2D
{
    [OneTimeTearDown]
    public void PruneTheScratchRoot() => Maxymum.Mcp.Editor.Tests.ToolTestBase.PruneScratchRoot();
}
