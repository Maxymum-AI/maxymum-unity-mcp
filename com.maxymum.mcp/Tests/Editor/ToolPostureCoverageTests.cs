// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Maxymum.Mcp;
using NUnit.Framework;
using Maxymum.Mcp.Editor.Unity;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Every assembly in this package that declares tools has a posture baseline.
    /// Each baseline knows only its own assembly, so a new gated tool assembly would otherwise ship with no approval record.
    /// The check runs over loaded assemblies, since a gated one is absent without its package.
    /// </summary>
    [TestFixture]
    public class ToolPostureCoverageTests
    {
        [Test]
        public void EveryAssemblyDeclaringToolsHasABaseline()
        {
            var declaring = AssembliesDeclaringTools();

            // An empty scan would pass, so the main tool assembly must be found.
            CollectionAssert.Contains(declaring, "com.maxymum.mcp.Tools",
                "the scan did not even find the main tool assembly, so it found nothing and proves "
                + "nothing. Fix the scan rather than the list.");

            var uncovered = declaring
                .Where(a => !ToolPosture.CoveredAssemblies.Contains(a, StringComparer.Ordinal))
                .OrderBy(a => a, StringComparer.Ordinal)
                .ToList();

            CollectionAssert.IsEmpty(uncovered,
                "these assemblies declare [McpTool] methods and no baseline records their approval "
                + "posture, so a tool in one of them could stop asking before it deletes something "
                + "and nothing would fail. Add a *ToolPostureBaselineTests fixture calling "
                + "ToolPosture.AssertMatches, and list the assembly in ToolPosture.CoveredAssemblies: "
                + string.Join(", ", uncovered));
        }

        [Test]
        public void TheCoveredListNamesNoAssemblyTwice()
        {
            // A duplicate makes the list look one assembly longer than it is.
            var dupes = ToolPosture.CoveredAssemblies
                .GroupBy(a => a, StringComparer.Ordinal)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToList();

            CollectionAssert.IsEmpty(dupes, "duplicated in CoveredAssemblies: " + string.Join(", ", dupes));
        }

        /// <summary>List this package's assemblies that declare an [McpTool]. Downstream packages record their own posture.</summary>
        private static List<string> AssembliesDeclaringTools()
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic
                                       | BindingFlags.Static | BindingFlags.DeclaredOnly;

            var found = new List<string>();
            foreach (var asm in LoadedAssemblies.All())
            {
                var name = asm.GetName().Name;
                if (!name.StartsWith("com.maxymum.mcp.", StringComparison.Ordinal)) continue;
                if (name.Contains(".Tests")) continue;

                Type[] types;
                try { types = asm.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }

                var declares = types.Any(t => t.GetMethods(flags)
                    .Any(m => m.GetCustomAttribute<McpToolAttribute>() != null));

                if (declares) found.Add(name);
            }

            found.Sort(StringComparer.Ordinal);
            return found;
        }
    }
}
