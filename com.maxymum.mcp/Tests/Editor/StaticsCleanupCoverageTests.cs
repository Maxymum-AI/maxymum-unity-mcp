// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Every type here with static state declares what happens to it on a play mode transition, as UAL0010 requires.
    /// The analyzer sees only what one compile built, so reflection over the loaded assemblies checks every type.
    /// </summary>
    /// <remarks>
    /// Adding Unity.Scripting.dll to a noEngineReferences assembly's precompiledReferences does not make the cleanup
    /// attributes usable there. The asmdef compiles until an attribute is added.
    /// </remarks>
    [TestFixture]
    [NoAutoStaticsCleanup]
    public partial class StaticsCleanupCoverageTests
    {
        private const string AutoName = "Unity.Scripting.LifecycleManagement.AutoStaticsCleanupAttribute";
        private const string NoAutoName = "Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanupAttribute";

        /// <summary>Check whether this package owns the assembly.</summary>
        private static bool IsOurs(Assembly a) =>
            a.GetName().Name.StartsWith("com.maxymum.mcp", StringComparison.Ordinal);

        /// <summary>List the static state UAL0010 counts, meaning non constant fields, events and auto properties.</summary>
        /// <remarks>An auto property's backing field is CompilerGenerated like a closure's, so auto properties are matched by name.</remarks>
        private static List<string> StaticStateOf(Type t)
        {
            const BindingFlags F = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
                                   | BindingFlags.DeclaredOnly;
            var names = new List<string>();

            foreach (var f in t.GetFields(F))
            {
                if (f.IsLiteral) continue;                                   // Constants hold no state.
                if (f.IsDefined(typeof(CompilerGeneratedAttribute), false)) continue;
                if (f.Name.StartsWith("__autoCleanup", StringComparison.Ordinal)) continue;
                names.Add(f.Name);
            }
            foreach (var e in t.GetEvents(F)) names.Add(e.Name);
            foreach (var p in t.GetProperties(F))
            {
                // A computed property holds no state.
                var getter = p.GetGetMethod(true);
                if (getter == null) continue;
                if (!getter.IsDefined(typeof(CompilerGeneratedAttribute), false)) continue;
                names.Add(p.Name);
            }
            return names;
        }

        private static bool Declares(MemberInfo m) =>
            m.GetCustomAttributes(false).Any(a =>
            {
                var n = a.GetType().FullName;
                return n == AutoName || n == NoAutoName;
            });

        /// <summary>Check that the type or each of its static members carries a cleanup attribute.</summary>
        private static bool IsCovered(Type t)
        {
            if (Declares(t)) return true;
            const BindingFlags F = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
                                   | BindingFlags.DeclaredOnly;
            var members = t.GetFields(F).Cast<MemberInfo>()
                           .Concat(t.GetEvents(F))
                           .Concat(t.GetProperties(F).Where(p =>
                               p.GetGetMethod(true)?.IsDefined(typeof(CompilerGeneratedAttribute), false) == true))
                           .ToList();
            var relevant = members.Where(m => !(m is FieldInfo fi && fi.IsLiteral)
                                              && !m.IsDefined(typeof(CompilerGeneratedAttribute), false)
                                              && !m.Name.StartsWith("__autoCleanup", StringComparison.Ordinal))
                                  .ToList();
            return relevant.Count > 0 && relevant.All(Declares);
        }

        [Test]
        public void EveryTypeHoldingStaticStateDeclaresItsCleanupPolicy()
        {
            var types = new List<Type>();
            foreach (var a in LoadedAssemblies.All().Where(IsOurs))
            {
                Type[] ts;
                try { ts = a.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { ts = ex.Types.Where(x => x != null).ToArray(); }
                types.AddRange(ts);
            }

            Assert.Greater(types.Count, 300,
                "reflected over almost no types — the assembly filter is broken, not the package clean.");

            var missing = new List<string>();
            var withState = 0;

            foreach (var t in types)
            {
                if (t.IsDefined(typeof(CompilerGeneratedAttribute), false)) continue;
                var state = StaticStateOf(t);
                if (state.Count == 0) continue;
                withState++;
                if (IsCovered(t)) continue;
                missing.Add($"{t.FullName}  [{string.Join(", ", state.Take(6))}{(state.Count > 6 ? ", …" : "")}]");
            }

            Assert.Greater(withState, 50,
                "almost no types with static state were found — the detector is broken.");

            missing.Sort(StringComparer.Ordinal);

            // The test runner truncates long messages, so the full list goes to a file.
            var report = McpPaths.EnsureDirFor(McpPaths.Temp("statics-cleanup-missing.txt"));
            if (missing.Count > 0)
                System.IO.File.WriteAllLines(report, missing);

            CollectionAssert.IsEmpty(missing,
                $"Full list: {report}\n" +
                $"{missing.Count} of {withState} types holding static state do not say what happens to it "
                + "on a play-mode transition. With Domain Reload disabled those values survive Play, "
                + "which is what the attribute exists to decide. Add [AutoStaticsCleanup] (reset it) or "
                + "[NoAutoStaticsCleanup] (it is meant to persist) — on the type, or on each static "
                + "member:\n  " + string.Join("\n  ", missing));
        }
    }
}
