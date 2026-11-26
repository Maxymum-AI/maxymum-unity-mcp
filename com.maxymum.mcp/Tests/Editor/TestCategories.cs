// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// NUnit categories this suite uses. Public, because the Input test assembly tags its fixtures
    /// with them too.
    /// </summary>
    public static class TestCategories
    {
        /// <summary>
        /// The test enters play mode. Entering and leaving play mode is slow, so a run can leave these
        /// out with <c>categories: ["!EntersPlayMode"]</c>.
        /// </summary>
        public const string EntersPlayMode = "EntersPlayMode";
    }
}
