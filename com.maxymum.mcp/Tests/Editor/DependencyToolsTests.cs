// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using System.Linq;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class DependencyToolsTests : ToolTestBase
    {
        const string FixtureFolder = "DependencyToolsTests";
        string _scratchFolder;

        // Found by AssetDatabase search, so it works under Packages or embedded under Assets.
        string _playerScriptPath;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            _scratchFolder = EnsureScratchFolder(FixtureFolder);
            _playerScriptPath = FindFixtureScript("McpDepTestPlayer");
            Assert.IsFalse(string.IsNullOrEmpty(_playerScriptPath),
                "McpDepTestPlayer.cs fixture not found via AssetDatabase. Did the file get imported?");
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            DeleteScratchFolder(FixtureFolder);
        }

        // Declarers

        [Test]
        public void Declarers_FieldOfTarget_FindsIt()
        {
            var info = ParseJson(DependencyTools.Declarers("McpDepTestPlayer"));
            var results = (JArray)info["results"];
            Assert.IsTrue(results.Any(r =>
                r["owner"].Value<string>() == "McpDepTestInventory" &&
                r["member"].Value<string>() == "playerRef" &&
                r["kind"].Value<string>() == "field"));
        }

        [Test]
        public void Declarers_PropertyOfTarget_FindsIt_WhenIncludePropertiesTrue()
        {
            var info = ParseJson(DependencyTools.Declarers("McpDepTestPlayer", includeProperties: true));
            var results = (JArray)info["results"];
            Assert.IsTrue(results.Any(r =>
                r["owner"].Value<string>() == "McpDepTestInventory" &&
                r["member"].Value<string>() == "ActivePlayer" &&
                r["kind"].Value<string>() == "property"));
        }

        [Test]
        public void Declarers_PropertyOfTarget_Excluded_WhenIncludePropertiesFalse()
        {
            var info = ParseJson(DependencyTools.Declarers("McpDepTestPlayer", includeProperties: false));
            var results = (JArray)info["results"];
            Assert.IsTrue(results.Any(r => r["member"].Value<string>() == "playerRef"));
            Assert.IsFalse(results.Any(r =>
                r["member"].Value<string>() == "ActivePlayer" &&
                r["kind"].Value<string>() == "property"));
        }

        [Test]
        public void Declarers_GenericArgument_FindsRosterField()
        {
            var info = ParseJson(DependencyTools.Declarers("McpDepTestPlayer"));
            var results = (JArray)info["results"];
            Assert.IsTrue(results.Any(r => r["member"].Value<string>() == "roster"),
                "Generic-argument declarer 'roster' was not surfaced.");
        }

        [Test]
        public void Declarers_ExcludesUnityTypesByDefault()
        {
            var info = ParseJson(DependencyTools.Declarers("UnityEngine.Transform"));
            var results = (JArray)info["results"];
            foreach (var r in results)
            {
                var asm = r["ownerAssembly"]?.Value<string>() ?? "";
                Assert.IsFalse(asm == "UnityEngine" || asm.StartsWith("UnityEngine."),
                    $"Unity owner leaked through: {asm}/{r["owner"]}");
            }
        }

        [Test]
        public void Declarers_IncludesUnityTypes_WhenFlagged()
        {
            var results = AllPages(offset => DependencyTools.Declarers("UnityEngine.Transform", includeUnityTypes: true, offset: offset, limit: 1000));
            Assert.IsTrue(results.Any(r =>
            {
                var asm = r["ownerAssembly"]?.Value<string>() ?? "";
                return asm == "UnityEngine" || asm.StartsWith("UnityEngine.");
            }), "Expected at least one UnityEngine.* declarer for Transform when includeUnityTypes is true.");
        }

        [Test]
        public void Declarers_UnknownType_ReturnsNotFound()
        {
            AssertError(DependencyTools.Declarers("__NoSuchType_xyz123__"), "NotFound");
        }

        [Test]
        public void Declarers_LimitPagesAndSetsTruncated()
        {
            var info = ParseJson(DependencyTools.Declarers("McpDepTestPlayer", limit: 1));
            Assert.AreEqual(1, ((JArray)info["results"]).Count);
            Assert.IsTrue(info["truncated"].Value<bool>(),
                "truncated should be true when more results exist than the page holds.");
        }

        // Join every page of a paged result.
        static JArray AllPages(System.Func<int, object> call)
        {
            var all = new JArray();
            for (int offset = 0; ; )
            {
                var page = ParseJson(call(offset));
                var rows = (JArray)page["results"];
                foreach (var row in rows) all.Add(row);
                offset += rows.Count;
                if (!page["truncated"].Value<bool>() || rows.Count == 0) return all;
            }
        }

        // Usages

        [Test]
        public void Usages_MethodParameter_FindsIt()
        {
            var info = ParseJson(DependencyTools.Usages("McpDepTestPlayer"));
            var results = (JArray)info["results"];
            Assert.IsTrue(results.Any(r =>
                r["owner"].Value<string>() == "McpDepTestSpawner" &&
                r["method"].Value<string>() == "Spawn" &&
                r["kind"].Value<string>() == "parameter" &&
                r["paramName"].Value<string>() == "template"));
        }

        [Test]
        public void Usages_MethodReturn_FindsIt()
        {
            var info = ParseJson(DependencyTools.Usages("McpDepTestPlayer"));
            var results = (JArray)info["results"];
            Assert.IsTrue(results.Any(r =>
                r["owner"].Value<string>() == "McpDepTestSpawner" &&
                r["method"].Value<string>() == "Spawn" &&
                r["kind"].Value<string>() == "return"));
        }

        [Test]
        public void Usages_VoidMethod_NotSurfaced()
        {
            // NoOp returns void, so it is never a usage of the type.
            var info = ParseJson(DependencyTools.Usages("McpDepTestPlayer"));
            var results = (JArray)info["results"];
            Assert.IsFalse(results.Any(r =>
                r["owner"].Value<string>() == "McpDepTestSpawner" &&
                r["method"].Value<string>() == "NoOp"));
        }

        [Test]
        public void Usages_ExcludesUnityTypesByDefault()
        {
            var info = ParseJson(DependencyTools.Usages("UnityEngine.Transform"));
            var results = (JArray)info["results"];
            foreach (var r in results)
            {
                var asm = r["ownerAssembly"]?.Value<string>() ?? "";
                Assert.IsFalse(asm == "UnityEngine" || asm.StartsWith("UnityEngine."),
                    $"Unity owner leaked through: {asm}/{r["owner"]}");
            }
        }

        [Test]
        public void Usages_IncludesUnityTypes_WhenFlagged()
        {
            var results = AllPages(offset => DependencyTools.Usages("UnityEngine.Transform", includeUnityTypes: true, offset: offset, limit: 1000));
            Assert.IsTrue(results.Any(r =>
            {
                var asm = r["ownerAssembly"]?.Value<string>() ?? "";
                return asm == "UnityEngine" || asm.StartsWith("UnityEngine.");
            }), "Expected at least one UnityEngine.* usage for Transform when includeUnityTypes is true.");
        }

        [Test]
        public void Usages_UnknownType_ReturnsNotFound()
        {
            AssertError(DependencyTools.Usages("__NoSuchType_xyz123__"), "NotFound");
        }

        // TypesForScript

        [Test]
        public void TypesForScript_KnownFixtureScript_ReturnsClass()
        {
            var info = ParseJson(DependencyTools.TypesForScript(_playerScriptPath));
            var types = (JArray)info["types"];
            Assert.AreEqual(1, types.Count);
            Assert.AreEqual("McpDepTestPlayer", types[0]["name"].Value<string>());
            Assert.AreEqual("class", types[0]["kind"].Value<string>());
        }

        [Test]
        public void TypesForScript_AssetNotFound_ReturnsNotFound()
        {
            AssertError(DependencyTools.TypesForScript("Assets/__no_such_script_xyz__.cs"), "NotFound");
        }

        [Test]
        public void TypesForScript_EmptyPath_ReturnsInvalidArgument()
        {
            AssertError(DependencyTools.TypesForScript(""), "InvalidArgument");
        }

        [Test]
        public void TypesForScript_NonScriptAsset_ReturnsEmptyWithHint()
        {
            var txtPath = _scratchFolder + "/not_a_script.txt";
            File.WriteAllText(txtPath, "not a script");
            AssetDatabase.ImportAsset(txtPath);

            var info = ParseJson(DependencyTools.TypesForScript(txtPath));
            Assert.AreEqual(0, ((JArray)info["types"]).Count);
            Assert.IsFalse(string.IsNullOrEmpty(info["hint"].Value<string>()));
        }

        // A .cs file reaches the hint path only when Unity finds no class in it, and a test must not create scripts. The non script test above covers the hint.

        // Impact

        [Test]
        public void Impact_ScriptAsset_HasCodeAndAssetEdges()
        {
            var info = ParseJson(DependencyTools.Impact(_playerScriptPath, maxResults: 1000));

            Assert.IsNotNull(info["type"]);
            Assert.AreEqual("McpDepTestPlayer", info["type"].Value<string>());

            var code = (JObject)info["codeEdges"];
            Assert.IsNotNull(code, "codeEdges should be present for a script asset.");

            var subtypes = (JArray)code["subtypes"];
            Assert.IsTrue(subtypes.Any(s => s["type"].Value<string>() == "McpDepTestSpecialPlayer"),
                "McpDepTestSpecialPlayer was not surfaced as a subtype.");

            var declarers = (JArray)code["declarers"];
            Assert.IsTrue(declarers.Any(d =>
                d["owner"].Value<string>() == "McpDepTestInventory" &&
                d["member"].Value<string>() == "playerRef"));

            var usages = (JArray)code["usages"];
            Assert.IsTrue(usages.Any(u =>
                u["owner"].Value<string>() == "McpDepTestSpawner" &&
                u["method"].Value<string>() == "Spawn"));

            Assert.IsNotNull(info["assetEdges"]);
        }

        [Test]
        public void Impact_NonScriptAsset_OmitsCodeEdges()
        {
            var txtPath = _scratchFolder + "/impact_target.txt";
            File.WriteAllText(txtPath, "test");
            AssetDatabase.ImportAsset(txtPath);

            var info = ParseJson(DependencyTools.Impact(txtPath));

            Assert.IsTrue(info["type"] == null || info["type"].Type == JTokenType.Null,
                "type should be null for non-script assets.");

            var code = info["codeEdges"];
            Assert.IsTrue(code == null || code.Type == JTokenType.Null,
                "codeEdges should be null for non-script assets.");

            Assert.IsNotNull(info["assetEdges"]);
        }

        [Test]
        public void Impact_AssetNotFound_ReturnsNotFound()
        {
            AssertError(DependencyTools.Impact("Assets/__no_such_asset_xyz__.cs"), "NotFound");
        }

        [Test]
        public void Impact_EmptyPath_ReturnsInvalidArgument()
        {
            AssertError(DependencyTools.Impact(""), "InvalidArgument");
        }

        [Test]
        public void Impact_BackslashPath_NormalizedAndSucceeds()
        {
            var backslashed = _playerScriptPath.Replace('/', '\\');
            var info = ParseJson(DependencyTools.Impact(backslashed));
            Assert.AreEqual("McpDepTestPlayer", info["type"].Value<string>());
        }

        [Test]
        public void Impact_MaxResultsClampsSubtypesAndDeclarers()
        {
            // The fixture has several declarers, so maxResults 1 truncates.
            var info = ParseJson(DependencyTools.Impact(_playerScriptPath, maxResults: 1));
            var trunc = (JObject)info["truncated"];
            Assert.IsTrue(trunc["declarers"].Value<bool>(),
                "declarers should be truncated when maxResults=1 and multiple declarers exist.");
        }

        /// <summary>
        /// The scan visits only owners in assemblies that reference the target's assembly. Wrong pruning would drop edges with no visible sign, so it is held against the whole domain walk.
        /// A fields only Declarers with includeUnityTypes true is the cheapest walk that still visits the whole domain.
        /// </summary>
        [Test]
        public void AssemblyPruning_FindsTheSameDeclarersAsAWholeDomainWalk()
        {
            string[] Run()
            {
                var results = (JArray)ParseJson(
                    DependencyTools.Declarers("McpDepTestPlayer", includeUnityTypes: true,
                        includeProperties: false))["results"];
                return results
                    .Select(r => r["owner"].Value<string>() + "." + r["member"].Value<string>()
                                 + ":" + r["kind"].Value<string>())
                    .OrderBy(s => s, StringComparer.Ordinal)
                    .ToArray();
            }

            var pruned = Run();

            string[] unpruned;
            DependencyTools.DisableAssemblyPruningForTests = true;
            try { unpruned = Run(); }
            finally { DependencyTools.DisableAssemblyPruningForTests = false; }

            Assert.IsNotEmpty(unpruned, "the whole-domain walk found nothing — this would pass vacuously");
            CollectionAssert.AreEqual(unpruned, pruned,
                "pruning by assembly reference dropped or invented declarers. Missing: "
                + string.Join(", ", unpruned.Except(pruned)) + "; extra: "
                + string.Join(", ", pruned.Except(unpruned)));
        }

        // Helpers

        // Find a fixture .cs file by name, whether the package sits under Packages or Assets.
        static string FindFixtureScript(string scriptName)
        {
            var guids = AssetDatabase.FindAssets("t:MonoScript " + scriptName);
            foreach (var guid in guids)
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (Path.GetFileNameWithoutExtension(path) == scriptName && path.EndsWith(".cs"))
                    return path;
            }
            return null;
        }
    }
}
