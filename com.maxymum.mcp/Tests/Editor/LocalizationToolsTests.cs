// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class LocalizationToolsTests : ToolTestBase
    {
        [TearDown]
        public void RemoveScratch() => DeleteScratchFolder("LocalizationWrites");

        static bool RuntimeAvailable() =>
            ToolHelpers.FindType("UnityEngine.Localization.Locale") != null;

        static bool EditorAvailable() =>
            ToolHelpers.FindType("UnityEditor.Localization.StringTableCollection") != null;

        [Test]
        public void ListLocales_WithPackage_ReturnsLocalesArray()
        {
            if (!RuntimeAvailable()) Assert.Ignore("Localization not installed");
            var json = ParseJson(LocalizationTools.ListLocales());
            Assert.IsNotNull(json["count"]);
            Assert.IsNotNull(json["locales"] as JArray);
        }

        [Test]
        public void ListStringTables_WithPackage_ReturnsTablesArray()
        {
            if (!EditorAvailable()) Assert.Ignore("Localization not installed");
            var json = ParseJson(LocalizationTools.ListStringTables());
            Assert.IsNotNull(json["count"]);
            Assert.IsNotNull(json["tables"] as JArray);
        }

        [Test]
        public void GetStrings_WithPackage_MissingTable_ReturnsNotFound()
        {
            if (!EditorAvailable()) Assert.Ignore("Localization not installed");
            AssertError(LocalizationTools.GetStrings("__no_such_table__"), "NotFound");
        }

        // Localization writes

        static System.Threading.Tasks.Task<McpToolResult> Call(string method, JObject args)
        {
            var info = typeof(LocalizationTools).GetMethod(method,
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            Assert.IsNotNull(info, $"there is no LocalizationTools.{method}");
            return InvokeAsync(info, args);
        }

        [Test]
        public async System.Threading.Tasks.Task ATableAndALocaleAreCreated_AStringIsSet_AndItsKeyRemoved()
        {
            if (!EditorAvailable()) Assert.Ignore("Localization not installed");
            var folder = EnsureScratchFolder("LocalizationWrites");
            var groups = AddressableGroupsSnapshot.Take();
            const string table = "McpWriteTestTable";
            UnityEngine.Object locale = null;
            try
            {
                AssertSuccess(await Call("CreateStringTable", new JObject { ["name"] = table, ["folder"] = folder }));
                AssertError(await Call("CreateStringTable", new JObject { ["name"] = table, ["folder"] = folder }), "Conflict");

                var added = await Call("AddLocale", new JObject { ["code"] = "fr", ["folder"] = folder });
                AssertSuccess(added);
                locale = UnityEditor.AssetDatabase.LoadMainAssetAtPath(ParseJson(added)["path"]?.Value<string>());
                Assert.IsNotNull(locale, ParseJson(added).ToString());
                AssertError(await Call("AddLocale", new JObject { ["code"] = "fr", ["folder"] = folder }), "Conflict");
                AssertError(await Call("AddLocale", new JObject { ["code"] = "not a culture", ["folder"] = folder }), "InvalidArgument");

                AssertSuccess(await Call("SetString", new JObject { ["table"] = table, ["key"] = "greeting", ["locale"] = "fr", ["value"] = "Bonjour" }));
                var read = ParseJson(LocalizationTools.GetStrings(table));
                Assert.AreEqual("Bonjour", read["entries"]?[0]?["values"]?["fr"]?.Value<string>(), read.ToString());
                AssertError(await Call("SetString", new JObject { ["table"] = table, ["key"] = "greeting", ["locale"] = "de", ["value"] = "Hallo" }), "NotFound");

                AssertSuccess(await Call("RemoveKey", new JObject { ["table"] = table, ["key"] = "greeting" }));
                Assert.AreEqual(0, ParseJson(LocalizationTools.GetStrings(table))["totalCount"]?.Value<int>());
                AssertError(await Call("RemoveKey", new JObject { ["table"] = table, ["key"] = "greeting" }), "NotFound");
            }
            finally
            {
                if (locale != null)
                    ToolHelpers.FindType("UnityEditor.Localization.LocalizationEditorSettings")
                        ?.GetMethod("RemoveLocale", new[] { locale.GetType(), typeof(bool) })
                        ?.Invoke(null, new object[] { locale, false });
                groups.RemoveNewGroups();
            }
        }
    }
}
