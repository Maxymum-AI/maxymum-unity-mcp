// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Core.Serialization;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class ToonWriterTests
    {
        // Root types

        [Test]
        public void Write_NullToken_EmitsNullLiteral()
        {
            Assert.AreEqual("null", ToonWriter.Write((JToken)null));
            Assert.AreEqual("null", ToonWriter.Write((object)null));
            Assert.AreEqual("null", ToonWriter.Write(JValue.CreateNull()));
        }

        [Test]
        public void Write_RootScalar_EmitsBareValue()
        {
            Assert.AreEqual("42", ToonWriter.Write(new JValue(42)));
            Assert.AreEqual("true", ToonWriter.Write(new JValue(true)));
            Assert.AreEqual("hello", ToonWriter.Write(new JValue("hello")));
        }

        // Object form

        [Test]
        public void Write_FlatObject_EmitsKeyColonValuePerLine()
        {
            var obj = new JObject
            {
                ["name"] = "foo",
                ["count"] = 3,
                ["active"] = true,
            };
            var result = ToonWriter.Write(obj);
            StringAssert.Contains("name: foo", result);
            StringAssert.Contains("count: 3", result);
            StringAssert.Contains("active: true", result);
        }

        [Test]
        public void Write_NestedObject_IndentsChildrenTwoSpaces()
        {
            var obj = new JObject
            {
                ["user"] = new JObject
                {
                    ["name"] = "foo",
                    ["age"] = 30
                }
            };
            var result = ToonWriter.Write(obj);
            StringAssert.Contains("user:", result);
            StringAssert.Contains("  name: foo", result);
            StringAssert.Contains("  age: 30", result);
        }

        [Test]
        public void Write_ObjectWithNullValue_EmitsNullLiteral()
        {
            var obj = new JObject { ["x"] = JValue.CreateNull() };
            var result = ToonWriter.Write(obj);
            StringAssert.Contains("x: null", result);
        }

        [Test]
        public void Write_EmptyObject_AsValueEmitsBraces()
        {
            var obj = new JObject { ["meta"] = new JObject() };
            var result = ToonWriter.Write(obj);
            StringAssert.Contains("meta: {}", result);
        }

        // Array forms

        [Test]
        public void Write_UniformObjectArray_AsTabular()
        {
            var arr = new JArray
            {
                new JObject { ["path"] = "Assets/a.png", ["guid"] = "abc" },
                new JObject { ["path"] = "Assets/b.png", ["guid"] = "def" },
            };
            var result = ToonWriter.Write(arr);
            StringAssert.StartsWith("[2]{path,guid}:", result);
            StringAssert.Contains("  Assets/a.png,abc", result);
            StringAssert.Contains("  Assets/b.png,def", result);
        }

        [Test]
        public void Write_UniformObjectArray_KeyedInObject()
        {
            var obj = new JObject
            {
                ["items"] = new JArray
                {
                    new JObject { ["name"] = "x", ["v"] = 1 },
                    new JObject { ["name"] = "y", ["v"] = 2 },
                }
            };
            var result = ToonWriter.Write(obj);
            StringAssert.Contains("items[2]{name,v}:", result);
            StringAssert.Contains("  x,1", result);
            StringAssert.Contains("  y,2", result);
        }

        [Test]
        public void Write_PrimitiveArray_EmitsInlineCsv()
        {
            var obj = new JObject
            {
                ["tags"] = new JArray { "a", "b", "c" }
            };
            var result = ToonWriter.Write(obj);
            StringAssert.Contains("tags[3]: a,b,c", result);
        }

        [Test]
        public void Write_EmptyArray_AsValueEmitsBrackets()
        {
            var obj = new JObject { ["xs"] = new JArray() };
            Assert.AreEqual("xs: []", ToonWriter.Write(obj));
        }

        [Test]
        public void Write_RootEmptyArray_EmitsBrackets()
        {
            var result = ToonWriter.Write(new JArray());
            Assert.AreEqual("[]", result);
        }

        [Test]
        public void Write_NonUniformArray_FallsBackToListForm()
        {
            var arr = new JArray
            {
                new JObject { ["x"] = 1 },
                new JObject { ["y"] = 2, ["z"] = 3 },
            };
            var result = ToonWriter.Write(arr);
            StringAssert.StartsWith("[2]:", result);
            StringAssert.Contains("- x: 1", result);
        }

        [Test]
        public void Write_ArrayWithNestedObject_FallsBackToListForm()
        {
            // Tabular rows hold only scalar cells.
            var arr = new JArray
            {
                new JObject { ["name"] = "a", ["meta"] = new JObject { ["v"] = 1 } },
                new JObject { ["name"] = "b", ["meta"] = new JObject { ["v"] = 2 } },
            };
            var result = ToonWriter.Write(arr);
            StringAssert.StartsWith("[2]:", result);
        }

        // Quoting rules

        [Test]
        public void Quote_StringWithComma()
        {
            var obj = new JObject { ["x"] = "a,b" };
            StringAssert.Contains("x: \"a,b\"", ToonWriter.Write(obj));
        }

        [Test]
        public void Quote_StringWithColon()
        {
            var obj = new JObject { ["x"] = "key: value" };
            StringAssert.Contains("x: \"key: value\"", ToonWriter.Write(obj));
        }

        [Test]
        public void Quote_StringWithNewline_EscapesAsBackslashN()
        {
            var obj = new JObject { ["x"] = "line1\nline2" };
            StringAssert.Contains("x: \"line1\\nline2\"", ToonWriter.Write(obj));
        }

        [Test]
        public void Quote_StringWithQuote_EscapesAsBackslashQuote()
        {
            var obj = new JObject { ["x"] = "he said \"hi\"" };
            StringAssert.Contains("x: \"he said \\\"hi\\\"\"", ToonWriter.Write(obj));
        }

        [Test]
        public void Quote_StringWithBackslash_EscapesAsDoubleBackslash()
        {
            var obj = new JObject { ["x"] = "a\\b" };
            StringAssert.Contains("x: \"a\\\\b\"", ToonWriter.Write(obj));
        }

        [Test]
        public void Quote_NumericLookingString()
        {
            var obj = new JObject { ["x"] = "42" };
            StringAssert.Contains("x: \"42\"", ToonWriter.Write(obj));
        }

        [Test]
        public void Quote_ReservedWordString()
        {
            var obj = new JObject
            {
                ["a"] = "true",
                ["b"] = "false",
                ["c"] = "null",
            };
            var result = ToonWriter.Write(obj);
            StringAssert.Contains("a: \"true\"", result);
            StringAssert.Contains("b: \"false\"", result);
            StringAssert.Contains("c: \"null\"", result);
        }

        [Test]
        public void Quote_LeadingSpaceString()
        {
            var obj = new JObject { ["x"] = " leading" };
            StringAssert.Contains("x: \" leading\"", ToonWriter.Write(obj));
        }

        [Test]
        public void Quote_LeadingDashString()
        {
            // A bare -x would read as a list item marker.
            var obj = new JObject { ["x"] = "-x" };
            StringAssert.Contains("x: \"-x\"", ToonWriter.Write(obj));
        }

        [Test]
        public void Quote_EmptyString()
        {
            var obj = new JObject { ["x"] = "" };
            StringAssert.Contains("x: \"\"", ToonWriter.Write(obj));
        }

        [Test]
        public void Quote_PlainAsciiNotQuoted()
        {
            var obj = new JObject { ["x"] = "hello_world" };
            StringAssert.Contains("x: hello_world", ToonWriter.Write(obj));
            StringAssert.DoesNotContain("\"hello_world\"", ToonWriter.Write(obj));
        }

        [Test]
        public void Write_AssetFindResultShape_CompactCsvOutput()
        {
            // Uniform rows, the shape TOON's tabular form compresses best.
            var arr = new JArray
            {
                new JObject { ["path"] = "Assets/T1.png", ["guid"] = "g1", ["type"] = "Texture2D" },
                new JObject { ["path"] = "Assets/T2.png", ["guid"] = "g2", ["type"] = "Texture2D" },
                new JObject { ["path"] = "Assets/M1.mat", ["guid"] = "g3", ["type"] = "Material" },
            };

            var toon = ToonWriter.Write(arr);
            var json = arr.ToString(Newtonsoft.Json.Formatting.None);

            // The bound is loose so encoder changes do not break it.
            Assert.Less(toon.Length, json.Length * 0.7,
                $"TOON ({toon.Length}) should be < 70% of JSON ({json.Length}) for tabular data.\nTOON:\n{toon}\nJSON:\n{json}");
        }
    }
}
