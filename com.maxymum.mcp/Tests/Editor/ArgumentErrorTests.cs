// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Maxymum.Mcp.Core.Registration;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Tests that the binder explains an unusable argument in one sentence and refuses a fraction for a whole number.</summary>
    [TestFixture]
    public class ArgumentErrorTests : ToolTestBase
    {
        static MethodInfo M(Type type, string name) => type.GetMethod(name);

        // A parameter that takes any JSON value (event_add_listener's staticArgument) has a list
        // of types in its schema. Describing the parameters must still work for such a tool.
        [Test]
        public async Task AToolWithAnAnyValueParameterStillDescribesItsParameters()
        {
            var body = await Refusal(M(typeof(EventTools), nameof(EventTools.AddListener)), new JObject { ["bogus"] = 1 });
            StringAssert.Contains("staticArgument", body["hint"]?.Value<string>() ?? "");
        }

        static async Task<JObject> Refusal(MethodInfo method, JObject args)
        {
            var r = await InvokeAsync(method, args);
            Assert.IsTrue(r.IsError, "expected the call to be refused: " + r.Content[0].Text);
            return JObject.Parse(r.Content[0].Text);
        }

        [Test]
        public async Task AnEnumValueThatIsNotOne_ListsTheValues()
        {
            var message = (await Refusal(M(typeof(ProjectMapTools), nameof(ProjectMapTools.GetMap)),
                new JObject { ["section"] = "Bogus" }))["message"].Value<string>();

            StringAssert.Contains("Summary, Types", message);
            StringAssert.DoesNotContain("{ ... }", message, "an enum is given the shape advice for an object");
            StringAssert.DoesNotContain("Maxymum.Mcp", message, "an internal type name reaches the person");
        }

        [Test]
        public async Task AWordForAnInteger_SaysAWholeNumber()
        {
            var message = (await Refusal(M(typeof(AssetTools), nameof(AssetTools.Find)),
                new JObject { ["filter"] = "t:Material", ["limit"] = "five" }))["message"].Value<string>();

            StringAssert.Contains("whole number", message);
            StringAssert.DoesNotContain("{ ... }", message, "a number is given the shape advice for an object");
        }

        [Test]
        public async Task AWordForABoolean_SaysTrueOrFalse()
        {
            var message = (await Refusal(M(typeof(AssetTools), nameof(AssetTools.GetDependencies)),
                new JObject { ["path"] = "Assets", ["recursive"] = "maybe" }))["message"].Value<string>();

            StringAssert.Contains("true or false", message);
        }

        [Test]
        public async Task AFractionForAWholeNumber_IsRefused_NotCutShort()
        {
            var message = (await Refusal(M(typeof(AssetTools), nameof(AssetTools.Find)),
                new JObject { ["filter"] = "t:Material", ["limit"] = 2.5 }))["message"].Value<string>();

            StringAssert.Contains("whole number", message);
        }

        [Test]
        public void AParameterWithADefault_SaysTheDefaultInItsDescription()
        {
            var schema = JsonSchemaGenerator.GenerateToolSchema(M(typeof(AssetTools), nameof(AssetTools.Find)).GetParameters());

            StringAssert.Contains("(default 200)", schema["properties"]["limit"]["description"].Value<string>());
        }

        // The word default in a description, as a value or inside a name, must not stop the
        // default or (optional) suffix being added.
        public enum ProbeKind { Default, Sprite }

        public static void SchemaProbe(
            [McpDescription("One of 'Default', 'Sprite'.")] string textureType = "Sprite",
            [McpDescription("A property such as m_DefaultContactOffset.")] string propertyPath = null,
            [McpDescription("Max items. Default 50.")] int limit = 50,
            [McpDescription("Uses the default name when empty.")] string label = "x",
            ProbeKind kind = ProbeKind.Sprite) { }

        [Test]
        public void TheWordDefaultInADescription_DoesNotHideTheDefault()
        {
            var props = JsonSchemaGenerator.GenerateToolSchema(M(typeof(ArgumentErrorTests), nameof(SchemaProbe)).GetParameters())["properties"];

            StringAssert.EndsWith("(default \"Sprite\")", props["textureType"]["description"].Value<string>());
            StringAssert.EndsWith("(optional)", props["propertyPath"]["description"].Value<string>());
            Assert.AreEqual("Max items. Default 50.", props["limit"]["description"].Value<string>(),
                "a description that already states its default must not say it twice");
            // A description starting "default n" is not read as "default null".
            StringAssert.EndsWith("(default \"x\")", props["label"]["description"].Value<string>());
        }

        [Test]
        public void AnEnumDefaultIsSpelledByName()
        {
            // ParameterInfo.DefaultValue can hand an enum back as its underlying integer.
            var props = JsonSchemaGenerator.GenerateToolSchema(M(typeof(ArgumentErrorTests), nameof(SchemaProbe)).GetParameters())["properties"];

            StringAssert.Contains("Sprite", props["kind"]["description"]?.Value<string>() ?? "");
            StringAssert.DoesNotContain("(default 1)", props["kind"]["description"]?.Value<string>() ?? "");
        }

        [Test]
        public void TheParameterListSaysTheDefaultOnce()
        {
            var text = UnityToolRegistration.DescribeParameters(M(typeof(AssetTools), nameof(AssetTools.Find)).GetParameters());
            var line = text.Split('\n').First(l => l.StartsWith("- limit"));

            Assert.AreEqual(1, Regex.Matches(line, "default 200").Count, line);
        }
    }
}
