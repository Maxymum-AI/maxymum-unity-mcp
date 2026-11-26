// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;

namespace Maxymum.Mcp.Core.Server
{
    /// <summary>Bearer token gate for HTTP requests while remote access is on.</summary>
    /// <remarks>
    /// Whether auth is required is passed in, because a null token can also mean the token file could not
    /// be read. With auth required and no token, every request is denied, so an I/O error fails closed.
    /// </remarks>
    internal sealed class TokenValidator
    {
        private readonly bool _authRequired;
        private readonly string _requiredToken;

        public TokenValidator(bool authRequired, string requiredToken)
        {
            _authRequired = authRequired;
            _requiredToken = string.IsNullOrEmpty(requiredToken) ? null : requiredToken;
        }

        public bool IsAuthorized(string authorizationHeader)
        {
            if (!_authRequired) return true;

            // Auth is required but there is no token to check against, so deny.
            if (_requiredToken == null) return false;

            if (string.IsNullOrEmpty(authorizationHeader)) return false;

            const string scheme = "Bearer ";
            if (!authorizationHeader.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) return false;

            return FixedTimeEquals(authorizationHeader.Substring(scheme.Length).Trim(), _requiredToken);
        }

        // Fixed time compare written by hand, so it does not depend on CryptographicOperations in Unity's .NET profile. Length is not secret.
        private static bool FixedTimeEquals(string a, string b)
        {
            if (a.Length != b.Length) return false;
            var diff = 0;
            for (var i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }
    }
}
