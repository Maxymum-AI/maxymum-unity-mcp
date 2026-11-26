// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Checks project_get_map gives the model the project in one call, with its code, assets, scenes, packages and paged types, read fresh each call.</summary>
    [TestFixture]
    public class ProjectMapTests : ToolTestBase
    {
        const string FixtureFolder = "ProjectMapTests";
        string _scratchFolder;

        [OneTimeSetUp]
        public void OneTimeSetUp() => _scratchFolder = EnsureScratchFolder(FixtureFolder);

        [OneTimeTearDown]
        public void OneTimeTearDown() => DeleteScratchFolder(FixtureFolder);

        static JObject Summary() => ParseJson(ProjectMapTools.GetMap(limit: 1000));

        static JObject Assembly(JObject summary, string name) =>
            ((JArray)summary["assemblies"]?["items"])?.OfType<JObject>().FirstOrDefault(a => a["name"]?.Value<string>() == name);

        [Test]
        public void TheSummary_ListsTheProjectsOwnAssemblies_WhereTheyLiveAndWhatTheyAre()
        {
            var summary = Summary();
            var tools = Assembly(summary, "com.maxymum.mcp.Tools");
            Assert.IsNotNull(tools, "a local package's assembly is the project's own code");
            Assert.AreEqual("editor", tools["kind"]?.Value<string>());
            Assert.AreEqual("Packages/com.maxymum.mcp/Editor/Tools", tools["folder"]?.Value<string>());
            Assert.Greater(tools["scripts"]?.Value<int>() ?? 0, 0);
            Assert.AreEqual("tests", Assembly(summary, "com.maxymum.mcp.Editor.Tests")?["kind"]?.Value<string>());
            Assert.IsNull(Assembly(summary, "Unity.InputSystem"), "an installed package's assembly is a dependency, not the project's code");
        }

        [Test]
        public void TheSummary_CountsAssetsByKindAndTopLevelFolder()
        {
            var path = _scratchFolder + "/MapProbe.mat";
            AssetDatabase.CreateAsset(new Material(Shader.Find("Hidden/InternalErrorShader")), path);
            try
            {
                var assets = Summary()["assets"];
                Assert.GreaterOrEqual(assets?["byKind"]?["materials"]?.Value<int>() ?? 0, 1);
                var top = string.Join("/", _scratchFolder.Split('/').Take(2));
                var folders = ((JArray)assets?["folders"])?.Select(f => f["path"]?.Value<string>()).ToList();
                CollectionAssert.Contains(folders, top);
            }
            finally { AssetDatabase.DeleteAsset(path); }
        }

        [Test]
        public void TheSummary_ListsTheBuildScenes_AndTheOwnedPackages()
        {
            var summary = Summary();
            var inBuild = ((JArray)summary["scenes"]?["inBuild"])?.Select(s => s["path"]?.Value<string>()).ToList();
            CollectionAssert.AreEqual(EditorBuildSettings.scenes.Select(s => s.path).ToList(), inBuild);
            var owned = ((JArray)summary["packages"]?["projectOwned"])?.Select(p => p["name"]?.Value<string>()).ToList();
            CollectionAssert.Contains(owned, "com.maxymum.mcp");
        }

        [Test]
        public void Types_GiveEachTypeItsScript_AndFilter()
        {
            var found = ParseJson(ProjectMapTools.GetMap(ProjectMapTools.MapSection.Types, search: "PerforceTools"));
            var entry = ((JArray)found["types"])?.OfType<JObject>().FirstOrDefault(t => t["name"]?.Value<string>() == "PerforceTools");
            Assert.IsNotNull(entry);
            Assert.AreEqual("com.maxymum.mcp.Tools", entry["assembly"]?.Value<string>());
            Assert.AreEqual("class", entry["kind"]?.Value<string>());
            Assert.AreEqual("Packages/com.maxymum.mcp/Editor/Tools/PerforceTools.cs", entry["script"]?.Value<string>());

            var settings = ParseJson(ProjectMapTools.GetMap(ProjectMapTools.MapSection.Types, assembly: "com.maxymum.mcp.Editor",
                kind: ProjectMapTools.TypeKind.ScriptableObject, limit: 1000));
            var kinds = ((JArray)settings["types"])?.Select(t => t["kind"]?.Value<string>()).ToList();
            Assert.IsNotEmpty(kinds);
            Assert.That(kinds, Is.All.EqualTo("scriptableobject"));
        }

        /// <summary>Checks that the context block gives the map in a few lines and points at the full map tool, because a client reads the block whole.</summary>
        [Test]
        public void TheContextProvider_SaysTheMapInAFewLines()
        {
            var text = ProjectMapTools.MapContext()?.Text ?? "";
            var largest = ((JArray)Summary()["assemblies"]?["items"])?.FirstOrDefault()?["name"]?.Value<string>();
            if (largest != null) StringAssert.Contains(largest, text, "the largest assembly is named");
            else StringAssert.Contains("Code: 0 assemblies", text, "a project with no code of its own says so");
            StringAssert.Contains("project_get_map", text, "it points at the full map");
            Assert.Less(text.Length, 2500, "it stays short");
        }

        [Test]
        public void GeneratedTypes_AreLeftOut()
        {
            foreach (var name in new[] { "AnonymousType", "UnitySourceGeneratedAssemblyMonoScriptTypes" })
            {
                var result = ParseJson(ProjectMapTools.GetMap(ProjectMapTools.MapSection.Types, assembly: "com.maxymum.mcp.Tools", search: name));
                Assert.AreEqual(0, result["totalCount"]?.Value<int>() ?? -1, name + " is compiler output, not the project's code");
            }
        }
    }
}
