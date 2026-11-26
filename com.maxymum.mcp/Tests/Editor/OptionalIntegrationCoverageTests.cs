// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Maxymum.Mcp.Tools;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks every installed optional package's probe resolves, so its tests do not skip in silence.
    /// Each fixture ignores itself when its package is missing, and a skipped test is green. Probes are type names matched as strings, so an upgrade that moves a type would skip every test behind it.
    /// Nothing asserts a package is present, since running without one is valid.
    /// </summary>
    [TestFixture]
    [AutoStaticsCleanup]
    public partial class OptionalIntegrationCoverageTests
    {
        /// <summary>One optional integration with its package, the type names its fixture probes and the fixture file. Which package supplies a type cannot be derived from this repo.</summary>
        sealed class Integration
        {
            public string Label;          // as written in Assert.Ignore("<Label> not installed")
            public string PackageId;
            public string[] ProbeTypes;   // any one resolving counts as present
            public string Fixture;
        }

        // The [AutoStaticsCleanup] generator mangles collection initializers, so a factory builds this.
        static Integration[] Integrations = BuildIntegrations();

        static Integration[] BuildIntegrations() => new Integration[]
        {
            new Integration { Label = "ProBuilder", PackageId = "com.unity.probuilder",
                ProbeTypes = new[] { "UnityEngine.ProBuilder.ProBuilderMesh" },
                Fixture = "ProBuilderToolsTests.cs" },

            new Integration { Label = "Splines", PackageId = "com.unity.splines",
                ProbeTypes = new[] { "UnityEngine.Splines.SplineContainer" },
                Fixture = "SplinesToolsTests.cs" },

            new Integration { Label = "Timeline", PackageId = "com.unity.timeline",
                ProbeTypes = new[] { "UnityEngine.Timeline.TimelineAsset" },
                Fixture = "TimelineToolsTests.cs" },

            new Integration { Label = "Cinemachine", PackageId = "com.unity.cinemachine",
                // The namespace differs between major versions, so probe both.
                ProbeTypes = new[] { "Unity.Cinemachine.CinemachineCamera", "Cinemachine.CinemachineVirtualCamera" },
                Fixture = "CinemachineToolsTests.cs" },

            new Integration { Label = "AI Navigation", PackageId = "com.unity.ai.navigation",
                ProbeTypes = new[] { "Unity.AI.Navigation.NavMeshSurface", "Unity.AI.Navigation.Editor.NavMeshAssetManager" },
                Fixture = "NavMeshBakeAndAssetSaveTests.cs" },

            new Integration { Label = "Universal RP", PackageId = "com.unity.render-pipelines.universal",
                ProbeTypes = new[] { "UnityEngine.Rendering.Universal.UniversalRendererData", "UnityEngine.Rendering.Universal.UniversalAdditionalCameraData" },
                Fixture = "UrpFeaturesAndCameraStackTests.cs" },

            new Integration { Label = "Localization", PackageId = "com.unity.localization",
                ProbeTypes = new[] { "UnityEngine.Localization.Locale" },
                Fixture = "LocalizationToolsTests.cs" },

            new Integration { Label = "InputSystem", PackageId = "com.unity.inputsystem",
                ProbeTypes = new[] { "UnityEngine.InputSystem.InputActionAsset" },
                Fixture = "InputSystemToolsTests.cs" },

            new Integration { Label = "TMP", PackageId = "com.unity.ugui",
                // TextMeshPro ships inside com.unity.ugui from Unity 2023.
                ProbeTypes = new[] { "TMPro.TextMeshProUGUI", "TMPro.TextMeshPro" },
                Fixture = "TextMeshProToolsTests.cs" },

            new Integration { Label = "VFX Graph", PackageId = "com.unity.visualeffectgraph",
                // VisualEffect is in the engine without the package. The tests need package assets, so probe a package type.
                ProbeTypes = new[] { "UnityEngine.VFX.Utility.VFXPropertyBinder" },
                Fixture = "VfxToolsTests.cs" },

            new Integration { Label = "Shader Graph", PackageId = "com.unity.shadergraph",
                // An internal importer found by name. URP depends on Shader Graph, so it is present wherever URP is.
                ProbeTypes = new[] { "UnityEditor.ShaderGraph.ShaderGraphImporter" },
                Fixture = "ShaderToolsTests.cs" },
        };

        static HashSet<string> InstalledPackageIds()
        {
            var ids = new HashSet<string>(System.StringComparer.Ordinal);
            foreach (var p in UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages())
                ids.Add(p.name);
            return ids;
        }

        static string TestsRoot()
        {
            var pkg = UnityEditor.PackageManager.PackageInfo.FindForAssembly(
                typeof(Maxymum.Mcp.Editor.ToolError).Assembly);
            var root = !string.IsNullOrEmpty(pkg?.resolvedPath) ? pkg.resolvedPath
                                                                : Path.GetFullPath("Packages/com.maxymum.mcp");
            var tests = Path.Combine(root, "Tests/Editor");
            if (!Directory.Exists(tests))
                Assert.Fail("Could not locate Tests/Editor on disk — this guard would pass vacuously.");
            return tests;
        }

        [Test]
        public void AnInstalledPackageMeansItsIntegrationTestsActuallyRun()
        {
            var installed = InstalledPackageIds();
            Assert.Greater(installed.Count, 10,
                "The package list came back nearly empty, so nothing below is actually being checked.");

            var rotted = new List<string>();
            int live = 0, absent = 0;

            foreach (var i in Integrations)
            {
                if (!installed.Contains(i.PackageId)) { absent++; continue; }

                var resolves = i.ProbeTypes.Any(t => ToolHelpers.FindType(t) != null);
                if (resolves) { live++; continue; }

                rotted.Add($"{i.Label}: {i.PackageId} IS installed but none of "
                           + $"[{string.Join(", ", i.ProbeTypes)}] resolves, so every test in "
                           + $"{i.Fixture} is skipping");
            }

            Assert.IsEmpty(rotted,
                "An optional integration's package is installed, but the type its tests probe for no "
                + "longer exists — so those tests skip, the suite stays green, and the integration is "
                + "untested. Usually a package upgrade moved or renamed the type; update the probe in "
                + "the named fixture AND in the tool code that guards on the same name:\n  "
                + string.Join("\n  ", rotted));

            // At least one integration must be installed, or this checks nothing.
            Assert.Greater(live, 0,
                $"None of the {Integrations.Length} optional integrations is installed in this "
                + $"project ({absent} absent), so this suite covers none of that reflection. That is "
                + "a legitimate way to RUN the plugin, but not a useful way to test it.");
        }

        [Test]
        public void TheTableCoversEveryIntegrationTheTestsGateOn()
        {
            // The labels come from the tree, so a new "X not installed" gate fails until it is listed above.
            var gate = new Regex(@"Assert\.Ignore\(""(?<label>[A-Za-z0-9 .]+) not installed""",
                                 RegexOptions.Compiled);
            var found = new HashSet<string>(System.StringComparer.Ordinal);
            foreach (var file in Directory.GetFiles(TestsRoot(), "*.cs", SearchOption.AllDirectories))
            {
                // Scan code lines only, since comments quote placeholder labels.
                foreach (var line in TestSourceCache.Text(file).Split('\n'))
                {
                    var t = line.TrimStart();
                    if (t.StartsWith("//") || t.StartsWith("///") || t.StartsWith("*")) continue;
                    foreach (Match m in gate.Matches(t))
                        found.Add(m.Groups["label"].Value);
                }
            }

            Assert.IsNotEmpty(found, "No package gates found at all — the pattern has changed and this "
                                     + "guard is no longer reading anything.");

            var known = new HashSet<string>(Integrations.Select(i => i.Label), System.StringComparer.Ordinal);
            var unlisted = found.Where(f => !known.Contains(f)).OrderBy(f => f, System.StringComparer.Ordinal).ToList();

            Assert.IsEmpty(unlisted,
                "These integrations gate their tests on a package being installed but are not in the "
                + "table above, so nothing checks that their probe still resolves after a package "
                + "upgrade: " + string.Join(", ", unlisted));
        }

        [Test]
        public void EveryListedIntegrationHasTheFixtureItNames()
        {
            var root = TestsRoot();
            var missing = Integrations
                .Where(i => !File.Exists(Path.Combine(root, i.Fixture)))
                .Select(i => $"{i.Label} -> {i.Fixture}")
                .ToList();

            Assert.IsEmpty(missing,
                "The table names a fixture that does not exist, so the message a rotted probe prints "
                + "would send the reader to nothing: " + string.Join(", ", missing));
        }
    }
}
