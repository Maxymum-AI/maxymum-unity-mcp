// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    // Clients branch on kind, so these factories' kind values are a contract.
    [TestFixture]
    public class ToolErrorTests
    {
        static JObject Body(McpToolResult r)
        {
            Assert.IsNotNull(r);
            Assert.IsTrue(r.IsError, "factory must produce IsError=true");
            Assert.AreEqual(1, r.Content.Count);
            return JObject.Parse(r.Content[0].Text);
        }

        [Test]
        public void NotFound_HasKindAndMessage()
        {
            var body = Body(ToolError.NotFound("GameObject", "Cube"));
            Assert.AreEqual("NotFound", body["kind"]?.Value<string>());
            Assert.AreEqual("GameObject not found: 'Cube'", body["message"]?.Value<string>());
            StringAssert.Contains(McpToolNames.GameObjectFind, body["hint"]?.Value<string>());
        }

        [Test]
        public void NotFound_WithSuggestion_PointsAtTheTool()
        {
            // The hint names the suggested tool, never the `what` argument.
            var body = Body(ToolError.NotFound("class", "Foo", suggestion: "type_list"));
            Assert.AreEqual("Call type_list to see what exists, then retry with an exact name.", body["hint"]?.Value<string>());
        }

        [Test]
        public void InvalidArgument_WithAllowedList_FormatsCommaSeparated()
        {
            var body = Body(ToolError.InvalidArgument("mode", "fast",
                allowed: new[] { "EditMode", "PlayMode" }));
            Assert.AreEqual("InvalidArgument", body["kind"]?.Value<string>());
            Assert.AreEqual("Invalid mode: 'fast'. Allowed: EditMode, PlayMode",
                body["message"]?.Value<string>());
        }

        [Test]
        public void InvalidArgument_WithoutAllowed_OmitsAllowedSuffix()
        {
            // Without the cast, overload resolution picks InvalidArgument(string message, string hint).
            var body = Body(ToolError.InvalidArgument("mode", (object)"fast"));
            Assert.AreEqual("Invalid mode: 'fast'", body["message"]?.Value<string>());
        }

        [Test]
        public void InvalidArgument_MessageOverload()
        {
            var body = Body(ToolError.InvalidArgument("Width must be > 0", hint: "try 1920"));
            Assert.AreEqual("InvalidArgument", body["kind"]?.Value<string>());
            Assert.AreEqual("Width must be > 0", body["message"]?.Value<string>());
            Assert.AreEqual("try 1920", body["hint"]?.Value<string>());
        }

        [Test]
        public void WrongMode_FormatsExpectedAndActual()
        {
            var body = Body(ToolError.WrongMode("PlayMode", "EditMode"));
            Assert.AreEqual("WrongMode", body["kind"]?.Value<string>());
            Assert.AreEqual("Operation requires PlayMode; editor is in EditMode",
                body["message"]?.Value<string>());
        }

        [Test]
        public void Conflict_PassesMessageThrough()
        {
            var body = Body(ToolError.Conflict("Asset already exists", hint: "use overwrite=true"));
            Assert.AreEqual("Conflict", body["kind"]?.Value<string>());
            Assert.AreEqual("Asset already exists", body["message"]?.Value<string>());
            Assert.AreEqual("use overwrite=true", body["hint"]?.Value<string>());
        }

        [Test]
        public void FileNotFound_FormatsPath()
        {
            var body = Body(ToolError.FileNotFound("Assets/missing.png"));
            Assert.AreEqual("FileNotFound", body["kind"]?.Value<string>());
            Assert.AreEqual("File not found: 'Assets/missing.png'", body["message"]?.Value<string>());
        }

        [Test]
        public void MissingPackage_DefaultsHintToInstallInstruction()
        {
            var body = Body(ToolError.MissingPackage("com.unity.addressables"));
            Assert.AreEqual("MissingPackage", body["kind"]?.Value<string>());
            Assert.AreEqual("Required Unity package is not installed: com.unity.addressables",
                body["message"]?.Value<string>());
            Assert.AreEqual("Install 'com.unity.addressables' via Package Manager.",
                body["hint"]?.Value<string>());
        }

        [Test]
        public void MissingPackage_RespectsExplicitHint()
        {
            var body = Body(ToolError.MissingPackage("com.unity.x", hint: "see docs"));
            Assert.AreEqual("see docs", body["hint"]?.Value<string>());
        }

        [Test]
        public void Unsupported_HasKindAndMessage()
        {
            var body = Body(ToolError.Unsupported("Not available in 2021.3"));
            Assert.AreEqual("Unsupported", body["kind"]?.Value<string>());
            Assert.AreEqual("Not available in 2021.3", body["message"]?.Value<string>());
        }
    }
}
