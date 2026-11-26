// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class McpElicitationResultTests
    {
        [Test]
        public void IsAccepted_ReturnsTrueForAccept()
        {
            var result = new McpElicitationResult { Action = "accept" };

            Assert.IsTrue(result.IsAccepted);
            Assert.IsFalse(result.IsDeclined);
            Assert.IsFalse(result.IsCancelled);
        }

        [Test]
        public void IsDeclined_ReturnsTrueForDecline()
        {
            var result = new McpElicitationResult { Action = "decline" };

            Assert.IsTrue(result.IsDeclined);
            Assert.IsFalse(result.IsAccepted);
            Assert.IsFalse(result.IsCancelled);
        }

        [Test]
        public void IsCancelled_ReturnsTrueForCancel()
        {
            var result = new McpElicitationResult { Action = "cancel" };

            Assert.IsTrue(result.IsCancelled);
            Assert.IsFalse(result.IsAccepted);
            Assert.IsFalse(result.IsDeclined);
        }

        [Test]
        public void Content_IsAccessibleWhenAccepted()
        {
            var result = new McpElicitationResult
            {
                Action = "accept",
                Content = new JObject { ["environment"] = "staging" }
            };

            Assert.IsTrue(result.IsAccepted);
            Assert.AreEqual("staging", result.Content["environment"].Value<string>());
        }

        [Test]
        public void DefaultState_HasNullActionAndContent()
        {
            var result = new McpElicitationResult();

            Assert.IsNull(result.Action);
            Assert.IsNull(result.Content);
            Assert.IsFalse(result.IsAccepted);
            Assert.IsFalse(result.IsDeclined);
            Assert.IsFalse(result.IsCancelled);
        }
    }
}
