// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class ContextToolsTests : ToolTestBase
    {
        [Test]
        public void ListContexts_ReturnsProvidersArray()
        {
            var info = ParseJson(ContextTools.ListContexts());
            Assert.IsNotNull(info["count"]);
            Assert.IsNotNull(info["providers"]);
        }

        [Test]
        public void GetContext_EmptyIds_ReturnsInvalidArgument()
        {
            AssertError(ContextTools.GetContext(new string[0]), "InvalidArgument");
        }

        [Test]
        public void GetContext_UnknownProvider_ReturnsNotFound()
        {
            AssertError(
                ContextTools.GetContext(new[] { "no_such_provider_xyz" }),
                "NotFound");
        }

        [Test]
        public void GetContext_KnownProvider_ReturnsContextsMap()
        {
            var providers = ParseJson(ContextTools.ListContexts())["providers"] as Newtonsoft.Json.Linq.JArray;
            if (providers == null || providers.Count == 0) Assert.Ignore("no context providers registered");

            var firstId = providers[0]["id"].Value<string>();
            AssertSuccess(ContextTools.GetContext(new[] { firstId }));
        }
    }
}
