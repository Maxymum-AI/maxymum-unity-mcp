// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Checks git_log and git_show reject a revision that git would read as an option or split into arguments, and accept ordinary refs.</summary>
    [TestFixture]
    public class GitToolsArgSafetyTests
    {
        [TestCase("--output=/tmp/evil.txt")]
        [TestCase("-O/tmp/evil")]
        [TestCase("--upload-pack=touch x")]
        [TestCase("-")]
        [TestCase("HEAD --output=x")]   // whitespace → splits into a 2nd argument
        [TestCase("HEAD\toutput")]      // tab is whitespace too
        [TestCase("HEAD\nrm")]          // newline
        [TestCase("HEAD\"")]            // quote confusion in the arg string
        public void RejectsUnsafeRevisions(string revision)
        {
            Assert.IsFalse(GitArgs.IsSafeRef(revision), $"expected '{revision}' to be rejected");
        }

        [TestCase("HEAD")]
        [TestCase("HEAD~3")]
        [TestCase("HEAD^")]
        [TestCase("HEAD@{2}")]
        [TestCase("main")]
        [TestCase("origin/main")]
        [TestCase("feature/some-branch")]
        [TestCase("v1.2.3")]
        [TestCase("0a1b2c3")]
        [TestCase("0123456789abcdef0123456789abcdef01234567")]
        [TestCase("abc123..def456")]
        public void AllowsLegitimateRevisions(string revision)
        {
            Assert.IsTrue(GitArgs.IsSafeRef(revision), $"expected '{revision}' to be allowed");
        }

        [Test]
        public void NullOrEmptyIsSafe_GitFallsBackToDefault()
        {
            Assert.IsTrue(GitArgs.IsSafeRef(null));
            Assert.IsTrue(GitArgs.IsSafeRef(""));
        }
    }
}
