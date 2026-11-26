// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Call Object.FindObjectsByType unsorted on both 6000.0 and 6000.5, where the FindObjectsSortMode overloads are deprecated.</summary>
    internal static class ObjectFindCompat
    {
        public static T[] All<T>() where T : Object =>
#if UNITY_6000_5_OR_NEWER
            Object.FindObjectsByType<T>();
#else
            Object.FindObjectsByType<T>(FindObjectsSortMode.None);
#endif

        public static T[] All<T>(FindObjectsInactive inactive) where T : Object =>
#if UNITY_6000_5_OR_NEWER
            Object.FindObjectsByType<T>(inactive);
#else
            Object.FindObjectsByType<T>(inactive, FindObjectsSortMode.None);
#endif

        public static Object[] All(System.Type type) =>
#if UNITY_6000_5_OR_NEWER
            Object.FindObjectsByType(type);
#else
            Object.FindObjectsByType(type, FindObjectsSortMode.None);
#endif
    }
}
