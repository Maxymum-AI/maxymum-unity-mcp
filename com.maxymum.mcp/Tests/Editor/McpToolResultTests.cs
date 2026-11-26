// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class McpToolResultTests
    {
        [Test]
        public void Success_CreatesResultWithTextContent()
        {
            var result = McpToolResult.Success("hello");

            Assert.IsFalse(result.IsError);
            Assert.AreEqual(1, result.Content.Count);
            Assert.AreEqual("text", result.Content[0].Type);
            Assert.AreEqual("hello", result.Content[0].Text);
        }

        [Test]
        public void Error_CreatesResultWithIsErrorTrue()
        {
            var result = McpToolResult.Error("bad stuff");

            Assert.IsTrue(result.IsError);
            Assert.AreEqual(1, result.Content.Count);

            var body = JObject.Parse(result.Content[0].Text);
            Assert.AreEqual("bad stuff", body["message"].Value<string>());
        }

        [Test]
        public void Error_WithHintAndKind_EmbedsFieldsInBody()
        {
            var result = McpToolResult.Error("parent not found", hint: "check scene hierarchy", kind: "NotFound", tool: "gameobject_create");

            var body = JObject.Parse(result.Content[0].Text);
            Assert.AreEqual("parent not found", body["message"].Value<string>());
            Assert.AreEqual("check scene hierarchy", body["hint"].Value<string>());
            Assert.AreEqual("NotFound", body["kind"].Value<string>());
            Assert.AreEqual("gameobject_create", body["tool"].Value<string>());
        }

        [Test]
        public void Error_EscapesSpecialCharacters()
        {
            var result = McpToolResult.Error("line1\nline2 \"quoted\" \\backslash");

            var body = JObject.Parse(result.Content[0].Text);
            Assert.AreEqual("line1\nline2 \"quoted\" \\backslash", body["message"].Value<string>());
        }

        [Test]
        public void Success_EmptyString_CreatesContent()
        {
            var result = McpToolResult.Success("");

            Assert.IsFalse(result.IsError);
            Assert.AreEqual(1, result.Content.Count);
            Assert.AreEqual("", result.Content[0].Text);
        }

        [Test]
        public void TextContent_SetsTypeAndText()
        {
            var content = McpContent.TextContent("test text");

            Assert.AreEqual("text", content.Type);
            Assert.AreEqual("test text", content.Text);
        }

        [Test]
        public void ImageContent_SetsTypeAndBase64Data()
        {
            var bytes = new byte[] { 0x89, 0x50, 0x4E, 0x47 };
            var content = McpContent.ImageContent(bytes, "image/png");

            Assert.AreEqual("image", content.Type);
            Assert.AreEqual(System.Convert.ToBase64String(bytes), content.Data);
            Assert.AreEqual("image/png", content.MimeType);
        }
    }
}
