// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using System.Linq;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class ShaderToolsTests : ToolTestBase
    {
        const string FixtureFolder = "ShaderToolsTests";
        string _scratchFolder;

        // Unity warns on duplicate shader names, so each test uses its own.
        static string UnlitShaderSource(string shaderName) => @"Shader """ + shaderName + @"""
{
    Properties
    {
        _Color (""Tint"", Color) = (1, 0, 0, 1)
        _Cutoff (""Cutoff"", Range(0, 1)) = 0.5
    }
    SubShader
    {
        Tags { ""RenderType"" = ""Opaque"" }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include ""UnityCG.cginc""

            fixed4 _Color;

            float4 vert (float4 vertex : POSITION) : SV_POSITION
            {
                return UnityObjectToClipPos(vertex);
            }

            fixed4 frag () : SV_Target
            {
                return _Color;
            }
            ENDCG
        }
    }
}";

        // frag lacks a closing parenthesis, so the shader fails to compile.
        const string BrokenShader = @"Shader ""McpTest/Broken""
{
    SubShader
    {
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            float4 vert (float4 vertex : POSITION) : SV_POSITION
            {
                return vertex;
            }

            fixed4 frag () : SV_Target
            {
                return fixed4(1, 0, 0, 1;
            }
            ENDCG
        }
    }
}";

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

        string ShaderPath(string name) => _scratchFolder + "/" + name + ".shader";

        [Test]
        public void Create_ValidShader_ReportsNoErrors()
        {
            var path = ShaderPath("Valid");
            var json = ParseJson(ShaderTools.Create(path, UnlitShaderSource("McpTest/Valid")));

            Assert.IsFalse(json["hasErrors"].Value<bool>(),
                "valid shader should compile clean: " + json["messages"]);
            Assert.AreEqual("McpTest/Valid", json["shaderName"].Value<string>());
            Assert.IsNotNull(Shader.Find("McpTest/Valid"));
        }

        [Test]
        public void Create_BrokenShader_ReportsErrorWithLine()
        {
            var path = ShaderPath("Broken");
            // Compiling the broken shader logs an expected error. Set the flag here, not in SetUp,
            // since SetUp runs in its own log scope and drops the flag when it returns.
            var previousIgnore = LogAssert.ignoreFailingMessages;
            LogAssert.ignoreFailingMessages = true;
            try
            {
                var json = ParseJson(ShaderTools.Create(path, BrokenShader));

                Assert.IsTrue(json["hasErrors"].Value<bool>(), "broken shader must report hasErrors");
                var messages = (JArray)json["messages"];
                Assert.GreaterOrEqual(messages.Count, 1);

                var foundError = false;
                foreach (var message in messages)
                {
                    if (message["severity"].Value<string>() != "Error") continue;
                    foundError = true;
                    Assert.Greater(message["line"].Value<int>(), 0, "error should carry a line number");
                }
                Assert.IsTrue(foundError, "at least one Error-severity message expected");
            }
            finally
            {
                LogAssert.ignoreFailingMessages = previousIgnore;
                // Later imports repeat a broken shader's compile error and fail other fixtures.
                AssetDatabase.DeleteAsset(path);
            }
        }

        [Test]
        public void Create_IdenticalContentTwice_IsIdempotent()
        {
            var path = ShaderPath("Idempotent");
            var source = UnlitShaderSource("McpTest/Idempotent");
            AssertSuccess(ShaderTools.Create(path, source));

            var second = ResultText(ShaderTools.Create(path, source));
            StringAssert.Contains("no change", second);
        }

        [Test]
        public void Create_CsPath_ReturnsInvalidArgument()
        {
            AssertError(ShaderTools.Create(_scratchFolder + "/NotAShader.cs", "class X {}"), "InvalidArgument");
        }

        [Test]
        public void Create_ShaderGraphPath_ReturnsInvalidArgument()
        {
            AssertError(ShaderTools.Create(_scratchFolder + "/Graph.shadergraph", "{}"), "InvalidArgument");
        }

        [Test]
        public void Create_ExistingDifferentContent_ReturnsConflict()
        {
            var path = ShaderPath("Conflict");
            var source = UnlitShaderSource("McpTest/Conflict");
            AssertSuccess(ShaderTools.Create(path, source));
            AssertError(ShaderTools.Create(path, source + "\n// changed"), "Conflict");
        }

        [Test]
        public void Update_MissingFile_ReturnsFileNotFound()
        {
            AssertError(ShaderTools.Update(ShaderPath("Nope"), UnlitShaderSource("McpTest/Nope")), "FileNotFound");
        }

        [Test]
        public void GetInfo_ValidShader_ListsPropertiesAndPasses()
        {
            var path = ShaderPath("Info");
            AssertSuccess(ShaderTools.Create(path, UnlitShaderSource("McpTest/Info")));
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);

            var json = ParseJson(ShaderTools.GetInfo(shader));
            Assert.GreaterOrEqual(json["passCount"].Value<int>(), 1);
            Assert.AreEqual(2, json["propertyCount"].Value<int>());

            var properties = (JArray)json["properties"];
            var foundColor = false;
            var foundRange = false;
            foreach (var property in properties)
            {
                if (property["name"].Value<string>() == "_Color")
                {
                    foundColor = true;
                    Assert.AreEqual("Color", property["type"].Value<string>());
                }
                if (property["name"].Value<string>() == "_Cutoff")
                {
                    foundRange = true;
                    Assert.AreEqual("Range", property["type"].Value<string>());
                    Assert.AreEqual(0f, property["min"].Value<float>(), 0.001f);
                    Assert.AreEqual(1f, property["max"].Value<float>(), 0.001f);
                }
            }
            Assert.IsTrue(foundColor && foundRange, "expected _Color and _Cutoff properties");
        }

        [Test]
        public void GetErrors_ValidShader_EmptyMessages()
        {
            var path = ShaderPath("CleanErrors");
            AssertSuccess(ShaderTools.Create(path, UnlitShaderSource("McpTest/CleanErrors")));
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);

            var json = ParseJson(ShaderTools.GetErrors(shader));
            Assert.IsFalse(json["hasErrors"].Value<bool>());
        }

        // The find test needs the default material the importer builds beside each graph's shader.
        static bool ShaderGraphAvailable() =>
            System.Type.GetType("UnityEditor.ShaderGraph.ShaderGraphImporter, Unity.ShaderGraph.Editor") != null;

        [Test]
        public void FindMaterials_ShaderGraph_ListsMaterialAssetsNotTheGraphItself()
        {
            if (!ShaderGraphAvailable()) Assert.Ignore("Shader Graph not installed");

            // Public API cannot write a Shader Graph, so copy the Truncate sample, which has no dependencies.
            // Without its .meta the copy gets a GUID of its own.
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath("Packages/com.unity.shadergraph");
            var source = Path.Combine(package.resolvedPath, "Samples~", "NodeReference", "Math", "Truncate.shadergraph");
            if (!File.Exists(source))
                Assert.Fail("Shader Graph " + package.version + " does not ship " + source
                            + " — copy another graph from Samples~/NodeReference that has no sub-graph nodes.");

            var graphPath = _scratchFolder + "/FindMaterialsGraph.shadergraph";
            var materialPath = _scratchFolder + "/UsesGraph.mat";
            try
            {
                File.Copy(source, Path.GetFullPath(graphPath), overwrite: true);
                AssetDatabase.ImportAsset(graphPath, ImportAssetOptions.ForceSynchronousImport);
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(graphPath);
                Assert.IsNotNull(shader, "the copied graph did not import as a Shader");
                Assert.IsTrue(AssetDatabase.LoadAllAssetsAtPath(graphPath).OfType<Material>().Any(),
                    "the Shader Graph importer built no default material, so this test checks nothing");

                var before = ParseJson(ShaderTools.FindMaterials(shader));
                Assert.AreEqual(0, before["totalCount"].Value<int>(),
                    "no material asset uses the graph yet, but the tool listed: " + before["materials"]);

                AssetDatabase.CreateAsset(new Material(shader), materialPath);
                var after = ParseJson(ShaderTools.FindMaterials(shader));
                CollectionAssert.AreEqual(new[] { materialPath }, after["materials"].ToObject<string[]>());
                Assert.AreEqual(1, after["totalCount"].Value<int>());
            }
            finally
            {
                AssetDatabase.DeleteAsset(materialPath);
                AssetDatabase.DeleteAsset(graphPath);
            }
        }
    }
}
