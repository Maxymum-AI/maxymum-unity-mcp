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
    public class ComponentSchemaToolsTests : ToolTestBase
    {
        [Test]
        public void GetSchema_Rigidbody_ReturnsFields()
        {
            var go = Spawn("c", _root.transform);
            go.AddComponent<Rigidbody>();

            var info = ParseJson(ComponentSchemaTools.GetSchema(PathOf(go), "Rigidbody"));

            Assert.IsNotNull(info["fields"]);
            Assert.AreEqual("UnityEngine.Rigidbody", info["componentType"].Value<string>());
        }

        [Test]
        public void GetSchema_MissingGameObject_ReturnsNotFound()
        {
            AssertError(
                ComponentSchemaTools.GetSchema("nope", "Rigidbody"),
                "NotFound");
        }

        [Test]
        public void GetSchema_UnknownType_ReturnsNotFound()
        {
            var go = Spawn("c", _root.transform);
            AssertError(
                ComponentSchemaTools.GetSchema(PathOf(go), "DefinitelyNotARealComponentXYZ"),
                "NotFound");
        }

        [Test]
        public void GetSchema_TypeNotPresentOnObject_ReturnsNotFound()
        {
            var go = Spawn("c", _root.transform);
            AssertError(
                ComponentSchemaTools.GetSchema(PathOf(go), "Rigidbody"),
                "NotFound");
        }
    }
}
