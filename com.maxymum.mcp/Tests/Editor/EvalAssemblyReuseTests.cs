// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using System.Text.RegularExpressions;
using Maxymum.Mcp.Tools;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks script_evaluate names its generated type by the snippet's content, so the same snippet reuses its loaded assembly.
    /// A fresh Guid on every call would load a new assembly each time, and Mono cannot unload one before a domain reload.
    /// </summary>
    [TestFixture]
    public class EvalAssemblyReuseTests
    {
        [Test]
        public void SourceKey_IsStableForTheSameSnippet()
        {
            const string snippet = "return UnityEngine.Application.unityVersion;";
            Assert.AreEqual(EvalTools.SourceKey(snippet), EvalTools.SourceKey(snippet),
                "the same source must map to the same assembly, or reuse can never hit");
        }

        [Test]
        public void SourceKey_DiffersForDifferentSnippets()
        {
            Assert.AreNotEqual(EvalTools.SourceKey("return 1;"), EvalTools.SourceKey("return 2;"),
                "distinct sources sharing a key would run the WRONG snippet's compiled code");
        }

        [Test]
        public void SourceKey_IsSensitiveToWhitespaceOnly_ByDesign()
        {
            // Not normalized, since a wrong merge would run code the caller did not send.
            Assert.AreNotEqual(EvalTools.SourceKey("return 1;"), EvalTools.SourceKey("return  1;"));
        }

        [Test]
        public void SourceKey_Is16HexChars()
        {
            // 64 bits, since a collision runs a different snippet's code.
            StringAssert.IsMatch("^[0-9a-f]{16}$", EvalTools.SourceKey("return 1;"));
        }

        [Test]
        public void EvalTools_DoesNotMintARandomAssemblyName()
        {
            var path = FindEvalToolsSource();
            Assert.IsNotNull(path, "EvalTools.cs not locatable. This guard READS source, so it asserts nothing until it can.");

            var text = File.ReadAllText(path);
            Assert.IsFalse(Regex.IsMatch(text, @"Guid\.NewGuid\(\)"),
                "EvalTools generates its assembly name from a hash of the snippet (SourceKey) so an " +
                "already-loaded assembly can be reused. A fresh Guid per call makes that impossible.");
        }

        private static string FindEvalToolsSource()
        {
            var pkg = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(EvalTools).Assembly);
            var roots = new[]
            {
                pkg?.resolvedPath,
                Path.GetFullPath("Packages/com.maxymum.mcp"),
            };

            foreach (var root in roots)
            {
                if (string.IsNullOrEmpty(root)) continue;
                var candidate = Path.Combine(root, "Editor", "Tools", "EvalTools.cs");
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }
    }
}
