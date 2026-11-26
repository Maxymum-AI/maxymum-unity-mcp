// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class McpContextResultTests
    {
        [Test]
        public void FromText_StoresText_NoImages()
        {
            var r = McpContextResult.FromText("hello");
            Assert.AreEqual("hello", r.Text);
            Assert.IsTrue(r.Images == null || r.Images.Count == 0);
            Assert.IsFalse(r.IsEmpty);
        }

        [Test]
        public void FromImage_StoresOneImage_NoText()
        {
            var bytes = new byte[] { 0x89, 0x50, 0x4E, 0x47 }; // PNG header bytes
            var r = McpContextResult.FromImage(bytes);
            Assert.IsNull(r.Text);
            Assert.IsNotNull(r.Images);
            Assert.AreEqual(1, r.Images.Count);
            Assert.AreEqual(bytes, r.Images[0].Bytes);
            Assert.AreEqual("image/png", r.Images[0].MimeType);
            Assert.IsFalse(r.IsEmpty);
        }

        [Test]
        public void FromImage_CustomMimeType_Honored()
        {
            var bytes = new byte[] { 1, 2, 3 };
            var r = McpContextResult.FromImage(bytes, "image/jpeg");
            Assert.AreEqual("image/jpeg", r.Images[0].MimeType);
        }

        [Test]
        public void Combined_HasBothTextAndImage()
        {
            var bytes = new byte[] { 0xFF };
            var r = McpContextResult.Combined("caption", bytes);
            Assert.AreEqual("caption", r.Text);
            Assert.AreEqual(1, r.Images.Count);
            Assert.AreEqual(bytes, r.Images[0].Bytes);
        }

        [Test]
        public void ImplicitConversion_FromString_ProducesTextResult()
        {
            McpContextResult r = "auto-converted";
            Assert.AreEqual("auto-converted", r.Text);
            Assert.IsTrue(r.Images == null || r.Images.Count == 0);
        }

        [Test]
        public void IsEmpty_TrueForNullText_NoImages()
        {
            var r = new McpContextResult();
            Assert.IsTrue(r.IsEmpty);
        }

        [Test]
        public void IsEmpty_TrueForWhitespaceText_NoImages()
        {
            var r = McpContextResult.FromText("   ");
            Assert.IsTrue(r.IsEmpty);
        }

        [Test]
        public void IsEmpty_FalseWhenImagesPresent_EvenWithoutText()
        {
            var r = McpContextResult.FromImage(new byte[] { 1 });
            Assert.IsFalse(r.IsEmpty);
        }

        [Test]
        public void McpContextImage_StoresBytesAndMimeType()
        {
            var bytes = new byte[] { 0x42 };
            var img = new McpContextImage(bytes, "image/webp");
            Assert.AreEqual(bytes, img.Bytes);
            Assert.AreEqual("image/webp", img.MimeType);
        }
    }
}
