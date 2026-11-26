// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor.VersionControl;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class VersionControlToolsTests : ToolTestBase
    {
        [Test]
        public void GetStatus_ReturnsExpectedKeys()
        {
            var info = ParseJson(VersionControlTools.GetStatus());
            Assert.IsNotNull(info["enabled"]);
            Assert.IsNotNull(info["isActive"]);
            Assert.IsNotNull(info["onlineState"]);
        }

        [Test]
        public void GetChanges_WhenInactive_ReturnsConflict()
        {
            // Every tool except get_status refuses with Conflict when the provider is off.
            if (Provider.enabled && Provider.isActive)
                Assert.Ignore("VC provider is active in this project — cannot test inactive path here");

            AssertError(VersionControlTools.GetChanges(), "Conflict");
        }

        [Test]
        public void Submit_EmptyDescription_ReturnsErrorEvenWhenInactive()
        {
            if (Provider.enabled && Provider.isActive)
                Assert.Ignore("VC provider is active in this project");

            AssertError(VersionControlTools.Submit(""));
        }
    }
}
