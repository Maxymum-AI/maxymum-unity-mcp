// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;

// Fixture types for DependencyToolsTests, in the global namespace so the TypeCache scan finds them. Together they cover every edge kind the dependency tools report.

public class McpDepTestSpecialPlayer : McpDepTestPlayer
{
}

public interface IMcpDepTestSpawnable
{
}

public class McpDepTestInventory : IMcpDepTestSpawnable
{
    public McpDepTestPlayer playerRef;
    public List<McpDepTestPlayer> roster;
    public McpDepTestPlayer ActivePlayer { get; set; }
}

public class McpDepTestSpawner
{
    public McpDepTestPlayer Spawn(McpDepTestPlayer template) => null;
    public void NoOp() { }
}
