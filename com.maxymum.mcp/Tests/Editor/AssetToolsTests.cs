// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class AssetToolsTests : ToolTestBase
    {
        const string FixtureFolder = "AssetToolsTests";
        string _scratchFolder;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            _scratchFolder = EnsureScratchFolder(FixtureFolder);
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            DeleteScratchFolder(FixtureFolder);
        }

        // Create a small text asset for tests that need a real file.
        string MakeTextAsset(string fileName, string content = "test")
        {
            var path = _scratchFolder + "/" + fileName;
            File.WriteAllText(path, content);
            AssetDatabase.ImportAsset(path);
            return path;
        }

        [Test]
        public void Find_WithTypeFilter_ReturnsPaginatedEnvelope()
        {
            // The project may hold no textures, so this checks only the envelope shape and page sizes.
            var info = ParseJson(AssetTools.Find("t:Texture2D"));
            Assert.IsNotNull(info["totalCount"]);
            Assert.IsNotNull(info["offset"]);
            Assert.IsNotNull(info["returned"]);
            Assert.IsNotNull(info["truncated"]);
            Assert.IsNotNull(info["items"]);

            var returned = info["returned"].Value<int>();
            var totalCount = info["totalCount"].Value<int>();
            Assert.LessOrEqual(returned, 200, "returned must not exceed the page limit");
            Assert.GreaterOrEqual(totalCount, returned, "totalCount must be at least the returned page size");
            Assert.AreEqual(returned, ((JArray)info["items"]).Count, "returned must match items length");
        }

        [Test]
        public void Find_OffsetBeyondTotal_ReturnsEmptyPageButRealTotal()
        {
            var info = ParseJson(AssetTools.Find("t:Texture2D", offset: 100000, limit: 10));
            Assert.AreEqual(0, info["returned"].Value<int>());
            Assert.AreEqual(0, ((JArray)info["items"]).Count);
            Assert.IsFalse(info["truncated"].Value<bool>());
        }

        [Test]
        public void GetInfo_MissingAsset_ReturnsNotFound()
        {
            AssertError(AssetTools.GetInfo("Assets/__no_such_asset_xyz__.txt"), "NotFound");
        }

        [Test]
        public void GetInfo_OnExistingAsset_ReturnsPathAndGuid()
        {
            var path = MakeTextAsset(TestContext.CurrentContext.Test.Name + ".txt");
            var info = ParseJson(AssetTools.GetInfo(path));
            Assert.AreEqual(path, info["path"].Value<string>());
            Assert.IsFalse(string.IsNullOrEmpty(info["guid"].Value<string>()));
        }

        [Test]
        public void CreateFolder_NewName_Succeeds()
        {
            AssertSuccess(AssetTools.CreateFolder(_scratchFolder, "subfolder_create"));
            Assert.IsTrue(AssetDatabase.IsValidFolder(_scratchFolder + "/subfolder_create"));
        }

        [Test]
        public void CreateFolder_MissingParent_CreatesTheChain()
        {
            var parent = _scratchFolder + "/missing_parent/deeper";
            AssertSuccess(AssetTools.CreateFolder(parent, "leaf"));
            Assert.IsTrue(AssetDatabase.IsValidFolder(parent + "/leaf"), "the folder and its missing parents were not created");
        }

        [Test]
        public void CreateFolder_OutsideAssets_WithAMissingParent_IsRefused()
        {
            AssertError(AssetTools.CreateFolder("NotAssets/__no_such_parent__", "x"), "InvalidArgument");
        }

        [Test]
        public void CreateFolder_AlreadyExists_ReturnsConflict()
        {
            AssertSuccess(AssetTools.CreateFolder(_scratchFolder, "dup_folder"));
            // The precheck refuses the second create.
            var result = AssetTools.CreateFolder(_scratchFolder, "dup_folder");
            AssertError(result, "Conflict");
            var body = JObject.Parse(Normalize(result).Content[0].Text);
            StringAssert.Contains("already exists", body["message"].Value<string>(),
                "Conflict message must say the target already exists so the AI knows it tried to create a duplicate.");
        }

        [Test]
        public async System.Threading.Tasks.Task CreateFolder_AlreadyExists_DispatcherShortCircuitsBeforeMainHandler()
        {
            // Runs through the dispatcher, so it checks the precheck is wired in, not only the tool body.
            AssetTools.CreateFolder(_scratchFolder, "dispatcher_dup");

            var method = typeof(AssetTools).GetMethod(nameof(AssetTools.CreateFolder));
            var args = new JObject
            {
                ["parentFolder"] = _scratchFolder,
                ["folderName"] = "dispatcher_dup",
            };
            var result = await InvokeAsync(method, args);

            Assert.IsTrue(result.IsError);
            var body = JObject.Parse(result.Content[0].Text);
            Assert.AreEqual("Conflict", body["kind"].Value<string>());
        }

        [Test]
        public void Rename_ExistingAsset_Succeeds()
        {
            var path = MakeTextAsset("rename_me.txt");
            AssertSuccess(AssetTools.Rename(path, "renamed"));
            Assert.IsNull(AssetDatabase.LoadMainAssetAtPath(path));
            Assert.IsNotNull(AssetDatabase.LoadMainAssetAtPath(_scratchFolder + "/renamed.txt"));
        }

        [Test]
        public void Move_ToExistingFolder_Succeeds()
        {
            var path = MakeTextAsset("to_move.txt");
            AssetDatabase.CreateFolder(_scratchFolder, "moveDest");
            var dest = _scratchFolder + "/moveDest/moved.txt";

            AssertSuccess(AssetTools.Move(path, dest));
            Assert.IsNotNull(AssetDatabase.LoadMainAssetAtPath(dest));
        }

        [Test]
        public void Copy_ToNewPath_Succeeds()
        {
            var path = MakeTextAsset("to_copy.txt");
            var dest = _scratchFolder + "/copied.txt";

            AssertSuccess(AssetTools.Copy(path, dest));
            Assert.IsNotNull(AssetDatabase.LoadMainAssetAtPath(dest));
        }

        // CopyAsset replaces the asset at the destination and gives it a new GUID, which breaks
        // every reference to it.
        [Test]
        public void Copy_OntoAnExistingAsset_RefusesAndLeavesItUntouched()
        {
            var source = MakeTextAsset("copy_src.txt", "source");
            var dest = MakeTextAsset("copy_occupied.txt", "keep me");
            var guidBefore = AssetDatabase.AssetPathToGUID(dest);

            AssertError(AssetTools.Copy(source, dest), "Conflict");

            Assert.AreEqual(guidBefore, AssetDatabase.AssetPathToGUID(dest), "the destination's GUID changed");
            Assert.AreEqual("keep me", File.ReadAllText(dest), "the destination was overwritten");
        }

        [Test]
        public void Copy_OntoAnExistingAsset_IsRefusedByThePrecheckBeforeApproval()
        {
            var source = MakeTextAsset("copy_src_pre.txt");
            var dest = MakeTextAsset("copy_occupied_pre.txt");
            var precheck = typeof(AssetTools).GetMethod("CopyPrecheck",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.IsNotNull(precheck, "asset_copy declares Precheck = nameof(CopyPrecheck)");
            AssertError(precheck.Invoke(null, new object[] { source, dest }), "Conflict");
            Assert.IsNull(precheck.Invoke(null, new object[] { source, _scratchFolder + "/copy_free.txt" }));
        }

        [Test]
        public void Find_RejectsANegativeOffsetAndAZeroLimit()
        {
            AssertError(AssetTools.Find("t:TextAsset", offset: -1), "InvalidArgument");
            AssertError(AssetTools.Find("t:TextAsset", limit: 0), "InvalidArgument");
            AssertSuccess(AssetTools.Find("t:TextAsset", offset: 0, limit: 1));
        }

        [Test]
        public void GetLabels_MissingAsset_ReturnsNotFound()
        {
            AssertError(AssetTools.GetLabels("Assets/__no_such_xyz__.txt"), "NotFound");
        }

        [Test]
        public void SetGetLabels_RoundTripsLabels()
        {
            var path = MakeTextAsset("labels.txt");
            AssertSuccess(AssetTools.SetLabels(path, new[] { "alpha", "beta" }));

            var arr = ParseJsonArray(AssetTools.GetLabels(path));
            Assert.AreEqual(2, arr.Count);
        }

        [Test]
        public void ListFolder_OurScratchFolder_ReturnsAPage()
        {
            Assert.IsNotNull(ParseJson(AssetTools.ListFolder(_scratchFolder))["items"]);
        }

        [Test]
        public void ListFolder_ListsEveryDirectChildOfABigFolder()
        {
            // URP has thousands of assets below its root, so a capped recursive search would drop children.
            const string folder = "Packages/com.unity.render-pipelines.universal";
            if (!AssetDatabase.IsValidFolder(folder)) Assert.Ignore("URP is not installed in this project");
            var listed = ListedPaths(AssetTools.ListFolder(folder));
            foreach (var sub in AssetDatabase.GetSubFolders(folder))
                CollectionAssert.Contains(listed, sub, "a direct subfolder is missing from the listing");
        }

        // Read the listed paths from a bare array or a paged envelope.
        static System.Collections.Generic.List<string> ListedPaths(object result)
        {
            var text = ResultText(result);
            JToken token;
            var trimmed = text.TrimStart();
            if (trimmed.StartsWith("{") || trimmed.StartsWith("[")) token = JToken.Parse(text);
            else Assert.IsTrue(Maxymum.Mcp.Core.Serialization.ToonReader.TryRead(text, out token), text);
            var items = token as JArray ?? (JArray)token["items"];
            var paths = new System.Collections.Generic.List<string>();
            foreach (var item in items) paths.Add(item["path"].Value<string>());
            return paths;
        }

        [Test]
        public void GetDependencies_OnTextAsset_ReturnsAPage()
        {
            var path = MakeTextAsset("dep.txt");
            Assert.IsInstanceOf<JArray>(ParseJson(AssetTools.GetDependencies(path, recursive: false))["dependencies"]);
        }

        // Awaited, because Refresh can wait on the main thread and .Result would block it.
        [Test]
        public async System.Threading.Tasks.Task Refresh_ReturnsSuccess()
        {
            AssertSuccess(await AssetTools.Refresh());
        }

        [Test]
        public void Import_ReturnsSuccess()
        {
            var path = MakeTextAsset("reimport.txt");
            AssertSuccess(AssetTools.Import(path));
        }

        [Test]
        public void GetReverseDependencies_MissingAsset_ReturnsNotFound()
        {
            AssertError(
                AssetTools.GetReverseDependencies("Assets/__no_such_xyz__.txt"),
                "NotFound");
        }

        [Test]
        public void GetDependencyTree_MissingAsset_ReturnsNotFound()
        {
            AssertError(
                AssetTools.GetDependencyTree("Assets/__no_such_xyz__.txt"),
                "NotFound");
        }

        [Test]
        public void GetReferencesInScene_MissingAsset_ReturnsNotFound()
        {
            AssertError(
                AssetTools.GetReferencesInScene("Assets/__no_such_xyz__.txt"),
                "NotFound");
        }

        [Test]
        public void Validate_OnScratchFolder_ReturnsIssueCount()
        {
            var info = ParseJson(AssetTools.Validate(_scratchFolder));
            Assert.IsNotNull(info["issueCount"]);
            Assert.IsNotNull(info["issues"]);
        }

        [Test]
        public void FindMissingReferences_ReturnsCountAndResults()
        {
            var info = ParseJson(AssetTools.FindMissingReferences(_scratchFolder, includeOpenScenes: false));
            Assert.IsNotNull(info["count"]);
            Assert.IsNotNull(info["results"]);
        }
    }
}
