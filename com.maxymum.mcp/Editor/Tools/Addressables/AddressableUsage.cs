// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;

namespace Maxymum.Mcp.Tools
{
    /// <summary>
    /// Reports addressable asset paths to asset_find_unused, since Addressables stores entries as GUID
    /// strings that no dependency follows. Only this assembly may name the package.
    /// </summary>
    internal static class AddressableUsage
    {
        [InitializeOnLoadMethod]
        static void Register() => AssetTools.AddressableAssetPaths = Paths;

        /// <summary>Collect the path of every addressable asset, including those under an addressable folder.</summary>
        internal static ICollection<string> Paths()
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            if (settings == null) return null;
            var entries = new List<AddressableAssetEntry>();
            settings.GetAllAssets(entries, false);
            var paths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in entries)
                if (!string.IsNullOrEmpty(entry.AssetPath)) paths.Add(entry.AssetPath);
            return paths;
        }
    }
}
