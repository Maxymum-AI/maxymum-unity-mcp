// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;

namespace Maxymum.Mcp.Editor.Unity.Settings
{
    /// <summary>How freeasset_search queries a configured source.</summary>
    internal enum FreeAssetSourceKind
    {
        /// <summary>Builds a search URL for a site with no public API.</summary>
        Browser = 0,
        GitHub = 1,
        Sketchfab = 2
    }

    [Serializable]
    internal sealed class FreeAssetSource
    {
        public string name = "";
        public bool enabled = true;
        public FreeAssetSourceKind kind = FreeAssetSourceKind.Browser;

        /// <summary>Search URL with a {query} placeholder, encoded when sent.</summary>
        public string searchUrl = "";

        /// <summary>Optional API key for this source. An empty GitHub key falls back to the global token.</summary>
        public string apiKey = "";
    }
}
