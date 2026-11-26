// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Maxymum.Mcp.Core.Handlers;
using Maxymum.Mcp.Core.Registration;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks outputSchema support. MCP requires a tool that declares an outputSchema to return conforming structuredContent, so schemas are opt in and these tests police them.
    /// Every tool builds its payload as an anonymous type, so no schema can be derived.
    /// </summary>
    [TestFixture]
    [AutoStaticsCleanup]
    public partial class OutputSchemaTests
    {
        private static List<DiscoveredTool> AllTools()
        {
            var tools = new MethodRegistry().ScanAll();
            Assert.Greater(tools.Count, 100, "tool discovery returned almost nothing — this would pass vacuously");
            return tools.ToList();
        }

        [Test]
        public void EveryDeclaredOutputSchemaResolves()
        {
            // The resolver warns and skips a bad schema name, so only this test catches a typo.
            var broken = new List<string>();
            foreach (var tool in AllTools())
            {
                var attr = tool.Method.GetCustomAttribute<McpToolAttribute>();
                if (attr == null || string.IsNullOrEmpty(attr.OutputSchema)) continue;
                if (tool.OutputSchema == null) broken.Add($"{tool.Name} → '{attr.OutputSchema}'");
            }

            CollectionAssert.IsEmpty(broken,
                "These tools name an OutputSchema method that could not be resolved or invoked, so "
                + "they registered WITHOUT a schema and the declaration does nothing. Use "
                + "nameof(...) and make the method static and parameterless: " + string.Join(", ", broken));
        }

        [Test]
        public void EveryDeclaredOutputSchemaIsAnObjectSchema()
        {
            // structuredContent is always a JSON object, so a schema of any other type can never match.
            var wrong = new List<string>();
            foreach (var tool in AllTools())
            {
                if (tool.OutputSchema == null) continue;
                var type = tool.OutputSchema["type"]?.Value<string>();
                if (type != "object") wrong.Add($"{tool.Name} (type: {type ?? "<missing>"})");
            }

            CollectionAssert.IsEmpty(wrong,
                "An output schema must be type 'object' — structuredContent is an object: "
                + string.Join(", ", wrong));
        }

        [Test]
        public void TheMechanismIsActuallyInUse()
        {
            // Some tool must declare a schema, or the feature goes untested.
            var withSchema = AllTools().Where(t => t.OutputSchema != null).Select(t => t.Name).ToList();
            CollectionAssert.IsNotEmpty(withSchema,
                "No tool declares an OutputSchema — either adoption regressed or discovery broke.");
        }

        [Test]
        public void PlayModeStateDeclaresItsThreeBooleans()
        {
            var tool = AllTools().FirstOrDefault(t => t.Name == "editor_get_play_mode_state");
            Assert.IsNotNull(tool, "editor_get_play_mode_state should exist");
            Assert.IsNotNull(tool.OutputSchema, "it is the reference adopter of the mechanism");

            var props = tool.OutputSchema["properties"] as JObject;
            Assert.IsNotNull(props);
            CollectionAssert.AreEquivalent(
                new[] { "isPlaying", "isPaused", "isCompiling" },
                props.Properties().Select(p => p.Name).ToArray(),
                "the schema must match what the tool actually returns");
        }

        // structuredContent attachment

        private static JObject Attach(JObject schema, McpToolResult result)
        {
            var reg = new CoreToolRegistration(
                "T", "d", new JObject(), (_, __) => System.Threading.Tasks.Task.FromResult(result))
            { OutputSchema = schema };

            var resultObj = Maxymum.Mcp.Core.Serialization.McpJsonSerializer.SerializeToJObject(result);

            var m = typeof(ToolsHandler).GetMethod("AttachStructuredContent",
                BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(m, "AttachStructuredContent should exist — renamed?");
            m.Invoke(null, new object[] { reg, result, resultObj });
            return resultObj;
        }

        private static JObject ObjectSchema = BuildObjectSchema();

        private static JObject BuildObjectSchema() => new JObject { ["type"] = "object" };

        [Test]
        public void ASuccessfulObjectPayloadBecomesStructuredContent()
        {
            var res = Attach(ObjectSchema, McpToolResult.Success(new { isPlaying = true, count = 3 }));

            var structured = res["structuredContent"] as JObject;
            Assert.IsNotNull(structured, "a tool with an output schema must return structuredContent");
            Assert.IsTrue(structured["isPlaying"].Value<bool>());
            Assert.AreEqual(3, structured["count"].Value<int>());
        }

        [Test]
        public void AToolWithoutASchemaGetsNoStructuredContent()
        {
            // Unasked structuredContent would change the result for every client.
            var res = Attach(null, McpToolResult.Success(new { a = 1 }));
            Assert.IsNull(res["structuredContent"]);
        }

        [Test]
        public void AnErrorIsExemptFromTheObligation()
        {
            // An error envelope never matches the success schema, and isError already tells the client.
            var res = Attach(ObjectSchema, McpToolResult.Error("nope", kind: "NotFound"));
            Assert.IsNull(res["structuredContent"]);
        }

        [Test]
        public void ANonObjectPayloadIsNotAttached()
        {
            // A bare string or array cannot be structuredContent, so it is left out.
            var res = Attach(ObjectSchema, McpToolResult.Success("just a string"));
            Assert.IsNull(res["structuredContent"]);
        }
    }
}
