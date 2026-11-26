// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Core.Server;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class TokenValidatorTests
    {
        const string Token = "deadbeefdeadbeefdeadbeefdeadbeefdeadbeefdeadbeefdeadbeefdeadbeef";

        /// <summary>With auth required and no token loaded, every request is denied. A token read can fail on disk errors, so a null token never means auth is off.</summary>
        [Test]
        public void AuthRequiredButNoToken_DeniesEverything()
        {
            var v = new TokenValidator(authRequired: true, requiredToken: null);

            Assert.IsFalse(v.IsAuthorized(null));
            Assert.IsFalse(v.IsAuthorized(""));
            Assert.IsFalse(v.IsAuthorized("Bearer anything"));
            Assert.IsFalse(v.IsAuthorized("Bearer " + Token),
                "not even a well-formed bearer token can be accepted with no secret to compare it to");
        }

        [Test]
        public void AuthNotRequired_AllowsEverything()
        {
            // The loopback default, which needs no setup.
            foreach (var v in new[]
                     {
                         new TokenValidator(authRequired: false, requiredToken: null),
                         new TokenValidator(authRequired: false, requiredToken: ""),
                     })
            {
                Assert.IsTrue(v.IsAuthorized(null));
                Assert.IsTrue(v.IsAuthorized(""));
                Assert.IsTrue(v.IsAuthorized("Bearer anything"));
            }
        }

        [Test]
        public void Enabled_MissingOrEmptyHeader_IsRejected()
        {
            var v = new TokenValidator(true, Token);
            Assert.IsFalse(v.IsAuthorized(null));
            Assert.IsFalse(v.IsAuthorized(""));
        }

        [Test]
        public void Enabled_WrongScheme_IsRejected()
        {
            var v = new TokenValidator(true, Token);
            Assert.IsFalse(v.IsAuthorized("Basic " + Token));
            Assert.IsFalse(v.IsAuthorized(Token)); // bare token without scheme
        }

        [Test]
        public void Enabled_WrongToken_IsRejected()
        {
            var v = new TokenValidator(true, Token);
            Assert.IsFalse(v.IsAuthorized("Bearer not-the-token"));
            Assert.IsFalse(v.IsAuthorized("Bearer " + Token.Substring(0, Token.Length - 1))); // truncated
            Assert.IsFalse(v.IsAuthorized("Bearer " + Token + "0")); // extended
            Assert.IsFalse(v.IsAuthorized("Bearer " + Token.ToUpperInvariant())); // the token is case sensitive
        }

        [Test]
        public void Enabled_CorrectToken_IsAccepted()
        {
            var v = new TokenValidator(true, Token);
            Assert.IsTrue(v.IsAuthorized("Bearer " + Token));
        }

        [Test]
        public void SchemePrefix_IsCaseInsensitive_AndWhitespaceTolerant()
        {
            var v = new TokenValidator(true, Token);
            Assert.IsTrue(v.IsAuthorized("bearer " + Token));
            Assert.IsTrue(v.IsAuthorized("BEARER " + Token));
            Assert.IsTrue(v.IsAuthorized("Bearer " + Token + "  ")); // trailing whitespace trimmed
        }
    }
}
