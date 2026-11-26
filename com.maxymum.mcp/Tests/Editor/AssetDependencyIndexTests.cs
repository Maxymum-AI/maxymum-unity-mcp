// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Tests that the dependency index answers like a full scan however the project changed since the last query. It hears no import events, so every change here is made without one. Real assets, because only Unity's own hash shows whether it moves.</summary>
    [TestFixture]
    public class AssetDependencyIndexTests : ToolTestBase
    {
        const string FixtureFolder = "AssetDependencyIndexTests";
        static IReadOnlyList<string> AssetsRoot => new[] { "Assets" };
        string _dir, _t1, _t2, _m, _file;

        [SetUp]
        public void CreateAssets()
        {
            // Keep this test's index file apart from the editor's.
            _file = Path.Combine(Path.GetTempPath(), "MaxymumIndexTest-" + Guid.NewGuid().ToString("N") + ".bin");
            AssetDependencyIndex.FilePathOverrideForTests = _file;
            AssetDependencyIndex.ResetForTests();
            _dir = EnsureScratchFolder(FixtureFolder);
            _t1 = _dir + "/T1.asset";
            _t2 = _dir + "/T2.asset";
            _m = _dir + "/M.mat";
            AssetDatabase.CreateAsset(new Texture2D(4, 4), _t1);
            AssetDatabase.CreateAsset(new Texture2D(4, 4), _t2);
            var mat = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"))
            {
                mainTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(_t1),
            };
            AssetDatabase.CreateAsset(mat, _m);
            AssetDatabase.SaveAssets();
        }

        [TearDown]
        public void DeleteAssets()
        {
            AssetDependencyIndex.ValidateHookForTests = null;
            DeleteScratchFolder(FixtureFolder);
            AssetDependencyIndex.ResetForTests();
            AssetDependencyIndex.FilePathOverrideForTests = null;
            if (File.Exists(_file)) File.Delete(_file);
        }

        /// <summary>Simulate a domain reload by saving the index and clearing its statics.</summary>
        static void Reload()
        {
            AssetDependencyIndex.Save();
            AssetDependencyIndex.ResetForTests();
        }

        [Test]
        public void TheIndex_SurvivesAReload_AndReadsNothingAgain()
        {
            Referrers(_t1);
            Reload();
            Assert.IsTrue(File.Exists(_file), "saved before the reload");

            CollectionAssert.AreEqual(new[] { _m }, Referrers(_t1));
            Assert.AreEqual(0, AssetDependencyIndex.LastPass.Recomputed, "loaded, then checked: nothing had changed");
            Assert.Greater(AssetDependencyIndex.LastPass.Checked, 2);
        }

        [Test]
        public void AChangeMadeWhileTheIndexWasOnDisk_IsSeen()
        {
            Referrers(_t1);
            Reload();
            var mat = AssetDatabase.LoadAssetAtPath<Material>(_m);
            mat.mainTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(_t2);
            Save(mat);

            CollectionAssert.IsEmpty(Referrers(_t1));
            Assert.AreEqual(1, AssetDependencyIndex.LastPass.Recomputed, "only the material's hash moved");
            CollectionAssert.AreEqual(new[] { _m }, Referrers(_t2));
        }

        /// <summary>The GUIDs seen are saved with the entries, so a returning asset is caught after a reload too.</summary>
        [Test]
        public void AnAssetThatCameBackWhileTheIndexWasOnDisk_IsSeen()
        {
            Referrers(_t1);
            var stash = Path.Combine(Path.GetTempPath(), "MaxymumIndexTest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stash);
            try
            {
                File.Copy(_t1, Path.Combine(stash, "T1.asset"));
                File.Copy(_t1 + ".meta", Path.Combine(stash, "T1.asset.meta"));
                AssetDatabase.DeleteAsset(_t1);
                var mat = AssetDatabase.LoadAssetAtPath<Material>(_m);
                mat.color = Color.red;
                Save(mat);
                CollectionAssert.IsEmpty(Referrers(_t2), "read again while its texture is missing");
                Reload();

                File.Copy(Path.Combine(stash, "T1.asset"), _t1);
                File.Copy(Path.Combine(stash, "T1.asset.meta"), _t1 + ".meta");
                AssetDatabase.ImportAsset(_t1, ImportAssetOptions.ForceSynchronousImport);
                CollectionAssert.Contains(AssetDatabase.GetDependencies(_m, false), _t1, "precondition: Unity sees the reference again");

                CollectionAssert.AreEqual(new[] { _m }, Referrers(_t1));
            }
            finally { Directory.Delete(stash, true); }
        }

        [Test]
        public void AnUnreadableFile_IsABuildFromNothing()
        {
            Referrers(_t1);
            Reload();
            File.WriteAllBytes(_file, new byte[] { 1, 0, 0, 0, 7, 7 });

            CollectionAssert.AreEqual(new[] { _m }, Referrers(_t1));
            Assert.Greater(AssetDependencyIndex.LastPass.Recomputed, 2, "nothing from the file was trusted");
        }

        static List<string> Referrers(string path) => AssetDependencyIndex.ReferrersOf(new[] { path }, AssetsRoot);

        static void Save(Material mat)
        {
            EditorUtility.SetDirty(mat);
            AssetDatabase.SaveAssets();
        }

        [Test]
        public void TheFirstQuery_BuildsTheIndex_AndFindsTheReferrer()
        {
            CollectionAssert.AreEqual(new[] { _m }, Referrers(_t1));
            Assert.Greater(AssetDependencyIndex.LastPass.Recomputed, 2, "a first query reads every asset under the roots");
        }

        [Test]
        public void ASecondQuery_ReadsNothingAgain_WhenNothingChanged()
        {
            Referrers(_t1);
            CollectionAssert.AreEqual(new[] { _m }, Referrers(_t1));
            Assert.AreEqual(0, AssetDependencyIndex.LastPass.Recomputed);
            Assert.Greater(AssetDependencyIndex.LastPass.Checked, 2, "but every entry was checked");
        }

        [Test]
        public void AReferenceChangedBehindItsBack_IsSeen_AndOnlyThatAssetIsReadAgain()
        {
            Referrers(_t1);
            var mat = AssetDatabase.LoadAssetAtPath<Material>(_m);
            mat.mainTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(_t2);
            Save(mat);

            CollectionAssert.IsEmpty(Referrers(_t1));
            Assert.AreEqual(1, AssetDependencyIndex.LastPass.Recomputed, "only the material's hash moved");
            CollectionAssert.AreEqual(new[] { _m }, Referrers(_t2));
        }

        /// <summary>
        /// Moving an asset changes neither its own dependency hash nor its referrers', so
        /// an index holding paths would answer with the old one. It holds GUIDs and asks Unity for
        /// the path at query time.
        /// </summary>
        [Test]
        public void MovedAssets_AreReportedWhereTheyAreNow()
        {
            Referrers(_t1);
            AssetDatabase.CreateFolder(_dir, "Moved");
            Assert.IsEmpty(AssetDatabase.MoveAsset(_m, _dir + "/Moved/M.mat"));
            Assert.IsEmpty(AssetDatabase.MoveAsset(_t1, _dir + "/Moved/T1.asset"));

            CollectionAssert.AreEqual(new[] { _dir + "/Moved/M.mat" }, Referrers(_dir + "/Moved/T1.asset"));
        }

        [Test]
        public void ADeletedReferrer_IsDropped()
        {
            Referrers(_t1);
            AssetDatabase.DeleteAsset(_m);

            CollectionAssert.IsEmpty(Referrers(_t1));
            Assert.GreaterOrEqual(AssetDependencyIndex.LastPass.Removed, 1);
        }

        /// <summary>A missing asset drops out of its referrer's dependencies, and its return under the same GUID leaves the referrer's hash unchanged. A version control checkout does this, so a new GUID makes every older entry suspect.</summary>
        [Test]
        public void AnAssetThatVanishesAndComesBack_IsSeenAgain()
        {
            CollectionAssert.AreEqual(new[] { _m }, Referrers(_t1));
            var stash = Path.Combine(Path.GetTempPath(), "MaxymumIndexTest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stash);
            try
            {
                File.Copy(_t1, Path.Combine(stash, "T1.asset"));
                File.Copy(_t1 + ".meta", Path.Combine(stash, "T1.asset.meta"));
                var guid = AssetDatabase.AssetPathToGUID(_t1);
                AssetDatabase.DeleteAsset(_t1);

                // The material changes while its texture is gone, so the index rereads it without the texture.
                var mat = AssetDatabase.LoadAssetAtPath<Material>(_m);
                mat.color = Color.red;
                Save(mat);
                CollectionAssert.IsEmpty(Referrers(_t2));
                Assert.GreaterOrEqual(AssetDependencyIndex.LastPass.Recomputed, 1, "the material was read again while its texture was missing");

                File.Copy(Path.Combine(stash, "T1.asset"), _t1);
                File.Copy(Path.Combine(stash, "T1.asset.meta"), _t1 + ".meta");
                AssetDatabase.ImportAsset(_t1, ImportAssetOptions.ForceSynchronousImport);
                Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(_t1), "precondition: the same asset came back");
                CollectionAssert.Contains(AssetDatabase.GetDependencies(_m, false), _t1, "precondition: Unity sees the reference again");

                CollectionAssert.AreEqual(new[] { _m }, Referrers(_t1));
            }
            finally { Directory.Delete(stash, true); }
        }

        /// <summary>Compare the index with a full GetDependencies pass over the same roots.</summary>
        [Test]
        public void TheIndex_AgreesWithAFullScan_BeforeAndAfterItIsCached()
        {
            var roots = AssetDependencyIndex.ProjectRoots();
            var expected = new HashSet<(string, string)>();
            foreach (var path in AssetDatabase.GetAllAssetPaths())
            {
                if (!roots.Any(r => McpPaths.IsUnderAssetFolder(path, r))) continue;
                foreach (var dep in AssetDatabase.GetDependencies(path, false))
                    if (dep != path) expected.Add((path, dep));
            }
            // The package's own assets reference nothing, so the material this fixture made is the one
            // edge every host project has.
            CollectionAssert.Contains(expected, (_m, _t1), "the full scan missed the fixture's material, so it compares nothing");

            for (var pass = 0; pass < 2; pass++)
            {
                var actual = new HashSet<(string, string)>(AssetDependencyIndex.Edges(roots));
                var missing = expected.Except(actual).Take(5).ToList();
                var extra = actual.Except(expected).Take(5).ToList();
                Assert.IsEmpty(missing, $"pass {pass}: edges a full scan finds and the index does not");
                Assert.IsEmpty(extra, $"pass {pass}: edges the index reports that a full scan does not");
            }
            Assert.AreEqual(0, AssetDependencyIndex.LastPass.Recomputed, "the second pass came from the index");
        }

        [Test]
        public void AFailedCheck_StartsAgainFromNothing_AndStillAnswers()
        {
            Referrers(_t1);
            var calls = 0;
            AssetDependencyIndex.ValidateHookForTests = () =>
            {
                if (calls++ == 0) throw new InvalidOperationException("simulated failure mid-check");
            };
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            try { CollectionAssert.AreEqual(new[] { _m }, Referrers(_t1)); }
            finally { UnityEngine.TestTools.LogAssert.ignoreFailingMessages = false; }
            Assert.IsTrue(AssetDependencyIndex.LastPass.Recovered);
            Assert.Greater(AssetDependencyIndex.LastPass.Recomputed, 2, "nothing from before the failure was trusted");
        }

        [Test]
        public void TheProjectRoots_AreAssetsAndTheEditablePackages()
        {
            var roots = AssetDependencyIndex.ProjectRoots();
            CollectionAssert.Contains(roots, "Assets");
            CollectionAssert.Contains(roots, "Packages/com.maxymum.mcp");
            CollectionAssert.DoesNotContain(roots, "Packages/com.unity.test-framework");
        }

        /// <summary>The roots are matched through McpPaths, at a segment boundary and ignoring case.</summary>
        [Test]
        public void AFolderRoot_HoldsItsOwnAssetsAndNoSiblingsWithTheSamePrefix()
        {
            Assert.IsTrue(McpPaths.IsUnderAssetFolder("Assets/Art/x.png", "Assets/Art"));
            Assert.IsTrue(McpPaths.IsUnderAssetFolder("Assets/Art/x.png", "Assets/Art/"), "a trailing slash changes nothing");
            Assert.IsTrue(McpPaths.IsUnderAssetFolder("Assets/Art", "Assets/Art"), "the folder itself is inside");
            Assert.IsTrue(McpPaths.IsUnderAssetFolder("Assets/Art/x.png", "assets/art"), "the AssetDatabase ignores case, so does this");
            Assert.IsFalse(McpPaths.IsUnderAssetFolder("Assets/ArtBackup/x.png", "Assets/Art"), "a sibling with the same prefix");
            Assert.IsFalse(McpPaths.IsUnderAssetFolder("Assets", "Assets/Art"));
        }

        [Test]
        public void ReferencedFrom_HoldsWhatTheRootsReference()
        {
            var referenced = AssetDependencyIndex.ReferencedFrom(AssetsRoot);
            CollectionAssert.Contains(referenced, _t1);
            CollectionAssert.DoesNotContain(referenced, _t2);
            CollectionAssert.DoesNotContain(referenced, _m);
        }
    }
}
