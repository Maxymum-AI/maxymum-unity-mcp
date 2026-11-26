// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Reflection;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>The one place that lists the editor's loaded assemblies, behind a Unity version gate.</summary>
    /// <remarks>Under CoreCLR <c>AppDomain.GetAssemblies</c> can return unloaded assemblies (UAC0005). TypeCache misses assemblies loaded after a domain reload, which some callers need. The 6000.5 gate is conservative because <c>CurrentAssemblies</c> is not documented for the 6000.0 minimum.</remarks>
    internal static class LoadedAssemblies
    {
        /// <summary>List every assembly loaded in this editor.</summary>
        internal static IReadOnlyList<Assembly> All()
        {
#if UNITY_6000_5_OR_NEWER
            return UnityEngine.Assemblies.CurrentAssemblies.GetLoadedAssemblies();
#else
            return System.AppDomain.CurrentDomain.GetAssemblies();
#endif
        }

        /// <summary>Get the path an assembly was loaded from.</summary>
        /// <remarks><c>Assembly.Location</c> returns an empty string under CoreCLR (UAC0007). The gate matches <see cref="All"/>, though both APIs exist from 6000.3, to avoid compiling against an untested API shape.</remarks>
        internal static string PathOf(Assembly assembly)
        {
            if (assembly == null || assembly.IsDynamic) return null;
#if UNITY_6000_5_OR_NEWER
            // AssemblyExtension lives in UnityEngine, not in UnityEngine.Assemblies.
            return UnityEngine.AssemblyExtension.GetLoadedAssemblyPath(assembly);
#else
            return assembly.Location;
#endif
        }
    }
}
