// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp.Editor.Unity;
using NUnit.Framework;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Checks which windows screenshot_editor stitches. Unity parks hidden windows near (-18285, -18285), which would overflow the 16384 texture limit, so they are dropped.
    /// Parked rects are compressed, so an all parked layout is refused instead of drawn wrong.
    /// </summary>
    [TestFixture]
    [NoAutoStaticsCleanup]
    public partial class EditorWindowCaptureBoundsTests
    {
        private static readonly Rect MainWindow = new Rect(183, 51, 1278, 817);

        // The visible editor with its six front tabs.
        private static readonly Rect[] VisibleLayout =
        {
            new Rect(183, 51, 1278, 36),    // MainToolbarWindow
            new Rect(183, 87, 216, 502),    // HierarchyWindow
            new Rect(400, 87, 639, 502),    // GameView
            new Rect(1041, 87, 419, 502),   // TestRunnerWindow
            new Rect(183, 615, 624, 207),   // ProjectBrowser
            new Rect(808, 615, 652, 207),   // ConsoleWindow
        };

        // The editor mid transition, with four windows live and two parked.
        private static readonly Rect[] MixedLayout =
        {
            new Rect(1041, 87, 419, 502),        // live
            new Rect(183, 87, 216, 502),         // live
            new Rect(183, 615, 624, 207),        // live
            new Rect(400, 87, 639, 502),         // live
            new Rect(-18285, -18285, 1278, 36),  // parked
            new Rect(-17928, -17963, 652, 207),  // parked
        };

        // The minimised editor, with every window parked.
        private static readonly Rect[] AllParkedLayout =
        {
            new Rect(-17795, -18265, 419, 502),
            new Rect(-18285, -18265, 216, 502),
            new Rect(-18285, -18285, 1278, 36),
            new Rect(-18285, -17963, 624, 207),
            new Rect(-18161, -18265, 639, 502),
            new Rect(-17928, -17963, 652, 207),
        };

        private static Rect[] Kept(IEnumerable<Rect> rects) =>
            rects.Where(r => EditorWindowCapture.IsOnScreen(r, MainWindow)).ToArray();

        private static (int w, int h) CanvasOf(IReadOnlyCollection<Rect> rects)
        {
            var minX = rects.Min(r => r.xMin);
            var minY = rects.Min(r => r.yMin);
            return (Mathf.RoundToInt(rects.Max(r => r.xMax) - minX),
                    Mathf.RoundToInt(rects.Max(r => r.yMax) - minY));
        }

        [Test]
        public void TheVisibleLayout_IsKeptWhole()
        {
            // Nothing is dropped and the canvas matches the editor's size.
            var kept = Kept(VisibleLayout);
            Assert.AreEqual(VisibleLayout.Length, kept.Length, "no window of a visible editor may be dropped");

            var (w, h) = CanvasOf(kept);
            Assert.AreEqual(1278, w, "canvas width should match the editor layout (the toolbar spans 183..1461)");
            Assert.AreEqual(771, h, "canvas height should match the editor layout");
            Assert.IsTrue(EditorWindowCapture.FitsInTexture(w, h, 16384));
        }

        [Test]
        public void MixedLayout_KeepsTheLiveWindowsAndDropsTheParkedOnes()
        {
            var kept = Kept(MixedLayout);
            Assert.AreEqual(4, kept.Length);
            Assert.IsTrue(kept.All(r => r.xMin >= 0), "no parked rect may survive");

            var (w, h) = CanvasOf(kept);
            Assert.IsTrue(EditorWindowCapture.FitsInTexture(w, h, 16384), $"canvas {w}x{h}");
        }

        [Test]
        public void MixedLayout_Unfiltered_WouldNotFit()
        {
            // If this starts fitting, the fixture no longer exercises the overflow.
            var (w, h) = CanvasOf(MixedLayout);
            Assert.IsFalse(EditorWindowCapture.FitsInTexture(w, h, 16384),
                $"the unfiltered canvas ({w}x{h}) must still exceed the limit");
        }

        [Test]
        public void AllParkedLayout_IsRefusedEntirely()
        {
            // Parked coordinates draw the Console over the Game view, so nothing kept lets the tool ask for a restore.
            Assert.IsEmpty(Kept(AllParkedLayout),
                "parked coordinates are compressed, not shifted, so a capture built from them misplaces the panels");
        }

        [Test]
        public void AWindowOnASecondMonitorIsKept()
        {
            // An undocked Inspector right of the main window. Dropping it would truncate the screenshot.
            var inspectorOnTheRight = new Rect(2961, 87, 504, 902);
            Assert.IsTrue(EditorWindowCapture.IsOnScreen(inspectorOnTheRight, MainWindow));
        }

        [Test]
        public void ADegenerateMainWindow_FailsOpen()
        {
            // With nothing to measure against, capture everything rather than blank the screenshot.
            Assert.IsTrue(EditorWindowCapture.IsOnScreen(new Rect(-18285, -18285, 1278, 36), new Rect()));
        }

        [Test]
        public void FitsInTexture_RejectsAnOverflowAndDegenerateSizes()
        {
            Assert.IsFalse(EditorWindowCapture.FitsInTexture(19746, 19108, 16384), "over the limit on both sides");
            Assert.IsFalse(EditorWindowCapture.FitsInTexture(16385, 10, 16384), "one over on width");
            Assert.IsFalse(EditorWindowCapture.FitsInTexture(10, 16385, 16384), "one over on height");
            Assert.IsFalse(EditorWindowCapture.FitsInTexture(0, 100, 16384), "zero is not a texture");
            Assert.IsFalse(EditorWindowCapture.FitsInTexture(-5, 100, 16384), "negative is not a texture");
            Assert.IsTrue(EditorWindowCapture.FitsInTexture(16384, 16384, 16384), "exactly the limit is allowed");
            Assert.IsTrue(EditorWindowCapture.FitsInTexture(1278, 771, 16384), "a typical editor canvas");
        }
    }
}
