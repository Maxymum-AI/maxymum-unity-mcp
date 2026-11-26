// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    // Evaluate compiles with Unity's AssemblyBuilder, which is slow in the test runner, so these cover the reject list and validation only.
    [TestFixture]
    public class EvalToolsTests : ToolTestBase
    {
        [Test]
        public async Task Evaluate_EmptyCode_ReturnsInvalidArgument()
        {
            AssertError(await EvalTools.Evaluate(""), "InvalidArgument");
        }

        [Test]
        public async Task Evaluate_WhitespaceOnly_ReturnsInvalidArgument()
        {
            AssertError(await EvalTools.Evaluate("   \n\t  "), "InvalidArgument");
        }

        [Test]
        public async Task Evaluate_BannedIOToken_ReturnsConflict()
        {
            AssertError(
                await EvalTools.Evaluate("var x = System.IO.File.ReadAllText(\"a\");"),
                "Conflict");
        }

        [Test]
        public async Task Evaluate_BannedProcessToken_ReturnsConflict()
        {
            AssertError(
                await EvalTools.Evaluate("System.Diagnostics.Process.Start(\"x\");"),
                "Conflict");
        }

        // StreamWriter and BinaryWriter are on the list because they are the most obvious way to
        // write a file. The list is a heuristic for catching accidents and not a security
        // boundary. It has to catch the accident a caller is most likely to have.
        [Test]
        public async Task Evaluate_BannedStreamWriterToken_ReturnsConflict()
        {
            AssertError(
                await EvalTools.Evaluate("using (var w = new System.IO.StreamWriter(\"a\")) w.Write(\"x\");"),
                "Conflict");
        }

        [Test]
        public async Task Evaluate_BannedBinaryWriterToken_ReturnsConflict()
        {
            AssertError(
                await EvalTools.Evaluate("var w = new System.IO.BinaryWriter(null);"),
                "Conflict");
        }

        [Test]
        public async Task Evaluate_ReadOnly_RejectsAssetDatabaseWrite()
        {
            AssertError(
                await EvalTools.Evaluate(
                    "AssetDatabase.DeleteAsset(\"Assets/x\");",
                    readOnly: true),
                "Conflict");
        }

        [Test]
        public async Task Evaluate_ReadOnly_RejectsDestroyImmediate()
        {
            AssertError(
                await EvalTools.Evaluate(
                    "DestroyImmediate(null);",
                    readOnly: true),
                "Conflict");
        }
    }
}
