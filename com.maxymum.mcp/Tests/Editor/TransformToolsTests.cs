// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class TransformToolsTests : ToolTestBase
    {
        [Test]
        public void Get_ValidPath_ReturnsAllSpaces()
        {
            var child = Spawn("t", _root.transform);
            child.transform.localPosition = new Vector3(1, 2, 3);

            var info = ParseJson(TransformTools.Get(child.transform));

            Assert.IsNotNull(info["worldPosition"]);
            Assert.IsNotNull(info["localPosition"]);
            Assert.IsNotNull(info["worldRotation"]);
            Assert.IsNotNull(info["localRotation"]);
            Assert.IsNotNull(info["localScale"]);
            Assert.IsNotNull(info["lossyScale"]);
            Assert.AreEqual(1f, info["localPosition"]["x"].Value<float>(), 0.0001f);
            Assert.AreEqual(2f, info["localPosition"]["y"].Value<float>(), 0.0001f);
            Assert.AreEqual(3f, info["localPosition"]["z"].Value<float>(), 0.0001f);
        }

        [Test]
        public async Task Get_MissingPath_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(TransformTools).GetMethod(nameof(TransformTools.Get)),
                new { gameObjectPath = "nope" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void Set_WorldPosition_AppliesToTransform()
        {
            var child = Spawn("t", _root.transform);

            AssertSuccess(TransformTools.Set(child.transform, position: new Vector3(5, 0, 0)));
            Assert.AreEqual(new Vector3(5, 0, 0), child.transform.position);
        }

        [Test]
        public void Set_LocalPosition_AppliesToLocalSpace()
        {
            _root.transform.position = new Vector3(10, 0, 0);
            var child = Spawn("t", _root.transform);

            AssertSuccess(TransformTools.Set(
                child.transform,
                position: new Vector3(1, 0, 0),
                space: TransformTools.TransformSpace.Local));

            Assert.AreEqual(new Vector3(1, 0, 0), child.transform.localPosition);
            Assert.AreEqual(new Vector3(11, 0, 0), child.transform.position);
        }

        [Test]
        public void Set_RotationAsEuler_AppliesAsQuaternion()
        {
            var child = Spawn("t", _root.transform);

            AssertSuccess(TransformTools.Set(child.transform, rotation: new Vector3(0, 90, 0)));
            Assert.AreEqual(90f, child.transform.eulerAngles.y, 0.01f);
        }

        [Test]
        public void Set_Scale_AppliesAsLocalScale()
        {
            var child = Spawn("t", _root.transform);

            AssertSuccess(TransformTools.Set(child.transform, scale: new Vector3(2, 2, 2)));
            Assert.AreEqual(new Vector3(2, 2, 2), child.transform.localScale);
        }

        [Test]
        public void Set_NothingToSet_ReturnsInvalidArgument()
        {
            var child = Spawn("t", _root.transform);
            AssertError(TransformTools.Set(child.transform), "InvalidArgument");
        }

        [Test]
        public async Task Set_MissingPath_ReturnsNotFound()
        {
            // Raw Vector3 serialization loops on Vector3.normalized, so position goes as {x,y,z}.
            var result = await InvokeAsync(
                typeof(TransformTools).GetMethod(nameof(TransformTools.Set)),
                new { gameObjectPath = "nope", position = new { x = 0f, y = 0f, z = 0f } });
            AssertError(result, "NotFound");
        }

        [Test]
        public void LookAt_PointsObjectAtTarget()
        {
            var child = Spawn("t", _root.transform);
            child.transform.position = Vector3.zero;

            AssertSuccess(TransformTools.LookAt(child.transform, 0, 0, 5));

            // Looking at +Z is the identity rotation.
            Assert.AreEqual(0f, child.transform.eulerAngles.y, 0.01f);
        }

        [Test]
        public async Task LookAt_MissingPath_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(TransformTools).GetMethod(nameof(TransformTools.LookAt)),
                new { gameObjectPath = "nope", x = 0, y = 0, z = 0 });
            AssertError(result, "NotFound");
        }

        [Test]
        public void GetChildren_ReturnsImmediateChildren()
        {
            Spawn("a", _root.transform);
            Spawn("b", _root.transform);
            var c = Spawn("c", _root.transform);
            Spawn("grandchild", c.transform);

            var arr = ParseJsonArray(TransformTools.GetChildren(_root.transform));
            Assert.AreEqual(3, arr.Count);
        }

        [Test]
        public async Task GetChildren_MissingPath_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(TransformTools).GetMethod(nameof(TransformTools.GetChildren)),
                new { gameObjectPath = "nope" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void Get_IncludesSiblingIndex()
        {
            Spawn("first", _root.transform);
            var second = Spawn("second", _root.transform);

            var info = ParseJson(TransformTools.Get(second.transform));
            Assert.AreEqual(1, info["siblingIndex"].Value<int>());
        }

        // SetSiblingIndex

        [Test]
        public void SetSiblingIndex_ReordersAmongSiblings()
        {
            var a = Spawn("a", _root.transform);
            Spawn("b", _root.transform);
            var c = Spawn("c", _root.transform);

            var info = ParseJson(TransformTools.SetSiblingIndex(c.transform, 0));

            Assert.AreEqual(0, info["actualIndex"].Value<int>());
            Assert.AreEqual(0, c.transform.GetSiblingIndex());
            Assert.AreEqual(1, a.transform.GetSiblingIndex());
            Assert.IsTrue(info["undoable"].Value<bool>());
        }

        [Test]
        public void SetSiblingIndex_MinusOne_MovesToLast()
        {
            var a = Spawn("a", _root.transform);
            Spawn("b", _root.transform);
            Spawn("c", _root.transform);

            var info = ParseJson(TransformTools.SetSiblingIndex(a.transform, -1));

            Assert.AreEqual(2, info["actualIndex"].Value<int>());
            Assert.AreEqual(2, a.transform.GetSiblingIndex());
        }

        [Test]
        public void SetSiblingIndex_BeyondRange_ClampsToLast()
        {
            var a = Spawn("a", _root.transform);
            Spawn("b", _root.transform);
            Spawn("c", _root.transform);

            var info = ParseJson(TransformTools.SetSiblingIndex(a.transform, 99));

            Assert.AreEqual(99, info["requestedIndex"].Value<int>());
            Assert.AreEqual(2, info["actualIndex"].Value<int>());
            Assert.AreEqual(2, a.transform.GetSiblingIndex());
        }

        [Test]
        public void SetSiblingIndex_BelowMinusOne_ReturnsInvalidArgument()
        {
            var a = Spawn("a", _root.transform);
            AssertError(TransformTools.SetSiblingIndex(a.transform, -2), "InvalidArgument");
        }

        // PlaceOnSurface
        // Geometry lives at an offset position so stray colliders near the scene
        // origin can't interfere with the raycasts.

        [Test]
        public void PlaceOnSurface_DropsCubeOntoPlane()
        {
            var plane = GameObject.CreatePrimitive(PrimitiveType.Plane);
            plane.transform.SetParent(_root.transform, false);
            plane.transform.position = new Vector3(500, 0, 500);

            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.SetParent(_root.transform, false);
            cube.transform.position = new Vector3(500, 3, 500);

            AssertSuccess(TransformTools.PlaceOnSurface(cube.transform));

            Assert.IsTrue(ToolHelpers.TryGetWorldBounds(cube, out var bounds, out _));
            Assert.AreEqual(0f, bounds.min.y, 0.05f, "cube bottom should rest on the plane");
            Assert.IsTrue(cube.GetComponent<Collider>().enabled,
                "own collider must be re-enabled after the raycast");
            Assert.IsTrue(plane.GetComponent<Collider>().enabled);
        }

        [Test]
        public void PlaceOnSurface_AlignToNormal_TurnsTheObjectToTheSlope()
        {
            var ramp = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ramp.transform.SetParent(_root.transform, false);
            ramp.transform.position = new Vector3(600, 0, 600);
            ramp.transform.rotation = Quaternion.Euler(0, 0, 20);

            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.SetParent(_root.transform, false);
            cube.transform.position = new Vector3(600, 3, 600);

            AssertSuccess(TransformTools.PlaceOnSurface(cube.transform, alignToNormal: true));

            Assert.Less(Vector3.Angle(cube.transform.up, ramp.transform.up), 0.5f,
                "the cube's up axis should follow the ramp's normal");
        }

        [Test]
        public void PlaceOnSurface_AlignToNormal_RestsTheCubeOnTheSlope()
        {
            var ramp = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ramp.transform.SetParent(_root.transform, false);
            ramp.transform.position = new Vector3(700, 0, 700);
            ramp.transform.rotation = Quaternion.Euler(0, 0, 20);

            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.SetParent(_root.transform, false);
            cube.transform.position = new Vector3(700, 3, 700);

            AssertSuccess(TransformTools.PlaceOnSurface(cube.transform, alignToNormal: true));

            // Contact is measured along the normal, not by resting the turned cube's world AABB on the hit.
            var surface = new Plane(ramp.transform.up, ramp.transform.position);
            Assert.AreEqual(0.5f, surface.GetDistanceToPoint(cube.transform.position), 0.01f,
                "a unit cube pivoted at its centre should sit with its bottom face on the ramp");
        }

        [Test]
        public void PlaceOnSurface_AlignToNormal_PutsABasePivotOnTheSlope()
        {
            var ramp = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ramp.transform.SetParent(_root.transform, false);
            ramp.transform.position = new Vector3(750, 0, 700);
            ramp.transform.rotation = Quaternion.Euler(0, 0, 30);

            // A wide prop pivoted at its base, like an imported model. An AABB rest would float it on a slope.
            var prop = Spawn("prop", _root.transform);
            prop.transform.position = new Vector3(750, 3, 700);
            var body = GameObject.CreatePrimitive(PrimitiveType.Cube);
            body.transform.SetParent(prop.transform, false);
            body.transform.localPosition = new Vector3(0, 0.5f, 0);
            body.transform.localScale = new Vector3(2, 1, 1);

            AssertSuccess(TransformTools.PlaceOnSurface(prop.transform, alignToNormal: true));

            var surface = new Plane(ramp.transform.up, ramp.transform.position);
            Assert.AreEqual(0f, surface.GetDistanceToPoint(prop.transform.position), 0.01f,
                "a pivot at the object's base should sit on the slope");
        }

        [Test]
        public void PlaceOnSurface_AlignToNormal_RestsATiltedColliderOnlyBoxOnTheSlope()
        {
            var ramp = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ramp.transform.SetParent(_root.transform, false);
            ramp.transform.position = new Vector3(800, 0, 700);
            ramp.transform.rotation = Quaternion.Euler(0, 0, 20);

            // No renderer, so the bounds come from the collider, which follows the physics scene, not the transform.
            // Starting tilted exposes a pose read taken before the turn as a wrong height.
            var box = Spawn("box", _root.transform);
            box.AddComponent<BoxCollider>();
            box.transform.position = new Vector3(800, 3, 700);
            box.transform.rotation = Quaternion.Euler(40, 0, 0);

            AssertSuccess(TransformTools.PlaceOnSurface(box.transform, alignToNormal: true));

            var surface = new Plane(ramp.transform.up, ramp.transform.position);
            Assert.Less(Vector3.Angle(box.transform.up, ramp.transform.up), 0.5f);
            Assert.AreEqual(0.5f, surface.GetDistanceToPoint(box.transform.position), 0.01f,
                "a unit box collider should sit with its bottom face on the ramp");
        }

        [Test]
        public void PlaceOnSurface_AlignToNormal_LeavesTheOffsetAlongTheNormal()
        {
            var ramp = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ramp.transform.SetParent(_root.transform, false);
            ramp.transform.position = new Vector3(850, 0, 700);
            ramp.transform.rotation = Quaternion.Euler(0, 0, 20);

            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.SetParent(_root.transform, false);
            cube.transform.position = new Vector3(850, 3, 700);

            AssertSuccess(TransformTools.PlaceOnSurface(cube.transform, surfaceOffset: 0.25f, alignToNormal: true));

            var surface = new Plane(ramp.transform.up, ramp.transform.position);
            Assert.AreEqual(0.75f, surface.GetDistanceToPoint(cube.transform.position), 0.01f,
                "the gap is between the slope and the bottom face, so it is measured along the normal");
        }

        [Test]
        public void PlaceOnSurface_WithoutAlign_KeepsTheRotation()
        {
            var ramp = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ramp.transform.SetParent(_root.transform, false);
            ramp.transform.position = new Vector3(650, 0, 600);
            ramp.transform.rotation = Quaternion.Euler(0, 0, 20);

            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.SetParent(_root.transform, false);
            cube.transform.position = new Vector3(650, 3, 600);

            AssertSuccess(TransformTools.PlaceOnSurface(cube.transform));

            Assert.Less(Vector3.Angle(cube.transform.up, Vector3.up), 0.01f);
        }

        [Test]
        public void PlaceOnSurface_WithSurfaceOffset_LeavesGap()
        {
            var plane = GameObject.CreatePrimitive(PrimitiveType.Plane);
            plane.transform.SetParent(_root.transform, false);
            plane.transform.position = new Vector3(600, 0, 600);

            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.SetParent(_root.transform, false);
            cube.transform.position = new Vector3(600, 3, 600);

            AssertSuccess(TransformTools.PlaceOnSurface(cube.transform, surfaceOffset: 0.25f));

            Assert.IsTrue(ToolHelpers.TryGetWorldBounds(cube, out var bounds, out _));
            Assert.AreEqual(0.25f, bounds.min.y, 0.05f);
        }

        [Test]
        public void PlaceOnSurface_NothingBelow_ReturnsConflict()
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.SetParent(_root.transform, false);
            cube.transform.position = new Vector3(1000, 500, 1000);

            AssertError(TransformTools.PlaceOnSurface(cube.transform), "Conflict");
            Assert.IsTrue(cube.GetComponent<Collider>().enabled,
                "own collider must be re-enabled even when no surface is found");
        }

        // Through the dispatcher

        [Test]
        public async Task Get_ViaDispatcher_WithTransformPath_ReturnsAllSpaces()
        {
            var child = Spawn("t", _root.transform);
            child.transform.localPosition = new Vector3(1, 2, 3);

            var result = await InvokeAsync(
                typeof(TransformTools).GetMethod(nameof(TransformTools.Get)),
                new { gameObjectPath = PathOf(child) });

            var info = ParseJson(result);
            Assert.IsNotNull(info["worldPosition"]);
            Assert.IsNotNull(info["localPosition"]);
            Assert.AreEqual(1f, info["localPosition"]["x"].Value<float>(), 0.0001f);
            Assert.AreEqual(2f, info["localPosition"]["y"].Value<float>(), 0.0001f);
            Assert.AreEqual(3f, info["localPosition"]["z"].Value<float>(), 0.0001f);
        }

        [Test]
        public async Task Set_ViaDispatcher_WithTransformPath_AppliesPosition()
        {
            var child = Spawn("t", _root.transform);

            // Raw Vector3 serialization loops on Vector3.normalized, so position goes as {x,y,z}.
            var result = await InvokeAsync(
                typeof(TransformTools).GetMethod(nameof(TransformTools.Set)),
                new { gameObjectPath = PathOf(child), position = new { x = 5f, y = 0f, z = 0f } });

            AssertSuccess(result);
            Assert.AreEqual(new Vector3(5, 0, 0), child.transform.position);
        }

        [Test]
        public async Task LookAt_ViaDispatcher_WithTransformPath_PointsAtTarget()
        {
            var child = Spawn("t", _root.transform);
            child.transform.position = Vector3.zero;

            var result = await InvokeAsync(
                typeof(TransformTools).GetMethod(nameof(TransformTools.LookAt)),
                new { gameObjectPath = PathOf(child), x = 0f, y = 0f, z = 5f });

            AssertSuccess(result);
            // Looking at +Z is the identity rotation.
            Assert.AreEqual(0f, child.transform.eulerAngles.y, 0.01f);
        }

        [Test]
        public async Task GetChildren_ViaDispatcher_WithTransformPath_ReturnsImmediateChildren()
        {
            Spawn("a", _root.transform);
            Spawn("b", _root.transform);
            var c = Spawn("c", _root.transform);
            Spawn("grandchild", c.transform);

            var result = await InvokeAsync(
                typeof(TransformTools).GetMethod(nameof(TransformTools.GetChildren)),
                new { gameObjectPath = PathOf(_root) });

            var arr = ParseJsonArray(result);
            Assert.AreEqual(3, arr.Count);
        }
    }
}
