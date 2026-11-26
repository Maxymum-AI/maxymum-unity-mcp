// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class GameObjectToolsTests : ToolTestBase
    {
        [Test]
        public void Create_UnderRoot_Succeeds()
        {
            var result = GameObjectTools.Create("child", _root);
            var info = ParseJson(result);

            Assert.AreEqual("child", info["name"].Value<string>());
            Assert.IsTrue(info["path"].Value<string>().StartsWith(_root.name + "/"));
            Assert.AreEqual(1, _root.transform.childCount);
        }

        [Test]
        public void Create_AtSceneRoot_NoParent_Succeeds()
        {
            var result = GameObjectTools.Create("__rootCreate__");
            var info = ParseJson(result);

            Assert.AreEqual("__rootCreate__", info["name"].Value<string>());
            var go = GameObject.Find("__rootCreate__");
            Assert.IsNotNull(go);
            Object.DestroyImmediate(go);
        }

        [Test]
        public async Task Create_WithMissingParent_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(GameObjectTools).GetMethod(nameof(GameObjectTools.Create)),
                new { name = "orphan", parentPath = "no/such/parent" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void CreatePrimitive_Cube_Succeeds()
        {
            var result = GameObjectTools.CreatePrimitive("Cube", "myCube", _root);
            var info = ParseJson(result);

            Assert.AreEqual("myCube", info["name"].Value<string>());
            Assert.IsNotNull(_root.transform.Find("myCube").GetComponent<MeshFilter>());
        }

        [Test]
        public void CreatePrimitive_BadType_ReturnsInvalidArgument()
        {
            var result = GameObjectTools.CreatePrimitive("Pyramid", "bad", _root);
            AssertError(result, "InvalidArgument");
        }

        [Test]
        public async Task CreatePrimitive_MissingParent_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(GameObjectTools).GetMethod(nameof(GameObjectTools.CreatePrimitive)),
                new { type = "Cube", name = "x", parentPath = "no/such/parent" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void Destroy_ExistingObject_Succeeds()
        {
            var child = Spawn("toDestroy", _root.transform);

            var result = GameObjectTools.Destroy(child);
            AssertSuccess(result);
            Assert.IsNull(_root.transform.Find("toDestroy"));
        }

        [Test]
        public async Task Destroy_MissingPath_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(GameObjectTools).GetMethod(nameof(GameObjectTools.Destroy)),
                new { gameObjectPath = "does/not/exist" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void Find_NoFilters_ReturnsInvalidArgument()
        {
            AssertError(GameObjectTools.Find(), "InvalidArgument");
        }

        [Test]
        public void Find_ByName_FindsOurChild()
        {
            Spawn("__needle__", _root.transform);

            var result = GameObjectTools.Find(name: "__needle__");
            // The result carries a total and a truncated flag, so a model never mistakes a page for the full set.
            var payload = ParseJson(result);
            var arr = (Newtonsoft.Json.Linq.JArray)payload["gameObjects"];

            Assert.GreaterOrEqual(arr.Count, 1);
            Assert.GreaterOrEqual(payload["totalCount"].Value<int>(), arr.Count,
                "totalCount counts every match, including any beyond the cap");
            Assert.IsFalse(payload["truncated"].Value<bool>(),
                "one needle in a test scene is nowhere near the 100 cap");
            bool found = false;
            foreach (var item in arr)
                if (item["name"].Value<string>() == "__needle__") { found = true; break; }
            Assert.IsTrue(found);
        }

        [Test]
        public void Find_ByUnknownLayer_ReturnsNotFound()
        {
            AssertError(GameObjectTools.Find(layer: "definitely-not-a-layer-xyz"), "NotFound");
        }

        [Test]
        public void GetInfo_ValidPath_ReturnsName()
        {
            var child = Spawn("info", _root.transform);
            var info = ParseJson(GameObjectTools.GetInfo(child));

            Assert.AreEqual("info", info["name"].Value<string>());
            Assert.IsNotNull(info["components"]);
        }

        [Test]
        public async Task GetInfo_MissingPath_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(GameObjectTools).GetMethod(nameof(GameObjectTools.GetInfo)),
                new { gameObjectPath = "nope" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void SetActive_TogglesActiveState()
        {
            var child = Spawn("active", _root.transform);

            AssertSuccess(GameObjectTools.SetActive(child, false));
            Assert.IsFalse(child.activeSelf);

            AssertSuccess(GameObjectTools.SetActive(child, true));
            Assert.IsTrue(child.activeSelf);
        }

        [Test]
        public async Task SetActive_MissingPath_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(GameObjectTools).GetMethod(nameof(GameObjectTools.SetActive)),
                new { gameObjectPath = "nope", active = true });
            AssertError(result, "NotFound");
        }

        [Test]
        public void SetTag_Untagged_Succeeds()
        {
            var child = Spawn("tag", _root.transform);
            AssertSuccess(GameObjectTools.SetTag(child, "Untagged"));
            Assert.AreEqual("Untagged", child.tag);
        }

        [Test]
        public async Task SetTag_MissingPath_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(GameObjectTools).GetMethod(nameof(GameObjectTools.SetTag)),
                new { gameObjectPath = "nope", tag = "Untagged" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void SetLayer_Default_Succeeds()
        {
            var child = Spawn("layer", _root.transform);
            AssertSuccess(GameObjectTools.SetLayer(child, "Default"));
            Assert.AreEqual(0, child.layer);
        }

        [Test]
        public void SetLayer_UnknownLayer_ReturnsNotFound()
        {
            var child = Spawn("layer", _root.transform);
            AssertError(GameObjectTools.SetLayer(child, "no-such-layer-xyz"), "NotFound");
        }

        [Test]
        public void SetStatic_TogglesIsStatic()
        {
            var child = Spawn("static", _root.transform);
            AssertSuccess(GameObjectTools.SetStatic(child, true));
            Assert.IsTrue(child.isStatic);
        }

        [Test]
        public void Duplicate_CreatesSecondInstanceUnderSameParent()
        {
            var child = Spawn("dup", _root.transform);
            var info = ParseJson(GameObjectTools.Duplicate(child));

            StringAssert.StartsWith("dup", info["name"].Value<string>());
            Assert.AreEqual(2, _root.transform.childCount);
        }

        [Test]
        public void Duplicate_Twice_ProducesUniqueSiblingNames()
        {
            var child = Spawn("dup", _root.transform);
            var first = ParseJson(GameObjectTools.Duplicate(child));
            var second = ParseJson(GameObjectTools.Duplicate(child));

            var names = new System.Collections.Generic.HashSet<string>
            {
                child.name,
                first["name"].Value<string>(),
                second["name"].Value<string>(),
            };
            Assert.AreEqual(3, names.Count, "original and both duplicates must have distinct sibling names");

            // The path must resolve to the duplicate, since a shared sibling name would break every call by path.
            var resolved = ToolHelpers.FindGameObjectByPath(second["path"].Value<string>());
            Assert.IsNotNull(resolved);
            Assert.AreNotSame(child, resolved);
            Assert.AreEqual(second["name"].Value<string>(), resolved.name);
        }

        [Test]
        public async Task Duplicate_MissingPath_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(GameObjectTools).GetMethod(nameof(GameObjectTools.Duplicate)),
                new { gameObjectPath = "nope" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void Reparent_BetweenSiblings_MovesObject()
        {
            var a = Spawn("a", _root.transform);
            var b = Spawn("b", _root.transform);
            var leaf = Spawn("leaf", a.transform);

            AssertSuccess(GameObjectTools.Reparent(leaf, b));
            Assert.AreEqual(0, a.transform.childCount);
            Assert.AreEqual(1, b.transform.childCount);
            Assert.AreSame(b.transform, leaf.transform.parent);
        }

        [Test]
        public void Reparent_ToRoot_DetachesFromParent()
        {
            var leaf = Spawn("rooted", _root.transform);
            AssertSuccess(GameObjectTools.Reparent(leaf, null));
            Assert.IsNull(leaf.transform.parent);
            Object.DestroyImmediate(leaf);
        }

        [Test]
        public async Task Reparent_MissingPath_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(GameObjectTools).GetMethod(nameof(GameObjectTools.Reparent)),
                new { gameObjectPath = "nope", newParentPath = PathOf(_root) });
            AssertError(result, "NotFound");
        }

        [Test]
        public async Task Reparent_MissingNewParent_ReturnsNotFound()
        {
            var leaf = Spawn("leaf", _root.transform);
            var result = await InvokeAsync(
                typeof(GameObjectTools).GetMethod(nameof(GameObjectTools.Reparent)),
                new { gameObjectPath = PathOf(leaf), newParentPath = "no/such/parent" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void Reparent_WithSiblingIndex_InsertsAtIndex()
        {
            var parent = Spawn("p", _root.transform);
            Spawn("c0", parent.transform);
            Spawn("c1", parent.transform);
            var leaf = Spawn("leaf", _root.transform);

            AssertSuccess(GameObjectTools.Reparent(leaf, parent, siblingIndex: 0));

            Assert.AreSame(parent.transform, leaf.transform.parent);
            Assert.AreEqual(0, leaf.transform.GetSiblingIndex());
        }

        [Test]
        public void Reparent_WithSiblingIndexMinusOne_AppendsLast()
        {
            var parent = Spawn("p", _root.transform);
            Spawn("c0", parent.transform);
            Spawn("c1", parent.transform);
            var leaf = Spawn("leaf", _root.transform);

            AssertSuccess(GameObjectTools.Reparent(leaf, parent, siblingIndex: -1));
            Assert.AreEqual(2, leaf.transform.GetSiblingIndex());
        }

        [Test]
        public void GetBounds_Cube_ReturnsUnitSize()
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.SetParent(_root.transform, false);

            var info = ParseJson(GameObjectTools.GetBounds(cube));

            Assert.AreEqual(1f, info["size"]["x"].Value<float>(), 0.001f);
            Assert.AreEqual(1f, info["size"]["y"].Value<float>(), 0.001f);
            Assert.AreEqual(1f, info["size"]["z"].Value<float>(), 0.001f);
            Assert.AreEqual("renderers", info["source"].Value<string>());
            Assert.IsNotNull(info["center"]);
            Assert.IsNotNull(info["min"]);
            Assert.IsNotNull(info["max"]);
        }

        [Test]
        public void GetBounds_ColliderOnly_FallsBackToColliders()
        {
            var go = Spawn("colliderOnly", _root.transform);
            go.AddComponent<BoxCollider>();

            var info = ParseJson(GameObjectTools.GetBounds(go));
            Assert.AreEqual("colliders", info["source"].Value<string>());
        }

        [Test]
        public void GetBounds_ReportsWhereThePivotSitsInTheBounds()
        {
            // The pivot sits at the model's base, so the visible cube sits 0.5 above its parent's origin.
            var root = Spawn("pivotAtBase", _root.transform);
            root.transform.position = new Vector3(700, 0, 700);
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.SetParent(root.transform, false);
            cube.transform.localPosition = new Vector3(0, 0.5f, 0);

            var info = ParseJson(GameObjectTools.GetBounds(root));

            Assert.AreEqual(0f, info["pivotAboveBottom"].Value<float>(), 0.001f);
            Assert.AreEqual(-0.5f, info["pivotOffsetFromCenter"]["y"].Value<float>(), 0.001f);
            Assert.AreEqual(700f, info["pivot"]["x"].Value<float>(), 0.001f);
        }

        // CheckFit
        // Objects sit far from the origin, away from stray scene colliders.

        GameObject Cube(string name, Vector3 position)
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = name;
            cube.transform.SetParent(_root.transform, false);
            cube.transform.position = position;
            return cube;
        }

        [Test]
        public void CheckFit_OverlappingCube_DoesNotFit_AndIsNamed()
        {
            var mover = Cube("mover", new Vector3(900, 50, 900));
            var blocker = Cube("blocker", new Vector3(920, 50, 900));

            var info = ParseJson(GameObjectTools.CheckFit(mover, position: new Vector3(920.5f, 50, 900)));

            Assert.IsFalse(info["fits"].Value<bool>());
            StringAssert.Contains("blocker", info["overlapping"].ToString());
            Assert.AreEqual(new Vector3(900, 50, 900), mover.transform.position, "a check must not move the object");
        }

        [Test]
        public void CheckFit_FreeSpot_Fits_AndIgnoresTheObjectsOwnCollider()
        {
            var mover = Cube("mover", new Vector3(900, 80, 900));
            Cube("farAway", new Vector3(960, 80, 900));

            var info = ParseJson(GameObjectTools.CheckFit(mover));

            Assert.IsTrue(info["fits"].Value<bool>(), info.ToString());
        }

        [Test]
        public void CheckFit_SeesTwoDColliders_OnFlatObjects()
        {
            // 2D objects are flat along Z and use 2D physics, so 3D checks alone always say they fit.
            GameObject Box2D(string name, Vector3 position)
            {
                var go = Spawn(name, _root.transform);
                go.transform.position = position;
                go.AddComponent<BoxCollider2D>();
                return go;
            }
            var mover = Box2D("mover2D", new Vector3(700, 700, 0));
            Box2D("blocker2D", new Vector3(710, 700, 0));

            var blocked = ParseJson(GameObjectTools.CheckFit(mover, position: new Vector3(710.5f, 700, 0)));
            Assert.IsFalse(blocked["fits"].Value<bool>(), blocked.ToString());
            StringAssert.Contains("blocker2D", blocked["overlapping"].ToString());

            var free = ParseJson(GameObjectTools.CheckFit(mover));
            Assert.IsTrue(free["fits"].Value<bool>(), free.ToString());
        }

        [Test]
        public void CheckFit_AFlatPlane_TakesTheRecommendedPadding()
        {
            // A Plane is flat along Y, so the recommended -0.01 padding must still leave a box.
            var plane = GameObject.CreatePrimitive(PrimitiveType.Plane);
            plane.transform.SetParent(_root.transform, false);
            plane.transform.position = new Vector3(1300, 1300, 1300);

            var result = ParseJson(GameObjectTools.CheckFit(plane, padding: -0.01f));
            Assert.IsTrue(result["fits"].Value<bool>(), result.ToString());
            Assert.Greater(result["testedBox"]["halfExtents"]["y"].Value<float>(), 0f);
        }

        [Test]
        public void CheckFit_RestingOnAFloor_NegativePaddingIgnoresTheContact()
        {
            var floor = Cube("floor", new Vector3(900, 110, 900));
            floor.transform.localScale = new Vector3(10, 1, 10);
            var box = Cube("box", new Vector3(900, 111, 900)); // bottom touches the floor's top

            Assert.IsFalse(ParseJson(GameObjectTools.CheckFit(box))["fits"].Value<bool>(),
                "touching counts as overlapping at padding 0");
            Assert.IsTrue(ParseJson(GameObjectTools.CheckFit(box, padding: -0.01f))["fits"].Value<bool>());
        }

        [Test]
        public void CheckFit_PaddingThatRemovesTheBox_IsRefused()
        {
            var mover = Cube("mover", new Vector3(900, 140, 900));
            AssertError(GameObjectTools.CheckFit(mover, padding: -1f), "InvalidArgument");
        }

        [Test]
        public void GetBounds_EmptyObject_ReturnsConflict()
        {
            var empty = Spawn("empty", _root.transform);
            AssertError(GameObjectTools.GetBounds(empty), "Conflict");
        }

        [Test]
        public void Rename_ChangesName()
        {
            var child = Spawn("oldName", _root.transform);
            AssertSuccess(GameObjectTools.Rename(child, "newName"));
            Assert.AreEqual("newName", child.name);
        }

        [Test]
        public async Task Rename_MissingPath_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(GameObjectTools).GetMethod(nameof(GameObjectTools.Rename)),
                new { gameObjectPath = "nope", newName = "x" });
            AssertError(result, "NotFound");
        }

        // Dispatcher tests
        // The tests above pass typed Unity objects and skip the resolver, so these cover resolving path strings.

        [Test]
        public async Task Create_ViaDispatcher_WithParentPath_CreatesUnderParent()
        {
            var result = await InvokeAsync(
                typeof(GameObjectTools).GetMethod(nameof(GameObjectTools.Create)),
                new { name = "dispChild", parentPath = PathOf(_root) });

            var info = ParseJson(result);
            Assert.AreEqual("dispChild", info["name"].Value<string>());
            Assert.IsNotNull(_root.transform.Find("dispChild"));
        }

        [Test]
        public async Task CreatePrimitive_ViaDispatcher_WithParentPath_CreatesPrimitiveUnderParent()
        {
            var result = await InvokeAsync(
                typeof(GameObjectTools).GetMethod(nameof(GameObjectTools.CreatePrimitive)),
                new { type = "Cube", name = "dispCube", parentPath = PathOf(_root) });

            AssertSuccess(result);
            var cube = _root.transform.Find("dispCube");
            Assert.IsNotNull(cube);
            Assert.IsNotNull(cube.GetComponent<MeshFilter>());
        }

        [Test]
        public async Task Destroy_ViaDispatcher_WithGameObjectPath_DestroysObject()
        {
            var child = Spawn("dispDestroy", _root.transform);

            var result = await InvokeAsync(
                typeof(GameObjectTools).GetMethod(nameof(GameObjectTools.Destroy)),
                new { gameObjectPath = PathOf(child) });

            AssertSuccess(result);
            Assert.IsNull(_root.transform.Find("dispDestroy"));
        }

        [Test]
        public async Task GetInfo_ViaDispatcher_WithGameObjectPath_ReturnsName()
        {
            var child = Spawn("dispInfo", _root.transform);

            var result = await InvokeAsync(
                typeof(GameObjectTools).GetMethod(nameof(GameObjectTools.GetInfo)),
                new { gameObjectPath = PathOf(child) });

            var info = ParseJson(result);
            Assert.AreEqual("dispInfo", info["name"].Value<string>());
            Assert.IsNotNull(info["components"]);
        }

        [Test]
        public async Task SetActive_ViaDispatcher_WithGameObjectPath_TogglesActive()
        {
            var child = Spawn("dispActive", _root.transform);

            var result = await InvokeAsync(
                typeof(GameObjectTools).GetMethod(nameof(GameObjectTools.SetActive)),
                new { gameObjectPath = PathOf(child), active = false });

            AssertSuccess(result);
            Assert.IsFalse(child.activeSelf);
        }

        [Test]
        public async Task SetTag_ViaDispatcher_WithGameObjectPath_SetsTag()
        {
            var child = Spawn("dispTag", _root.transform);

            var result = await InvokeAsync(
                typeof(GameObjectTools).GetMethod(nameof(GameObjectTools.SetTag)),
                new { gameObjectPath = PathOf(child), tag = "Untagged" });

            AssertSuccess(result);
            Assert.AreEqual("Untagged", child.tag);
        }

        [Test]
        public async Task SetLayer_ViaDispatcher_WithGameObjectPath_SetsLayer()
        {
            var child = Spawn("dispLayer", _root.transform);

            var result = await InvokeAsync(
                typeof(GameObjectTools).GetMethod(nameof(GameObjectTools.SetLayer)),
                new { gameObjectPath = PathOf(child), layer = "Default" });

            AssertSuccess(result);
            Assert.AreEqual(0, child.layer);
        }

        [Test]
        public async Task SetStatic_ViaDispatcher_WithGameObjectPath_TogglesIsStatic()
        {
            var child = Spawn("dispStatic", _root.transform);

            var result = await InvokeAsync(
                typeof(GameObjectTools).GetMethod(nameof(GameObjectTools.SetStatic)),
                new { gameObjectPath = PathOf(child), isStatic = true });

            AssertSuccess(result);
            Assert.IsTrue(child.isStatic);
        }

        [Test]
        public async Task Duplicate_ViaDispatcher_WithGameObjectPath_CreatesSecondInstance()
        {
            var child = Spawn("dispDup", _root.transform);

            var result = await InvokeAsync(
                typeof(GameObjectTools).GetMethod(nameof(GameObjectTools.Duplicate)),
                new { gameObjectPath = PathOf(child) });

            var info = ParseJson(result);
            StringAssert.StartsWith("dispDup", info["name"].Value<string>());
            Assert.AreEqual(2, _root.transform.childCount);
        }

        [Test]
        public async Task Reparent_ViaDispatcher_WithBothPaths_MovesObject()
        {
            var a = Spawn("dispA", _root.transform);
            var b = Spawn("dispB", _root.transform);
            var leaf = Spawn("dispLeaf", a.transform);

            var result = await InvokeAsync(
                typeof(GameObjectTools).GetMethod(nameof(GameObjectTools.Reparent)),
                new { gameObjectPath = PathOf(leaf), newParentPath = PathOf(b) });

            AssertSuccess(result);
            Assert.AreEqual(0, a.transform.childCount);
            Assert.AreEqual(1, b.transform.childCount);
            Assert.AreSame(b.transform, leaf.transform.parent);
        }

        [Test]
        public async Task Rename_ViaDispatcher_WithGameObjectPath_ChangesName()
        {
            var child = Spawn("dispOld", _root.transform);

            var result = await InvokeAsync(
                typeof(GameObjectTools).GetMethod(nameof(GameObjectTools.Rename)),
                new { gameObjectPath = PathOf(child), newName = "dispNew" });

            AssertSuccess(result);
            Assert.AreEqual("dispNew", child.name);
        }

        // Static flags

        [Test]
        public void SetStaticFlags_ContributeGI_RoundTrips()
        {
            var child = Spawn("flags", _root.transform);

            var info = ParseJson(GameObjectTools.SetStaticFlags(child, contributeGI: true));

            Assert.Contains("ContributeGI", info["flags"].ToObject<string[]>());
            Assert.AreEqual(0, info["childrenAffected"].Value<int>());
            Assert.IsTrue((GameObjectUtility.GetStaticEditorFlags(child) & StaticEditorFlags.ContributeGI) != 0);

            var read = ParseJson(GameObjectTools.GetStaticFlags(child));
            Assert.Contains("ContributeGI", read["flags"].ToObject<string[]>());
        }

        [Test]
        public void SetStaticFlags_PartialUpdate_LeavesOtherFlagsUntouched()
        {
            var child = Spawn("flagsPartial", _root.transform);
            GameObjectUtility.SetStaticEditorFlags(child, StaticEditorFlags.BatchingStatic);

            AssertSuccess(GameObjectTools.SetStaticFlags(child, occluderStatic: true));

            var flags = GameObjectUtility.GetStaticEditorFlags(child);
            Assert.IsTrue((flags & StaticEditorFlags.BatchingStatic) != 0, "untouched flag must survive");
            Assert.IsTrue((flags & StaticEditorFlags.OccluderStatic) != 0);
        }

        [Test]
        public void SetStaticFlags_False_ClearsOnlyThatFlag()
        {
            var child = Spawn("flagsClear", _root.transform);
            GameObjectUtility.SetStaticEditorFlags(child,
                StaticEditorFlags.ContributeGI | StaticEditorFlags.OccludeeStatic);

            AssertSuccess(GameObjectTools.SetStaticFlags(child, contributeGI: false));

            var flags = GameObjectUtility.GetStaticEditorFlags(child);
            Assert.IsTrue((flags & StaticEditorFlags.ContributeGI) == 0, "flag must be cleared");
            Assert.IsTrue((flags & StaticEditorFlags.OccludeeStatic) != 0, "other flag must survive");
        }

        [Test]
        public void SetStaticFlags_IncludeChildren_AffectsSubtree()
        {
            var parent = Spawn("flagsParent", _root.transform);
            var child = Spawn("flagsChild", parent.transform);

            var info = ParseJson(GameObjectTools.SetStaticFlags(parent, contributeGI: true, includeChildren: true));

            Assert.AreEqual(1, info["childrenAffected"].Value<int>());
            Assert.IsTrue((GameObjectUtility.GetStaticEditorFlags(child) & StaticEditorFlags.ContributeGI) != 0,
                "child must be affected with includeChildren: true");
        }

        [Test]
        public void SetStaticFlags_WithoutIncludeChildren_LeavesChildAlone()
        {
            var parent = Spawn("flagsNoKids", _root.transform);
            var child = Spawn("flagsKid", parent.transform);

            AssertSuccess(GameObjectTools.SetStaticFlags(parent, contributeGI: true));

            Assert.IsTrue((GameObjectUtility.GetStaticEditorFlags(child) & StaticEditorFlags.ContributeGI) == 0,
                "child must be untouched without includeChildren");
        }

        [Test]
        public void SetStaticFlags_NothingPassed_ReturnsInvalidArgument()
        {
            var child = Spawn("flagsNothing", _root.transform);
            AssertError(GameObjectTools.SetStaticFlags(child), "InvalidArgument");
        }

        [Test]
        public void GetStaticFlags_NoFlags_ReturnsEmptyList()
        {
            var child = Spawn("flagsEmpty", _root.transform);
            GameObjectUtility.SetStaticEditorFlags(child, 0);

            var info = ParseJson(GameObjectTools.GetStaticFlags(child));

            Assert.IsFalse(info["isStatic"].Value<bool>());
            Assert.AreEqual(0, info["flags"].ToObject<string[]>().Length);
        }
    }
}
