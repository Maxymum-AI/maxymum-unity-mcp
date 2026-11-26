// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
using System.Linq;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Tests script_find_symbol, which maps a type or member name to its file and line. Reflection says what exists and the source says where, with nothing cached.</summary>
    [TestFixture]
    public class ScriptSymbolTests : ToolTestBase
    {
        const string Package = "Packages/com.maxymum.mcp/";

        /// <summary>Find the 1 based number of the first line in a package file that contains text.</summary>
        static int LineOf(string packageRelative, string text)
        {
            var lines = File.ReadAllLines(Path.Combine(ToolNameReferenceTests.PackageRoot(), packageRelative));
            var index = Array.FindIndex(lines, l => l.Contains(text));
            Assert.GreaterOrEqual(index, 0, $"precondition: '{text}' is in {packageRelative}");
            return index + 1;
        }

        static JArray Locations(JObject result, string field) => (JArray)result[field];

        static string[] Where(JArray items) =>
            items.Select(l => l["path"]?.Value<string>() + ":" + l["line"]?.Value<int>()).ToArray();

        [Test]
        public void AType_IsFoundInEveryFileThatDeclaresIt()
        {
            var result = ParseJson(ScriptTools.FindSymbol("Maxymum.Mcp.Tools.AssetTools"));
            var found = Where(Locations(result, "declarations"));
            CollectionAssert.Contains(found, Package + "Editor/Tools/AssetTools.cs:" + LineOf("Editor/Tools/AssetTools.cs", "partial class AssetTools"));
            CollectionAssert.Contains(found, Package + "Editor/Tools/AssetTools.Dependencies.cs:" + LineOf("Editor/Tools/AssetTools.Dependencies.cs", "partial class AssetTools"));
        }

        [Test]
        public void AMember_IsFoundAtItsLine()
        {
            var result = ParseJson(ScriptTools.FindSymbol("AssetTools.FindUnused"));
            CollectionAssert.AreEqual(
                new[] { Package + "Editor/Tools/AssetTools.Dependencies.cs:" + LineOf("Editor/Tools/AssetTools.Dependencies.cs", "public static object FindUnused(") },
                Where(Locations(result, "locations")));
            Assert.AreEqual("method", result["memberKind"]?.Value<string>());
        }

        [Test]
        public void AnOverloadedMember_GivesEveryOverload()
        {
            var result = ParseJson(ScriptTools.FindSymbol("Maxymum.Mcp.Editor.Unity.DomainReloadLock.ShouldLock"));
            Assert.AreEqual(2, Locations(result, "locations").Count);
        }

        [Test]
        public void AnInheritedMember_IsReportedWhereItIsDeclared()
        {
            var result = ParseJson(ScriptTools.FindSymbol("Maxymum.Mcp.Editor.Tests.ProjectMapTests.ParseJson"));
            Assert.AreEqual("Maxymum.Mcp.Editor.Tests.ToolTestBase", result["declaringType"]?.Value<string>());
            CollectionAssert.AreEqual(
                new[] { Package + "Tests/Editor/ToolTestBase.cs:" + LineOf("Tests/Editor/ToolTestBase.cs", "protected static JObject ParseJson(") },
                Where(Locations(result, "locations")));
        }

        [Test]
        public void ANestedType_Resolves()
        {
            var result = ParseJson(ScriptTools.FindSymbol("AssetDependencyIndex.Pass"));
            Assert.AreEqual("struct", result["kind"]?.Value<string>());
            CollectionAssert.AreEqual(
                new[] { Package + "Editor/Unity/AssetDependencyIndex.cs:" + LineOf("Editor/Unity/AssetDependencyIndex.cs", "internal struct Pass") },
                Where(Locations(result, "declarations")));
        }

        [Test]
        public void ATypeQuery_OutlinesItsMembers()
        {
            var result = ParseJson(ScriptTools.FindSymbol("Maxymum.Mcp.Editor.Unity.AssetDependencyIndex"));
            var items = (JArray)result["members"]?["items"];
            var referrers = items?.FirstOrDefault(m => m["name"]?.Value<string>() == "ReferrersOf");
            Assert.IsNotNull(referrers);
            Assert.AreEqual("method", referrers["kind"]?.Value<string>());
            Assert.AreEqual(LineOf("Editor/Unity/AssetDependencyIndex.cs", "internal static List<string> ReferrersOf("), referrers["line"]?.Value<int>());
        }

        // Two types named alike in the project's own code, and one named like an engine type.
        public class SymbolTwin { }
        public class TwinHolder { public class SymbolTwin { } }
        public class GraphicsSettings { public int Marker; }

        /// <summary>A short name can match several types, and the type index keeps the first it met. The project's own type wins, and two of the project's own are refused.</summary>
        [Test]
        public void AShortName_PrefersTheProjectsOwnType_AndSaysWhatElseIsNamedSo()
        {
            var result = ParseJson(ScriptTools.FindSymbol("GraphicsSettings"));
            Assert.AreEqual(typeof(GraphicsSettings).FullName, result["type"]?.Value<string>());
            CollectionAssert.Contains(((JArray)result["alsoNamed"])?.Select(n => n.Value<string>()).ToArray(), "UnityEngine.Rendering.GraphicsSettings");
        }

        [Test]
        public void AShortNameThatNamesTwoOfTheProjectsTypes_IsRefused_WithBoth()
        {
            var text = Normalize(ScriptTools.FindSymbol("SymbolTwin")).Content[0].Text;
            StringAssert.Contains("InvalidArgument", text);
            StringAssert.Contains(typeof(SymbolTwin).FullName, text);
            StringAssert.Contains(typeof(TwinHolder.SymbolTwin).FullName, text);
        }

        [Test]
        public void AnUnknownMember_IsNotFound()
        {
            AssertError(ScriptTools.FindSymbol("AssetTools.NoSuchMemberAnywhere"), "NotFound");
        }

        [Test]
        public void ATypeWithNoSourceInTheProject_SaysSo()
        {
            var result = ParseJson(ScriptTools.FindSymbol("UnityEngine.Transform"));
            CollectionAssert.IsEmpty(Locations(result, "declarations"));
            StringAssert.Contains("compiled", result["note"]?.Value<string>());
        }
    }
}
