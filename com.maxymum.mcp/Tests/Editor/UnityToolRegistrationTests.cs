// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using Maxymum.Mcp.Core.Serialization;
using Maxymum.Mcp;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class UnityToolRegistrationTests
    {
        [Test]
        public async Task CreateHandler_StringReturn_WrapsInMcpToolResult()
        {
            var method = typeof(TestTools).GetMethod(nameof(TestTools.ReturnsString));
            var handler = UnityToolRegistration.CreateHandler(method);

            var result = await handler(new JObject { ["input"] = "test" }, default);

            Assert.IsFalse(result.IsError);
            Assert.AreEqual(1, result.Content.Count);
            Assert.AreEqual("hello: test", result.Content[0].Text);
        }

        [Test]
        public async Task CreateHandler_VoidReturn_ReturnsEmptySuccess()
        {
            var method = typeof(TestTools).GetMethod(nameof(TestTools.ReturnsVoid));
            var handler = UnityToolRegistration.CreateHandler(method);

            var result = await handler(new JObject(), default);

            Assert.IsFalse(result.IsError);
            Assert.AreEqual("", result.Content[0].Text);
        }

        [Test]
        public async Task CreateHandler_McpToolResultReturn_PassesThrough()
        {
            var method = typeof(TestTools).GetMethod(nameof(TestTools.ReturnsMcpToolResult));
            var handler = UnityToolRegistration.CreateHandler(method);

            var result = await handler(new JObject(), default);

            Assert.IsFalse(result.IsError);
            Assert.AreEqual("direct result", result.Content[0].Text);
        }

        [Test]
        public async Task CreateHandler_ErrorResult_PreservesIsError()
        {
            var method = typeof(TestTools).GetMethod(nameof(TestTools.ReturnsError));
            var handler = UnityToolRegistration.CreateHandler(method);

            var result = await handler(new JObject(), default);

            Assert.IsTrue(result.IsError);
            var body = JObject.Parse(result.Content[0].Text);
            Assert.AreEqual("something failed", body["message"].Value<string>());
        }

        [Test]
        public async Task CreateHandler_DefaultParameter_UsedWhenNotProvided()
        {
            var method = typeof(TestTools).GetMethod(nameof(TestTools.HasDefaultParam));
            var handler = UnityToolRegistration.CreateHandler(method);

            var result = await handler(new JObject { ["name"] = "world" }, default);

            Assert.AreEqual("world-42", result.Content[0].Text);
        }

        [Test]
        public async Task CreateHandler_OverrideDefaultParameter()
        {
            var method = typeof(TestTools).GetMethod(nameof(TestTools.HasDefaultParam));
            var handler = UnityToolRegistration.CreateHandler(method);

            var result = await handler(new JObject { ["name"] = "world", ["count"] = 7 }, default);

            Assert.AreEqual("world-7", result.Content[0].Text);
        }

        [Test]
        public async Task CreateHandler_NullArguments_UsesDefaults()
        {
            var method = typeof(TestTools).GetMethod(nameof(TestTools.AllDefaults));
            var handler = UnityToolRegistration.CreateHandler(method);

            var result = await handler(null, default);

            Assert.IsFalse(result.IsError);
            Assert.AreEqual("default-10", result.Content[0].Text);
        }

        [Test]
        public async Task CreateHandler_ObjectReturn_IsToonEncodedByDefault()
        {
            var method = typeof(TestTools).GetMethod(nameof(TestTools.ReturnsObject));
            var handler = UnityToolRegistration.CreateHandler(method);

            var result = await handler(new JObject(), default);

            Assert.IsFalse(result.IsError);
            // A substring check passes for JSON too, so the TOON payload is parsed.
            Assert.IsTrue(ToonReader.TryRead(result.Content[0].Text, out var payload),
                "not TOON: " + result.Content[0].Text);
            Assert.AreEqual(42, payload["value"]?.Value<int>());
            StringAssert.DoesNotContain("\"value\"", result.Content[0].Text,
                "still JSON-encoded, so TOON is not the default encoding, or this tool declares an "
                + "outputSchema and should be in the carve-out test below instead.");
        }

        /// <summary>
        /// A tool with an outputSchema stays JSON, since MCP 2025-06-18 requires structuredContent built from that text.
        /// TOON there fails silently and drops the structured content.
        /// Floors check that ordinary tools get TOON and that at least one tool declares a schema.
        /// </summary>
        [Test]
        public void EveryToolDeclaringAnOutputSchemaStaysJson()
        {
            var plain = typeof(TestTools).GetMethod(nameof(TestTools.ReturnsObject));
            Assert.AreEqual(UnityToolRegistration.ResultEncoding.Toon,
                UnityToolRegistration.EncodingFor(plain),
                "an ordinary tool is no longer TOON, so the check below proves nothing");

            var schemaTools = new List<string>();
            foreach (var tool in new MethodRegistry().ScanAll())
            {
                if (tool.Method == null) continue;
                var declares = tool.Method.GetCustomAttribute<McpToolAttribute>()?.OutputSchema;
                if (string.IsNullOrEmpty(declares)) continue;
                schemaTools.Add(tool.Name);
                Assert.AreEqual(UnityToolRegistration.ResultEncoding.Json,
                    UnityToolRegistration.EncodingFor(tool.Method),
                    tool.Name + " advertises an outputSchema but would be TOON-encoded, so "
                    + "structuredContent would silently stop being attached.");
            }

            Assert.IsNotEmpty(schemaTools,
                "No registered tool declares an outputSchema, so this test asserted nothing. If "
                + "the last one was removed that is fine — delete this test with it.");
        }

        // Some models send an array or object argument as a JSON string. The dispatcher parses it instead of throwing.
        [Test]
        public async Task CreateHandler_JsonStringForComplexParam_IsParsedNotThrown()
        {
            var method = typeof(TestTools).GetMethod(nameof(TestTools.ArrayCount));
            var handler = UnityToolRegistration.CreateHandler(method);

            var result = await handler(new JObject { ["items"] = "[1,2,3]" }, default);

            Assert.IsFalse(result.IsError, "a stringified JSON array must be parsed, not error");
            Assert.AreEqual("3", result.Content[0].Text);
        }

        [Test]
        public async Task CreateHandler_RealArrayForComplexParam_StillWorks()
        {
            var method = typeof(TestTools).GetMethod(nameof(TestTools.ArrayCount));
            var handler = UnityToolRegistration.CreateHandler(method);

            var result = await handler(new JObject { ["items"] = new JArray(1, 2, 3) }, default);

            Assert.IsFalse(result.IsError);
            Assert.AreEqual("3", result.Content[0].Text);
        }

        // [McpRange] enforcement
        // [McpRange] is enforced at call time as well as written into the schema.

        private static async Task<JObject> InvokeExpectingError(string methodName, JObject args)
        {
            var method = typeof(TestTools).GetMethod(methodName);
            var handler = UnityToolRegistration.CreateHandler(method);
            var result = await handler(args, default);
            Assert.IsTrue(result.IsError, "expected an error result");
            return JObject.Parse(result.Content[0].Text);
        }

        private static async Task<McpToolResult> Invoke(string methodName, JObject args)
        {
            var method = typeof(TestTools).GetMethod(methodName);
            var handler = UnityToolRegistration.CreateHandler(method);
            return await handler(args, default);
        }

        [Test]
        public async Task McpRange_WithinBounds_Passes()
        {
            var result = await Invoke(nameof(TestTools.RangedInt), new JObject { ["seconds"] = 30 });

            Assert.IsFalse(result.IsError);
            Assert.AreEqual("s=30", result.Content[0].Text);
        }

        [Test]
        public async Task McpRange_BoundsAreInclusive()
        {
            var atMin = await Invoke(nameof(TestTools.RangedInt), new JObject { ["seconds"] = 0 });
            var atMax = await Invoke(nameof(TestTools.RangedInt), new JObject { ["seconds"] = 60 });

            Assert.IsFalse(atMin.IsError, "min bound should be allowed");
            Assert.IsFalse(atMax.IsError, "max bound should be allowed");
        }

        [Test]
        public async Task McpRange_AboveMax_IsRejected()
        {
            var body = await InvokeExpectingError(
                nameof(TestTools.RangedInt), new JObject { ["seconds"] = 3600 });

            Assert.AreEqual("InvalidArgument", body["kind"].Value<string>());
            var message = body["message"].Value<string>();
            StringAssert.Contains("seconds", message);
            StringAssert.Contains("3600", message);
            StringAssert.Contains("0..60", message);
        }

        [Test]
        public async Task McpRange_BelowMin_IsRejected()
        {
            var body = await InvokeExpectingError(
                nameof(TestTools.RangedInt), new JObject { ["seconds"] = -1 });

            Assert.AreEqual("InvalidArgument", body["kind"].Value<string>());
            StringAssert.Contains("seconds", body["message"].Value<string>());
        }

        // The binder accepts numbers sent as strings, so the range check must read them too.
        [Test]
        public async Task McpRange_StringEncodedNumber_IsStillRangeChecked()
        {
            var body = await InvokeExpectingError(
                nameof(TestTools.RangedInt), new JObject { ["seconds"] = "3600" });

            Assert.AreEqual("InvalidArgument", body["kind"].Value<string>());
            StringAssert.Contains("3600", body["message"].Value<string>());
        }

        [Test]
        public async Task McpRange_AbsentParameter_UsesDefaultAndDoesNotFail()
        {
            var result = await Invoke(nameof(TestTools.RangedInt), new JObject());

            Assert.IsFalse(result.IsError);
            Assert.AreEqual("s=0", result.Content[0].Text);
        }

        [Test]
        public async Task McpRange_FloatOutOfBounds_IsRejected()
        {
            var ok = await Invoke(nameof(TestTools.RangedFloat), new JObject { ["weight"] = 0.5f });
            Assert.IsFalse(ok.IsError);

            var body = await InvokeExpectingError(
                nameof(TestTools.RangedFloat), new JObject { ["weight"] = 1.5f });
            Assert.AreEqual("InvalidArgument", body["kind"].Value<string>());
        }

        [Test]
        public async Task McpRange_NullableParameter_NullIsAllowedButOutOfRangeIsNot()
        {
            var asNull = await Invoke(nameof(TestTools.RangedNullable),
                new JObject { ["cascades"] = JValue.CreateNull() });
            Assert.IsFalse(asNull.IsError, "an explicit null means 'not supplied'");

            var body = await InvokeExpectingError(
                nameof(TestTools.RangedNullable), new JObject { ["cascades"] = 9 });
            Assert.AreEqual("InvalidArgument", body["kind"].Value<string>());
        }

        // A wrong type is the binder's error to report, so the range check skips it.
        [Test]
        public async Task McpRange_NonNumericToken_IsNotReportedAsARangeError()
        {
            var method = typeof(TestTools).GetMethod(nameof(TestTools.RangedInt));
            var handler = UnityToolRegistration.CreateHandler(method);

            var result = await handler(new JObject { ["seconds"] = "not-a-number" }, default);

            if (result.IsError)
            {
                var message = JObject.Parse(result.Content[0].Text)["message"].Value<string>();
                StringAssert.DoesNotContain("out of range", message);
            }
        }

        // The model can echo a bound into its retry, so a locale's decimal comma would become a value it sends.
        [Test]
        public async Task McpRange_ErrorText_IsInvariantAndDropsTrailingZero()
        {
            var body = await InvokeExpectingError(
                nameof(TestTools.RangedFloat), new JObject { ["weight"] = 2.5f });

            var message = body["message"].Value<string>();
            StringAssert.Contains("0..1", message);
            StringAssert.DoesNotContain("0,", message);
            StringAssert.DoesNotContain("0.0..", message);
        }

        // Registration does not catch a reversed range or a range on a non numeric parameter, and both break the parameter.
        [Test]
        public void McpRange_EveryAnnotationOnTheRealToolSurfaceIsWellFormed()
        {
            var tools = new MethodRegistry().ScanAll();
            Assert.That(tools, Is.Not.Empty, "no tools discovered — the sweep would pass vacuously");

            var problems = new List<string>();
            var annotated = 0;
            foreach (var tool in tools)
            {
                foreach (var p in tool.Method.GetParameters())
                {
                    var range = p.GetCustomAttribute<McpRangeAttribute>();
                    if (range == null) continue;
                    annotated++;

                    if (range.Min > range.Max)
                        problems.Add($"{tool.Name}.{p.Name}: min {range.Min} > max {range.Max}");

                    var t = Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType;
                    if (t != typeof(int) && t != typeof(long) && t != typeof(float)
                        && t != typeof(double) && t != typeof(decimal) && t != typeof(short)
                        && t != typeof(byte))
                    {
                        problems.Add($"{tool.Name}.{p.Name}: [McpRange] on non-numeric {t.Name}");
                    }
                }
            }

            Assert.That(annotated, Is.GreaterThan(0), "no [McpRange] found — sweep proves nothing");
            Assert.That(problems, Is.Empty, string.Join("\n", problems));
        }

        // A wrong call is answered with the tool's parameters
        // An argument error lists each parameter, so the model can retry without reading the schema.

        static string ErrorText(JObject body) => body["message"] + "\n" + body["hint"];

        static void AssertDescribesEveryParameter(JObject body)
        {
            var text = ErrorText(body);
            StringAssert.Contains("path (string, required): Where to look, relative to the project.", text);
            StringAssert.Contains("limit (integer, 1..500, default 50): How many rows to return", text);
            StringAssert.Contains("mood (string, one of: Calm, Loud; default Calm): How it sounds", text);
            StringAssert.Contains("hidden (boolean, default false): Also include hidden ones", text);
            StringAssert.Contains("parentPath (string, optional)", text);
        }

        [Test]
        public async Task AnUnknownParameter_IsAnsweredWithTheToolsParameters()
            => AssertDescribesEveryParameter(await InvokeExpectingError("Described", new JObject { ["pth"] = "x" }));

        [Test]
        public async Task AMissingRequiredParameter_IsAnsweredWithTheToolsParameters()
            => AssertDescribesEveryParameter(await InvokeExpectingError("Described", new JObject()));

        [Test]
        public async Task AnOutOfRangeValue_IsAnsweredWithTheToolsParameters()
            => AssertDescribesEveryParameter(await InvokeExpectingError("Described", new JObject { ["path"] = "x", ["limit"] = 9999 }));

        [Test]
        public async Task AValueThatDoesNotParse_IsAnsweredWithTheToolsParameters()
            => AssertDescribesEveryParameter(await InvokeExpectingError("Described", new JObject { ["path"] = "x", ["hidden"] = "maybe" }));

        [Test]
        public async Task AWrongTypedPath_IsAnsweredWithTheToolsParameters()
            => AssertDescribesEveryParameter(await InvokeExpectingError("Described", new JObject { ["path"] = "x", ["parentPath"] = 5 }));

        [Test]
        public async Task AnObjectParameterNamedWithoutItsPathSuffix_IsSuggested()
        {
            // Prose like "LOCAL to `parent`" leads the model to send parent, but the wire name is parentPath.
            Assert.AreEqual("parentPath", UnityToolRegistration.SuggestParameter("parent", new[] { "path", "parentPath" }, out var renamed));
            Assert.IsFalse(renamed);
            var body = await InvokeExpectingError("Described", new JObject { ["path"] = "x", ["parent"] = "A" });
            StringAssert.Contains("parent (did you mean 'parentPath'?)", body["message"].Value<string>());
        }

        // Public and static so reflection finds them.
        public static class TestTools
        {
            public enum Mood { Calm, Loud }

            // One parameter of each shape the description renders.
            public static string Described(
                [McpDescription("Where to look, relative to the project.")] string path,
                [McpDescription("How many rows to return.")] [McpRange(1, 500)] int limit = 50,
                [McpDescription("How it sounds.")] Mood mood = Mood.Calm,
                [McpDescription("Also include hidden ones.")] bool hidden = false,
                UnityEngine.GameObject parent = null) => "ok";

            public static string ReturnsString(string input) => $"hello: {input}";

            public static string ArrayCount(JArray items) => (items?.Count ?? -1).ToString();

            public static void ReturnsVoid() { }

            public static McpToolResult ReturnsMcpToolResult() => McpToolResult.Success("direct result");

            public static McpToolResult ReturnsError() => McpToolResult.Error("something failed");

            public static string HasDefaultParam(string name, int count = 42) => $"{name}-{count}";

            public static string AllDefaults(string name = "default", int count = 10) => $"{name}-{count}";

            public static object ReturnsObject() => new { value = 42 };

            // [McpRange] fixtures
            // One fixture per [McpRange] shape on the tool surface.

            public static string RangedInt([McpRange(0, 60)] int seconds = 0) => $"s={seconds}";

            public static string RangedFloat([McpRange(0f, 1f)] float weight = 0f) => $"w={weight}";

            public static string RangedNullable([McpRange(1, 4)] int? cascades = null)
                => $"c={(cascades.HasValue ? cascades.Value.ToString() : "null")}";
        }
    }
}
