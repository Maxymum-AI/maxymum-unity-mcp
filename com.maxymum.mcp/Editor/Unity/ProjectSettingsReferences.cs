// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using UnityEditor;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Finds the assets the Project Settings files reference. GetDependencies returns nothing
    /// for these files, so without this the render pipeline asset looks unused.</summary>
    internal static class ProjectSettingsReferences
    {
        /// <summary>List every reference from a settings file to an asset, by project path.</summary>
        internal static List<(string settings, string asset)> Edges()
        {
            var edges = new List<(string, string)>();
            var seen = new HashSet<(string, string)>();
            foreach (var settingsPath in AssetDatabase.GetAllAssetPaths())
            {
                if (!settingsPath.StartsWith("ProjectSettings/", StringComparison.Ordinal)) continue;
                foreach (var obj in AssetDatabase.LoadAllAssetsAtPath(settingsPath))
                {
                    if (obj == null) continue;
                    using (var so = new SerializedObject(obj))
                    {
                        var property = so.GetIterator();
                        while (property.Next(true))
                        {
                            if (property.propertyType != SerializedPropertyType.ObjectReference || property.objectReferenceValue == null) continue;
                            var asset = AssetDatabase.GetAssetPath(property.objectReferenceValue);
                            if (string.IsNullOrEmpty(asset) || asset == settingsPath) continue;
                            if (seen.Add((settingsPath, asset))) edges.Add((settingsPath, asset));
                        }
                    }
                }
            }
            return edges;
        }

        /// <summary>List the settings files that reference any target path, sorted.</summary>
        internal static List<string> ReferrersOf(ICollection<string> targetPaths)
        {
            var targets = new HashSet<string>(targetPaths, StringComparer.OrdinalIgnoreCase);
            var referrers = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var (settings, asset) in Edges())
                if (targets.Contains(asset)) referrers.Add(settings);
            return new List<string>(referrers);
        }
    }
}
