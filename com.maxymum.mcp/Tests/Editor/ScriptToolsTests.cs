// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class ScriptToolsTests : ToolTestBase
    {
        const string FixtureFolder = "ScriptToolsTests";
        string _scratchFolder;
        bool _importPendingAtStart;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            _scratchFolder = EnsureScratchFolder(FixtureFolder);
            _importPendingAtStart = Maxymum.Mcp.Editor.Unity.ToolBatch.IsUnityImportPending;
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            DeleteScratchFolder(FixtureFolder);
            // The scripts are gone, so restore the import pending flag, or the next run imports mid suite.
            Maxymum.Mcp.Editor.Unity.ToolBatch.UnityImportPendingForTests = _importPendingAtStart;
        }

        // ReplaceExact
        // Tested directly, so no .cs file is written and no recompile runs.

        [Test]
        public void ReplaceExact_UniqueMatch_Replaces()
        {
            var (content, error) = ScriptTools.ReplaceExact("int x = 1;", "x = 1", "x = 2", false);
            Assert.IsNull(error);
            Assert.AreEqual("int x = 2;", content);
        }

        [Test]
        public void ReplaceExact_NotFound_ReturnsError()
        {
            var (content, error) = ScriptTools.ReplaceExact("abc", "zzz", "q", false);
            Assert.IsNull(content);
            StringAssert.Contains("not found", error);
        }

        [Test]
        public void ReplaceExact_NotUnique_ReturnsError()
        {
            var (content, error) = ScriptTools.ReplaceExact("a a a", "a", "b", false);
            Assert.IsNull(content);
            StringAssert.Contains("not unique", error);
        }

        [Test]
        public void ReplaceExact_ReplaceAll_ReplacesEvery()
        {
            var (content, error) = ScriptTools.ReplaceExact("a a a", "a", "b", true);
            Assert.IsNull(error);
            Assert.AreEqual("b b b", content);
        }

        [Test]
        public void ReplaceExact_EmptyFind_ReturnsError()
        {
            var (content, error) = ScriptTools.ReplaceExact("abc", "", "x", false);
            Assert.IsNull(content);
            StringAssert.Contains("empty", error);
        }

        [Test]
        public void Read_MissingFile_ReturnsFileNotFound()
        {
            AssertError(ScriptTools.Read("Assets/__no_such_script_xyz.cs"), "FileNotFound");
        }

        [Test]
        public async Task Update_MissingFile_ReturnsFileNotFound()
        {
            AssertError(
                await ScriptTools.Update("Assets/__no_such_script_xyz.cs", "// content"),
                "FileNotFound");
        }

        [Test]
        public async Task Append_MissingFile_ReturnsFileNotFound()
        {
            AssertError(
                await ScriptTools.Append("Assets/__no_such_script_xyz.cs", "// content"),
                "FileNotFound");
        }

        [Test]
        public void List_OnAssetsFolder_ReturnsPaginationEnvelope()
        {
            var info = ParseJson(ScriptTools.List("Assets"));
            Assert.IsNotNull(info["scripts"], "expected scripts array");
            Assert.IsNotNull(info["totalCount"]);
            Assert.IsNotNull(info["returned"]);
            Assert.IsNotNull(info["offset"]);
            Assert.IsNotNull(info["truncated"]);
            Assert.AreEqual(0, info["offset"].Value<int>());
        }

        [Test]
        public void List_Pagination_OffsetAndLimitClampReturnedAndSetTruncated()
        {
            // Expectations come from the reported totalCount, so any number of scripts under Assets works.
            var info = ParseJson(ScriptTools.List("Assets", limit: 1, offset: 0));
            int total = info["totalCount"].Value<int>();
            int returned = info["returned"].Value<int>();
            Assert.LessOrEqual(returned, 1, "limit=1 must cap returned at 1");
            Assert.AreEqual(((JArray)info["scripts"]).Count, returned, "returned must match scripts array length");
            Assert.AreEqual(total > 1, info["truncated"].Value<bool>(), "truncated must reflect total vs page");
        }

        [Test]
        public void FindByType_EmptyName_ReturnsInvalidArgument()
        {
            AssertError(ScriptTools.FindByType(""), "InvalidArgument");
        }

        [Test]
        public void FindByType_UnknownType_ReturnsNotFound()
        {
            AssertError(ScriptTools.FindByType("DefinitelyNotARealType_xyz"), "NotFound");
        }

        [Test]
        public async Task CreateFromTemplate_BadTemplate_ReturnsInvalidArgument()
        {
            // The path does not exist yet, so the bad template is the first failure.
            AssertError(
                await ScriptTools.CreateFromTemplate(
                    _scratchFolder + "/BadTemplate.cs", "BadTemplate", "NotARealTemplate"),
                "InvalidArgument");
        }

        [Test]
        public async Task Create_ExistingFileDifferentContent_ReturnsConflict()
        {
            // Write directly so Unity neither imports nor compiles it. The precheck reads only the file system.
            var path = _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + ".cs";
            File.WriteAllText(path, "// existing content");

            var result = await ScriptTools.Create(path, "// different content");
            AssertError(result, "Conflict");
            var body = JObject.Parse(Normalize(result).Content[0].Text);
            StringAssert.Contains("already exists", body["message"].Value<string>());
        }

        [Test]
        public async Task Create_ExistingFileSameContent_ReturnsIdempotentSkip()
        {
            // The precheck lets identical content through, so a retry skips the write and the domain reload.
            var path = _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + ".cs";
            const string content = "// stable content";
            File.WriteAllText(path, content);

            var result = await ScriptTools.Create(path, content);
            AssertSuccess(result);
            StringAssert.Contains("no change", Normalize(result).Content[0].Text);
        }

        [Test]
        public async Task CreateFromTemplate_ExistingFileDifferentContent_ReturnsConflict()
        {
            var path = _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + ".cs";
            File.WriteAllText(path, "// some other content");

            var result = await ScriptTools.CreateFromTemplate(path, "MyClass", "MonoBehaviour");
            AssertError(result, "Conflict");
            var body = JObject.Parse(Normalize(result).Content[0].Text);
            StringAssert.Contains("already exists", body["message"].Value<string>());
        }

        [Test]
        public void CompileCheck_ReturnsExpectedKeys()
        {
            var info = ParseJson(ScriptTools.CompileCheck());
            Assert.IsNotNull(info["isCompiling"]);
            Assert.IsNotNull(info["assemblies"]);
        }

        [Test]
        public void GetCompileErrors_ReturnsEntriesArray()
        {
            var info = ParseJson(ScriptTools.GetCompileErrors());
            Assert.IsNotNull(info["entries"]);
            Assert.IsNotNull(info["errorCount"]);
            Assert.IsNotNull(info["warningCount"]);
        }

        // CheckSyntax
        // Tested directly, so no .cs file is written. Every reported issue is certainly broken C#.

        [Test]
        public void CheckSyntax_BalancedClass_NoIssues()
        {
            var issues = ScriptTools.CheckSyntax("public class X { void M() { int a = 1; } }");
            Assert.IsEmpty(issues);
        }

        [Test]
        public void CheckSyntax_UnclosedBrace_ReportsIssue()
        {
            var issues = ScriptTools.CheckSyntax("class X { void M() { ");
            Assert.IsNotEmpty(issues);
        }

        [Test]
        public void CheckSyntax_ExtraClosingBrace_ReportsIssue()
        {
            var issues = ScriptTools.CheckSyntax("class X { } }");
            Assert.IsNotEmpty(issues);
        }

        [Test]
        public void CheckSyntax_MismatchedDelimiter_ReportsIssue()
        {
            var issues = ScriptTools.CheckSyntax("class X { void M() ] }");
            Assert.IsNotEmpty(issues);
        }

        [Test]
        public void CheckSyntax_BracesInsideStringAndComment_NotCounted()
        {
            // Braces in a string and a comment do not count. Only the class body is a real pair.
            const string src = "class X { string s = \"} not real {\"; /* } also fake { */ }";
            var issues = ScriptTools.CheckSyntax(src);
            Assert.IsEmpty(issues, "string/comment contents must be ignored by the balance scan");
        }

        [Test]
        public void CheckSyntax_VerbatimStringWithBraces_NotCounted()
        {
            const string src = "class X { string s = @\"line1 } { line2\"; }";
            var issues = ScriptTools.CheckSyntax(src);
            Assert.IsEmpty(issues);
        }

        [Test]
        public void CheckSyntax_UnterminatedString_ReportsIssue()
        {
            var issues = ScriptTools.CheckSyntax("class X { string s = \"oops; }");
            Assert.IsNotEmpty(issues);
        }

        [Test]
        public void CheckSyntax_InterpolatedStringWithNestedQuotesAndBraces_NotCounted()
        {
            // Nested quotes and a ternary inside an interpolation hole are legal and must not block a write.
            const string src = "class X { void M(bool b) { var s = $\"val: {(b ? \"yes\" : \"no\")} done\"; } }";
            var issues = ScriptTools.CheckSyntax(src);
            Assert.IsEmpty(issues, "interpolation holes with nested quotes/braces must not false-positive");
        }

        [Test]
        public void CheckSyntax_BraceInCharLiteral_NotCounted()
        {
            // A '{' as a char literal must not count toward brace balance.
            const string src = "class X { char c = '{'; }";
            var issues = ScriptTools.CheckSyntax(src);
            Assert.IsEmpty(issues);
        }

        [Test]
        public void CheckSyntax_ValidButUnknownType_NoIssues()
        {
            // The type does not exist but the syntax is fine, and semantics are the compiler's job.
            const string src = @"using UnityEngine;
public class Probe : MonoBehaviour {
    void Start() { var x = SomeUndefinedType.DoThing(42); Debug.Log(x); }
}";
            var issues = ScriptTools.CheckSyntax(src);
            Assert.IsEmpty(issues, "semantic errors must not be flagged by the structural gate");
        }

        // script_create syntax gate

        [Test]
        public async Task Create_SyntacticallyBroken_ReturnsInvalidArgumentAndDoesNotWrite()
        {
            var path = _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + ".cs";
            // The syntax gate runs before any write, so the file never reaches disk.
            var result = await ScriptTools.Create(path, "public class Broken { void M() { ");

            AssertError(result, "InvalidArgument");
            Assert.IsFalse(File.Exists(Path.GetFullPath(path)),
                "syntax-broken script must NOT be written to disk");
        }

        [Test]
        public void CheckSyntaxForWrite_ValidButUnknownType_DoesNotBlock()
        {
            // The gate returns null for valid syntax with an unresolved type, so script_create would write it.
            const string content = @"using UnityEngine;
public class UnknownTypeProbe : MonoBehaviour {
    void Start() { var v = TotallyMadeUpType.Create(); Debug.Log(v); }
}";
            Assert.IsNull(ScriptTools.CheckSyntaxForWrite(content),
                "semantic-only errors (unknown type) must not block the write");
        }

        [Test]
        public async Task Create_ValidSyntaxUnknownType_WritesFile()
        {
            // An open ToolBatch lets Create run the gate and write without an inline refresh.
            var path = _scratchFolder + "/" + TestContext.CurrentContext.Test.Name + ".cs";
            var fullPath = Path.GetFullPath(path);
            const string content = @"using UnityEngine;
public class UnknownTypeProbe : MonoBehaviour {
    void Start() { var v = TotallyMadeUpType.Create(); Debug.Log(v); }
}";

            var previousIgnore = UnityEngine.TestTools.LogAssert.ignoreFailingMessages;
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            await Maxymum.Mcp.Editor.Unity.ToolBatch.BeginAsync();
            try
            {
                var result = await ScriptTools.Create(path, content);
                AssertSuccess(result);
                Assert.IsTrue(File.Exists(fullPath),
                    "valid-syntax script must be written even when it references an unknown type");
            }
            finally
            {
                // Delete before closing so the batch refresh sees no assembly change.
                if (File.Exists(fullPath)) File.Delete(fullPath);
                var meta = fullPath + ".meta";
                if (File.Exists(meta)) File.Delete(meta);
                // The test runner holds a requested compile until the run ends, and every later
                // script_evaluate build waits behind it. The script is gone, so the batch requests none.
                Maxymum.Mcp.Editor.Unity.ToolBatch.ForgetScriptChangesForTest();
                // Nothing is left to compile, so a short timeout balances the refcount without the long wait.
                await Maxymum.Mcp.Editor.Unity.ToolBatch.EndAsync(startTimeoutSeconds: 1);
                UnityEngine.TestTools.LogAssert.ignoreFailingMessages = previousIgnore;
            }
        }

        // script_find_in_file

        [Test]
        public async Task FindInFile_EmptyQuery_ReturnsInvalidArgument()
        {
            AssertError(await ScriptTools.FindInFile(""), "InvalidArgument");
        }

        [Test]
        public async Task FindInFile_LiteralMatch_FindsToken()
        {
            var token = "FindMarker_" + System.Guid.NewGuid().ToString("N").Substring(0, 8);
            var path = WriteScratchScript("LiteralProbe", $"// marker {token}\nclass LiteralProbe {{ }}");
            try
            {
                var info = ParseJson(await ScriptTools.FindInFile(token));
                Assert.GreaterOrEqual(info["totalMatches"].Value<int>(), 1, "literal token must be found");
                var matches = (JArray)info["matches"];
                Assert.IsTrue(matches.Count >= 1);
                var first = (JObject)matches[0];
                StringAssert.Contains(token, first["text"].Value<string>());
                Assert.IsNotNull(first["line"]);
                Assert.IsNotNull(first["column"]);
                StringAssert.EndsWith(".cs", first["path"].Value<string>());
            }
            finally { DeleteScratch(path); }
        }

        [Test]
        public async Task FindInFile_RegexMatch_FindsPattern()
        {
            var token = "Rx" + System.Guid.NewGuid().ToString("N").Substring(0, 8);
            var path = WriteScratchScript("RegexProbe", $"class {token}_Alpha {{ }}\nclass {token}_Beta {{ }}");
            try
            {
                var info = ParseJson(await ScriptTools.FindInFile($"{token}_(Alpha|Beta)", regex: true));
                Assert.AreEqual(2, info["totalMatches"].Value<int>(), "regex must match both class lines");
            }
            finally { DeleteScratch(path); }
        }

        [Test]
        public async Task FindInFile_BadRegex_ReturnsInvalidArgument()
        {
            AssertError(await ScriptTools.FindInFile("(unclosed", regex: true), "InvalidArgument");
        }

        [Test]
        public async Task FindInFile_CaseSensitivity_Respected()
        {
            var token = "CaseTok" + System.Guid.NewGuid().ToString("N").Substring(0, 8);
            var path = WriteScratchScript("CaseProbe", $"// {token}\nclass CaseProbe {{ }}");
            try
            {
                var sensitive = ParseJson(await ScriptTools.FindInFile(token.ToLowerInvariant(), caseSensitive: true));
                Assert.AreEqual(0, sensitive["totalMatches"].Value<int>());

                var insensitive = ParseJson(await ScriptTools.FindInFile(token.ToLowerInvariant(), caseSensitive: false));
                Assert.GreaterOrEqual(insensitive["totalMatches"].Value<int>(), 1);
            }
            finally { DeleteScratch(path); }
        }

        [Test]
        public async Task FindInFile_PathGlob_ScopesSearch()
        {
            var token = "GlobTok" + System.Guid.NewGuid().ToString("N").Substring(0, 8);
            var inScope = WriteScratchScript("GlobInScope", $"// {token}\nclass GlobInScope {{ }}");
            // Same token under a sibling scratch folder that the glob excludes.
            var otherFolder = EnsureScratchFolder(FixtureFolder + "_GlobOther");
            var outOfScopePath = otherFolder + "/GlobOut.cs";
            File.WriteAllText(outOfScopePath, $"// {token}\nclass GlobOut {{ }}");
            try
            {
                var info = ParseJson(await ScriptTools.FindInFile(token, pathGlob: _scratchFolder + "/**"));
                var matches = (JArray)info["matches"];
                foreach (JObject m in matches)
                    StringAssert.StartsWith(_scratchFolder, m["path"].Value<string>(),
                        "pathGlob must restrict results to the scoped folder");
                Assert.GreaterOrEqual(info["totalMatches"].Value<int>(), 1, "in-scope file must still match");
            }
            finally
            {
                DeleteScratch(inScope);
                DeleteScratchFolder(FixtureFolder + "_GlobOther");
            }
        }

        [Test]
        public async Task FindInFile_Pagination_OffsetAndMaxResults()
        {
            var token = "PageTok" + System.Guid.NewGuid().ToString("N").Substring(0, 8);
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < 5; i++) sb.Append("// ").Append(token).Append(' ').Append(i).Append('\n');
            var path = WriteScratchScript("PageProbe", sb + "class PageProbe { }");
            try
            {
                var full = ParseJson(await ScriptTools.FindInFile(token, pathGlob: _scratchFolder + "/**"));
                Assert.AreEqual(5, full["totalMatches"].Value<int>());

                var page = ParseJson(await ScriptTools.FindInFile(
                    token, pathGlob: _scratchFolder + "/**", maxResults: 2, offset: 1));
                Assert.AreEqual(5, page["totalMatches"].Value<int>(), "totalMatches counts all, not just the page");
                Assert.AreEqual(2, page["returned"].Value<int>());
                Assert.AreEqual(1, page["offset"].Value<int>());
                Assert.IsTrue(page["truncated"].Value<bool>(), "more matches remain beyond the page");
            }
            finally { DeleteScratch(path); }
        }

        [Test]
        public async Task FindInFile_ContextLines_IncludesSurroundingLines()
        {
            var token = "CtxTok" + System.Guid.NewGuid().ToString("N").Substring(0, 8);
            var path = WriteScratchScript("CtxProbe", $"// above\n// {token}\n// below\nclass CtxProbe {{ }}");
            try
            {
                var info = ParseJson(await ScriptTools.FindInFile(
                    token, pathGlob: _scratchFolder + "/**", contextLines: 1));
                var first = (JObject)((JArray)info["matches"])[0];
                var ctx = (JArray)first["context"];
                Assert.AreEqual(3, ctx.Count, "1 line of context each side → 3 lines total");
            }
            finally { DeleteScratch(path); }
        }

        // Scratch file helpers
        // FindInFile reads the file system, so these are written with File.WriteAllText and never imported, which avoids a domain reload.

        private string WriteScratchScript(string name, string content)
        {
            var path = _scratchFolder + "/" + name + "_" + System.Guid.NewGuid().ToString("N").Substring(0, 8) + ".cs";
            File.WriteAllText(Path.GetFullPath(path), content);
            return path;
        }

        private static void DeleteScratch(string projectRelativePath)
        {
            var full = Path.GetFullPath(projectRelativePath);
            if (File.Exists(full)) File.Delete(full);
            var meta = full + ".meta";
            if (File.Exists(meta)) File.Delete(meta);
        }
    }
}
