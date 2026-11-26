// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

// Stands in for Unity's statics lifecycle attributes before 6000.4, so call sites need no #if.
// Unity.Scripting.dll first ships AutoStaticsCleanupAttribute in 6000.4 although the docs list it
// from 6.5. A guard at 6.5 would declare a second copy on 6000.4 and fail with CS0104.
// It must stay in com.maxymum.mcp.Editor, whose InternalsVisibleTo reaches every editor assembly that uses it.
#if !UNITY_6000_4_OR_NEWER
using System;

namespace Unity.Scripting.LifecycleManagement
{
    /// <summary>Stands in for Unity's attribute of the same name on editors that predate it. Internal, because a public copy would add package surface only old editors have. AttributeUsage matches the real type so call sites compile against both.</summary>
    [AttributeUsage(
        AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Property |
        AttributeTargets.Field | AttributeTargets.Event, Inherited = true)]
    internal sealed class AutoStaticsCleanupAttribute : Attribute
    {
    }

    /// <summary>Stands in for Unity's attribute of the same name on editors that predate it.</summary>
    [AttributeUsage(
        AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Property |
        AttributeTargets.Field | AttributeTargets.Event, Inherited = true)]
    internal sealed class NoAutoStaticsCleanupAttribute : Attribute
    {
    }
}
#endif
