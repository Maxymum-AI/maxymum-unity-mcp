// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// The <c>script_evaluate</c> wrapper owns the snippet's <c>using</c> directives, so any
    /// ambiguity it creates is unfixable from inside the snippet.
    /// <para/>
    /// It imports both <c>System</c> and <c>UnityEngine</c>, so a snippet that says <c>Object</c>
    /// fails with <c>error CS0104: 'Object' is an ambiguous reference between 'UnityEngine.Object'
    /// and 'object'</c>. The snippet author cannot add an alias, so the wrapper resolves it.
    /// </summary>
    [TestFixture]
    public class EvalWrapperTests
    {
        private static string Wrapped(string body = "return 1;")
            => EvalTools.BuildWrappedSource("McpEvalTest", "__Probe", body);

        [Test]
        public void TheAmbiguityConditionsAreStillPresent()
        {
            // System and UnityEngine both define Object, so bare Object needs this alias.
            var src = Wrapped();
            StringAssert.Contains("using System;", src);
            StringAssert.Contains("using UnityEngine;", src);
        }

        [Test]
        public void BareObjectIsAliasedToTheUnityOne()
        {
            StringAssert.Contains("using Object = UnityEngine.Object;", Wrapped());
        }

        [Test]
        public void TheAliasComesAfterTheImportsThatCauseTheClash()
        {
            // A using alias must follow the plain usings, or every eval fails to compile.
            var src = Wrapped();
            Assert.Greater(src.IndexOf("using Object = UnityEngine.Object;", System.StringComparison.Ordinal),
                src.IndexOf("using UnityEngine;", System.StringComparison.Ordinal));
        }

        [Test]
        public void TheSnippetBodyIsStillInjected()
        {
            // A template that drops the body makes every eval return null and report success.
            StringAssert.Contains("return 42;", Wrapped("return 42;"));
        }

        [Test]
        public void TheSchemaTellsTheModelWhatBareObjectMeans()
        {
            // A model wanting System.Object must learn to write object. The code parameter carries that note.
            var tool = Maxymum.Mcp.Editor.Unity.McpServerBootstrap.Server?.FindTool("script_evaluate");
            if (tool == null) Assert.Ignore("MCP server not running in this editor session.");

            var codeDesc = tool.InputSchema?["properties"]?["code"]?["description"]?.ToString() ?? "";
            Assert.IsNotEmpty(codeDesc, "The `code` parameter must carry the snippet contract.");
            StringAssert.Contains("aliased to UnityEngine.Object", codeDesc);
        }
    }
}
