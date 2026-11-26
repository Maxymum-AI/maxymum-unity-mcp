// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using UnityEditor;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Load ProjectSettings/TagManager.asset for layer and sorting layer edits, which have no public editor helper.</summary>
    internal static class TagManagerAsset
    {
        /// <summary>Load the TagManager as a SerializedObject.</summary>
        internal static SerializedObject Load()
        {
            var assets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset");
            return (assets == null || assets.Length == 0) ? null : new SerializedObject(assets[0]);
        }
    }
}
