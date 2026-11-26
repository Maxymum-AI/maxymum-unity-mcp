// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Maxymum.Mcp.Core.Registration;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class JsonSchemaGeneratorTests
    {
        [SetUp]
        public void SetUp()
        {
            JsonSchemaGenerator.ClearCache();
            UnityJsonSchemaExtensions.RegisterUnityTypes();
        }

        [Test]
        public void PrimitiveTypes_GenerateCorrectSchema()
        {
            Assert.AreEqual("boolean", GenerateTypeSchema(typeof(bool))["type"].Value<string>());
            Assert.AreEqual("integer", GenerateTypeSchema(typeof(int))["type"].Value<string>());
            Assert.AreEqual("integer", GenerateTypeSchema(typeof(long))["type"].Value<string>());
            Assert.AreEqual("number", GenerateTypeSchema(typeof(float))["type"].Value<string>());
            Assert.AreEqual("number", GenerateTypeSchema(typeof(double))["type"].Value<string>());
            Assert.AreEqual("string", GenerateTypeSchema(typeof(string))["type"].Value<string>());
        }

        [Test]
        public void Enum_GeneratesStringSchemaWithValues()
        {
            var schema = GenerateTypeSchema(typeof(TestEnum));
            Assert.AreEqual("string", schema["type"].Value<string>());
            var enumValues = schema["enum"] as JArray;
            Assert.IsNotNull(enumValues);
            Assert.AreEqual(3, enumValues.Count);
            Assert.AreEqual("Alpha", enumValues[0].Value<string>());
            Assert.AreEqual("Beta", enumValues[1].Value<string>());
            Assert.AreEqual("Gamma", enumValues[2].Value<string>());
        }

        [Test]
        public void Array_GeneratesArraySchema()
        {
            var schema = GenerateTypeSchema(typeof(int[]));
            Assert.AreEqual("array", schema["type"].Value<string>());
            Assert.AreEqual("integer", schema["items"]["type"].Value<string>());
        }

        [Test]
        public void List_GeneratesArraySchema()
        {
            var schema = GenerateTypeSchema(typeof(List<string>));
            Assert.AreEqual("array", schema["type"].Value<string>());
            Assert.AreEqual("string", schema["items"]["type"].Value<string>());
        }

        [Test]
        public void Dictionary_GeneratesObjectSchemaWithAdditionalProperties()
        {
            var schema = GenerateTypeSchema(typeof(Dictionary<string, int>));
            Assert.AreEqual("object", schema["type"].Value<string>());
            Assert.AreEqual("integer", schema["additionalProperties"]["type"].Value<string>());
        }

        [Test]
        public void Vector3_GeneratesCorrectSchema()
        {
            var schema = GenerateTypeSchema(typeof(Vector3));
            Assert.AreEqual("object", schema["type"].Value<string>());
            var props = schema["properties"] as JObject;
            Assert.IsNotNull(props);
            Assert.AreEqual("number", props["x"]["type"].Value<string>());
            Assert.AreEqual("number", props["y"]["type"].Value<string>());
            Assert.AreEqual("number", props["z"]["type"].Value<string>());
        }

        [Test]
        public void Color_GeneratesCorrectSchema()
        {
            var schema = GenerateTypeSchema(typeof(Color));
            var props = schema["properties"] as JObject;
            Assert.IsNotNull(props);
            Assert.AreEqual("number", props["r"]["type"].Value<string>());
            Assert.AreEqual("number", props["g"]["type"].Value<string>());
            Assert.AreEqual("number", props["b"]["type"].Value<string>());
            Assert.AreEqual("number", props["a"]["type"].Value<string>());
        }

        [Test]
        public void ToolSchema_GeneratesRequiredFields()
        {
            var method = typeof(TestMethods).GetMethod(nameof(TestMethods.ToolWithRequiredAndOptional));
            var parameters = method.GetParameters();
            var schema = JsonSchemaGenerator.GenerateToolSchema(parameters);

            Assert.AreEqual("object", schema["type"].Value<string>());
            var required = schema["required"] as JArray;
            Assert.IsNotNull(required);
            Assert.AreEqual(1, required.Count);
            Assert.AreEqual("name", required[0].Value<string>());
        }

        [Test]
        public void ToolSchema_IncludesParameterDescriptions()
        {
            var method = typeof(TestMethods).GetMethod(nameof(TestMethods.ToolWithDescriptions));
            var parameters = method.GetParameters();
            var schema = JsonSchemaGenerator.GenerateToolSchema(parameters);

            var props = schema["properties"] as JObject;
            Assert.AreEqual("The name", props["name"]["description"].Value<string>());
        }

        [Test]
        public void AReferenceParameterWithoutADefault_IsRequired_AsTheBinderEnforces()
        {
            // The binder rejects a call missing `label`, so the schema marks it required.
            var schema = JsonSchemaGenerator.GenerateToolSchema(
                typeof(TestMethods).GetMethod(nameof(TestMethods.ToolWithRequiredReference)).GetParameters());
            var required = (schema["required"] as JArray)?.Select(r => r.Value<string>()).ToList();
            Assert.IsNotNull(required);
            CollectionAssert.AreEquivalent(new[] { "label", "items" }, required, "optional and nullable ones stay out");
        }

        [Test]
        public void NullableParameter_IsNotRequired()
        {
            var method = typeof(TestMethods).GetMethod(nameof(TestMethods.ToolWithNullable));
            var parameters = method.GetParameters();
            var schema = JsonSchemaGenerator.GenerateToolSchema(parameters);

            var required = schema["required"] as JArray;
            Assert.IsNull(required);
        }

        // Parameter attribute branches

        [Test]
        public void ToolSchema_McpRange_EmitsMinimumAndMaximum()
        {
            var schema = ToolSchemaFor(nameof(TestMethods.ToolWithRange));
            var props = schema["properties"]["speed"];
            Assert.AreEqual(0.0, props["minimum"].Value<double>(), 0.0001);
            Assert.AreEqual(100.0, props["maximum"].Value<double>(), 0.0001);
        }

        [Test]
        public void ToolSchema_RegularExpression_EmitsPattern()
        {
            var schema = ToolSchemaFor(nameof(TestMethods.ToolWithRegex));
            Assert.AreEqual("^[a-z]+$", schema["properties"]["s"]["pattern"].Value<string>());
        }

        [Test]
        public void ToolSchema_MinLength_EmitsMinLength()
        {
            var schema = ToolSchemaFor(nameof(TestMethods.ToolWithMinLength));
            Assert.AreEqual(3, schema["properties"]["s"]["minLength"].Value<int>());
        }

        [Test]
        public void ToolSchema_MaxLength_EmitsMaxLength()
        {
            var schema = ToolSchemaFor(nameof(TestMethods.ToolWithMaxLength));
            Assert.AreEqual(20, schema["properties"]["s"]["maxLength"].Value<int>());
        }

        [Test]
        public void ToolSchema_TooltipFallback_UsedAsDescription()
        {
            var schema = ToolSchemaFor(nameof(TestMethods.ToolWithTooltip));
            Assert.AreEqual("hint from tooltip", schema["properties"]["s"]["description"].Value<string>());
        }

        [Test]
        public void ToolSchema_McpDescriptionWinsOverTooltip()
        {
            var schema = ToolSchemaFor(nameof(TestMethods.ToolWithBothDescriptionAndTooltip));
            Assert.AreEqual("primary", schema["properties"]["s"]["description"].Value<string>());
        }

        [Test]
        public void ToolSchema_CancellationTokenParameter_OmittedFromSchema()
        {
            var schema = ToolSchemaFor(nameof(TestMethods.ToolWithCancellationToken));

            var props = schema["properties"] as JObject;
            Assert.IsFalse(props.ContainsKey("ct"), "CancellationToken should be skipped");
            Assert.AreEqual("string", props["name"]["type"].Value<string>());

            var required = schema["required"] as JArray;
            if (required != null)
            {
                foreach (var t in required)
                    Assert.AreNotEqual("ct", t.Value<string>());
            }
        }

        // Type schema branches

        [Test]
        public void Enum_Flags_GeneratesArraySchemaOfStrings()
        {
            var schema = GenerateTypeSchema(typeof(TestFlagsEnum));
            Assert.AreEqual("array", schema["type"].Value<string>());
            Assert.AreEqual("string", schema["items"]["type"].Value<string>());

            var enumValues = schema["items"]["enum"] as JArray;
            Assert.IsNotNull(enumValues);
            Assert.AreEqual(4, enumValues.Count);
        }

        [Test]
        public void Dictionary_NonStringKey_GeneratesPlainObjectSchema()
        {
            var schema = GenerateTypeSchema(typeof(Dictionary<int, string>));
            Assert.AreEqual("object", schema["type"].Value<string>());
            Assert.IsNull(schema["additionalProperties"]);
        }

        [Test]
        public void FloatArray_GeneratesArrayOfNumbers()
        {
            var schema = GenerateTypeSchema(typeof(float[]));
            Assert.AreEqual("array", schema["type"].Value<string>());
            Assert.AreEqual("number", schema["items"]["type"].Value<string>());
        }

        [Test]
        public void NonGenericIEnumerable_GeneratesArraySchemaWithoutItems()
        {
            var schema = GenerateTypeSchema(typeof(IEnumerable));
            Assert.AreEqual("array", schema["type"].Value<string>());
            Assert.IsNull(schema["items"]);
        }

        // JToken types
        // JToken types implement IEnumerable<JToken>, so without their own branch they get an array schema. A JToken parameter accepts any JSON shape.

        [Test]
        public void JObject_GeneratesObjectSchema_NotArray()
        {
            var schema = GenerateTypeSchema(typeof(JObject));
            Assert.AreEqual("object", schema["type"].Value<string>(),
                "JObject must emit an object schema, never the IEnumerable fallback's array.");
        }

        [Test]
        public void JArray_GeneratesArraySchema()
        {
            var schema = GenerateTypeSchema(typeof(JArray));
            Assert.AreEqual("array", schema["type"].Value<string>());
        }

        [Test]
        public void JValue_GeneratesScalarUnion_NotArray()
        {
            var schema = GenerateTypeSchema(typeof(JValue));
            var types = schema["type"] as JArray;
            Assert.IsNotNull(types, "JValue must emit a `type` union of scalar JSON types, not a single string type.");
            CollectionAssert.AreEquivalent(
                new[] { "string", "number", "boolean", "null" },
                types.Select(t => t.Value<string>()).ToArray());
        }

        [Test]
        public void JToken_GeneratesFullValueUnion_NotArray()
        {
            var schema = GenerateTypeSchema(typeof(JToken));
            var types = schema["type"] as JArray;
            Assert.IsNotNull(types,
                "JToken must emit a `type` union covering every JSON value shape — without this, the schema collapses to 'array' (via the IEnumerable fallback) and the LLM wraps object payloads in [...].");
            CollectionAssert.AreEquivalent(
                new[] { "object", "array", "string", "number", "boolean", "null" },
                types.Select(t => t.Value<string>()).ToArray());
        }

        [Test]
        public void JTokenSubclass_NotJObjectOrJArrayOrJValue_FallsBackToValueUnion()
        {
            // Any JToken subclass maps to any JSON value, not to the array fallback.
            var schema = GenerateTypeSchema(typeof(JProperty));
            var types = schema["type"] as JArray;
            Assert.IsNotNull(types, "Arbitrary JToken subclasses must hit the JToken catch-all, not the IEnumerable fallback.");
        }

        [Test]
        public void RegisterTypeOverride_BeatsBuiltInJTokenHandling()
        {
            JsonSchemaGenerator.RegisterTypeOverride(typeof(JObject),
                () => new JObject { ["type"] = "string", ["format"] = "user-override-marker" });
            JsonSchemaGenerator.ClearCache();

            try
            {
                var schema = GenerateTypeSchema(typeof(JObject));
                Assert.AreEqual("string", schema["type"].Value<string>());
                Assert.AreEqual("user-override-marker", schema["format"].Value<string>());
            }
            finally
            {
                // SetUp never removes overrides, so a leftover one breaks later JObject lookups.
                JsonSchemaGenerator.RemoveTypeOverride(typeof(JObject));
                JsonSchemaGenerator.ClearCache();
            }
        }

        [Test]
        public void CustomStruct_GeneratesObjectSchemaWithRequiredOnlyForValueTypes()
        {
            var schema = GenerateTypeSchema(typeof(TestStruct));
            Assert.AreEqual("object", schema["type"].Value<string>());

            var props = schema["properties"] as JObject;
            Assert.IsNotNull(props);
            Assert.AreEqual("integer", props["health"]["type"].Value<string>());
            Assert.AreEqual("string", props["label"]["type"].Value<string>());

            // Value types are required and strings are not.
            var required = schema["required"] as JArray;
            Assert.IsNotNull(required);
            Assert.AreEqual(1, required.Count);
            Assert.AreEqual("health", required[0].Value<string>());
        }

        [Test]
        public void RegisterTypeOverride_IsHonored()
        {
            JsonSchemaGenerator.RegisterTypeOverride(typeof(OverrideTarget),
                () => new JObject { ["type"] = "string", ["format"] = "uuid" });
            JsonSchemaGenerator.ClearCache();

            var schema = GenerateTypeSchema(typeof(OverrideTarget));
            Assert.AreEqual("string", schema["type"].Value<string>());
            Assert.AreEqual("uuid", schema["format"].Value<string>());
        }

        [Test]
        public void Cache_ReturnsDeepCloneSoMutationsDoNotLeak()
        {
            var first = GenerateTypeSchema(typeof(TestStruct));
            // A shared cached instance would carry this mutation into the second call.
            ((JObject)first["properties"])["__mutation_marker__"] = "tampered";

            var second = GenerateTypeSchema(typeof(TestStruct));
            Assert.IsNull(second["properties"]["__mutation_marker__"],
                "second call should return a clean clone, not the mutated cached object");
        }

        // Tool catalog sweep
        // A parameter type that implements IEnumerable but holds any JSON value must not get an array schema.

        [Test]
        public void AllRegisteredMcpTools_JsonValueParameters_DoNotGenerateArrayOnlySchema()
        {
            var registry = new MethodRegistry();
            var tools = registry.ScanAll(includeTestAssemblies: false);
            Assert.IsNotEmpty(tools, "MethodRegistry didn't discover any tools — the sweep would silently pass.");

            // The IEnumerable fallback emits "array" with no items, which only a JArray parameter may have.
            var failures = new List<string>();
            foreach (var tool in tools)
            {
                var parameters = tool.Method.GetParameters();
                JObject toolSchema;
                try { toolSchema = JsonSchemaGenerator.GenerateToolSchema(parameters, tool.Name); }
                catch (Exception ex)
                {
                    failures.Add($"{tool.Name}: schema generation threw {ex.GetType().Name}: {ex.Message}");
                    continue;
                }
                var props = toolSchema["properties"] as JObject;
                if (props == null) continue;

                foreach (var param in parameters)
                {
                    var t = param.ParameterType;
                    bool needsRichSchema =
                        t == typeof(JToken) ||
                        t == typeof(JObject) ||
                        t == typeof(JValue) ||
                        (t != typeof(JArray) && typeof(JToken).IsAssignableFrom(t));
                    if (!needsRichSchema) continue;

                    var paramSchema = props[param.Name] as JObject;
                    Assert.IsNotNull(paramSchema,
                        $"{tool.Name}.{param.Name}: schema generator dropped the parameter entirely.");

                    var typeTok = paramSchema["type"];
                    if (typeTok != null && typeTok.Type == JTokenType.String && typeTok.Value<string>() == "array")
                    {
                        failures.Add(
                            $"{tool.Name}.{param.Name} (declared {t.Name}) → `{{\"type\":\"array\"}}` — " +
                            "this is the IEnumerable-fallback bug shape. The LLM will wrap object payloads " +
                            "in `[...]`. Add a built-in branch in JsonSchemaGenerator or register a type override.");
                    }
                }
            }

            if (failures.Count > 0)
            {
                var sb = new StringBuilder().AppendLine(
                    "One or more registered tools have JSON-value parameters emitting an array-only schema:");
                foreach (var f in failures) sb.Append("  • ").AppendLine(f);
                Assert.Fail(sb.ToString());
            }
        }

        // Helpers

        private static JObject ToolSchemaFor(string methodName)
        {
            var method = typeof(TestMethods).GetMethod(methodName);
            return JsonSchemaGenerator.GenerateToolSchema(method.GetParameters());
        }

        private static JObject GenerateTypeSchema(Type type)
        {
            return JsonSchemaGenerator.GenerateTypeSchema(type, 0);
        }

        private enum TestEnum { Alpha, Beta, Gamma }

        [Flags]
        private enum TestFlagsEnum { None = 0, A = 1, B = 2, C = 4 }

        // Read only by reflection, so the fields are never assigned.
#pragma warning disable CS0649
        private struct TestStruct
        {
            public int health;
            public string label;
        }
#pragma warning restore CS0649

        private class OverrideTarget { }

        private static class TestMethods
        {
            // The generator treats reference types as nullable, so only a value type is required.
            public static void ToolWithRequiredAndOptional(int name, int count = 5) { }

            public static void ToolWithDescriptions([McpDescription("The name")] string name) { }

            public static void ToolWithNullable(int? count) { }

            public static void ToolWithRequiredReference(string label, JArray items, string note = null, int? count = null) { }

            public static void ToolWithRange([McpRange(0f, 100f)] float speed) { }

            // The generator matches these attributes by short name, so local copies stand in for System.ComponentModel.DataAnnotations.
            public static void ToolWithRegex([RegularExpression("^[a-z]+$")] string s) { }
            public static void ToolWithMinLength([MinLength(3)] string s) { }
            public static void ToolWithMaxLength([MaxLength(20)] string s) { }

            public static void ToolWithTooltip([Tooltip("hint from tooltip")] string s) { }

            public static void ToolWithBothDescriptionAndTooltip(
                [McpDescription("primary")] [Tooltip("fallback")] string s) { }

            public static void ToolWithCancellationToken(string name, CancellationToken ct) { }
        }

        // Local attribute classes

        [AttributeUsage(AttributeTargets.Parameter)]
        private sealed class RegularExpressionAttribute : Attribute
        {
            public string Pattern { get; }
            public RegularExpressionAttribute(string pattern) { Pattern = pattern; }
        }

        [AttributeUsage(AttributeTargets.Parameter)]
        private sealed class MinLengthAttribute : Attribute
        {
            public int Length { get; }
            public MinLengthAttribute(int length) { Length = length; }
        }

        [AttributeUsage(AttributeTargets.Parameter)]
        private sealed class MaxLengthAttribute : Attribute
        {
            public int Length { get; }
            public MaxLengthAttribute(int length) { Length = length; }
        }
    }
}
