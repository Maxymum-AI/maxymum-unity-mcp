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
    public class MaterialSchemaToolsTests : ToolTestBase
    {
        const string FixtureFolder = "MaterialSchemaToolsTests";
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

        [Test]
        public void GetSchema_StandardMaterial_ReturnsProperties()
        {
            var matPath = _scratchFolder + "/schema_test.mat";
            AssertSuccess(MaterialTools.Create(matPath, "Standard"));

            var material = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            var info = ParseJson(MaterialSchemaTools.GetSchema(material));
            Assert.AreEqual(matPath, info["assetPath"].Value<string>());
            Assert.AreEqual("Standard", info["shader"].Value<string>());

            var props = (Newtonsoft.Json.Linq.JArray)info["properties"];
            Assert.Greater(props.Count, 0);
        }

        [Test]
        public async Task GetSchema_MissingMaterial_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(MaterialSchemaTools).GetMethod(nameof(MaterialSchemaTools.GetSchema)),
                new { materialPath = "Assets/__no_such_mat__.mat" });
            AssertError(result, "NotFound");
        }

        // These go through the dispatcher, as a client call does.

        [Test]
        public async Task GetSchema_ViaDispatcher_WithMaterialPath_ReturnsProperties()
        {
            var matPath = _scratchFolder + "/dispatcher_schema_test.mat";
            AssertSuccess(MaterialTools.Create(matPath, "Standard"));

            var result = await InvokeAsync(
                typeof(MaterialSchemaTools).GetMethod(nameof(MaterialSchemaTools.GetSchema)),
                new { materialPath = matPath });

            var info = ParseJson(result);
            Assert.AreEqual(matPath, info["assetPath"].Value<string>());
            Assert.AreEqual("Standard", info["shader"].Value<string>());
            var props = (JArray)info["properties"];
            Assert.Greater(props.Count, 0);
        }
    }
}
