// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Tests that asset_find_unused never lists an addressable asset. Addressables stores entries as GUID strings, so no dependency points at them. Ignored when the project has no Addressables settings.</summary>
    [TestFixture]
    public class AddressablesUsageTests : ToolTestBase
    {
        const string FixtureFolder = "AddressablesUsageTests";
        string _dir;
        AddressableAssetSettings _settings;

        [SetUp]
        public void CreateFolder()
        {
            _settings = AddressableAssetSettingsDefaultObject.Settings;
            if (_settings == null) Assert.Ignore("this project has no Addressables settings");
            _dir = EnsureScratchFolder(FixtureFolder);
        }

        [TearDown]
        public void DeleteFolder()
        {
            if (_settings == null) return;
            foreach (var guid in AssetDatabase.FindAssets("", new[] { _dir }).Append(AssetDatabase.AssetPathToGUID(_dir)))
                _settings.RemoveAssetEntry(guid);
            DeleteScratchFolder(FixtureFolder);
        }

        string Texture(string path)
        {
            AssetDatabase.CreateAsset(new Texture2D(4, 4), path);
            return path;
        }

        static string[] UnusedPaths(JObject result) =>
            ((JArray)result["unused"]).Select(u => u["path"]?.Value<string>()).ToArray();

        [Test]
        public void AnAddressableAsset_IsNotListed_UntilItStopsBeingAddressable()
        {
            var texture = Texture(_dir + "/Addressable.asset");
            var lonely = Texture(_dir + "/Lonely.asset");
            _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(texture), _settings.DefaultGroup);

            var result = ParseJson(AssetTools.FindUnused(searchFolder: _dir));
            CollectionAssert.DoesNotContain(UnusedPaths(result), texture, "it is loaded by its address");
            CollectionAssert.Contains(UnusedPaths(result), lonely);
            Assert.GreaterOrEqual(result["notListed"]?["addressable"]?.Value<int>() ?? 0, 1);
            Assert.IsNull(result["note"], "entries are read, so there is nothing to warn about");

            _settings.RemoveAssetEntry(AssetDatabase.AssetPathToGUID(texture));
            CollectionAssert.Contains(UnusedPaths(ParseJson(AssetTools.FindUnused(searchFolder: _dir))), texture,
                "read fresh: no longer addressable, so listed again");
        }

        [Test]
        public void AnAssetInAnAddressableFolder_IsNotListed()
        {
            AssetDatabase.CreateFolder(_dir, "Loaded");
            var texture = Texture(_dir + "/Loaded/InFolder.asset");
            _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(_dir + "/Loaded"), _settings.DefaultGroup);

            CollectionAssert.DoesNotContain(UnusedPaths(ParseJson(AssetTools.FindUnused(searchFolder: _dir))), texture,
                "an addressable folder makes everything in it addressable");
        }
    }
}
