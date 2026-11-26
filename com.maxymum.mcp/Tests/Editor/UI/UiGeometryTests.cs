// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    // EventSystem components never run in edit mode, so these tests cover UiGeometry's direct raycaster fallback.
    [TestFixture]
    public class UiGeometryTests : ToolTestBase
    {
        // UI tools create roots outside _root, so these are tracked and cleaned up here.
        Canvas _canvas;
        GameObject _eventSystemBefore;

        [SetUp]
        public override void SetUp()
        {
            base.SetUp();
            // Only an EventSystem this test added gets deleted.
            _eventSystemBefore = GameObject.Find("EventSystem");
        }

        [TearDown]
        public override void TearDown()
        {
            if (_canvas != null) Object.DestroyImmediate(_canvas.gameObject);
            var es = GameObject.Find("EventSystem");
            if (es != null && _eventSystemBefore == null) Object.DestroyImmediate(es);
            base.TearDown();
        }

        GameObject CreateCanvasAndCapture()
        {
            var info = ParseJson(UITools.CreateCanvas("ScreenSpaceOverlay"));
            var canvasGo = GameObject.Find(info["name"].Value<string>());
            _canvas = canvasGo.GetComponent<Canvas>();
            // Sort above any canvas another fixture leaked, so the topmost hit is this one.
            _canvas.sortingOrder = 30000;
            return canvasGo;
        }

        RectTransform CreateButtonRect(GameObject canvasGo, string name)
        {
            ParseJson(UITools.CreateButton(canvasGo, "Click", name));
            return canvasGo.transform.Find(name).GetComponent<RectTransform>();
        }

        [Test]
        public void TryGetScreenRect_ButtonUnderOverlayCanvas_ReturnsPositiveRect()
        {
            var canvasGo = CreateCanvasAndCapture();
            var button = CreateButtonRect(canvasGo, "GeomButton");

            var ok = UiGeometry.TryGetScreenRect(button, out var screenRect, out var rootCanvas,
                out _, out var error);

            Assert.IsTrue(ok, "TryGetScreenRect failed: " + error);
            Assert.IsNull(error);
            Assert.AreEqual(_canvas, rootCanvas);
            Assert.Greater(screenRect.width, 0f);
            Assert.Greater(screenRect.height, 0f);
            Assert.IsTrue(screenRect.Contains(screenRect.center), "center must lie inside the rect");
        }

        [Test]
        public void TryGetScreenRect_NotUnderCanvas_ReturnsFalseWithError()
        {
            var go = Spawn("bare", _root.transform);
            var rect = go.AddComponent<RectTransform>();

            var ok = UiGeometry.TryGetScreenRect(rect, out _, out _, out _, out var error);

            Assert.IsFalse(ok);
            Assert.IsFalse(string.IsNullOrEmpty(error));
        }

        [Test]
        public void RaycastAt_ButtonCenter_HitsButtonWithoutEventSystem()
        {
            var canvasGo = CreateCanvasAndCapture();
            var button = CreateButtonRect(canvasGo, "GeomButton");
            Assert.IsTrue(UiGeometry.TryGetScreenRect(button, out var screenRect, out _, out _, out _));

            var hits = UiGeometry.RaycastAt(screenRect.center, out var usedEventSystem);

            Assert.IsFalse(usedEventSystem, "edit mode has no running EventSystem — fallback path expected");
            Assert.GreaterOrEqual(hits.Count, 1, "expected the button (or its label) under the center point");
            var hitButton = false;
            foreach (var hit in hits)
            {
                if (hit.gameObject == button.gameObject) { hitButton = true; break; }
            }
            Assert.IsTrue(hitButton, "the button's Image must be among the hits");
        }

        [Test]
        public void RaycastAt_FarOffscreenPoint_ReturnsEmpty()
        {
            var canvasGo = CreateCanvasAndCapture();
            CreateButtonRect(canvasGo, "GeomButton");

            var hits = UiGeometry.RaycastAt(new Vector2(-10000f, -10000f), out _);

            Assert.AreEqual(0, hits.Count);
        }

        [Test]
        public void RaycastAt_TwoStackedFullCanvasImages_LaterSiblingIsTopmost()
        {
            var canvasGo = CreateCanvasAndCapture();
            ParseJson(UITools.CreateImage(canvasGo, "ImgUnder"));
            ParseJson(UITools.CreateImage(canvasGo, "ImgOver"));
            var under = canvasGo.transform.Find("ImgUnder").GetComponent<RectTransform>();
            var over = canvasGo.transform.Find("ImgOver").GetComponent<RectTransform>();
            AssertSuccess(UITools.SetRectTransform(under, preset: "StretchAll"));
            AssertSuccess(UITools.SetRectTransform(over, preset: "StretchAll"));

            Assert.IsTrue(UiGeometry.TryGetScreenRect(over, out var screenRect, out _, out _, out _));
            var hits = UiGeometry.RaycastAt(screenRect.center, out _);

            Assert.GreaterOrEqual(hits.Count, 2, "both stacked images should be hit");
            Assert.AreEqual(over.gameObject, hits[0].gameObject,
                "the later sibling renders on top, so it must be the first (topmost) hit");
        }
    }
}
