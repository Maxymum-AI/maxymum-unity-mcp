// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class AssetBundleToolsTests : ToolTestBase
    {
        const string FixtureName = "AssetBundleToolsTests";
        const string TestBundleName = "__test_bundle__";
        string _scratch;
        string _testAssetPath;

        [SetUp]
        public override void SetUp()
        {
            base.SetUp();
            _scratch = EnsureScratchFolder(FixtureName);
            _testAssetPath = $"{_scratch}/Dummy.txt";
            System.IO.File.WriteAllText(_testAssetPath, "dummy");
            AssetDatabase.ImportAsset(_testAssetPath);
        }

        [TearDown]
        public override void TearDown()
        {
            // Untag any leftover bundle so the project keeps no stale bundle names.
            var importer = AssetImporter.GetAtPath(_testAssetPath);
            if (importer != null) importer.SetAssetBundleNameAndVariant("", "");
            AssetDatabase.RemoveUnusedAssetBundleNames();
            DeleteScratchFolder(FixtureName);
            base.TearDown();
        }

        [Test]
        public void List_ReturnsExpectedShape()
        {
            var info = ParseJson(AssetBundleTools.List());
            Assert.IsNotNull(info["count"]);
            Assert.IsNotNull(info["bundles"]);
        }

        [Test]
        public void GetAssets_EmptyBundleName_ReturnsInvalidArgument()
        {
            AssertError(AssetBundleTools.GetAssets(""), "InvalidArgument");
        }

        [Test]
        public void GetAssets_UnknownBundle_ReturnsNotFound()
        {
            // GetAssetPathsFromAssetBundle returns empty for an unknown name, so the tool checks it first.
            AssertError(AssetBundleTools.GetAssets("__no_such_bundle_definitely__"), "NotFound");
        }

        [Test]
        public void SetName_Tags_ThenClearsViaEmptyBundle()
        {
            var tagged = ParseJson(AssetBundleTools.SetName(_testAssetPath, TestBundleName));
            Assert.AreEqual(TestBundleName, tagged["bundle"].Value<string>());

            var importer = AssetImporter.GetAtPath(_testAssetPath);
            Assert.AreEqual(TestBundleName, importer.assetBundleName);

            var cleared = ParseJson(AssetBundleTools.SetName(_testAssetPath, ""));
            Assert.AreEqual("", cleared["bundle"].Value<string>());
            importer = AssetImporter.GetAtPath(_testAssetPath);
            Assert.AreEqual("", importer.assetBundleName);
        }

        [Test]
        public void SetName_UnknownAsset_ReturnsNotFound()
        {
            AssertError(
                AssetBundleTools.SetName("Assets/__no_such_asset__.txt", TestBundleName),
                "NotFound");
        }

        [Test]
        public void GetAssets_AfterSetName_ReturnsAsset()
        {
            ParseJson(AssetBundleTools.SetName(_testAssetPath, TestBundleName));
            // A full Refresh reloads the domain under the running tests and looks like a deadlock.
            AssetDatabase.ImportAsset(_testAssetPath, ImportAssetOptions.ForceUpdate);

            var info = ParseJson(AssetBundleTools.GetAssets(TestBundleName));
            Assert.GreaterOrEqual(info["count"].Value<int>(), 1);
        }
    }
}
