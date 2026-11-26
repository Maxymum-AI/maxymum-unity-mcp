// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

namespace Maxymum.Mcp.Editor.Tests
{
    // The waiter tools need Unity events a test run cannot trigger reliably, so these cover validation, the snapshot and the shortcut when nothing compiles.
    [TestFixture]
    public class DebugToolsTests : ToolTestBase
    {
        [Test]
        public async Task WaitForCompilation_NotCompiling_ReturnsImmediately()
        {
            // Nothing compiles during a test run, so the tool answers at once.
            Assert.IsFalse(EditorApplication.isCompiling, "precondition: editor should not be compiling");
            var json = ParseJson(await DebugTools.WaitForCompilation(timeoutSeconds: 5));
            // Before any compile this session the outcome is unknown and the fields are left out.
            if (!Maxymum.Mcp.Editor.Unity.UnityEventBridge.HasCompilationRecord)
            {
                Assert.IsNull(json["success"], json.ToString());
                StringAssert.Contains("unknown", json["note"]?.Value<string>(), json.ToString());
                return;
            }
            Assert.IsNotNull(json["success"]);
            Assert.IsNotNull(json["errorCount"]);
            Assert.IsNotNull(json["warningCount"]);
        }

        [Test]
        public async Task WaitForLogMatch_InvalidRegex_ReturnsInvalidArgument()
        {
            // Unbalanced parentheses make the Regex constructor throw.
            AssertError(await DebugTools.WaitForLogMatch("("), "InvalidArgument");
        }

        [Test]
        public async Task WaitForPlayMode_InvalidTargetState_ReturnsInvalidArgument()
        {
            AssertError(await DebugTools.WaitForPlayMode("not_a_state", timeoutSeconds: 1),
                "InvalidArgument");
        }

        [Test]
        public async Task WaitForSeconds_ShortDelay_Succeeds()
        {
            var r = await DebugTools.WaitForSeconds(0.1f);
            AssertSuccess(r);
        }

        [Test]
        public void Snapshot_ReturnsExpectedFields()
        {
            var json = ParseJson(DebugTools.Snapshot(recentErrorCount: 0));
            Assert.IsNotNull(json["isCompiling"]);
            Assert.IsNotNull(json["isPlaying"]);
            Assert.IsNotNull(json["isPaused"]);
            Assert.IsNotNull(json["errorCount"]);
            Assert.IsNotNull(json["warningCount"]);
            Assert.IsNotNull(json["logCount"]);
        }
    }
}
