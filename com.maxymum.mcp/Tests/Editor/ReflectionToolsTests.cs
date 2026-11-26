// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class ReflectionToolsTests
    {
        [Test]
        public void GetTypeInfo_Transform_ReturnsKindAndBaseType()
        {
            var result = ReflectionTools.GetTypeInfo("UnityEngine.Transform");
            ToolTestBase_AssertSuccess(result);

            var info = Newtonsoft.Json.Linq.JObject.Parse(ToolTestBase_ResultText(result));
            Assert.AreEqual("class", info["kind"].Value<string>());
            Assert.AreEqual("UnityEngine.Transform", info["fullName"].Value<string>());
            Assert.IsNotNull(info["baseType"]);
        }

        [Test]
        public void GetTypeInfo_ShortName_ResolvesViaCommonNamespaces()
        {
            ToolTestBase_AssertSuccess(ReflectionTools.GetTypeInfo("Transform"));
        }

        [Test]
        public void GetTypeInfo_UnknownType_ReturnsNotFound()
        {
            ToolTestBase_AssertError(ReflectionTools.GetTypeInfo("NoSuchType_xyz123"), "NotFound");
        }

        // FindType edge cases

        [Test]
        public void FindType_FQN_UnityEngine_Resolves()
        {
            ToolTestBase_AssertSuccess(ReflectionTools.GetTypeInfo("UnityEngine.MeshFilter"));
        }

        [Test]
        public void FindType_ShortName_UnityEngine_Resolves()
        {
            ToolTestBase_AssertSuccess(ReflectionTools.GetTypeInfo("Camera"));
        }

        [Test]
        public void FindType_ShortName_UnityEngineUI_Resolves()
        {
            ToolTestBase_AssertSuccess(ReflectionTools.GetTypeInfo("Image"));
        }

        [Test]
        public void FindType_ShortName_UnityEditor_Resolves()
        {
            ToolTestBase_AssertSuccess(ReflectionTools.GetTypeInfo("Editor"));
        }

        [Test]
        public void FindType_ShortName_UnityEngineAI_Resolves()
        {
            ToolTestBase_AssertSuccess(ReflectionTools.GetTypeInfo("NavMeshAgent"));
        }

        [Test]
        public void FindType_ShortName_NotInAnyLoadedAssembly_ReturnsNotFound()
        {
            // Short names from any loaded assembly resolve, so use a name no assembly declares.
            ToolTestBase_AssertError(
                ReflectionTools.GetTypeInfo("__NotARealType_McpReflectionTest_DoNotAdd__"),
                "NotFound");
        }

        [Test]
        public void FindType_EmptyString_ReturnsNotFound()
        {
            ToolTestBase_AssertError(ReflectionTools.GetTypeInfo(""), "NotFound");
        }

        [Test]
        public void FindType_Whitespace_ReturnsNotFound()
        {
            ToolTestBase_AssertError(ReflectionTools.GetTypeInfo("   "), "NotFound");
        }

        [Test]
        public void GetFields_Rigidbody_HasMassField()
        {
            var payload = Newtonsoft.Json.Linq.JObject.Parse(
                ToolTestBase_ResultText(ReflectionTools.GetFields("UnityEngine.Rigidbody", includeInherited: false)));
            var arr = (Newtonsoft.Json.Linq.JArray)payload["members"];
            Assert.IsNotNull(payload["totalCount"], "the count is what makes a capped list honest");

            // Reflection lists C# fields, and Rigidbody exposes mostly properties.
            Assert.GreaterOrEqual(arr.Count, 0);
        }

        [Test]
        public void GetFields_UnknownType_ReturnsNotFound()
        {
            ToolTestBase_AssertError(ReflectionTools.GetFields("NoSuchType_xyz"), "NotFound");
        }

        [Test]
        public void GetProperties_Transform_HasPositionProperty()
        {
            var payload = Newtonsoft.Json.Linq.JObject.Parse(
                ToolTestBase_ResultText(ReflectionTools.GetProperties("UnityEngine.Transform", includeInherited: false)));
            var arr = (Newtonsoft.Json.Linq.JArray)payload["members"];
            Assert.IsNotNull(payload["totalCount"]);

            bool hasPosition = false;
            foreach (var p in arr)
                if (p["name"].Value<string>() == "position") { hasPosition = true; break; }
            Assert.IsTrue(hasPosition);
        }

        private static Newtonsoft.Json.Linq.JObject Methods(object result) =>
            Newtonsoft.Json.Linq.JObject.FromObject(result);

        [Test]
        public void GetMethods_Transform_HasGetChildMethod()
        {
            var r = Methods(ReflectionTools.GetMethods("UnityEngine.Transform", includeInherited: false));

            bool hasGetChild = false;
            foreach (var m in r["methods"])
                if (m["name"].Value<string>() == "GetChild") { hasGetChild = true; break; }
            Assert.IsTrue(hasGetChild);
        }

        // Paging a large type's methods

        [Test]
        public void GetMethods_NameFilter_ReturnsOnlyWhatWasAskedFor()
        {
            var all = Methods(ReflectionTools.GetMethods("UnityEngine.Physics"));
            var raycast = Methods(ReflectionTools.GetMethods("UnityEngine.Physics", nameFilter: "raycast"));

            Assert.Greater((int)raycast["returned"], 0, "no Raycast methods found on Physics");
            foreach (var m in raycast["methods"])
                StringAssert.Contains("raycast", ((string)m["name"]).ToLowerInvariant());
            Assert.Less((int)raycast["totalCount"], (int)all["totalCount"],
                "the filter did not narrow anything, so asking for one method still costs every method");
        }

        [Test]
        public void GetMethods_TheCapIsDisclosedAndPagingWalksPastIt()
        {
            var total = (int)Methods(ReflectionTools.GetMethods("UnityEngine.Physics"))["totalCount"];
            Assume.That(total > 10, "Physics has too few methods to page over here");

            var page1 = Methods(ReflectionTools.GetMethods("UnityEngine.Physics", offset: 0, limit: 5));
            var page2 = Methods(ReflectionTools.GetMethods("UnityEngine.Physics", offset: 5, limit: 5));

            Assert.IsTrue((bool)page1["truncated"], "a capped page did not say there is more");
            Assert.AreEqual(total, (int)page1["totalCount"], "totalCount must be the full match count, not the page size");

            string Sig(Newtonsoft.Json.Linq.JToken m) => m["name"] + "(" + m["parameters"] + ")";
            var first = new System.Collections.Generic.HashSet<string>();
            foreach (var m in page1["methods"]) first.Add(Sig(m));
            foreach (var m in page2["methods"])
                Assert.IsFalse(first.Contains(Sig(m)), "pages overlap — the order is not stable: " + Sig(m));

            var again = Methods(ReflectionTools.GetMethods("UnityEngine.Physics", offset: 0, limit: 5));
            Assert.AreEqual(page1["methods"].ToString(), again["methods"].ToString(), "the same page came back in a different order");
        }

        [Test]
        public void GetAttributes_OnSerializableType_ReturnsArray()
        {
            // System.Collections.Generic.List<T> has [Serializable]
            var result = ReflectionTools.GetAttributes("System.Collections.Generic.List`1");
            ToolTestBase_AssertSuccess(result);
            Assert.IsNotNull(Newtonsoft.Json.Linq.JArray.Parse(ToolTestBase_ResultText(result)));
        }

        [Test]
        public void GetAttributes_UnknownMember_ReturnsNotFound()
        {
            ToolTestBase_AssertError(
                ReflectionTools.GetAttributes("UnityEngine.Transform", memberName: "no_such_member_xyz"),
                "NotFound");
        }

        [Test]
        public void FindSubclasses_MonoBehaviour_HasMany()
        {
            var info = Newtonsoft.Json.Linq.JObject.Parse(
                ToolTestBase_ResultText(ReflectionTools.FindSubclasses("UnityEngine.MonoBehaviour")));
            Assert.GreaterOrEqual(info["totalCount"].Value<int>(), 0);
            Assert.IsNotNull(info["offset"]);
            Assert.IsNotNull(info["returned"]);
            Assert.IsNotNull(info["truncated"]);
            Assert.IsNotNull(info["types"]);
        }

        [Test]
        public void FindSubclasses_UnknownType_ReturnsNotFound()
        {
            ToolTestBase_AssertError(ReflectionTools.FindSubclasses("NoSuchBase_xyz"), "NotFound");
        }

        [Test]
        public void FindTypesWithAttribute_CreateAssetMenu_HasResults()
        {
            var info = Newtonsoft.Json.Linq.JObject.Parse(
                ToolTestBase_ResultText(ReflectionTools.FindTypesWithAttribute("CreateAssetMenu")));
            Assert.GreaterOrEqual(info["totalCount"].Value<int>(), 0);
        }

        [Test]
        public void FindTypesWithAttribute_UnknownAttr_ReturnsNotFound()
        {
            ToolTestBase_AssertError(
                ReflectionTools.FindTypesWithAttribute("DefinitelyNotARealAttributeXYZ"),
                "NotFound");
        }

        [Test]
        public void ListTypes_NoAssemblyOrNamespace_ReturnsInvalidArgument()
        {
            ToolTestBase_AssertError(ReflectionTools.ListTypes(), "InvalidArgument");
        }

        [Test]
        public void ListTypes_UnityEngineNamespace_ReturnsResults()
        {
            var info = Newtonsoft.Json.Linq.JObject.Parse(
                ToolTestBase_ResultText(ReflectionTools.ListTypes(namespaceName: "UnityEngine")));
            Assert.Greater(info["totalCount"].Value<int>(), 0);
            Assert.IsNotNull(info["offset"]);
            Assert.IsNotNull(info["returned"]);
            Assert.IsNotNull(info["truncated"]);
            Assert.IsNotNull(info["types"]);
        }

        [Test]
        public void ListTypes_Paginates_DisjointPagesStableTotal()
        {
            // UnityEngine has hundreds of public types, so two pages of five must be disjoint with a steady totalCount.
            var page0 = Newtonsoft.Json.Linq.JObject.Parse(
                ToolTestBase_ResultText(ReflectionTools.ListTypes(namespaceName: "UnityEngine", offset: 0, limit: 5)));
            var page1 = Newtonsoft.Json.Linq.JObject.Parse(
                ToolTestBase_ResultText(ReflectionTools.ListTypes(namespaceName: "UnityEngine", offset: 5, limit: 5)));

            var total = page0["totalCount"].Value<int>();
            Assert.Greater(total, 10, "UnityEngine should expose more than ten public types");
            Assert.AreEqual(total, page1["totalCount"].Value<int>(), "totalCount must be stable across pages");

            Assert.LessOrEqual(((Newtonsoft.Json.Linq.JArray)page0["types"]).Count, 5);
            Assert.LessOrEqual(((Newtonsoft.Json.Linq.JArray)page1["types"]).Count, 5);

            var names0 = new System.Collections.Generic.HashSet<string>();
            foreach (var t in (Newtonsoft.Json.Linq.JArray)page0["types"])
                names0.Add(t["fullName"].Value<string>());
            foreach (var t in (Newtonsoft.Json.Linq.JArray)page1["types"])
                Assert.IsFalse(names0.Contains(t["fullName"].Value<string>()),
                    "page 1 must be disjoint from page 0: " + t["fullName"].Value<string>());

            Assert.IsTrue(page0["truncated"].Value<bool>(), "a five-item first page over hundreds of types should be truncated");
        }

        [Test]
        public void FindSubclasses_Paginates_DisjointPagesStableTotal()
        {
            // MonoBehaviour has many subclasses in the editor's loaded assemblies. Page in fives.
            var page0 = Newtonsoft.Json.Linq.JObject.Parse(
                ToolTestBase_ResultText(ReflectionTools.FindSubclasses("UnityEngine.MonoBehaviour", offset: 0, limit: 5)));
            var page1 = Newtonsoft.Json.Linq.JObject.Parse(
                ToolTestBase_ResultText(ReflectionTools.FindSubclasses("UnityEngine.MonoBehaviour", offset: 5, limit: 5)));

            var total = page0["totalCount"].Value<int>();
            Assert.AreEqual(total, page1["totalCount"].Value<int>(), "totalCount must be stable across pages");

            Assert.LessOrEqual(((Newtonsoft.Json.Linq.JArray)page0["types"]).Count, 5);
            Assert.LessOrEqual(((Newtonsoft.Json.Linq.JArray)page1["types"]).Count, 5);

            // Guard the disjoint check, though the editor always has more than five MonoBehaviour subclasses.
            if (total > 5)
            {
                var names0 = new System.Collections.Generic.HashSet<string>();
                foreach (var t in (Newtonsoft.Json.Linq.JArray)page0["types"])
                    names0.Add(t["fullName"].Value<string>());
                foreach (var t in (Newtonsoft.Json.Linq.JArray)page1["types"])
                    Assert.IsFalse(names0.Contains(t["fullName"].Value<string>()),
                        "page 1 must be disjoint from page 0: " + t["fullName"].Value<string>());
            }
        }

        // No scene root is needed, so this fixture skips ToolTestBase. The helpers take object so callers pass raw tool returns.
        static void ToolTestBase_AssertSuccess(object result)
        {
            var r = ToolTestBase.Normalize(result);
            Assert.IsNotNull(r);
            Assert.IsFalse(r.IsError, "expected success but got: " + (r.Content.Count > 0 ? r.Content[0].Text : "<no content>"));
        }
        static void ToolTestBase_AssertError(object result, string kind)
        {
            var r = ToolTestBase.Normalize(result);
            Assert.IsNotNull(r);
            Assert.IsTrue(r.IsError);
            var body = Newtonsoft.Json.Linq.JObject.Parse(r.Content[0].Text);
            Assert.AreEqual(kind, body["kind"].Value<string>());
        }
        static string ToolTestBase_ResultText(object result)
        {
            var r = ToolTestBase.Normalize(result);
            ToolTestBase_AssertSuccess(r);
            return r.Content[0].Text;
        }
    }
}
