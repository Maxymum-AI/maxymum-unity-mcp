// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class EditorStateToolsTests : ToolTestBase
    {
        [Test]
        public void GetDirtyState_ReturnsExpectedShape()
        {
            var info = ParseJson(EditorStateTools.GetDirtyState());

            Assert.IsNotNull(info["anyDirty"]);
            Assert.IsNotNull(info["dirtyScenes"]);
            Assert.IsNotNull(info["allScenes"]);
        }
    }
}
