// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor.Unity.Settings;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// The GitHub token is kept out of <c>ProjectSettings/</c>, which a team commits to share its
    /// settings. A credential there reaches everyone with repository access. A token still in the
    /// settings asset moves out once.
    /// <para/>
    /// Only the decision is tested, not the IO, because writing the real file would clobber the
    /// developer's own token.
    /// </summary>
    [TestFixture]
    public class GitHubTokenStoreTests
    {
        [Test]
        public void AnExistingFileIsAuthoritative_AndDoesNotMigrate()
        {
            var value = GitHubTokenStore.Resolve(
                fileExists: true, fileContent: "ghp_stored", legacyAssetValue: "ghp_committed",
                out var shouldMigrate);

            Assert.AreEqual("ghp_stored", value, "the stored token wins over the legacy asset copy");
            Assert.IsFalse(shouldMigrate);
        }

        /// <summary>An empty file means the user cleared the token and must not fall back to the committed asset, or the token returns on every read.</summary>
        [Test]
        public void AnEmptyFileStaysEmpty_RatherThanResurrectingTheCommittedToken()
        {
            var value = GitHubTokenStore.Resolve(
                fileExists: true, fileContent: "", legacyAssetValue: "ghp_committed",
                out var shouldMigrate);

            Assert.AreEqual("", value);
            Assert.IsFalse(shouldMigrate, "a cleared token must not be re-migrated");
        }

        [Test]
        public void WithNoFileAndACommittedToken_ItMigratesOnce()
        {
            var value = GitHubTokenStore.Resolve(
                fileExists: false, fileContent: null, legacyAssetValue: "  ghp_committed  ",
                out var shouldMigrate);

            Assert.AreEqual("ghp_committed", value, "trimmed on the way out");
            Assert.IsTrue(shouldMigrate, "and the caller then scrubs the asset copy");
        }

        [Test]
        public void WithNothingAnywhere_ThereIsNothingToMigrate()
        {
            var value = GitHubTokenStore.Resolve(
                fileExists: false, fileContent: null, legacyAssetValue: "",
                out var shouldMigrate);

            Assert.AreEqual("", value);
            Assert.IsFalse(shouldMigrate, "migrating an empty value would pointlessly dirty the asset");
        }

        [Test]
        public void AWhitespaceOnlyAssetValueIsNotAToken()
        {
            var value = GitHubTokenStore.Resolve(
                fileExists: false, fileContent: null, legacyAssetValue: "   ",
                out var shouldMigrate);

            Assert.AreEqual("", value);
            Assert.IsFalse(shouldMigrate);
        }
    }
}
