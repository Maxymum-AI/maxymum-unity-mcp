// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class ComponentToolsTests : ToolTestBase
    {
        [Test]
        public void Add_KnownType_Succeeds()
        {
            var go = Spawn("c", _root.transform);
            AssertSuccess(ComponentTools.Add(PathOf(go), "Rigidbody"));
            Assert.IsNotNull(go.GetComponent<Rigidbody>());
        }

        [Test]
        public void Add_MissingGameObject_ReturnsNotFound()
        {
            AssertError(ComponentTools.Add("nope", "Rigidbody"), "NotFound");
        }

        [Test]
        public void Add_UnknownType_ReturnsNotFound()
        {
            var go = Spawn("c", _root.transform);
            AssertError(ComponentTools.Add(PathOf(go), "TotallyMadeUpComponent"), "NotFound");
        }

        [Test]
        public void Remove_ExistingComponent_Succeeds()
        {
            var go = Spawn("c", _root.transform);
            go.AddComponent<Rigidbody>();

            AssertSuccess(ComponentTools.Remove(PathOf(go), "Rigidbody"));
            Assert.IsNull(go.GetComponent<Rigidbody>());
        }

        [Test]
        public void Remove_OutOfRangeIndex_ReturnsInvalidArgument()
        {
            var go = Spawn("c", _root.transform);
            go.AddComponent<Rigidbody>();
            AssertError(ComponentTools.Remove(PathOf(go), "Rigidbody", index: 5), "InvalidArgument");
        }

        [Test]
        public void List_ReturnsTransformAtMinimum()
        {
            var go = Spawn("c", _root.transform);
            var arr = ParseJsonArray(ComponentTools.List(go));

            Assert.GreaterOrEqual(arr.Count, 1);
            bool foundTransform = false;
            foreach (var item in arr)
                if (item["type"].Value<string>() == "Transform") { foundTransform = true; break; }
            Assert.IsTrue(foundTransform);
        }

        [Test]
        public async Task List_MissingGameObject_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(ComponentTools).GetMethod(nameof(ComponentTools.List)),
                new { gameObjectPath = "nope" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void GetProperties_RigidbodyMass_HasMassField()
        {
            var go = Spawn("c", _root.transform);
            go.AddComponent<Rigidbody>();

            var result = ParseJson(ComponentTools.GetProperties(PathOf(go), "Rigidbody"));
            Assert.IsNotNull(result["totalCount"]);
            Assert.IsNotNull(result["offset"]);
            Assert.IsNotNull(result["returned"]);
            Assert.IsNotNull(result["truncated"]);

            var items = (JObject)result["items"];
            Assert.IsNotNull(items["m_Mass"], "expected m_Mass property; got: " + result.ToString());
        }

        [Test]
        public void GetProperties_Paginates_DisjointPagesStableTotal()
        {
            var go = Spawn("c", _root.transform);
            go.AddComponent<Rigidbody>();

            // Rigidbody has many properties, so two pages of two must not overlap and totalCount must not change.
            var page0 = ParseJson(ComponentTools.GetProperties(PathOf(go), "Rigidbody", offset: 0, limit: 2));
            var page1 = ParseJson(ComponentTools.GetProperties(PathOf(go), "Rigidbody", offset: 2, limit: 2));

            var total = page0["totalCount"].Value<int>();
            Assert.Greater(total, 2, "Rigidbody should expose more than two serialized properties");
            Assert.AreEqual(total, page1["totalCount"].Value<int>(), "totalCount must be stable across pages");

            Assert.LessOrEqual(((JObject)page0["items"]).Count, 2);
            Assert.LessOrEqual(((JObject)page1["items"]).Count, 2);

            var keys0 = new System.Collections.Generic.HashSet<string>();
            foreach (var p in (JObject)page0["items"]) keys0.Add(p.Key);
            foreach (var p in (JObject)page1["items"])
                Assert.IsFalse(keys0.Contains(p.Key), "page 1 must be disjoint from page 0: " + p.Key);

            Assert.IsTrue(page0["truncated"].Value<bool>(), "a two-item first page should be truncated");
        }

        [Test]
        public void GetProperty_ExistingProperty_ReturnsValue()
        {
            var go = Spawn("c", _root.transform);
            var rb = go.AddComponent<Rigidbody>();
            rb.mass = 7f;

            var info = ParseJson(ComponentTools.GetProperty(PathOf(go), "Rigidbody", "m_Mass"));
            Assert.AreEqual("7", info["value"].Value<string>());
        }

        [Test]
        public void GetProperty_UnknownProperty_ReturnsNotFound()
        {
            var go = Spawn("c", _root.transform);
            go.AddComponent<Rigidbody>();
            AssertError(
                ComponentTools.GetProperty(PathOf(go), "Rigidbody", "no_such_property_xyz"),
                "NotFound");
        }

        [Test]
        public void SetProperty_RigidbodyMass_PersistsValue()
        {
            var go = Spawn("c", _root.transform);
            var rb = go.AddComponent<Rigidbody>();

            AssertSuccess(ComponentTools.SetProperty(PathOf(go), "Rigidbody", "m_Mass", JToken.FromObject(3.5f)));
            Assert.AreEqual(3.5f, rb.mass, 0.0001f);
        }

        [Test]
        public void SetProperty_UnknownProperty_ReturnsNotFound()
        {
            var go = Spawn("c", _root.transform);
            go.AddComponent<Rigidbody>();
            AssertError(
                ComponentTools.SetProperty(PathOf(go), "Rigidbody", "nope", JToken.FromObject(1)),
                "NotFound");
        }

        [Test]
        public void SetEnabled_OnBehaviour_TogglesEnabled()
        {
            var go = Spawn("c", _root.transform);
            go.AddComponent<BoxCollider>();

            AssertSuccess(ComponentTools.SetEnabled(PathOf(go), "BoxCollider", false));
            Assert.IsFalse(go.GetComponent<BoxCollider>().enabled);

            AssertSuccess(ComponentTools.SetEnabled(PathOf(go), "BoxCollider", true));
            Assert.IsTrue(go.GetComponent<BoxCollider>().enabled);
        }

        [Test]
        public void SetEnabled_OnTransform_ReturnsUnsupported()
        {
            var go = Spawn("c", _root.transform);
            // Transform is not a Behaviour, Collider or Renderer, so it cannot be toggled.
            AssertError(ComponentTools.SetEnabled(PathOf(go), "Transform", false), "Unsupported");
        }

        [Test]
        public void CopyPaste_RoundTrip_AddsComponentToTarget()
        {
            var src = Spawn("src", _root.transform);
            var rb = src.AddComponent<Rigidbody>();
            rb.mass = 4.2f;

            AssertSuccess(ComponentTools.Copy(PathOf(src), "Rigidbody"));

            var dst = Spawn("dst", _root.transform);
            AssertSuccess(ComponentTools.Paste(dst));

            var pasted = dst.GetComponent<Rigidbody>();
            Assert.IsNotNull(pasted);
            Assert.AreEqual(4.2f, pasted.mass, 0.0001f);
        }

        [Test]
        public void Copy_MissingGameObject_ReturnsNotFound()
        {
            AssertError(ComponentTools.Copy("nope", "Rigidbody"), "NotFound");
        }

        [Test]
        public async Task Paste_MissingGameObject_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(ComponentTools).GetMethod(nameof(ComponentTools.Paste)),
                new { targetGameObjectPath = "nope" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void ListAvailable_NoFilter_ReturnsAPage()
        {
            var arr = (JArray)ParseJson(ComponentTools.ListAvailable(""))["types"];
            Assert.Greater(arr.Count, 0);
        }

        [Test]
        public void ListAvailable_RigidbodyFilter_FindsRigidbody()
        {
            var arr = (JArray)ParseJson(ComponentTools.ListAvailable("Rigidbody"))["types"];
            bool found = false;
            foreach (var item in arr)
                if (item.Value<string>().Contains("Rigidbody", System.StringComparison.OrdinalIgnoreCase)) { found = true; break; }
            Assert.IsTrue(found);
        }

        // Dispatcher tests

        [Test]
        public async Task List_ViaDispatcher_WithGameObjectPath_ReturnsTransformAtMinimum()
        {
            var go = Spawn("c", _root.transform);

            var result = await InvokeAsync(
                typeof(ComponentTools).GetMethod(nameof(ComponentTools.List)),
                new { gameObjectPath = PathOf(go) });

            var arr = ParseJsonArray(result);
            Assert.GreaterOrEqual(arr.Count, 1);
            bool foundTransform = false;
            foreach (var item in arr)
                if (item["type"].Value<string>() == "Transform") { foundTransform = true; break; }
            Assert.IsTrue(foundTransform);
        }

        [Test]
        public async Task Paste_ViaDispatcher_AfterCopy_AddsComponentToTarget()
        {
            var src = Spawn("src", _root.transform);
            var rb = src.AddComponent<Rigidbody>();
            rb.mass = 4.2f;
            AssertSuccess(ComponentTools.Copy(PathOf(src), "Rigidbody"));

            var dst = Spawn("dst", _root.transform);
            var result = await InvokeAsync(
                typeof(ComponentTools).GetMethod(nameof(ComponentTools.Paste)),
                new { targetGameObjectPath = PathOf(dst) });

            AssertSuccess(result);
            var pasted = dst.GetComponent<Rigidbody>();
            Assert.IsNotNull(pasted);
            Assert.AreEqual(4.2f, pasted.mass, 0.0001f);
        }

        // SetArray. Unity will not attach a MonoBehaviour from an editor assembly, so these use LineRenderer and LODGroup. LODGroup.m_LODs is an array of structs that each hold an array.

        [Test]
        public void SetArray_PrimitiveElements_ResizesAndApplies()
        {
            var go = Spawn("c", _root.transform);
            var line = go.AddComponent<LineRenderer>();

            AssertSuccess(ComponentTools.SetArray(PathOf(go), "LineRenderer", "m_Positions",
                new JArray
                {
                    new JObject { ["x"] = 0f, ["y"] = 0f, ["z"] = 0f },
                    new JObject { ["x"] = 1f, ["y"] = 2f, ["z"] = 3f },
                    new JObject { ["x"] = 4f, ["y"] = 5f, ["z"] = 6f },
                }));

            Assert.AreEqual(3, line.positionCount);
            Assert.AreEqual(new Vector3(4f, 5f, 6f), line.GetPosition(2));
        }

        [Test]
        public void SetArray_NestedStructElements_Applies()
        {
            var go = Spawn("c", _root.transform);
            go.AddComponent<LODGroup>();

            // Each element is a Generic struct, so this covers the setter's struct branch.
            AssertSuccess(ComponentTools.SetArray(PathOf(go), "LODGroup", "m_LODs",
                new JArray
                {
                    new JObject { ["screenRelativeHeight"] = 0.6f, ["fadeTransitionWidth"] = 0f },
                    new JObject { ["screenRelativeHeight"] = 0.3f, ["fadeTransitionWidth"] = 0f },
                }));

            var lods = go.GetComponent<LODGroup>().GetLODs();
            Assert.AreEqual(2, lods.Length);
            Assert.AreEqual(0.6f, lods[0].screenRelativeTransitionHeight, 0.0001f);
            Assert.AreEqual(0.3f, lods[1].screenRelativeTransitionHeight, 0.0001f);
        }

        [Test]
        public void SetArray_NestedArrayInsideStructElement_Applies()
        {
            var go = Spawn("c", _root.transform);
            go.AddComponent<LODGroup>();
            var renderer = Spawn("r", go.transform).AddComponent<MeshRenderer>();

            // `renderers` is an array inside each LOD struct, so the setter recurses twice to reach an Object reference.
            AssertSuccess(ComponentTools.SetArray(PathOf(go), "LODGroup", "m_LODs",
                new JArray
                {
                    new JObject
                    {
                        ["screenRelativeHeight"] = 0.5f,
                        ["renderers"] = new JArray
                        {
                            new JObject { ["renderer"] = PathOf(renderer.gameObject) },
                        },
                    },
                }));

            var lods = go.GetComponent<LODGroup>().GetLODs();
            Assert.AreEqual(1, lods.Length);
            Assert.AreEqual(1, lods[0].renderers.Length);
            Assert.AreSame(renderer, lods[0].renderers[0]);
        }

        [Test]
        public void SetArray_ReportsSizeChange()
        {
            var go = Spawn("c", _root.transform);
            go.AddComponent<LineRenderer>();

            // LineRenderer starts with 2 positions.
            var result = Normalize(ComponentTools.SetArray(PathOf(go), "LineRenderer", "m_Positions",
                new JArray { new JObject { ["x"] = 0f, ["y"] = 0f, ["z"] = 0f } }));
            AssertSuccess(result);
            StringAssert.Contains("2 -> 1", result.Content[0].Text);
        }

        [Test]
        public void SetArray_OnScalarField_PointsAtSetProperty()
        {
            var go = Spawn("c", _root.transform);
            go.AddComponent<Rigidbody>();

            var result = Normalize(ComponentTools.SetArray(PathOf(go), "Rigidbody", "m_Mass",
                new JArray(1)));
            AssertError(result, "InvalidArgument");
            StringAssert.Contains("component_set_property", result.Content[0].Text);
        }

        [Test]
        public void SetArray_ElementError_ForwardsFieldName()
        {
            var go = Spawn("c", _root.transform);
            go.AddComponent<LODGroup>();

            var result = Normalize(ComponentTools.SetArray(PathOf(go), "LODGroup", "m_LODs",
                new JArray { new JObject { ["notAField"] = 1 } }));
            AssertError(result, "InvalidArgument");
            StringAssert.Contains("notAField", result.Content[0].Text);
        }

        [Test]
        public void SetArray_MissingProperty_ReturnsNotFound()
        {
            var go = Spawn("c", _root.transform);
            go.AddComponent<LineRenderer>();

            AssertError(ComponentTools.SetArray(PathOf(go), "LineRenderer", "noSuchField",
                new JArray(1)), "NotFound");
        }

        [Test]
        public void SetArray_MissingGameObject_ReturnsNotFound()
        {
            AssertError(ComponentTools.SetArray("nope", "LineRenderer", "m_Positions",
                new JArray(1)), "NotFound");
        }
    }
}
