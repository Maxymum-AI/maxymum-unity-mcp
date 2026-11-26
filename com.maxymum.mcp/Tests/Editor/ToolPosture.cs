// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using NUnit.Framework;
using Maxymum.Mcp.Editor.Unity;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Renders each tool's safety posture in an assembly and checks it against a committed baseline.
    /// A derived sweep cannot see someone delete RequiresApproval from a tool, so the old value is written down.
    /// Each tool assembly has its own baseline, gated by the same define, so no baseline has to tolerate missing tools.
    /// </summary>
    [NoAutoStaticsCleanup]
    internal static partial class ToolPosture
    {
        /// <summary>
        /// Every assembly with a baseline fixture. ToolPostureCoverageTests fails when a loaded assembly with tools is missing here.
        /// The check covers loaded assemblies only, and each entry's own fixture asserts its assembly loads.
        /// </summary>
        internal static readonly string[] CoveredAssemblies =
        {
            "com.maxymum.mcp.Tools",
            "com.maxymum.mcp.Tools.Addressables",
            "com.maxymum.mcp.Tools.Input",
            "com.maxymum.mcp.Tools.Sprite2D",
            "com.maxymum.mcp.Tools.UI",
        };

        /// <summary>Render one line per tool, sorted by name.</summary>
        /// <remarks>Group, Precheck and Requires stay out because they do not change whether a tool asks first.</remarks>
        internal static string Render(string assemblyName)
        {
            var lines = new List<string>();

            foreach (var (name, attr) in DeclaredTools(assemblyName))
                lines.Add(Line(name, attr));

            lines.Sort(StringComparer.Ordinal);
            return string.Join("\n", lines);
        }

        internal static string Line(string name, McpToolAttribute a)
            => name.PadRight(38) + " "
               + (a.RequiresApproval ? "APPROVAL" : "free    ") + "  "
               + "undo:" + YN(a.Undoable)
               + " scene:" + YN(a.SceneOnly)
               + " always:" + YN(a.AllowAlwaysAllow)
               // Only a non default effect is appended. Returning to the default still changes the line.
               + (a.Effect == McpToolEffect.FromApproval ? "" : "  effect:" + a.Effect);

        private static string YN(bool b) => b ? "Y" : "N";

        /// <summary>List every [McpTool] in an assembly with its registry name, read from the attribute so no server needs to run.</summary>
        private static IEnumerable<(string Name, McpToolAttribute Attr)> DeclaredTools(string assemblyName)
        {
            var asm = LoadedAssemblies.All()
                .FirstOrDefault(a => a.GetName().Name == assemblyName);

            Assert.IsNotNull(asm,
                "assembly '" + assemblyName + "' is not loaded, so this guard would examine nothing. " +
                "A baseline that scans an absent assembly passes vacuously, which is the failure it " +
                "exists to prevent — fix the reference rather than skipping.");

            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic
                                       | BindingFlags.Static | BindingFlags.DeclaredOnly;

            foreach (var type in asm.GetTypes())
            foreach (var method in type.GetMethods(flags))
            {
                var attr = method.GetCustomAttribute<McpToolAttribute>();
                if (attr == null) continue;
                var name = !string.IsNullOrEmpty(attr.Name)
                    ? attr.Name
                    : ToolName.Of(type, method.Name);
                yield return (name, attr);
            }
        }

        /// <summary>Fail when the live posture differs from the baseline by a changed flag, a missing tool or an unrecorded new tool.</summary>
        /// <remarks>floor stops an empty scan from matching an empty baseline.</remarks>
        internal static void AssertMatches(string assemblyName, string baseline, int floor)
        {
            var actual = Render(assemblyName);

            var expectedLines = Split(baseline);
            var actualLines = Split(actual);

            Assert.GreaterOrEqual(actualLines.Count, floor,
                assemblyName + " declares only " + actualLines.Count + " tools, below the floor of " +
                floor + ". The scan is broken, not the assembly empty — a guard that recognises no " +
                "tools cannot fail.");

            var expectedByName = ByName(expectedLines);
            var actualByName = ByName(actualLines);

            var added = actualByName.Keys.Where(k => !expectedByName.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
            var removed = expectedByName.Keys.Where(k => !actualByName.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
            var changed = actualByName.Keys
                .Where(k => expectedByName.ContainsKey(k) && expectedByName[k] != actualByName[k])
                .OrderBy(k => k, StringComparer.Ordinal)
                .Select(k => "\n    was: " + expectedByName[k] + "\n    now: " + actualByName[k])
                .ToList();

            if (added.Count == 0 && removed.Count == 0 && changed.Count == 0) return;

            var sb = new StringBuilder();
            sb.Append("The tool safety posture of ").Append(assemblyName)
              .Append(" no longer matches its committed baseline.\n\n");

            if (changed.Count > 0)
                sb.Append("CHANGED — a tool's approval, undo, scene or always allow posture moved. ")
                  .Append("If this is intended, say so in the commit message; if it is not, it means ")
                  .Append("a tool stopped asking before it acts:")
                  .Append(string.Join("", changed)).Append("\n\n");

            if (removed.Count > 0)
                sb.Append("GONE — these were in the baseline and are not tools any more. A rename is ")
                  .Append("the usual cause:\n    ").Append(string.Join("\n    ", removed)).Append("\n\n");

            if (added.Count > 0)
                sb.Append("NEW — these tools exist and no one recorded what they are allowed to do. ")
                  .Append("Add them to the baseline deliberately, after checking each flag is what ")
                  .Append("you meant:\n    ").Append(string.Join("\n    ", added)).Append("\n\n");

            sb.Append("To accept the current posture, replace the baseline with exactly this:\n\n")
              .Append(actual).Append('\n');

            Assert.Fail(sb.ToString());
        }

        private static List<string> Split(string text)
            => text.Replace("\r\n", "\n").Split('\n')
                   .Select(l => l.TrimEnd())
                   .Where(l => l.Length > 0)
                   .ToList();

        private static Dictionary<string, string> ByName(List<string> lines)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in lines)
            {
                var name = line.Split(' ')[0];
                map[name] = line;
            }
            return map;
        }
    }
}
