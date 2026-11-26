// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class InputSystemToolsTests : ToolTestBase
    {
        static bool PackageAvailable() =>
            ToolHelpers.FindType("UnityEngine.InputSystem.InputActionAsset") != null;

        [Test]
        public void ListAssets_WithPackage_ReturnsAssetsArray()
        {
            if (!PackageAvailable()) Assert.Ignore("InputSystem not installed");
            var json = ParseJson(InputSystemTools.ListAssets());
            Assert.IsNotNull(json["count"]);
            Assert.IsNotNull(json["assets"] as JArray);
        }

        [Test]
        public void GetAssetInfo_WithPackage_MissingAsset_ReturnsNotFound()
        {
            if (!PackageAvailable()) Assert.Ignore("InputSystem not installed");
            AssertError(InputSystemTools.GetAssetInfo("Assets/__no_such__.inputactions"), "NotFound");
        }
    }
}
