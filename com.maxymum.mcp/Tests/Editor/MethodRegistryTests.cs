// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Maxymum.Mcp.Editor.Unity.Settings;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class MethodRegistryTests
    {
        /// <summary>Discovery reads TypeCache, where a miss drops a tool in silence. An assembly walk with MethodRegistry's own filter is the reference the two must agree with.</summary>
        [Test]
        public void TypeCacheDiscovery_FindsExactlyWhatAnAssemblyWalkFinds()
        {
            var walked = new HashSet<MethodInfo>();
            foreach (var assembly in LoadedAssemblies.All())
            {
                if (MethodRegistry.ShouldSkipAssembly(assembly)) continue;
                Type[] types;
                try { types = assembly.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }
                foreach (var type in types)
                foreach (var method in type.GetMethods(
                             BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (method.GetCustomAttribute<McpToolAttribute>() != null) walked.Add(method);
                }
            }

            // The walk applies no test filter, so include test assemblies to compare like with like.
            var scanned = new HashSet<MethodInfo>(
                new MethodRegistry().ScanAll(includeTestAssemblies: true).Select(t => t.Method));

            Assert.Greater(walked.Count, 100, "the walk found almost nothing — this would pass vacuously");

            var missed = walked.Except(scanned).Select(Describe).OrderBy(s => s).ToList();
            var extra = scanned.Except(walked).Select(Describe).OrderBy(s => s).ToList();
            CollectionAssert.IsEmpty(missed,
                "TypeCache did not report these [McpTool] methods, so they silently stopped being tools: "
                + string.Join(", ", missed));
            CollectionAssert.IsEmpty(extra,
                "discovery returned methods an assembly walk cannot see: " + string.Join(", ", extra));
        }

        static string Describe(MethodInfo m) => m.DeclaringType?.FullName + "." + m.Name;

        /// <summary>The discovered set changes only on a domain reload, which clears the cache, so a second scan returns the first scan's objects.</summary>
        [Test]
        public void TheScanIsCached_SoAFixtureDoesNotPayForItPerTest()
        {
            var first = new MethodRegistry().ScanAll(includeTestAssemblies: true);
            var second = new MethodRegistry().ScanAll(includeTestAssemblies: true);

            Assert.AreNotSame(first, second,
                "the LIST must be a copy, or a caller could corrupt the shared cache");
            Assert.AreEqual(first.Count, second.Count);
            for (var i = 0; i < first.Count; i++)
            {
                Assert.AreSame(first[i], second[i],
                    "a second scan rebuilt the tool set instead of reusing the cache");
            }
        }

        [Test]
        public void ScanAll_DiscoversTestTools()
        {
            var registry = new MethodRegistry();
            var tools = registry.ScanAll(includeTestAssemblies: true);

            var tool = tools.FirstOrDefault(t => t.Name == "test_tool_for_registry");
            Assert.IsNotNull(tool, "Should find test_tool_for_registry");
            Assert.AreEqual("A test tool", tool.Description);
        }

        [Test]
        public void ScanAll_DefaultExcludesTestAssemblies()
        {
            // Production scan must never expose tools from test assemblies to MCP clients.
            var registry = new MethodRegistry();
            var tools = registry.ScanAll();

            Assert.IsNull(
                tools.FirstOrDefault(t => t.Name == "test_tool_for_registry"),
                "test_tool_for_registry leaked into the default scan");
        }

        [Test]
        public void ScanAll_PrecheckMethod_Resolved()
        {
            var registry = new MethodRegistry();
            var tools = registry.ScanAll(includeTestAssemblies: true);

            var tool = tools.FirstOrDefault(t => t.Name == "test_tool_with_precheck");
            Assert.IsNotNull(tool, "test_tool_with_precheck must be discovered");
            Assert.IsNotNull(tool.PrecheckMethod, "PrecheckMethod must be wired up");
            Assert.AreEqual(nameof(PrecheckFor_ToolWithPrecheck), tool.PrecheckMethod.Name);
        }

        [Test]
        public void ScanAll_NoPrecheckAttribute_LeavesMethodNull()
        {
            var registry = new MethodRegistry();
            var tools = registry.ScanAll(includeTestAssemblies: true);

            var tool = tools.FirstOrDefault(t => t.Name == "test_tool_for_registry");
            Assert.IsNotNull(tool);
            Assert.IsNull(tool.PrecheckMethod, "PrecheckMethod must be null when no Precheck name is specified");
        }

        [Test]
        public void ScanAll_PrecheckMethodMissing_LeavesNull()
        {
            // The warning depends on the Verbose setting, so it is not asserted.
            var registry = new MethodRegistry();
            var tools = registry.ScanAll(includeTestAssemblies: true);

            var tool = tools.FirstOrDefault(t => t.Name == "test_tool_precheck_missing");
            Assert.IsNotNull(tool, "tool must still register even when its precheck reference is bad");
            Assert.IsNull(tool.PrecheckMethod, "Bad precheck reference must not crash registration; just disable the precheck.");
        }

        [Test]
        public void ScanAll_PrecheckSignatureMismatch_LeavesNull()
        {
            var registry = new MethodRegistry();
            var tools = registry.ScanAll(includeTestAssemblies: true);

            var tool = tools.FirstOrDefault(t => t.Name == "test_tool_precheck_bad_signature");
            Assert.IsNotNull(tool, "tool must still register even when its precheck signature is wrong");
            Assert.IsNull(tool.PrecheckMethod, "Signature-mismatch precheck must be disabled rather than crash.");
        }

        // Undoable discovery

        [Test]
        public void ScanAll_DiscoversUndoableFlag()
        {
            // The approval policy runs undoable tools unasked, so the flag must survive discovery.
            var registry = new MethodRegistry();
            var tools = registry.ScanAll(includeTestAssemblies: true);

            var tool = tools.FirstOrDefault(t => t.Name == "test_tool_undoable");
            Assert.IsNotNull(tool, "test_tool_undoable must be discovered");
            Assert.IsTrue(tool.Undoable, "Undoable must reflect the [McpTool(Undoable = true)] flag.");
            Assert.IsTrue(tool.RequiresApproval, "fixture also sets RequiresApproval");
        }

        [Test]
        public void ScanAll_NonUndoableTool_HasUndoableFalse()
        {
            var registry = new MethodRegistry();
            var tools = registry.ScanAll(includeTestAssemblies: true);

            var tool = tools.FirstOrDefault(t => t.Name == "test_tool_for_registry");
            Assert.IsNotNull(tool);
            Assert.IsFalse(tool.Undoable, "A tool without Undoable must default to false.");
        }

        // Requires discovery

        [Test]
        public void ScanAll_DiscoversRequiresFlag()
        {
            // The environment gate hides tools whose Requires the editor cannot meet, so the flag must survive discovery.
            var registry = new MethodRegistry();
            var tools = registry.ScanAll(includeTestAssemblies: true);

            var tool = tools.FirstOrDefault(t => t.Name == "test_tool_requires_graphics");
            Assert.IsNotNull(tool, "test_tool_requires_graphics must be discovered");
            Assert.AreEqual(McpToolRequirements.GraphicsDevice, tool.Requires,
                "Requires must reflect the [McpTool(Requires = …)] flag.");
            // Compare with McpEnvironment.Supports, so the test passes with or without a GPU.
            Assert.AreEqual(McpEnvironment.Supports(McpToolRequirements.GraphicsDevice), tool.IsAvailable,
                "IsAvailable must be computed from McpEnvironment.Supports(Requires).");
        }

        [Test]
        public void ScanAll_NoRequires_DefaultsToNoneAndAvailable()
        {
            var registry = new MethodRegistry();
            var tools = registry.ScanAll(includeTestAssemblies: true);

            var tool = tools.FirstOrDefault(t => t.Name == "test_tool_for_registry");
            Assert.IsNotNull(tool);
            Assert.AreEqual(McpToolRequirements.None, tool.Requires,
                "A tool without Requires must default to None.");
            Assert.IsTrue(tool.IsAvailable,
                "A None-requirement tool is available in every environment, including headless.");
        }

        // Undoable production tools
        // Scene tools that one Ctrl+Z reverts are Undoable, and asset, file, global and read only tools are not. Lookup by declaring type and method name makes a rename fail the IsNotNull check.

        private static DiscoveredTool FindReal(
            System.Collections.Generic.List<DiscoveredTool> tools, System.Type type, string method) =>
            tools.FirstOrDefault(t => t.Method.DeclaringType == type && t.Method.Name == method);

        [Test]
        public void RealTools_SceneMutators_AreUndoable()
        {
            var tools = new MethodRegistry().ScanAll();

            (System.Type type, string method)[] expected =
            {
                (typeof(GameObjectTools), nameof(GameObjectTools.Create)),
                (typeof(GameObjectTools), nameof(GameObjectTools.Destroy)),
                (typeof(ComponentTools), nameof(ComponentTools.Add)),
                (typeof(TransformTools), nameof(TransformTools.Set)),
                // This assembly cannot see UITools, so UiToolsUndoableTests covers ui_create_text.
                (typeof(PhysicsTools), nameof(PhysicsTools.AddRigidbody)),
                (typeof(Physics2DTools), nameof(Physics2DTools.AddRigidbody)),
                (typeof(LightingTools), nameof(LightingTools.Create)),
                (typeof(MaterialTools), nameof(MaterialTools.SetColor)),
                (typeof(CameraTools), nameof(CameraTools.SetMain)),
                (typeof(CinemachineTools), nameof(CinemachineTools.SetPriority)),
                (typeof(TextMeshProTools), nameof(TextMeshProTools.CreateText)),
                (typeof(PrefabTools), nameof(PrefabTools.Instantiate)),
                (typeof(ScriptableObjectTools), nameof(ScriptableObjectTools.SetProperty)),
            };

            foreach (var (type, method) in expected)
            {
                var tool = FindReal(tools, type, method);
                Assert.IsNotNull(tool, $"{type.Name}.{method} must be a discovered tool");
                Assert.IsTrue(tool.Undoable, $"{type.Name}.{method} should be Undoable (scene-revertible).");
            }
        }

        [Test]
        public void RealTools_AssetGlobalAndClipboardMutators_AreNotUndoable()
        {
            var tools = new MethodRegistry().ScanAll();

            (System.Type type, string method)[] expected =
            {
                (typeof(AssetTools), nameof(AssetTools.Delete)),                 // asset on disk
                (typeof(ScriptTools), nameof(ScriptTools.Create)),               // writes a file
                (typeof(SceneTools), nameof(SceneTools.Open)),                   // scene lifecycle
                (typeof(ScriptableObjectTools), nameof(ScriptableObjectTools.Create)), // creates an asset
                (typeof(MaterialTools), nameof(MaterialTools.Create)),           // creates an asset
                (typeof(MeshTools), nameof(MeshTools.CreateQuad)),               // creates an asset
                (typeof(PhysicsTools), nameof(PhysicsTools.SetGravity)),         // global, no Undo
                (typeof(LightingTools), nameof(LightingTools.Bake)),             // async bake, no Undo
                (typeof(ComponentTools), nameof(ComponentTools.Copy)),           // clipboard, no scene change
            };

            foreach (var (type, method) in expected)
            {
                var tool = FindReal(tools, type, method);
                Assert.IsNotNull(tool, $"{type.Name}.{method} must be a discovered tool");
                Assert.IsFalse(tool.Undoable, $"{type.Name}.{method} is not Ctrl+Z-revertible and must not be Undoable.");
            }
        }

        [Test]
        public void RealTools_UndoableImpliesApprovalAndBlanketTrust()
        {
            // Undoable means something only on a tool that needs approval and allows Always Allow.
            var tools = new MethodRegistry().ScanAll();

            foreach (var tool in tools.Where(t => t.Undoable))
            {
                Assert.IsTrue(tool.RequiresApproval,
                    $"{tool.Name} is Undoable but not RequiresApproval — Undoable is meaningless without approval.");
                Assert.IsTrue(tool.AllowAlwaysAllow,
                    $"{tool.Name} is Undoable but opts out of blanket trust — it could never auto-approve.");
            }
        }

        // Environment requirements of production tools
        // Every screenshot or render tool must require GraphicsDevice, so a nographics editor leaves it out of tools/list.

        [Test]
        public void RealTools_Screenshots_RequireGraphics()
        {
            var tools = new MethodRegistry().ScanAll();

            string[] graphicsMethods =
            {
                nameof(ScreenshotTools.SceneView),
                nameof(ScreenshotTools.GameView),
                nameof(ScreenshotTools.CameraCapture),
                nameof(ScreenshotTools.SaveToFile),
                nameof(ScreenshotTools.Image),
                nameof(ScreenshotTools.Material),
                nameof(ScreenshotTools.SixViews),
                nameof(ScreenshotTools.Editor),
            };

            foreach (var method in graphicsMethods)
            {
                var tool = FindReal(tools, typeof(ScreenshotTools), method);
                Assert.IsNotNull(tool, $"ScreenshotTools.{method} must be a discovered tool");
                Assert.IsTrue(tool.Requires.HasFlag(McpToolRequirements.GraphicsDevice),
                    $"ScreenshotTools.{method} renders and must require GraphicsDevice.");
            }

            var editor = FindReal(tools, typeof(ScreenshotTools), nameof(ScreenshotTools.Editor));
            Assert.IsTrue(editor.Requires.HasFlag(McpToolRequirements.InteractiveEditor),
                "ScreenshotTools.Editor captures live windows and must also require InteractiveEditor.");
        }

        // Tool groups derived from the name

        [TestCase(null)]
        [TestCase("")]
        public void DeriveGroup_NoName_IsTheAlwaysOnGroup(string name)
        {
            Assert.AreEqual(McpServerSettings.AlwaysOnGroup, MethodRegistry.DeriveGroup(name));
        }

        [TestCase("refresh")]
        [TestCase("_leading")]
        public void DeriveGroup_NoUnderscoreAfterTheFirstCharacter_IsTheAlwaysOnGroup(string name)
        {
            Assert.AreEqual(McpServerSettings.AlwaysOnGroup, MethodRegistry.DeriveGroup(name));
        }

        [TestCase("gameobject_create", "gameobject")]
        [TestCase("asset_refresh", "asset")]
        [TestCase("physics3d_raycast_all", "physics3d")]
        public void DeriveGroup_IsTheWordBeforeTheFirstUnderscore(string name, string group)
        {
            Assert.AreEqual(group, MethodRegistry.DeriveGroup(name));
        }

        // Fixtures that MethodRegistry finds when test assemblies are included.

        [McpTool("test_tool_for_registry", "A test tool")]
        private static string TestTool(string input) => $"echo: {input}";

        [McpTool("test_tool_with_precheck", "Tool whose precheck always passes", Precheck = nameof(PrecheckFor_ToolWithPrecheck))]
        private static string ToolWithPrecheck(string input) => $"ran: {input}";

        private static McpToolResult PrecheckFor_ToolWithPrecheck(string input) => null;

        [McpTool("test_tool_precheck_missing", "Tool whose precheck name doesn't exist", Precheck = "ThisMethodDoesNotExist")]
        private static string ToolPrecheckMissing(string input) => $"ran: {input}";

        [McpTool("test_tool_precheck_bad_signature", "Tool whose precheck has a mismatched signature", Precheck = nameof(BadSignaturePrecheck))]
        private static string ToolPrecheckBadSignature(string input) => $"ran: {input}";

        // Extra parameter the tool method lacks.
        private static McpToolResult BadSignaturePrecheck(string input, int extra) => null;

        [McpTool("test_tool_undoable", "Tool whose effect is revertible with one Undo.", RequiresApproval = true, Undoable = true)]
        private static string ToolUndoable(string input) => $"ran: {input}";

        [McpTool("test_tool_requires_graphics", "Tool that needs a graphics device.", Requires = McpToolRequirements.GraphicsDevice)]
        private static string ToolRequiresGraphics(string input) => $"ran: {input}";
    }
}
