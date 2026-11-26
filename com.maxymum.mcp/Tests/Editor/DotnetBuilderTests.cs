// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.IO;
using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class DotnetBuilderTests
    {
        private string _tempDir;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "MaxymumDotnetTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        [TearDown]
        public void TearDown()
        {
            try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { /* best effort */ }
        }

        // FindDefaultSolution also matches .slnx, the newer format some IDEs emit, so those
        // projects do not fall back to the slow domain reload path.
        [Test]
        public void FindDefaultSolution_RecognizesSlnx()
        {
            var slnx = Path.Combine(_tempDir, Path.GetFileName(_tempDir) + ".slnx");
            File.WriteAllText(slnx, "<Solution></Solution>");

            Assert.AreEqual(slnx, DotnetBuilder.FindDefaultSolution(_tempDir));
        }

        [Test]
        public void FindDefaultSolution_PrefersSlnOverSlnx()
        {
            var name = Path.GetFileName(_tempDir);
            var sln = Path.Combine(_tempDir, name + ".sln");
            File.WriteAllText(sln, "");
            File.WriteAllText(Path.Combine(_tempDir, name + ".slnx"), "<Solution></Solution>");

            Assert.AreEqual(sln, DotnetBuilder.FindDefaultSolution(_tempDir),
                "classic .sln (the comprehensive Unity-generated one) should win when both exist");
        }

        [Test]
        public void FindDefaultSolution_NoSolution_ReturnsNull()
        {
            Assert.IsNull(DotnetBuilder.FindDefaultSolution(_tempDir));
        }

        // asmdef assemblies keep Unity's explicit list and gain the scripts not yet imported, so their warnings show.
        [Test]
        public void InjectCompileItems_AddsEntriesBeforeProjectClose()
        {
            const string csproj =
                "<Project>\r\n  <ItemGroup>\r\n    <Compile Include=\"Assets\\Existing.cs\" />\r\n  </ItemGroup>\r\n</Project>";

            var result = DotnetBuilder.InjectCompileItems(csproj, new List<string> { "Assets\\New.cs" });

            StringAssert.Contains("<Compile Include=\"Assets\\New.cs\" />", result);
            Assert.Less(result.IndexOf("Assets\\New.cs", StringComparison.Ordinal),
                        result.IndexOf("</Project>", StringComparison.Ordinal),
                        "injected Compile item must appear before </Project>");
            StringAssert.Contains("Assets\\Existing.cs", result); // existing items kept
        }

        // Glob transform
        // A default assembly's explicit <Compile> list becomes a glob, so files created after Unity last regenerated still compile.

        [Test]
        public void ReplaceCompileItemsWithGlob_StripsExplicitItems_InsertsGlob()
        {
            // Shaped like a Unity SDK csproj, with a stale Compile list and references, closed by the Sdk.targets import.
            const string csproj =
                "<Project>\r\n" +
                "  <Import Project=\"Sdk.props\" Sdk=\"Microsoft.NET.Sdk\" />\r\n" +
                "  <ItemGroup>\r\n" +
                "    <Compile Include=\"Assets\\Scripts\\Foo.cs\" />\r\n" +
                "    <Compile Include=\"Assets\\Scripts\\Bar.cs\" />\r\n" +
                "  </ItemGroup>\r\n" +
                "  <ItemGroup>\r\n" +
                "    <Reference Include=\"UnityEngine\"><HintPath>x.dll</HintPath></Reference>\r\n" +
                "  </ItemGroup>\r\n" +
                "  <Import Project=\"Sdk.targets\" Sdk=\"Microsoft.NET.Sdk\" />\r\n" +
                "</Project>";

            var result = DotnetBuilder.ReplaceCompileItemsWithGlob(
                csproj, @"Assets\**\*.cs", @"Assets\**\Editor\**\*.cs");

            StringAssert.DoesNotContain("Foo.cs", result);
            StringAssert.DoesNotContain("Bar.cs", result);
            StringAssert.Contains("<Compile Include=\"Assets\\**\\*.cs\" Exclude=\"Assets\\**\\Editor\\**\\*.cs\" />", result);
            StringAssert.Contains("<Reference Include=\"UnityEngine\">", result);
            Assert.Less(result.IndexOf("Assets\\**\\*.cs", StringComparison.Ordinal),
                        result.IndexOf("Sdk.targets", StringComparison.Ordinal),
                        "glob must be inserted before the closing Sdk.targets import");
            Assert.AreEqual(1, CountOccurrences(result, "<Compile "),
                "all explicit Compile items should be replaced by a single glob item");
        }

        [Test]
        public void ReplaceCompileItemsWithGlob_NoExclude_OmitsExcludeAttribute()
        {
            const string csproj =
                "<Project>\r\n  <ItemGroup>\r\n    <Compile Include=\"Assets\\A.cs\" />\r\n  </ItemGroup>\r\n</Project>";

            var result = DotnetBuilder.ReplaceCompileItemsWithGlob(csproj, @"Assets\**\*.cs", "");

            StringAssert.Contains("<Compile Include=\"Assets\\**\\*.cs\" />", result);
            StringAssert.DoesNotContain("Exclude=", result);
        }

        // Default assembly glob partition

        [Test]
        public void TryBuildDefaultAssemblyGlob_AssemblyCSharp_ExcludesEditor()
        {
            var glob = DotnetBuilder.TryBuildDefaultAssemblyGlob("Assembly-CSharp", _tempDir);

            Assert.IsNotNull(glob);
            Assert.AreEqual(@"Assets\**\*.cs", glob.Value.include);
            StringAssert.Contains(@"Assets\**\Editor\**\*.cs", glob.Value.exclude,
                "the non-editor default assembly must exclude Editor-folder scripts");
        }

        [Test]
        public void TryBuildDefaultAssemblyGlob_AssemblyCSharpEditor_IncludesOnlyEditor()
        {
            var glob = DotnetBuilder.TryBuildDefaultAssemblyGlob("Assembly-CSharp-Editor", _tempDir);

            Assert.IsNotNull(glob);
            Assert.AreEqual(@"Assets\**\Editor\**\*.cs", glob.Value.include,
                "the editor default assembly globs only Editor-folder scripts");
        }

        [Test]
        public void TryBuildDefaultAssemblyGlob_ExcludesAsmdefRootedSubtrees()
        {
            // An asmdef under Assets/MyLib owns its assembly, so the default glob excludes that subtree.
            var libDir = Path.Combine(_tempDir, "Assets", "MyLib");
            Directory.CreateDirectory(libDir);
            File.WriteAllText(Path.Combine(libDir, "MyLib.asmdef"), "{ \"name\": \"MyLib\" }");

            var glob = DotnetBuilder.TryBuildDefaultAssemblyGlob("Assembly-CSharp", _tempDir);

            Assert.IsNotNull(glob);
            StringAssert.Contains(@"Assets\MyLib\**\*.cs", glob.Value.exclude,
                "asmdef-rooted subtree must be excluded from the default assembly glob");
        }

        [Test]
        public void TryBuildDefaultAssemblyGlob_AsmdefAssembly_ReturnsNull()
        {
            // A named asmdef assembly is not a default assembly, so the caller falls back to injection.
            Assert.IsNull(DotnetBuilder.TryBuildDefaultAssemblyGlob("MyGame.Runtime", _tempDir));
        }

        // Owned glob solution
        // build_msbuild swaps each default assembly project for a glob sibling, so a whole solution build sees new scripts.

        [Test]
        public void ResolveGlobSolution_SwapsDefaultAssembly_LeavesOthers()
        {
            // A .slnx with the stale default assembly csproj and an unrelated package project.
            File.WriteAllText(Path.Combine(_tempDir, "Assembly-CSharp.csproj"),
                "<Project Sdk=\"Microsoft.NET.Sdk\">\r\n  <ItemGroup>\r\n    <Compile Include=\"Assets\\Old.cs\" />\r\n  </ItemGroup>\r\n</Project>");
            File.WriteAllText(Path.Combine(_tempDir, "SomePackage.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
            var slnx = Path.Combine(_tempDir, Path.GetFileName(_tempDir) + ".slnx");
            File.WriteAllText(slnx,
                "<Solution>\r\n  <Project Path=\"Assembly-CSharp.csproj\" />\r\n  <Project Path=\"SomePackage.csproj\" />\r\n</Solution>");

            var result = DotnetBuilder.ResolveGlobSolution(_tempDir);

            Assert.AreNotEqual(slnx, result);
            StringAssert.EndsWith(".MaxymumGen.slnx", result);

            var genSln = File.ReadAllText(result);
            StringAssert.Contains("Assembly-CSharp.MaxymumGen.csproj", genSln); // default assembly swapped
            StringAssert.Contains("SomePackage.csproj", genSln);                // package project preserved
            StringAssert.DoesNotContain("\"Assembly-CSharp.csproj\"", genSln);  // stale entry replaced

            var genCsproj = File.ReadAllText(Path.Combine(_tempDir, "Assembly-CSharp.MaxymumGen.csproj"));
            StringAssert.Contains(@"<Compile Include=""Assets\**\*.cs""", genCsproj);
            StringAssert.DoesNotContain("Old.cs", genCsproj);
        }

        [Test]
        public void ResolveGlobSolution_NoDefaultAssembly_ReturnsOriginal()
        {
            // With only asmdef and package projects there is nothing to glob, so the real solution builds.
            File.WriteAllText(Path.Combine(_tempDir, "MyGame.Runtime.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
            var slnx = Path.Combine(_tempDir, Path.GetFileName(_tempDir) + ".slnx");
            File.WriteAllText(slnx, "<Solution>\r\n  <Project Path=\"MyGame.Runtime.csproj\" />\r\n</Solution>");

            Assert.AreEqual(slnx, DotnetBuilder.ResolveGlobSolution(_tempDir));
        }

        [Test]
        public void ResolveGlobSolution_NoSolution_ReturnsNull()
        {
            Assert.IsNull(DotnetBuilder.ResolveGlobSolution(_tempDir));
        }

        private static int CountOccurrences(string haystack, string needle)
        {
            int count = 0, idx = 0;
            while ((idx = haystack.IndexOf(needle, idx, StringComparison.Ordinal)) >= 0) { count++; idx += needle.Length; }
            return count;
        }
    }
}
