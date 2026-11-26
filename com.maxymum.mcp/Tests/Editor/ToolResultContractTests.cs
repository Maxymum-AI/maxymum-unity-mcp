// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// What tool RESULTS promise, in cases where the call succeeds but the answer is wrong or
    /// unusable.
    /// </summary>
    [TestFixture]
    public class ToolResultContractTests
    {
        // A missing search folder must not become a console error
        // AssetDatabase.FindAssets logs an error for a missing folder and returns nothing.

        [Test]
        public void MissingFolder_IsAStructuredError_notAnEmptyResult()
        {
            var folder = "Assets/DefinitelyNotAFolder_" + System.Guid.NewGuid().ToString("N");
            var error = ToolError.ValidateSearchFolder(ref folder);

            Assert.IsNotNull(error, "a missing folder must be reported, not silently searched");
            Assert.IsTrue(error.IsError);
            var text = error.Content[0].Text;
            StringAssert.Contains("Folder", text);
            StringAssert.Contains(folder, text, "the message must name the folder that was asked for");
        }

        [Test]
        public void AnExistingFolder_Passes()
        {
            var folder = "Assets";
            Assert.IsNull(ToolError.ValidateSearchFolder(ref folder));
            Assert.AreEqual("Assets", folder);
        }

        [Test]
        public void TheFolderIsNormalizedBeforeUse()
        {
            // IsValidFolder rejects backslashes and trailing slashes, which users and the model both send.
            var backslashes = @"Assets\";
            Assert.IsNull(ToolError.ValidateSearchFolder(ref backslashes));
            Assert.AreEqual("Assets", backslashes);

            var trailing = "Assets/";
            Assert.IsNull(ToolError.ValidateSearchFolder(ref trailing));
            Assert.AreEqual("Assets", trailing);
        }

        [Test]
        public void EmptyOrNull_FallsBackToAssets()
        {
            string empty = "";
            Assert.IsNull(ToolError.ValidateSearchFolder(ref empty));
            Assert.AreEqual("Assets", empty);

            string nothing = null;
            Assert.IsNull(ToolError.ValidateSearchFolder(ref nothing));
            Assert.AreEqual("Assets", nothing);

            string whitespace = "   ";
            Assert.IsNull(ToolError.ValidateSearchFolder(ref whitespace));
            Assert.AreEqual("Assets", whitespace);
        }

        [Test]
        public void ScriptList_OnAMissingFolder_ReturnsTheErrorRatherThanSearching()
        {
            var missing = "Assets/NotThere_" + System.Guid.NewGuid().ToString("N");
            var result = ScriptTools.List(missing) as McpToolResult;

            Assert.IsNotNull(result, "expected the guard's structured error");
            Assert.IsTrue(result.IsError);
            StringAssert.Contains(missing, result.Content[0].Text);
        }

        // script_create says where the file landed
        // Tested on the message builder, because creating a script reloads the domain under the test session.

        [Test]
        public void CreatedMessage_CarriesBothTheRelativeAndAbsolutePath()
        {
            // A client outside the project root needs the absolute path to find the file.
            var msg = ScriptTools.CreatedMessage(
                "script", "Assets/Scripts/Player.cs", @"C:\proj\Assets\Scripts\Player.cs", noChange: false);

            StringAssert.Contains("Assets/Scripts/Player.cs", msg);
            StringAssert.Contains(@"C:\proj\Assets\Scripts\Player.cs", msg);
            StringAssert.DoesNotContain("no change", msg);
        }

        [Test]
        public void CreatedMessage_IdempotentRewrite_SaysSoAndStillCarriesThePath()
        {
            // The identical content case covers a retry after a permission timeout.
            var msg = ScriptTools.CreatedMessage(
                "script", "Assets/Scripts/Player.cs", @"C:\proj\Assets\Scripts\Player.cs", noChange: true);

            StringAssert.Contains("no change", msg);
            StringAssert.Contains(@"C:\proj\Assets\Scripts\Player.cs", msg);
        }

        [Test]
        public void CreatedMessage_LabelsTheTemplateVariant()
        {
            // script_create_from_template shares the builder, so its label has to survive.
            var msg = ScriptTools.CreatedMessage(
                "MonoBehaviour script", "Assets/A.cs", @"C:\proj\Assets\A.cs", noChange: false);
            StringAssert.Contains("MonoBehaviour script", msg);
        }
    }
}
