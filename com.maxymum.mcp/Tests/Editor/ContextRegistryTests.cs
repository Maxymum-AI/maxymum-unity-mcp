// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using Maxymum.Mcp;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks ContextRegistry finds [McpContext] providers that return a string or an McpContextResult and invokes both alike.
    /// </summary>
    [TestFixture]
    public class ContextRegistryTests
    {
        // The __test_ prefix makes a leaked provider easy to spot in a listing.

        [McpContext("__test_string_provider", "Test String Provider",
            Description = "Test fixture: string-return path")]
        public static string TestStringProvider() => "hello-string";

        [McpContext("__test_mcr_text_provider", "Test MCR Text Provider",
            Description = "Test fixture: McpContextResult text-only path")]
        public static McpContextResult TestMcrTextProvider() =>
            McpContextResult.FromText("hello-mcr");

        [McpContext("__test_mcr_image_provider", "Test MCR Image Provider",
            Description = "Test fixture: McpContextResult image path")]
        public static McpContextResult TestMcrImageProvider() =>
            McpContextResult.FromImage(new byte[] { 1, 2, 3 }, "image/png");

        [McpContext("__test_mcr_combined_provider", "Test MCR Combined Provider",
            Description = "Test fixture: McpContextResult text + image")]
        public static McpContextResult TestMcrCombinedProvider() =>
            McpContextResult.Combined("caption", new byte[] { 9 });

        [McpContext("__test_null_provider", "Test Null Provider",
            Description = "Test fixture: returns null (nothing to provide)")]
        public static string TestNullProvider() => null;

        [Test]
        public void All_DiscoversTestProviders()
        {
            var ids = ContextRegistry.All.Select(p => p.Id).ToList();
            CollectionAssert.Contains(ids, "__test_string_provider");
            CollectionAssert.Contains(ids, "__test_mcr_text_provider");
            CollectionAssert.Contains(ids, "__test_mcr_image_provider");
            CollectionAssert.Contains(ids, "__test_mcr_combined_provider");
        }

        [Test]
        public void Listed_LeavesOutTestProviders()
        {
            var ids = ContextRegistry.Listed.Select(p => p.Id).ToList();
            CollectionAssert.DoesNotContain(ids, "__test_string_provider",
                "a provider from a test assembly must never be listed to a client");
            Assert.IsNull(ContextRegistry.FindListed("__test_string_provider"));
            Assert.IsNotNull(ContextRegistry.Find("__test_string_provider"));
        }

        [Test]
        public void Find_UnknownId_ReturnsNull()
        {
            Assert.IsNull(ContextRegistry.Find("__no_such_provider_xyz"));
        }

        [Test]
        public void Invoke_StringProvider_WrapsAsTextResult()
        {
            var p = ContextRegistry.Find("__test_string_provider");
            Assert.IsNotNull(p);
            var r = p.Invoke();
            Assert.IsNotNull(r);
            Assert.AreEqual("hello-string", r.Text);
            Assert.IsTrue(r.Images == null || r.Images.Count == 0);
        }

        [Test]
        public void Invoke_McrTextProvider_ReturnsTextResult()
        {
            var r = ContextRegistry.Find("__test_mcr_text_provider").Invoke();
            Assert.AreEqual("hello-mcr", r.Text);
        }

        [Test]
        public void Invoke_McrImageProvider_ReturnsImage()
        {
            var r = ContextRegistry.Find("__test_mcr_image_provider").Invoke();
            Assert.IsNull(r.Text);
            Assert.AreEqual(1, r.Images.Count);
            CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, r.Images[0].Bytes);
            Assert.AreEqual("image/png", r.Images[0].MimeType);
        }

        [Test]
        public void Invoke_McrCombinedProvider_ReturnsBoth()
        {
            var r = ContextRegistry.Find("__test_mcr_combined_provider").Invoke();
            Assert.AreEqual("caption", r.Text);
            Assert.AreEqual(1, r.Images.Count);
        }

        [Test]
        public void Invoke_NullReturningProvider_ReturnsNull()
        {
            // A provider that returns null or empty makes Invoke yield null, so the caller adds nothing.
            var r = ContextRegistry.Find("__test_null_provider").Invoke();
            Assert.IsNull(r);
        }

        [Test]
        public void Provider_Metadata_Preserved()
        {
            var p = ContextRegistry.Find("__test_mcr_image_provider");
            Assert.AreEqual("Test MCR Image Provider", p.DisplayName);
            Assert.AreEqual("Test fixture: McpContextResult image path", p.Description);
            Assert.IsFalse(p.DefaultEnabled);
        }
    }
}
