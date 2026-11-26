// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

namespace Maxymum.Mcp.Editor.Tests
{
    // Bakes are long and global, so no test starts one. These cover the status shape and the idle error paths.
    [TestFixture]
    public class OcclusionToolsTests : ToolTestBase
    {
        [Test]
        public void GetStatus_ReturnsExpectedShape()
        {
            var info = ParseJson(OcclusionTools.GetStatus());

            Assert.IsNotNull(info["isRunning"]);
            Assert.IsNotNull(info["umbraDataSizeBytes"]);
            Assert.IsFalse(info["isRunning"].Value<bool>(), "no occlusion bake should be running during tests");
            Assert.GreaterOrEqual(info["umbraDataSizeBytes"].Value<long>(), 0);
        }

        [Test]
        public void Cancel_WhenIdle_ReturnsConflict()
        {
            Assert.IsFalse(StaticOcclusionCulling.isRunning, "precondition: no bake running");
            AssertError(OcclusionTools.Cancel(), "Conflict");
        }
    }
}
