// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using Maxymum.Mcp.Core.Serialization;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class McpJsonSerializerTests
    {
        private class Sample
        {
            public string FirstName { get; set; }
            public int RetryCount { get; set; }
            public string OptionalNote { get; set; }
            public List<string> Tags { get; set; }
        }

        [Test]
        public void Serialize_UsesCamelCasePropertyNames()
        {
            var json = McpJsonSerializer.Serialize(new Sample { FirstName = "Sam", RetryCount = 3 });
            var obj = JObject.Parse(json);

            Assert.IsTrue(obj.ContainsKey("firstName"));
            Assert.IsTrue(obj.ContainsKey("retryCount"));
            Assert.IsFalse(obj.ContainsKey("FirstName"));
            Assert.IsFalse(obj.ContainsKey("RetryCount"));
        }

        [Test]
        public void Serialize_IgnoresNullProperties()
        {
            var json = McpJsonSerializer.Serialize(new Sample { FirstName = "Sam", OptionalNote = null });
            var obj = JObject.Parse(json);

            Assert.IsFalse(obj.ContainsKey("optionalNote"),
                "null properties should be omitted from output");
        }

        [Test]
        public void Serialize_EmitsCompactJsonWithNoIndentation()
        {
            var json = McpJsonSerializer.Serialize(new Sample { FirstName = "Sam" });
            Assert.IsFalse(json.Contains("\n"));
            Assert.IsFalse(json.Contains("  "));
        }

        [Test]
        public void Roundtrip_PreservesValues()
        {
            var original = new Sample
            {
                FirstName = "Sam",
                RetryCount = 3,
                Tags = new List<string> { "a", "b", "c" }
            };
            var json = McpJsonSerializer.Serialize(original);
            var roundtripped = (Sample)McpJsonSerializer.DeserializeFromJToken(JToken.Parse(json), typeof(Sample));

            Assert.AreEqual(original.FirstName, roundtripped.FirstName);
            Assert.AreEqual(original.RetryCount, roundtripped.RetryCount);
            CollectionAssert.AreEqual(original.Tags, roundtripped.Tags);
        }

        [Test]
        public void SerializeToJObject_ProducesCamelCaseTokens()
        {
            var jobj = McpJsonSerializer.SerializeToJObject(new Sample { FirstName = "Sam", RetryCount = 5 });
            Assert.AreEqual("Sam", jobj["firstName"]?.Value<string>());
            Assert.AreEqual(5, jobj["retryCount"]?.Value<int>());
        }

        [Test]
        public void DeserializeFromJToken_Typed_RoundtripsCleanly()
        {
            var token = JToken.Parse("{\"firstName\":\"Sam\",\"retryCount\":2}");
            var result = McpJsonSerializer.DeserializeFromJToken(token, typeof(Sample));
            Assert.IsInstanceOf<Sample>(result);
            Assert.AreEqual("Sam", ((Sample)result).FirstName);
        }

        [Test]
        public void Serializer_PropertyExposesConfiguredInstance()
        {
            Assert.IsNotNull(McpJsonSerializer.Serializer);
            Assert.AreSame(McpJsonSerializer.Serializer, McpJsonSerializer.Serializer);
        }
    }
}
