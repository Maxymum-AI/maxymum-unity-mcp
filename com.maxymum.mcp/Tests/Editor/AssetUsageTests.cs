// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using System.Linq;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks the unused asset tools count every referrer in the project. The search folder and
    /// extension filter pick which assets are asked about, never which count as referrers.
    /// </summary>
    [TestFixture]
    public class AssetUsageTests : ToolTestBase
    {
        const string FixtureFolder = "AssetUsageTests";
        string _dir, _used, _lonely, _material, _inResources, _include;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            _dir = EnsureScratchFolder(FixtureFolder);
            AssetDatabase.CreateFolder(_dir, "Textures");
            AssetDatabase.CreateFolder(_dir, "Materials");
            _used = _dir + "/Textures/Used.asset";
            _lonely = _dir + "/Textures/Lonely.asset";
            _material = _dir + "/Materials/UsesIt.mat";
            AssetDatabase.CreateAsset(new Texture2D(4, 4), _used);
            AssetDatabase.CreateAsset(new Texture2D(4, 4), _lonely);
            var mat = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"))
            {
                mainTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(_used),
            };
            AssetDatabase.CreateAsset(mat, _material);

            // No reference points at a Resources asset or a shader include, yet deleting either breaks the project.
            AssetDatabase.CreateFolder(_dir, "Resources");
            _inResources = _dir + "/Resources/LoadedByName.asset";
            AssetDatabase.CreateAsset(new Texture2D(4, 4), _inResources);
            _include = _dir + "/Textures/Shared.cginc";
            File.WriteAllText(_include, "// a shader include");
            AssetDatabase.ImportAsset(_include, ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.SaveAssets();
        }

        [OneTimeTearDown]
        public void OneTimeTearDown() => DeleteScratchFolder(FixtureFolder);

        static string[] UnusedPaths(object result) =>
            ((JArray)ParseJson(result)["unused"]).Select(u => u["path"]?.Value<string>()).ToArray();

        [Test]
        public void FindUnused_AnAssetUsedFromAnotherFolder_IsNotUnused()
        {
            var unused = UnusedPaths(AssetTools.FindUnused(searchFolder: _dir + "/Textures"));
            CollectionAssert.DoesNotContain(unused, _used, "the material in the other folder uses it");
            CollectionAssert.Contains(unused, _lonely);
        }

        [Test]
        public void FindUnused_AnExtensionFilter_StillCountsEveryReferrer()
        {
            var unused = UnusedPaths(AssetTools.FindUnused(searchFolder: _dir, extensions: ".asset"));
            CollectionAssert.DoesNotContain(unused, _used, "a .mat uses it, though .mat is not being asked about");
            CollectionAssert.Contains(unused, _lonely);
        }

        [Test]
        public void FindUnused_AnAssetInAResourcesFolder_IsNotListed()
        {
            var result = ParseJson(AssetTools.FindUnused(searchFolder: _dir));
            CollectionAssert.DoesNotContain(UnusedPaths(result), _inResources, "Resources.Load finds it by name");
            Assert.GreaterOrEqual(result["notListed"]?["loadedByName"]?.Value<int>() ?? 0, 1);
        }

        /// <summary>A shader's #include is not one of its GetDependencies.</summary>
        [Test]
        public void FindUnused_AShaderInclude_IsNotListed()
        {
            var result = ParseJson(AssetTools.FindUnused(searchFolder: _dir));
            CollectionAssert.DoesNotContain(UnusedPaths(result), _include, "shaders include it by path");
            Assert.GreaterOrEqual(result["notListed"]?["compiledOrIncluded"]?.Value<int>() ?? 0, 1);
        }

        /// <summary>Only Graphics settings reference the project's render pipeline asset.</summary>
        [Test]
        public void FindUnused_TheRenderPipelineInGraphicsSettings_IsNotListed()
        {
            var pipeline = AssetDatabase.GetAssetPath(GraphicsSettings.defaultRenderPipeline);
            if (string.IsNullOrEmpty(pipeline) || !pipeline.StartsWith("Assets/"))
                Assert.Ignore("this project's Graphics settings name no render pipeline asset under Assets");
            var folder = pipeline.Substring(0, pipeline.LastIndexOf('/'));
            var result = ParseJson(AssetTools.FindUnused(searchFolder: folder, extensions: Path.GetExtension(pipeline)));
            CollectionAssert.DoesNotContain(UnusedPaths(result), pipeline);
            Assert.GreaterOrEqual(result["notListed"]?["referencedFromProjectSettings"]?.Value<int>() ?? 0, 1);
        }

        [Test]
        public void LoadedByName_FollowsUnitysFolderRules()
        {
            Assert.IsTrue(AssetTools.LoadedByName("Assets/Art/Resources/Icon.png"), "a Resources folder at any depth");
            Assert.IsTrue(AssetTools.LoadedByName("Packages/com.foo/Runtime/Resources/Icon.png"), "in a package too");
            Assert.IsTrue(AssetTools.LoadedByName("Assets/StreamingAssets/Intro.mp4"));
            Assert.IsTrue(AssetTools.LoadedByName("Assets/Gizmos/Marker.png"));
            Assert.IsTrue(AssetTools.LoadedByName("Assets/Editor Default Resources/Logo.png"));
            Assert.IsFalse(AssetTools.LoadedByName("Assets/ResourcesBackup/Icon.png"), "a folder whose name only starts the same");
            Assert.IsFalse(AssetTools.LoadedByName("Assets/Art/StreamingAssets/Intro.mp4"), "StreamingAssets counts only at the top");
            Assert.IsFalse(AssetTools.LoadedByName("Assets/Resources.png"), "a file is not a folder");
        }

        [Test]
        public void AProjectUsingAddressables_IsToldTheyAreNotCounted()
        {
            StringAssert.Contains("Addressables", AssetTools.AddressablesNote(new[] { "com.unity.input.settings.actions", "com.unity.addressableassets" }));
            Assert.IsNull(AssetTools.AddressablesNote(new[] { "com.unity.input.settings.actions" }));
        }

        static string PipelineAsset()
        {
            var pipeline = AssetDatabase.GetAssetPath(GraphicsSettings.defaultRenderPipeline);
            if (string.IsNullOrEmpty(pipeline)) Assert.Ignore("this project's Graphics settings name no render pipeline asset");
            return pipeline;
        }

        /// <summary>GetDependencies on a ProjectSettings file answers nothing, so they are read property by property.</summary>
        [Test]
        public void ProjectSettingsReferences_FindTheRenderPipeline()
        {
            var pipeline = PipelineAsset();
            CollectionAssert.Contains(ProjectSettingsReferences.Edges(), ("ProjectSettings/GraphicsSettings.asset", pipeline));
            CollectionAssert.AreEqual(new[] { "ProjectSettings/GraphicsSettings.asset" }, ProjectSettingsReferences.ReferrersOf(new[] { pipeline }).Take(1).ToArray());
            CollectionAssert.IsEmpty(ProjectSettingsReferences.ReferrersOf(new[] { _lonely }));
        }

        [Test]
        public void GetReverseDependencies_NamesTheProjectSettingsThatUseIt()
        {
            var pipeline = PipelineAsset();
            var settings = (JArray)ParseJson(AssetTools.GetReverseDependencies(pipeline))["referencedByProjectSettings"];
            CollectionAssert.Contains(settings.Select(s => s.Value<string>()).ToArray(), "ProjectSettings/GraphicsSettings.asset");
        }

        [Test]
        public void Impact_NamesTheProjectSettingsThatUseIt()
        {
            var pipeline = PipelineAsset();
            var settings = (JArray)ParseJson(DependencyTools.Impact(pipeline))["assetEdges"]?["referencedByProjectSettings"];
            CollectionAssert.Contains(settings?.Select(s => s.Value<string>()).ToArray(), "ProjectSettings/GraphicsSettings.asset");
        }

        [Test]
        public void GetReverseDependencies_FindsTheReferrer()
        {
            var dependents = (JArray)ParseJson(AssetTools.GetReverseDependencies(_used))["dependents"];
            CollectionAssert.AreEqual(new[] { _material }, dependents.Select(d => d["path"]?.Value<string>()).ToArray());
        }

        [Test]
        public void Impact_ListsTheReferrer()
        {
            var result = ParseJson(DependencyTools.Impact(_used));
            var referencedBy = (JArray)result["assetEdges"]?["referencedBy"];
            CollectionAssert.AreEqual(new[] { _material }, referencedBy?.Select(d => d["path"]?.Value<string>()).ToArray());
        }
    }
}
