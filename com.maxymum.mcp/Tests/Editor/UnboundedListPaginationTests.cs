// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Linq;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>A tool whose list grows with the project returns bounded pages a caller can walk.</summary>
    [TestFixture]
    public class UnboundedListPaginationTests : ToolTestBase
    {
        // uitoolkit_list_assets

        [Test]
        public void UiToolkitAssetsAreBoundedAndSayWhetherMoreExist()
        {
            var result = ParseJson(UIToolkitTools.ListAssets(limit: 1));

            Assert.IsNotNull(result["uxmlTotal"], "uxmlTotal is gone — without a total, a caller "
                + "cannot tell a full page from the whole set.");
            Assert.IsNotNull(result["ussTotal"]);
            Assert.IsNotNull(result["truncated"]);

            var uxml = result["uxml"] as JArray;
            var uss = result["uss"] as JArray;
            Assert.IsNotNull(uxml);
            Assert.IsNotNull(uss);
            Assert.LessOrEqual(uxml.Count, 1, "limit was not honoured for the UXML list.");
            Assert.LessOrEqual(uss.Count, 1, "limit was not honoured for the USS list.");
        }

        /// <summary>A shared cursor would make page 2 mean different things for the two lists.</summary>
        [Test]
        public void TheTwoListsPageIndependently()
        {
            var all = ParseJson(UIToolkitTools.ListAssets(limit: 1000));
            var uxmlTotal = all["uxmlTotal"]?.Value<int>() ?? 0;
            var ussTotal = all["ussTotal"]?.Value<int>() ?? 0;
            if (uxmlTotal == 0 && ussTotal == 0)
                Assert.Ignore("this project has no UI Toolkit assets, so paging cannot be exercised.");

            var page = ParseJson(UIToolkitTools.ListAssets(offset: 0, limit: 1));
            Assert.AreEqual(uxmlTotal, page["uxmlTotal"]?.Value<int>(),
                "the total changed with the page — it must count everything that MATCHED, before paging.");
            Assert.AreEqual(ussTotal, page["ussTotal"]?.Value<int>());
        }

        [Test]
        public void UiToolkitNameFilterAppliesBeforePaging()
        {
            var unfiltered = ParseJson(UIToolkitTools.ListAssets(limit: 1000));
            var total = (unfiltered["uxmlTotal"]?.Value<int>() ?? 0)
                      + (unfiltered["ussTotal"]?.Value<int>() ?? 0);
            if (total == 0) Assert.Ignore("no UI Toolkit assets in this project.");

            var filtered = ParseJson(UIToolkitTools.ListAssets(
                nameFilter: "__no_such_asset_name_xyz__", limit: 1000));

            Assert.AreEqual(0, filtered["uxmlTotal"]?.Value<int>(),
                "the filter is applied AFTER paging, so the total still counts everything — which "
                + "makes the total meaningless for a filtered query.");
            Assert.AreEqual(0, filtered["ussTotal"]?.Value<int>());
        }

        // The shared property

        /// <summary>FindAssets and assembly walks have no guaranteed order, so the tool sorts before paging.</summary>
        [Test]
        public void PagingIsOverAStableOrder()
        {
            var a = ParseJson(UIToolkitTools.ListAssets(limit: 3));
            var b = ParseJson(UIToolkitTools.ListAssets(limit: 3));

            var first = (a["uxml"] as JArray)?.Select(x => x["assetPath"]?.Value<string>()).ToArray();
            var second = (b["uxml"] as JArray)?.Select(x => x["assetPath"]?.Value<string>()).ToArray();
            if (first == null || first.Length == 0) Assert.Ignore("no UXML assets in this project.");

            CollectionAssert.AreEqual(first, second,
                "the same page returned different assets on a second call. Without a stable order, "
                + "offset/limit hands a caller an overlapping or gappy view of the project and "
                + "nothing anywhere reports it.");
        }
    }
}
