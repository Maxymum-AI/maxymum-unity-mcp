// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class ScriptableObjectToolsTests : ToolTestBase
    {
        const string FixtureFolder = "ScriptableObjectToolsTests";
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

        string AssetPath() => _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + ".asset";

        [Test]
        public void Create_KnownType_PersistsAsset()
        {
            var path = AssetPath();
            var info = ParseJson(ScriptableObjectTools.Create("McpTestScriptableObject", path));

            Assert.AreEqual(path, info["path"].Value<string>());
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<McpTestScriptableObject>(path));
        }

        [Test]
        public void Create_UnknownType_ReturnsNotFound()
        {
            AssertError(
                ScriptableObjectTools.Create("NoSuchSOType_xyz", AssetPath()),
                "NotFound");
        }

        [Test]
        public void Create_NonScriptableObjectType_ReturnsInvalidArgument()
        {
            AssertError(
                ScriptableObjectTools.Create("UnityEngine.Transform", AssetPath()),
                "InvalidArgument");
        }

        [Test]
        public void Create_EmptyPath_ReturnsInvalidArgument()
        {
            AssertError(
                ScriptableObjectTools.Create("McpTestScriptableObject", ""),
                "InvalidArgument");
        }

        [Test]
        public void Create_AlreadyExists_ReturnsConflict()
        {
            var path = AssetPath();
            AssertSuccess(ScriptableObjectTools.Create("McpTestScriptableObject", path));

            var result = ScriptableObjectTools.Create("McpTestScriptableObject", path);
            AssertError(result, "Conflict");
            var body = JObject.Parse(Normalize(result).Content[0].Text);
            StringAssert.Contains("already exists", body["message"].Value<string>());
        }

        [Test]
        public void Get_OnExistingAsset_ReturnsProperties()
        {
            var path = AssetPath();
            AssertSuccess(ScriptableObjectTools.Create("McpTestScriptableObject", path));
            var so = AssetDatabase.LoadAssetAtPath<ScriptableObject>(path);

            var info = ParseJson(ScriptableObjectTools.Get(so));
            Assert.IsNotNull(info["properties"]);
            Assert.AreEqual(5, info["properties"]["health"].Value<int>());
        }

        [Test]
        public async Task Get_MissingAsset_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(ScriptableObjectTools).GetMethod(nameof(ScriptableObjectTools.Get)),
                new { scriptableObjectPath = "Assets/__no_such_so__.asset" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void SetProperty_HealthInt_PersistsValue()
        {
            var path = AssetPath();
            AssertSuccess(ScriptableObjectTools.Create("McpTestScriptableObject", path));
            var so = AssetDatabase.LoadAssetAtPath<ScriptableObject>(path);

            AssertSuccess(ScriptableObjectTools.SetProperty(so, "health", JToken.FromObject(99)));

            var asTyped = AssetDatabase.LoadAssetAtPath<McpTestScriptableObject>(path);
            Assert.AreEqual(99, asTyped.health);
        }

        [Test]
        public void SetProperty_UnknownProperty_ReturnsNotFound()
        {
            var path = AssetPath();
            AssertSuccess(ScriptableObjectTools.Create("McpTestScriptableObject", path));
            var so = AssetDatabase.LoadAssetAtPath<ScriptableObject>(path);
            AssertError(
                ScriptableObjectTools.SetProperty(so, "no_such_field_xyz", JToken.FromObject(1)),
                "NotFound");
        }

        [Test]
        public void FindByType_KnownType_FindsCreatedAsset()
        {
            var path = AssetPath();
            AssertSuccess(ScriptableObjectTools.Create("McpTestScriptableObject", path));
            AssetDatabase.SaveAssets();

            var arr = (JArray)ParseJson(ScriptableObjectTools.FindByType("McpTestScriptableObject", _scratchFolder))["assets"];

            bool found = false;
            foreach (var item in arr)
                if (item["path"].Value<string>() == path) { found = true; break; }
            Assert.IsTrue(found);
        }

        [Test]
        public void FindByType_UnknownType_ReturnsNotFound()
        {
            AssertError(
                ScriptableObjectTools.FindByType("NoSuchType_xyz"),
                "NotFound");
        }

        /// <summary>
        /// The result is an envelope, so a caller can tell a complete answer from a partial one.
        /// </summary>
        [Test]
        public void ListSubclasses_FindsTestType()
        {
            var result = ParseJson(ScriptableObjectTools.ListSubclasses("McpTestScriptable"));

            var types = result["types"] as JArray;
            Assert.IsNotNull(types, "the result no longer carries a 'types' array: " + result);

            bool found = false;
            foreach (var item in types)
                if (item["name"].Value<string>() == nameof(McpTestScriptableObject)) { found = true; break; }
            Assert.IsTrue(found);

            Assert.GreaterOrEqual(result["totalCount"]?.Value<int>() ?? 0, 1,
                "totalCount is what lets a caller tell a full page from the whole set.");
        }

        [Test]
        public void ListSubclasses_PagesAndReportsThatMoreExist()
        {
            var firstPage = ParseJson(ScriptableObjectTools.ListSubclasses(limit: 1));
            var total = firstPage["totalCount"]?.Value<int>() ?? 0;
            Assert.Greater(total, 1, "this project should have more than one ScriptableObject subclass.");

            Assert.AreEqual(1, (firstPage["types"] as JArray)?.Count, "limit was not honoured.");
            Assert.IsTrue(firstPage["truncated"]?.Value<bool>() ?? false,
                "truncated must say that more exist — a caller reading a full page as the complete "
                + "set is the failure this envelope prevents.");

            // Assembly order is not guaranteed, so without a stable sort paging could skip types.
            var second = ParseJson(ScriptableObjectTools.ListSubclasses(offset: 1, limit: 1));
            Assert.AreNotEqual((firstPage["types"] as JArray)[0]["fullName"]?.Value<string>(),
                               (second["types"] as JArray)[0]["fullName"]?.Value<string>(),
                "offset returned the same type as offset 0, so paging does not advance.");

            var firstAgain = ParseJson(ScriptableObjectTools.ListSubclasses(limit: 1));
            Assert.AreEqual((firstPage["types"] as JArray)[0]["fullName"]?.Value<string>(),
                            (firstAgain["types"] as JArray)[0]["fullName"]?.Value<string>(),
                "the same page returned different types on a second call — the order is not stable, "
                + "so walking the list would silently skip entries.");
        }

        // Through the dispatcher

        [Test]
        public async Task Get_ViaDispatcher_WithScriptableObjectPath_ReturnsProperties()
        {
            var path = AssetPath();
            AssertSuccess(ScriptableObjectTools.Create("McpTestScriptableObject", path));

            var result = await InvokeAsync(
                typeof(ScriptableObjectTools).GetMethod(nameof(ScriptableObjectTools.Get)),
                new { scriptableObjectPath = path });

            var info = ParseJson(result);
            Assert.IsNotNull(info["properties"]);
            Assert.AreEqual(5, info["properties"]["health"].Value<int>());
        }

        [Test]
        public async Task SetProperty_ViaDispatcher_WithScriptableObjectPath_PersistsValue()
        {
            var path = AssetPath();
            AssertSuccess(ScriptableObjectTools.Create("McpTestScriptableObject", path));

            var result = await InvokeAsync(
                typeof(ScriptableObjectTools).GetMethod(nameof(ScriptableObjectTools.SetProperty)),
                new { scriptableObjectPath = path, propertyPath = "health", value = 42 });

            AssertSuccess(result);
            var asTyped = AssetDatabase.LoadAssetAtPath<McpTestScriptableObject>(path);
            Assert.AreEqual(42, asTyped.health);
        }
    }
}
