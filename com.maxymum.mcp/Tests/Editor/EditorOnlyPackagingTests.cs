// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Reflection;
using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks nothing in this package runs in a player build.
    /// com.maxymum.mcp.Attributes is the one assembly that ships, so a game method can carry [McpTool]. Every other asmdef must declare includePlatforms Editor.
    /// [AutoStaticsCleanup] makes the generator emit a field that runs at type load, which in a shipped assembly runs inside the game.
    /// </summary>
    [TestFixture]
    [NoAutoStaticsCleanup]
    public partial class EditorOnlyPackagingTests
    {
        /// <summary>The one assembly compiled into player builds.</summary>
        private const string ShippedAssembly = "com.maxymum.mcp.Attributes";

        /// <summary>
        /// Ask the package manager for the package root. It fails instead of returning nothing, because a guard that reads no files must not pass.
        /// </summary>
        internal static string FindPackageRoot()
        {
            var pkg = UnityEditor.PackageManager.PackageInfo.FindForAssembly(
                typeof(Maxymum.Mcp.Editor.ToolError).Assembly);
            if (!string.IsNullOrEmpty(pkg?.resolvedPath) &&
                Directory.Exists(Path.Combine(pkg.resolvedPath, "Editor")))
                return pkg.resolvedPath;

            var fallback = Path.GetFullPath("Packages/com.maxymum.mcp");
            if (Directory.Exists(Path.Combine(fallback, "Editor"))) return fallback;

            Assert.Fail("Could not locate the package source on disk — this guard would pass vacuously.");
            return null;
        }

        [Test]
        public void EveryAssemblyInThisPackageIsEditorOnly()
        {
            var root = FindPackageRoot();
            var asmdefs = Directory.GetFiles(root, "*.asmdef", SearchOption.AllDirectories)
                                   .Where(p => !p.Replace('\\', '/').Contains("/.dotnet/"))
                                   .ToList();

            Assert.GreaterOrEqual(asmdefs.Count, 10,
                "found almost no .asmdef files — the scan is broken, not the package clean.");

            var offenders = new List<string>();
            var shippedSeen = false;
            foreach (var path in asmdefs)
            {
                var json = JsonUtility.FromJson<AsmdefPlatforms>(File.ReadAllText(path));
                var platforms = json?.includePlatforms;
                var rel = path.Substring(root.Length).TrimStart('\\', '/').Replace('\\', '/');

                // The one exception, named by assembly so moving its folder cannot widen it. It must target every platform.
                if (json?.name == ShippedAssembly)
                {
                    shippedSeen = true;
                    if (platforms != null && platforms.Length != 0)
                        offenders.Add(rel + "  → " + ShippedAssembly + " must be all-platforms; it "
                                    + "exists so [McpTool] can be used on code the user SHIPS. "
                                    + "includePlatforms = [" + string.Join(", ", platforms) + "]");
                    continue;
                }

                // An absent or empty includePlatforms means every platform, so it fails like a wrong value.
                if (platforms == null || platforms.Length == 0)
                {
                    offenders.Add(rel + "  → includePlatforms is empty, which means ALL platforms");
                    continue;
                }
                if (platforms.Length != 1 || platforms[0] != "Editor")
                    offenders.Add(rel + "  → includePlatforms = [" + string.Join(", ", platforms) + "]");
            }

            Assert.IsTrue(shippedSeen,
                ShippedAssembly + " was not found. It is the one assembly allowed to ship, so if it "
                + "is gone or renamed the exception above is silently protecting nothing.");

            CollectionAssert.IsEmpty(offenders,
                "These assemblies would be compiled into a player build:\n  "
                + string.Join("\n  ", offenders)
                + "\n\nNothing in this package may execute in a build — editor and play mode only. "
                + "If an assembly genuinely has to ship, that is a decision to make deliberately, and "
                + "this test is where it gets recorded.");
        }

        /// <summary>
        /// An imported sample becomes project code, so only an Editor folder or an editor only asmdef keeps it out of the player build.
        /// Outside Editor it compiles in the editor and breaks the player build. Unity does not import Samples~, so no other test sees these files.
        /// </summary>
        [Test]
        public void EverySampleScriptIsScopedToTheEditorWhenImported()
        {
            var samples = Path.Combine(FindPackageRoot(), "Samples~");
            Assert.IsTrue(Directory.Exists(samples),
                "Samples~ is missing (" + samples + "). It is registered in package.json's " +
                "'samples' array, so either the array or this guard is now wrong.");

            var scripts = Directory.GetFiles(samples, "*.cs", SearchOption.AllDirectories);
            Assert.GreaterOrEqual(scripts.Length, 4,
                "found almost no sample scripts — the scan is broken, not the samples clean.");

            var offenders = new List<string>();
            foreach (var path in scripts)
            {
                var rel = path.Substring(samples.Length).TrimStart('\\', '/').Replace('\\', '/');
                var inEditorFolder = rel.Split('/').Any(seg =>
                    seg.Equals("Editor", StringComparison.Ordinal));

                // An editor only asmdef beside it does the same job.
                var dir = Path.GetDirectoryName(path);
                var covered = false;
                while (!covered && dir != null && dir.Length >= samples.Length)
                {
                    foreach (var asmdef in Directory.GetFiles(dir, "*.asmdef"))
                    {
                        var json = JsonUtility.FromJson<AsmdefPlatforms>(File.ReadAllText(asmdef));
                        var p = json?.includePlatforms;
                        if (p != null && p.Length == 1 && p[0] == "Editor") covered = true;
                    }
                    dir = Path.GetDirectoryName(dir);
                }

                if (!inEditorFolder && !covered) offenders.Add(rel);
            }

            CollectionAssert.IsEmpty(offenders,
                "These samples would be copied into the user's Assets/ outside any editor-only "
                + "scope:\n  " + string.Join("\n  ", offenders)
                + "\n\nThey would compile into Assembly-CSharp — a player assembly — which does NOT "
                + "reference com.maxymum.*. The editor shows no error (its pass DOES reference them); "
                + "the user's build fails instead. Put the script under an Editor/ folder, or ship an "
                + "asmdef with includePlatforms: [\"Editor\"].");
        }

        /// <summary>
        /// Tell whether a compiler or Unity generated the type.
        /// [CompilerGenerated] misses Unity's source generator types and &lt;PrivateImplementationDetails&gt;, so types are matched by shape.
        /// </summary>
        private static bool IsNotOurs(Type t)
        {
            for (var x = t; x != null; x = x.DeclaringType)
            {
                if (x.IsDefined(typeof(CompilerGeneratedAttribute), false)) return true;
                // '<' cannot appear in a C# identifier, so any type carrying one was emitted.
                if (x.Name.IndexOf('<') >= 0) return true;
                if (x.Name.StartsWith("UnitySourceGenerated", StringComparison.Ordinal)) return true;
            }
            return false;
        }

        /// <summary>
        /// Checks the shipped assembly declares only attributes and enums, read from the compiled assembly.
        /// Attribute constructors and accessors are exempt, since nothing in a player builds an attribute.
        /// </summary>
        [Test]
        public void TheShippedAttributeAssemblyExecutesNothing()
        {
            // AppDomain.GetAssemblies can return unloaded assemblies (UAC0005).
            var asm = LoadedAssemblies.All()
                .FirstOrDefault(a => a.GetName().Name == ShippedAssembly);
            Assert.IsNotNull(asm, ShippedAssembly + " is not loaded — this guard would prove nothing.");

            const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic
                                   | BindingFlags.Static | BindingFlags.Instance
                                   | BindingFlags.DeclaredOnly;
            var offenders = new List<string>();

            foreach (var t in asm.GetTypes())
            {
                if (IsNotOurs(t)) continue;

                if (!t.IsEnum && !typeof(Attribute).IsAssignableFrom(t))
                    offenders.Add(t.FullName + " is neither an attribute nor an enum");

                if (t.TypeInitializer != null)
                    offenders.Add(t.FullName + " has a static constructor, which RUNS on type load");

                foreach (var f in t.GetFields(BindingFlags.Static | BindingFlags.Public
                                            | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (!f.IsLiteral && !f.IsDefined(typeof(CompilerGeneratedAttribute), false))
                        offenders.Add(t.FullName + "." + f.Name + " is static state");

                foreach (var m in t.GetMethods(All))
                {
                    if (m.DeclaringType != t) continue;
                    if (m.IsSpecialName) continue;                  // property and event accessors
                    offenders.Add(t.FullName + "." + m.Name + "() is executable code");
                }
            }

            Assert.Greater(asm.GetTypes().Count(t => !IsNotOurs(t)), 3,
                "reflected over almost nothing — the assembly filter is broken, not the surface clean.");

            CollectionAssert.IsEmpty(offenders,
                ShippedAssembly + " is compiled into the user's player build, so it must stay purely "
                + "declarative:\n  " + string.Join("\n  ", offenders)
                + "\n\nThis assembly exists for exactly one reason — letting [McpTool] sit on a method "
                + "the user's GAME uses, so it stays callable over MCP. Anything else belongs in "
                + "com.maxymum.mcp.Editor instead.");
        }

        [Serializable]
        private class AsmdefPlatforms
        {
            public string name;
            public string[] includePlatforms;
        }
    }
}
