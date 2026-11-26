// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;

namespace Maxymum.Mcp.Core.Server
{
    internal sealed class OriginValidator
    {
        private readonly HashSet<string> _allowedOrigins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public OriginValidator(IEnumerable<string> additionalOrigins = null)
        {
            if (additionalOrigins != null)
            {
                foreach (var origin in additionalOrigins)
                {
                    if (!string.IsNullOrWhiteSpace(origin))
                        _allowedOrigins.Add(origin.TrimEnd('/'));
                }
            }
        }

        /// <summary>Check the request's origin. A request without one passes only over loopback, or a remote script could skip CORS by leaving it out.</summary>
        public bool IsAllowed(string origin, bool remoteIsLoopback)
        {
            if (string.IsNullOrEmpty(origin))
                return remoteIsLoopback;

            if (_allowedOrigins.Contains(origin.TrimEnd('/')))
                return true;

            if (IsLocalhostOrigin(origin))
                return true;

            return false;
        }

        private static bool IsLocalhostOrigin(string origin)
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri))
                return false;

            var host = uri.Host;
            return host == "localhost" ||
                   host == "127.0.0.1" ||
                   host == "[::1]" ||
                   host == "::1";
        }
    }
}
