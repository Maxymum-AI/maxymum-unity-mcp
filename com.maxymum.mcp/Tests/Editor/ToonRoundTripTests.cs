// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Maxymum.Mcp.Core.Serialization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Read(Write(x)) means the same as x for every shape the writer emits.
    /// Fixtures are JSON sent through the real ToonWriter, so the reader is tested against the writer itself.
    /// Numbers compare by value because 1.0 returns as 1. Everything else compares exactly.
    /// </summary>
    [TestFixture]
    [NoAutoStaticsCleanup]
    public partial class ToonRoundTripTests
    {
        /// <summary>Parse JSON with DateParseHandling.None, since Newtonsoft would turn an ISO 8601 string into a Date that the writer quotes back.</summary>
        private static JToken Parse(string json)
        {
            using (var reader = new JsonTextReader(new System.IO.StringReader(json))
                   { DateParseHandling = DateParseHandling.None })
                return JToken.ReadFrom(reader);
        }

        private static void RoundTrips(JToken original, string what)
        {
            var toon = ToonWriter.Write(original);

            Assert.IsTrue(ToonReader.TryRead(toon, out var parsed),
                what + ": the reader rejected what the writer produced:\n" + toon);

            Assert.IsTrue(Equivalent(original, parsed),
                what + " did not survive the round trip.\nTOON:\n" + toon
                + "\n\nexpected: " + original.ToString(Formatting.None)
                + "\n\nactual:   " + parsed.ToString(Formatting.None));
        }

        private static void RoundTrips(string json) => RoundTrips(Parse(json), json);

        // The writer forms

        [Test]
        public void TabularArrays() => RoundTrips(
            "{\"entries\":[{\"a\":1,\"b\":\"x\"},{\"a\":2,\"b\":\"y\"}],\"total\":2}");

        [Test]
        public void InlinePrimitiveArrays() => RoundTrips(
            "{\"nums\":[1,2,3],\"strs\":[\"a\",\"b\"],\"mixed\":[1,\"a\",true,null]}");

        [Test]
        public void HeterogeneousArraysUseTheListForm() => RoundTrips(
            "{\"items\":[{\"a\":1},{\"a\":1,\"b\":2},{\"c\":{\"d\":3}}]}");

        [Test]
        public void NestedObjects() => RoundTrips(
            "{\"a\":{\"b\":{\"c\":{\"d\":\"deep\"}}},\"e\":1}");

        [Test]
        public void EmptyForms() => RoundTrips(
            "{\"emptyObj\":{},\"emptyArr\":[],\"nil\":null,\"emptyStr\":\"\"}");

        [Test]
        public void RootArrays()
        {
            RoundTrips("[{\"a\":1},{\"a\":2}]");
            RoundTrips("[1,2,3]");
            RoundTrips("[{\"a\":1},2]");
            RoundTrips("[]");
        }

        [Test]
        public void RootScalars()
        {
            RoundTrips("\"just a string\"");
            RoundTrips("42");
            RoundTrips("true");
        }

        // Cases where the format could be ambiguous

        /// <summary>The writer quotes these strings, so the reader must not turn them into numbers or booleans.</summary>
        [Test]
        public void StringsThatLookLikeOtherTypes() => RoundTrips(
            "{\"a\":\"123\",\"b\":\"true\",\"c\":\"false\",\"d\":\"null\",\"e\":\"-4.5e10\","
            + "\"f\":\"  leading\",\"g\":\"trailing  \",\"h\":\"-dash\",\"i\":\"[bracket\","
            + "\"j\":\"{brace\"}");

        [Test]
        public void StringsCarryingStructuralCharacters() => RoundTrips(
            "{\"comma\":\"a,b\",\"colon\":\"a: b\",\"quote\":\"say \\\"hi\\\"\","
            + "\"backslash\":\"C:\\\\Users\\\\x\",\"newline\":\"one\\ntwo\",\"tab\":\"a\\tb\"}");

        /// <summary>A comma in a cell must not split the row. Stack traces carry commas often.</summary>
        [Test]
        public void TabularCellsContainingCommasAndNewlines() => RoundTrips(
            "{\"rows\":[{\"msg\":\"a,b\",\"trace\":\"l1\\nl2\"},{\"msg\":\"plain\",\"trace\":\"x\"}]}");

        /// <summary>A [ in a key starts an array header, so keys need quoting where values do not. SerializedProperty paths carry brackets.</summary>
        [Test]
        public void KeysCarryingStructuralCharacters() => RoundTrips(
            "{\"m_Materials.Array.data[0]\":\"Mat\",\"a:b\":1,\"c,d\":2,\"\":3,\"true\":4}");

        [Test]
        public void ControlCharactersAndUnicode() => RoundTrips(
            "{\"ctrl\":\"a\\u0001b\",\"emoji\":\"✓ ok — dash\",\"cjk\":\"日本語\"}");

        [Test]
        public void NumericEdges() => RoundTrips(
            "{\"big\":9007199254740993,\"neg\":-42,\"frac\":0.1,\"exp\":1.5e-9,\"zero\":0}");

        [Test]
        public void DeeplyNestedMixtures() => RoundTrips(
            "{\"a\":[{\"b\":[{\"c\":[1,2]},{\"c\":[]}]}],\"d\":[[1,2],[3]]}");

        // The generator

        /// <summary>Random documents from a fixed seed, so any failure reproduces.</summary>
        [Test]
        public void GeneratedDocumentsRoundTrip()
        {
            var rng = new System.Random(20260922);
            for (int i = 0; i < 500; i++)
                RoundTrips(RandomToken(rng, depth: 0), "generated document #" + i);
        }

        private static JToken RandomToken(System.Random rng, int depth)
        {
            var roll = rng.Next(depth >= 3 ? 5 : 10);
            switch (roll)
            {
                case 0: return JValue.CreateNull();
                case 1: return new JValue(rng.Next(2) == 0);
                case 2: return new JValue(rng.Next(-1000, 1000));
                case 3: return new JValue(rng.NextDouble() * 1000 - 500);
                case 4: return new JValue(RandomString(rng));
                case 5:
                case 6:
                {
                    var obj = new JObject();
                    var n = rng.Next(1, 5);
                    for (int i = 0; i < n; i++) obj[RandomKey(rng, i)] = RandomToken(rng, depth + 1);
                    return obj;
                }
                case 7:
                {
                    // Uniform rows for the tabular form, sometimes with one row that differs.
                    var cols = Enumerable.Range(0, rng.Next(1, 4)).Select(c => "c" + c).ToArray();
                    var arr = new JArray();
                    var rows = rng.Next(1, 5);
                    for (int r = 0; r < rows; r++)
                    {
                        var row = new JObject();
                        foreach (var c in cols) row[c] = RandomScalar(rng);
                        if (r == rows - 1 && rng.Next(4) == 0) row["extra"] = RandomScalar(rng);
                        arr.Add(row);
                    }
                    return arr;
                }
                case 8:
                {
                    var arr = new JArray();
                    for (int i = 0; i < rng.Next(1, 5); i++) arr.Add(RandomScalar(rng));
                    return arr;
                }
                default:
                {
                    var arr = new JArray();
                    for (int i = 0; i < rng.Next(0, 4); i++) arr.Add(RandomToken(rng, depth + 1));
                    return arr;
                }
            }
        }

        private static JToken RandomScalar(System.Random rng)
        {
            switch (rng.Next(5))
            {
                case 0: return JValue.CreateNull();
                case 1: return new JValue(rng.Next(2) == 0);
                case 2: return new JValue(rng.Next(-1000, 1000));
                case 3: return new JValue(rng.NextDouble() * 100);
                default: return new JValue(RandomString(rng));
            }
        }

        /// <summary>Strings that carry the characters the format treats as structure.</summary>
        private static readonly string[] s_stringAtoms =
        {
            "", "a", "plain text", "123", "true", "null", "-1", "a,b", "a: b", "\"q\"",
            "line\nbreak", "tab\there", "[br", "{br", " lead", "trail ", "日本語", "✓", "x\\y",
        };

        private static string RandomString(System.Random rng)
        {
            var sb = new StringBuilder();
            var n = rng.Next(1, 3);
            for (int i = 0; i < n; i++) sb.Append(s_stringAtoms[rng.Next(s_stringAtoms.Length)]);
            return sb.ToString();
        }

        private static string RandomKey(System.Random rng, int index)
        {
            // The index suffix keeps two generated keys from colliding.
            var atoms = new[] { "k", "a:b", "c,d", "arr[0]", "true", "-x", " sp", "日" };
            return atoms[rng.Next(atoms.Length)] + index;
        }

        // Equality

        private static bool Equivalent(JToken a, JToken b)
        {
            if (a == null || b == null) return a == null && b == null;

            if (IsNumber(a) && IsNumber(b))
                return Math.Abs(a.Value<double>() - b.Value<double>())
                       <= Math.Max(1e-9, Math.Abs(a.Value<double>()) * 1e-12);

            if (a.Type != b.Type)
            {
                // An absent tabular cell and an explicit null are the same fact.
                if (IsNullish(a) && IsNullish(b)) return true;
                return false;
            }

            switch (a.Type)
            {
                case JTokenType.Object:
                {
                    var oa = (JObject)a;
                    var ob = (JObject)b;
                    if (oa.Count != ob.Count) return false;
                    var pa = oa.Properties().ToList();
                    var pb = ob.Properties().ToList();
                    for (int i = 0; i < pa.Count; i++)
                    {
                        // The tabular header follows the first row's key order, so reordered keys would shift columns.
                        if (pa[i].Name != pb[i].Name) return false;
                        if (!Equivalent(pa[i].Value, pb[i].Value)) return false;
                    }
                    return true;
                }
                case JTokenType.Array:
                {
                    var aa = (JArray)a;
                    var ab = (JArray)b;
                    if (aa.Count != ab.Count) return false;
                    for (int i = 0; i < aa.Count; i++)
                        if (!Equivalent(aa[i], ab[i])) return false;
                    return true;
                }
                default:
                    return JToken.DeepEquals(a, b);
            }
        }

        private static bool IsNumber(JToken t)
            => t.Type == JTokenType.Integer || t.Type == JTokenType.Float;

        private static bool IsNullish(JToken t)
            => t == null || t.Type == JTokenType.Null || t.Type == JTokenType.Undefined;
    }
}
