// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Maxymum.Mcp.Tools;
using NUnit.Framework;
using UnityEditor;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Tests that writing an asset at a path creates the missing folders.</summary>
    [TestFixture]
    [NoAutoStaticsCleanup]
    public partial class AssetFoldersTests : ToolTestBase
    {
        private const string FixtureFolder = "AssetFoldersTests";
        private string _scratch;

        [SetUp]
        public override void SetUp()
        {
            base.SetUp();
            _scratch = EnsureScratchFolder(FixtureFolder);
        }

        [TearDown]
        public override void TearDown()
        {
            DeleteScratchFolder(FixtureFolder);
            base.TearDown();
        }

        [Test]
        public void AMissingChainIsCreatedAndASecondCallChangesNothing()
        {
            var asset = _scratch + "/a/b/c/Thing.asset";
            Assert.IsNull(AssetFolders.EnsureParentFolder(asset));
            Assert.IsTrue(AssetDatabase.IsValidFolder(_scratch + "/a/b/c"), "the chain was not created");

            Assert.IsNull(AssetFolders.EnsureParentFolder(asset), "a second call failed on folders that exist");
            Assert.AreEqual(1, AssetDatabase.GetSubFolders(_scratch).Length,
                "a second call created a duplicate folder: " + string.Join(", ", AssetDatabase.GetSubFolders(_scratch)));
        }

        [Test]
        public void OnlyAssetsFoldersAreCreatedAndTraversalIsRefused()
        {
            AssertError(AssetFolders.EnsureParentFolder("Packages/__no_such_pkg__/x.asset"), "InvalidArgument");
            AssertError(AssetFolders.EnsureParentFolder(_scratch + "/../escape/x.asset"), "InvalidArgument");
            Assert.IsNull(AssetFolders.EnsureParentFolder("NoFolder.asset"), "a bare name is the caller's to validate");
        }

        [Test]
        public void AssetCreatingToolsSucceedIntoAMissingFolder()
        {
            var mat = _scratch + "/new/Mats/Red.mat";
            AssertSuccess(MaterialTools.Create(mat, "Standard"));
            Assert.IsNotNull(AssetDatabase.LoadMainAssetAtPath(mat), "material_create reported success but no material exists");

            var ctrl = _scratch + "/new/Anim/Deep/Hero.controller";
            AssertSuccess(AnimationTools.CreateController(ctrl));
            Assert.IsNotNull(AssetDatabase.LoadMainAssetAtPath(ctrl), "animation_create_controller wrote nothing");

            var copy = _scratch + "/copies/elsewhere/Red.mat";
            AssertSuccess(AssetTools.Copy(mat, copy));
            Assert.IsNotNull(AssetDatabase.LoadMainAssetAtPath(copy), "asset_copy into a missing folder wrote nothing");
        }

        // Guard over every asset writing call site

        private static readonly string[] Writers =
        {
            "AssetDatabase.CreateAsset(", "SaveAsPrefabAssetAndConnect(", "SaveAsPrefabAsset(",
            "CreateAnimatorControllerAtPath(", "AssetDatabase.MoveAsset(", "AssetDatabase.CopyAsset(",
        };

        private static readonly string[] FolderGuards =
        {
            "EnsureParentFolder(", "CreateFolder(", "CreateDirectory(", "EnsureDirFor(",
        };

        /// <summary>Sites that write to a path which is known to exist, each with its reason.</summary>
        private static readonly Dictionary<string, string> Exempt = new Dictionary<string, string>
        {
            ["PrefabTools.cs|SaveAsPrefabAsset(stage.prefabContentsRoot"] =
                "saves an open prefab stage back to the path it was opened from",
        };

        private static readonly Regex MethodStart = new Regex(
            @"^\s*(public|internal|private|protected)\s+(static\s+)?(async\s+)?[\w<>\[\],\.\s\?]+\s+\w+\s*\(",
            RegexOptions.Compiled);

        /// <summary>
        /// Every call that writes an asset at a path must, earlier in the same method, make sure the
        /// folder exists. Derived from the source so a new write site cannot be added without it.
        /// </summary>
        [Test]
        public void EveryAssetWriteEnsuresItsFolderFirst()
        {
            var root = SceneOnlyToolTests.FindToolsRoot();
            Assert.IsNotNull(root, "package sources not locatable — a skip here would read as a pass");

            var checkedSites = 0;
            var unguarded = new List<string>();
            foreach (var file in Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                var name = Path.GetFileName(file);
                if (name == "AssetFolders.cs") continue;
                var lines = TestSourceCache.Text(file).Split('\n');
                for (var i = 0; i < lines.Length; i++)
                {
                    var line = lines[i];
                    var trimmed = line.TrimStart();
                    if (trimmed.StartsWith("//") || trimmed.StartsWith("*")) continue;
                    var writer = Writers.FirstOrDefault(w => line.Contains(w));
                    if (writer == null) continue;
                    // "SaveAsPrefabAsset(" also matches inside "SaveAsPrefabAssetAndConnect(".
                    if (writer == "SaveAsPrefabAsset(" && line.Contains("SaveAsPrefabAssetAndConnect(")) continue;

                    if (Exempt.Keys.Any(k => k.StartsWith(name + "|") && line.Contains(k.Substring(name.Length + 1))))
                        continue;

                    checkedSites++;
                    var start = i;
                    while (start > 0 && !MethodStart.IsMatch(lines[start])) start--;
                    var before = string.Join("\n", lines.Skip(start).Take(i - start));
                    if (!FolderGuards.Any(g => before.Contains(g)))
                        unguarded.Add($"{name}:{i + 1}  {trimmed.Trim()}");
                }
            }

            Assert.GreaterOrEqual(checkedSites, 15, "found almost no asset-writing sites — the scan is broken");
            CollectionAssert.IsEmpty(unguarded,
                "these write an asset at a caller-supplied path without creating a missing folder first, so "
                + "they fail with a raw Unity exception and no hint (call AssetFolders.EnsureParentFolder):\n"
                + string.Join("\n", unguarded));
        }
    }
}
