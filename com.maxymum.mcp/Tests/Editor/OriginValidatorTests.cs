// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Core.Server;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class OriginValidatorTests
    {
        [Test]
        public void EmptyOrigin_OnLoopback_IsAllowed()
        {
            var v = new OriginValidator();
            Assert.IsTrue(v.IsAllowed("", remoteIsLoopback: true));
            Assert.IsTrue(v.IsAllowed(null, remoteIsLoopback: true));
        }

        [Test]
        public void EmptyOrigin_OffLoopback_IsRejected()
        {
            // A remote script must not dodge CORS by omitting Origin.
            var v = new OriginValidator();
            Assert.IsFalse(v.IsAllowed("", remoteIsLoopback: false));
            Assert.IsFalse(v.IsAllowed(null, remoteIsLoopback: false));
        }

        [Test]
        public void LocalhostOrigin_IsAllowed_RegardlessOfRemoteAddress()
        {
            var v = new OriginValidator();
            Assert.IsTrue(v.IsAllowed("http://localhost", remoteIsLoopback: false));
            Assert.IsTrue(v.IsAllowed("http://localhost:8080", remoteIsLoopback: false));
            Assert.IsTrue(v.IsAllowed("http://127.0.0.1:3100", remoteIsLoopback: false));
            Assert.IsTrue(v.IsAllowed("https://localhost", remoteIsLoopback: false));
        }

        [Test]
        public void IPv6LoopbackOrigin_IsAllowed()
        {
            var v = new OriginValidator();
            Assert.IsTrue(v.IsAllowed("http://[::1]:3100", remoteIsLoopback: false));
        }

        [Test]
        public void UnknownOrigin_IsRejected()
        {
            var v = new OriginValidator();
            Assert.IsFalse(v.IsAllowed("https://evil.example.com", remoteIsLoopback: true));
            Assert.IsFalse(v.IsAllowed("https://evil.example.com", remoteIsLoopback: false));
        }

        [Test]
        public void ConfiguredAllowedOrigin_IsAllowed()
        {
            var v = new OriginValidator(new[] { "https://trusted.example.com" });
            Assert.IsTrue(v.IsAllowed("https://trusted.example.com", remoteIsLoopback: false));
        }

        [Test]
        public void AllowedOriginMatch_IsCaseInsensitive()
        {
            var v = new OriginValidator(new[] { "https://Trusted.Example.com" });
            Assert.IsTrue(v.IsAllowed("https://trusted.example.com", remoteIsLoopback: false));
            Assert.IsTrue(v.IsAllowed("HTTPS://TRUSTED.EXAMPLE.COM", remoteIsLoopback: false));
        }

        [Test]
        public void TrailingSlashIsNormalizedOnBothSides()
        {
            var v = new OriginValidator(new[] { "https://trusted.example.com/" });
            Assert.IsTrue(v.IsAllowed("https://trusted.example.com", remoteIsLoopback: false));
            Assert.IsTrue(v.IsAllowed("https://trusted.example.com/", remoteIsLoopback: false));
        }

        [Test]
        public void NullAndWhitespaceConfiguredOrigins_AreIgnored()
        {
            // Blank configured origins are ignored.
            var v = new OriginValidator(new[] { null, "", "   " });
            Assert.IsFalse(v.IsAllowed("https://anywhere.example", remoteIsLoopback: false));
            // An empty origin goes through the loopback check and does not match a configured "".
            Assert.IsFalse(v.IsAllowed("", remoteIsLoopback: false));
        }

        [Test]
        public void MalformedOriginString_IsRejected()
        {
            var v = new OriginValidator();
            Assert.IsFalse(v.IsAllowed("not a url", remoteIsLoopback: false));
            Assert.IsFalse(v.IsAllowed("javascript:alert(1)", remoteIsLoopback: false));
        }

        [Test]
        public void NullAdditionalOrigins_DoesNotThrow()
        {
            Assert.DoesNotThrow(() => new OriginValidator(null));
        }
    }
}
