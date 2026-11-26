// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Core.Serialization;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class McpAnnotationsSerializationTests
    {
        [Test]
        public void Annotations_WithAudienceAndPriority_SerializesCorrectly()
        {
            var content = McpContent.TextContent("hello");
            content.Annotations = new McpAnnotations
            {
                Audience = new[] { "user" },
                Priority = 0.8f
            };

            var json = McpJsonSerializer.SerializeToJObject(content);

            Assert.IsNotNull(json["annotations"]);
            Assert.AreEqual("user", json["annotations"]["audience"][0].Value<string>());
            Assert.AreEqual(0.8f, json["annotations"]["priority"].Value<float>(), 0.001f);
        }

        [Test]
        public void Annotations_WithOnlyAudience_OmitsPriority()
        {
            var content = McpContent.TextContent("hello");
            content.Annotations = new McpAnnotations
            {
                Audience = new[] { "user", "assistant" }
            };

            var json = McpJsonSerializer.SerializeToJObject(content);

            Assert.IsNotNull(json["annotations"]);
            Assert.AreEqual(2, ((JArray)json["annotations"]["audience"]).Count);
            Assert.IsNull(json["annotations"]["priority"]);
        }

        [Test]
        public void Content_WithoutAnnotations_OmitsField()
        {
            var content = McpContent.TextContent("no annotations");

            var json = McpJsonSerializer.SerializeToJObject(content);

            Assert.IsNull(json["annotations"]);
            Assert.AreEqual("text", json["type"].Value<string>());
            Assert.AreEqual("no annotations", json["text"].Value<string>());
        }

        [Test]
        public void ToolResult_WithAnnotatedContent_SerializesCorrectly()
        {
            var result = McpToolResult.Success("visible to user");
            result.Content[0].Annotations = new McpAnnotations
            {
                Audience = new[] { "user" },
                Priority = 1.0f
            };

            var json = McpJsonSerializer.SerializeToJObject(result);

            var firstContent = json["content"][0];
            Assert.IsNotNull(firstContent["annotations"]);
            Assert.AreEqual("user", firstContent["annotations"]["audience"][0].Value<string>());
        }

        [Test]
        public void ToolResult_WithMixedAnnotations_SerializesCorrectly()
        {
            var result = new McpToolResult();

            var userContent = McpContent.TextContent("For the user");
            userContent.Annotations = new McpAnnotations { Audience = new[] { "user" } };
            result.Content.Add(userContent);

            var assistantContent = McpContent.TextContent("{\"data\": 42}");
            assistantContent.Annotations = new McpAnnotations { Audience = new[] { "assistant" } };
            result.Content.Add(assistantContent);

            var json = McpJsonSerializer.SerializeToJObject(result);

            Assert.AreEqual(2, ((JArray)json["content"]).Count);
            Assert.AreEqual("user", json["content"][0]["annotations"]["audience"][0].Value<string>());
            Assert.AreEqual("assistant", json["content"][1]["annotations"]["audience"][0].Value<string>());
        }
    }
}
