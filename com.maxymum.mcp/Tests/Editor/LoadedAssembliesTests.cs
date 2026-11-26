// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.IO;
using System.Linq;
using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks every call site goes through <see cref="LoadedAssemblies.All"/> and not <c>AppDomain.GetAssemblies()</c>.
    /// Under CoreCLR that call can return unloaded assemblies (UAC0005). On Mono a direct call behaves the same, so only the source shows the defect.
    /// </summary>
    [TestFixture]
    public class LoadedAssembliesTests
    {
        [Test]
        public void All_ReturnsTheLoadedAssemblies()
        {
            var all = LoadedAssemblies.All();
            Assert.IsNotNull(all);
            CollectionAssert.IsNotEmpty(all);
            Assert.IsTrue(all.Any(a => a.GetName().Name == "com.maxymum.mcp.Editor"),
                "this package's own editor assembly is loaded, so it must appear");
        }

        [Test]
        public void NoFileInThePackageCallsAppDomainGetAssembliesDirectly()
        {
            var roots = FindShippingRoots();
            CollectionAssert.IsNotEmpty(roots, "package sources not locatable. This guard READS source, so it asserts nothing until it can.");

            var offenders = new List<string>();
            var scanned = 0;

            foreach (var root in roots)
            foreach (var file in Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                scanned++;
                var name = Path.GetFileName(file);
                // The helper holds the one permitted call.
                if (name == "LoadedAssemblies.cs") continue;
                // This file spells out the call in its needles and messages.
                if (name == "LoadedAssembliesTests.cs") continue;

                var lineNo = 0;
                foreach (var line in File.ReadAllLines(file))
                {
                    lineNo++;
                    if (!line.Contains("AppDomain") || !line.Contains("GetAssemblies")) continue;
                    // Comments may explain why the call is avoided, so skip comment lines.
                    var trimmed = line.TrimStart();
                    if (trimmed.StartsWith("//") || trimmed.StartsWith("///") || trimmed.StartsWith("*")) continue;
                    offenders.Add($"{name}:{lineNo}");
                }
            }

            // An empty walk passes every check above.
            Assert.Greater(scanned, 100, "scanned almost no .cs files -- the walk is broken, not the package clean");

            CollectionAssert.IsEmpty(offenders,
                "AppDomain.GetAssemblies() may return already-unloaded assemblies under CoreCLR (UAC0005). " +
                "Call LoadedAssemblies.All() instead -- it carries the version gate: " + string.Join(" | ", offenders));
        }

        /// <summary>Find every root the package owns, Tests included, since MethodRegistryTests walks loaded assemblies too.</summary>
        private static IReadOnlyList<string> FindShippingRoots()
        {
            var pkg = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(LoadedAssemblies).Assembly);
            var bases = new[] { pkg?.resolvedPath, Path.GetFullPath("Packages/com.maxymum.mcp") };

            foreach (var b in bases)
            {
                if (string.IsNullOrEmpty(b)) continue;
                var found = new[] { "Editor", "Attributes", "Tests" }
                    .Select(d => Path.Combine(b, d))
                    .Where(Directory.Exists)
                    .ToList();
                if (found.Count > 0) return found;
            }
            return new List<string>();
        }
    }
}
