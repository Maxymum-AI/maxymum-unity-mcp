// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Core.Serialization;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class McpToolResultSerializationTests
    {
        [Test]
        public void Success_SerializesToCorrectFormat()
        {
            var result = McpToolResult.Success("hello world");
            var json = McpJsonSerializer.SerializeToJObject(result);

            Assert.IsFalse(json["isError"].Value<bool>());
            var content = json["content"] as JArray;
            Assert.IsNotNull(content);
            Assert.AreEqual(1, content.Count);
            Assert.AreEqual("text", content[0]["type"].Value<string>());
            Assert.AreEqual("hello world", content[0]["text"].Value<string>());
        }

        [Test]
        public void Error_SerializesWithIsErrorTrue()
        {
            var result = McpToolResult.Error("something broke");
            var json = McpJsonSerializer.SerializeToJObject(result);

            Assert.IsTrue(json["isError"].Value<bool>());
            var content = json["content"] as JArray;
            var body = JObject.Parse(content[0]["text"].Value<string>());
            Assert.AreEqual("something broke", body["message"].Value<string>());
        }

        [Test]
        public void MultipleContent_SerializesAll()
        {
            var result = new McpToolResult();
            result.Content.Add(McpContent.TextContent("line 1"));
            result.Content.Add(McpContent.TextContent("line 2"));

            var json = McpJsonSerializer.SerializeToJObject(result);
            var content = json["content"] as JArray;
            Assert.AreEqual(2, content.Count);
            Assert.AreEqual("line 1", content[0]["text"].Value<string>());
            Assert.AreEqual("line 2", content[1]["text"].Value<string>());
        }

        [Test]
        public void ImageContent_SerializesBase64()
        {
            var result = new McpToolResult();
            result.Content.Add(McpContent.ImageContent(new byte[] { 1, 2, 3 }, "image/png"));

            var json = McpJsonSerializer.SerializeToJObject(result);
            var content = json["content"] as JArray;
            Assert.AreEqual("image", content[0]["type"].Value<string>());
            Assert.AreEqual("image/png", content[0]["mimeType"].Value<string>());
            Assert.IsNotNull(content[0]["data"].Value<string>());
        }
    }
}
