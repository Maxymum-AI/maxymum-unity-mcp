// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// A texture's real size, format and memory are reported, and any importer's settings (video,
    /// font, audio…) are read and written.
    /// </summary>
    [TestFixture]
    public class TextureAndImporterSettingsTests : ToolTestBase
    {
        const string Fixture = "TextureImporterSettings";
        string _png;

        [SetUp]
        public void MakeTexture()
        {
            var folder = EnsureScratchFolder(Fixture);
            _png = folder + "/Probe.png";
            var tex = new Texture2D(4, 2);
            File.WriteAllBytes(Path.GetFullPath(_png), tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(_png, ImportAssetOptions.ForceSynchronousImport);
        }

        [TearDown]
        public void Remove() => DeleteScratchFolder(Fixture);

        static Task<McpToolResult> Call(string typeName, string method, JObject args)
        {
            var type = typeof(AssetTools).Assembly.GetType("Maxymum.Mcp.Tools." + typeName);
            var info = type?.GetMethod(method, BindingFlags.Public | BindingFlags.Static);
            Assert.IsNotNull(info, $"there is no {typeName}.{method}");
            return InvokeAsync(info, args);
        }

        [Test]
        public async Task ATexturesRealSizeFormatAndMemoryAreReported()
        {
            var result = await Call("TextureTools", "GetInfo", new JObject { ["path"] = _png });
            AssertSuccess(result);
            var body = ParseJson(result);
            Assert.AreEqual(4, body["width"]?.Value<int>(), body.ToString());
            Assert.AreEqual(2, body["height"]?.Value<int>(), body.ToString());
            Assert.IsFalse(string.IsNullOrEmpty(body["format"]?.Value<string>()), body.ToString());
            Assert.Greater(body["memoryBytes"]?.Value<long>() ?? 0, 0, body.ToString());
        }

        [Test]
        public async Task AnyImportersSettingsAreReadAndWritten()
        {
            var read = await Call("AssetTools", "GetImportSettings", new JObject { ["path"] = _png });
            AssertSuccess(read);
            var names = ParseJson(read)["properties"]?.Select(p => p["propertyPath"]?.Value<string>()).ToList();
            CollectionAssert.Contains(names, "m_IsReadable", "the importer's properties are not listed");

            AssertSuccess(await Call("AssetTools", "SetImportSettings", new JObject
            {
                ["path"] = _png, ["properties"] = new JObject { ["m_IsReadable"] = true },
            }));
            Assert.IsTrue(((TextureImporter)AssetImporter.GetAtPath(_png)).isReadable, "the setting was not written");

            // One bad property changes nothing, the good one included.
            AssertError(await Call("AssetTools", "SetImportSettings", new JObject
            {
                ["path"] = _png, ["properties"] = new JObject { ["m_IsReadable"] = false, ["m_NoSuchSetting"] = 1 },
            }));
            Assert.IsTrue(((TextureImporter)AssetImporter.GetAtPath(_png)).isReadable, "a refused call changed a setting");
        }
    }
}
