// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class GameObjectQueryToolsTests : ToolTestBase
    {
        [Test]
        public void Query_HasComponent_FindsRigidbodies()
        {
            var a = Spawn("hasRb", _root.transform);
            a.AddComponent<Rigidbody>();
            Spawn("noRb", _root.transform);

            var info = ParseJson(GameObjectQueryTools.Query(hasComponent: "Rigidbody"));
            var results = (Newtonsoft.Json.Linq.JArray)info["results"];

            bool found = false;
            foreach (var item in results)
                if (item["path"].Value<string>().EndsWith("/hasRb")) { found = true; break; }
            Assert.IsTrue(found);
        }

        [Test]
        public void Query_UnknownComponentType_ReturnsNotFound()
        {
            AssertError(
                GameObjectQueryTools.Query(hasComponent: "NotARealComponentXYZ"),
                "NotFound");
        }

        [Test]
        public void Query_PropertyFilterBadJson_ReturnsInvalidArgument()
        {
            AssertError(
                GameObjectQueryTools.Query(hasComponent: "Rigidbody", propertyFilter: "{ not json"),
                "InvalidArgument");
        }

        [Test]
        public void Query_PathGlob_MatchesUnderRoot()
        {
            Spawn("inside", _root.transform);
            var info = ParseJson(GameObjectQueryTools.Query(pathGlob: _root.name + "/**"));
            var count = info["returned"].Value<int>();
            Assert.GreaterOrEqual(count, 1);
        }

        [Test]
        public void Query_PropertyFilterShorthand_FindsByExactValue()
        {
            var a = Spawn("a", _root.transform);
            var rb = a.AddComponent<Rigidbody>();
            rb.mass = 42f;

            var info = ParseJson(GameObjectQueryTools.Query(
                hasComponent: "Rigidbody",
                propertyFilter: "{\"m_Mass\": 42}"));
            var results = (Newtonsoft.Json.Linq.JArray)info["results"];

            bool found = false;
            foreach (var item in results)
                if (item["path"].Value<string>().EndsWith("/a")) { found = true; break; }
            Assert.IsTrue(found);
        }
    }
}
