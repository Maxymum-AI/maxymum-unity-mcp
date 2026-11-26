// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp.Tools;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Records the Addressables groups that exist now, so a test can remove the ones it created. Localization adds groups that outlive its deleted assets. Read by reflection, because this assembly does not reference Addressables.</summary>
    internal sealed class AddressableGroupsSnapshot
    {
        readonly List<UnityEngine.Object> _before;

        AddressableGroupsSnapshot(List<UnityEngine.Object> before) => _before = before;

        internal static AddressableGroupsSnapshot Take() => new AddressableGroupsSnapshot(Groups(Settings()));

        /// <summary>Remove every group created since Take.</summary>
        internal void RemoveNewGroups()
        {
            var settings = Settings();
            var remove = settings?.GetType().GetMethod("RemoveGroup");
            if (remove == null) return;
            foreach (var group in Groups(settings).Where(g => !_before.Contains(g)))
                remove.Invoke(settings, new object[] { group });
        }

        static object Settings() =>
            ToolHelpers.FindType("UnityEditor.AddressableAssets.AddressableAssetSettingsDefaultObject")
                ?.GetProperty("Settings")?.GetValue(null);

        static List<UnityEngine.Object> Groups(object settings) =>
            (settings?.GetType().GetProperty("groups")?.GetValue(settings) as IEnumerable)
                ?.Cast<UnityEngine.Object>().Where(g => g != null).ToList()
            ?? new List<UnityEngine.Object>();
    }
}
