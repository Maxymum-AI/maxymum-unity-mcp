// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using NUnit.Framework;

/// <summary>Prunes the shared scratch root after this assembly's run. A setup fixture covers only its own assembly, and only one in no namespace covers all of it.</summary>
[SetUpFixture]
public class ScratchFolderSetUpAddressables
{
    [OneTimeTearDown]
    public void PruneTheScratchRoot() => Maxymum.Mcp.Editor.Tests.ToolTestBase.PruneScratchRoot();
}
