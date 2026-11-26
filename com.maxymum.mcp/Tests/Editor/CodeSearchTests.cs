// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// script_find_in_file searches the project's own sources, embedded and local packages
    /// included, and reads UI and shader files as well as C#. A missing folder is NotFound, and
    /// files are read off the main thread so the editor keeps running.
    /// </summary>
    [TestFixture]
    public class CodeSearchTests : ToolTestBase
    {
        const string FixtureFolder = "CodeSearchTests";
        const string ThisFile = "Packages/com.maxymum.mcp/Tests/Editor/CodeSearchTests.cs";
        string _scratchFolder;

        [OneTimeSetUp]
        public void OneTimeSetUp() => _scratchFolder = EnsureScratchFolder(FixtureFolder);

        [OneTimeTearDown]
        public void OneTimeTearDown() => DeleteScratchFolder(FixtureFolder);

        static List<string> Paths(JObject result) =>
            ((JArray)result["matches"]).Select(m => m["path"].Value<string>()).ToList();

        [Test]
        public async Task TheProjectsOwnPackages_AreSearchedByDefault()
        {
            var result = ParseJson(await ScriptTools.FindInFile("public class CodeSearchTests : ToolTestBase"));
            CollectionAssert.Contains(Paths(result), ThisFile, "a local package is the project's own code");
            var roots = ((JArray)result["roots"])?.Select(r => r.Value<string>()).ToList() ?? new List<string>();
            CollectionAssert.Contains(roots, "Assets");
            CollectionAssert.Contains(roots, "Packages/com.maxymum.mcp");
            CollectionAssert.DoesNotContain(roots, "Packages/com.unity.test-framework", "an installed package is searched only when named");
            Assert.Greater(result["filesSearched"]?.Value<int>() ?? 0, 0);
        }

        [Test]
        public async Task APackagePath_SearchesThatPackage()
        {
            var result = ParseJson(await ScriptTools.FindInFile("APackagePath_SearchesThatPackage", pathGlob: ThisFile));
            CollectionAssert.Contains(Paths(result), ThisFile);
        }

        [Test]
        public async Task AnInstalledPackage_IsSearchedWhenNamed()
        {
            var result = ParseJson(await ScriptTools.FindInFile("class TestRunnerApi", pathGlob: "Packages/com.unity.test-framework/**"));
            Assert.That(Paths(result), Has.Some.StartsWith("Packages/com.unity.test-framework/"));
        }

        [Test]
        public async Task UiAndShaderFiles_AreSearched_AndFileTypesNarrowsIt()
        {
            var token = "UssTok" + System.Guid.NewGuid().ToString("N").Substring(0, 8);
            var path = _scratchFolder + "/Probe_" + token + ".uss";
            File.WriteAllText(Path.GetFullPath(path), ".probe { /* " + token + " */ color: red; }\n");
            try
            {
                CollectionAssert.Contains(Paths(ParseJson(await ScriptTools.FindInFile(token))), path);
                Assert.AreEqual(0, ParseJson(await ScriptTools.FindInFile(token, fileTypes: new[] { "cs" }))["totalMatches"].Value<int>());
            }
            finally
            {
                File.Delete(Path.GetFullPath(path));
                if (File.Exists(Path.GetFullPath(path) + ".meta")) File.Delete(Path.GetFullPath(path) + ".meta");
            }
        }

        [Test]
        public async Task AFolderThatDoesNotExist_IsNotFound_NotZeroMatches()
        {
            AssertError(await ScriptTools.FindInFile("anything", pathGlob: "Assets/NoSuchFolder_CodeSearch_7f3a"), "NotFound");
        }

        [Test]
        public async Task TheFiles_AreReadOffTheMainThread()
        {
            var main = System.Threading.Thread.CurrentThread.ManagedThreadId;
            var seen = new List<int>();
            TextSearch.ReadThreadForTests = id => { lock (seen) seen.Add(id); };
            try { await ScriptTools.FindInFile("public class CodeSearchTests", pathGlob: ThisFile); }
            finally { TextSearch.ReadThreadForTests = null; }
            Assert.IsNotEmpty(seen, "no file was read, so this measured nothing");
            CollectionAssert.DoesNotContain(seen, main, "a file was read on the main thread, which freezes the editor for the whole search");
        }
    }
}
