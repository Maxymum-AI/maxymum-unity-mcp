// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Maxymum.Mcp.Tools
{
    /// <summary>uGUI screen geometry and raycasts in Unity screen space, origin bottom left, the space Play_* input uses.</summary>
    internal static class UiGeometry
    {
        /// <summary>Get the screen rect of a RectTransform under its root canvas.</summary>
        /// <remarks>For ScreenSpaceOverlay the world corners are already screen coords, so one path covers every render mode.</remarks>
        public static bool TryGetScreenRect(RectTransform rectTransform,
            out Rect screenRect, out Canvas rootCanvas, out Camera eventCamera, out string error)
        {
            screenRect = default;
            eventCamera = null;
            rootCanvas = rectTransform.GetComponentInParent<Canvas>(true)?.rootCanvas;
            if (rootCanvas == null)
            {
                error = "element is not under a Canvas";
                return false;
            }

            // Layout does not run by itself in edit mode or for new elements, so force it.
            Canvas.ForceUpdateCanvases();

            // A ScreenSpaceCamera canvas with no worldCamera renders as overlay, so the null camera is right there too.
            eventCamera = rootCanvas.renderMode == RenderMode.ScreenSpaceOverlay
                ? null
                : rootCanvas.worldCamera;

            var corners = new Vector3[4];
            rectTransform.GetWorldCorners(corners);

            var min = new Vector2(float.MaxValue, float.MaxValue);
            var max = new Vector2(float.MinValue, float.MinValue);
            foreach (var corner in corners)
            {
                Vector2 screen = RectTransformUtility.WorldToScreenPoint(eventCamera, corner);
                min = Vector2.Min(min, screen);
                max = Vector2.Max(max, screen);
            }

            screenRect = new Rect(min, max - min);
            error = null;
            return true;
        }

        /// <summary>Get the screen size in the space TryGetScreenRect reports.</summary>
        // Screen.width and Screen.height are unreliable in the editor.
        public static Vector2 ScreenSizeFor(Canvas rootCanvas, Camera eventCamera)
        {
            if (eventCamera != null) return new Vector2(eventCamera.pixelWidth, eventCamera.pixelHeight);
            return rootCanvas != null ? rootCanvas.pixelRect.size : Vector2.zero;
        }

        /// <summary>Raycast uGUI at a screen point, topmost first.</summary>
        /// <remarks>Uses the live EventSystem when one runs. Otherwise walks each canvas depth first, which is uGUI's render order, and tests every raycastable Graphic. The fallback skips physics raycasters.</remarks>
        public static List<RaycastResult> RaycastAt(Vector2 screenPosition, out bool usedEventSystem)
        {
            Canvas.ForceUpdateCanvases();
            var results = new List<RaycastResult>();

            if (EventSystem.current != null)
            {
                usedEventSystem = true;
                var pointer = new PointerEventData(EventSystem.current) { position = screenPosition };
                EventSystem.current.RaycastAll(pointer, results);
                return results;
            }

            usedEventSystem = false;
            foreach (var canvas in ObjectFindCompat.All<Canvas>(FindObjectsInactive.Exclude))
            {
                if (!canvas.isActiveAndEnabled) continue;
                var rootCanvas = canvas.rootCanvas;
                var eventCamera = rootCanvas.renderMode == RenderMode.ScreenSpaceOverlay
                    ? null
                    : rootCanvas.worldCamera;

                var renderOrder = 0;
                VisitForRaycast(canvas.transform, isCanvasRoot: true, screenPosition, eventCamera,
                    canvas, results, ref renderOrder);
            }

            // Sort by RaycastComparer's leading keys. Depth is the traversal index, so later draws on top.
            results.Sort((a, b) =>
            {
                if (a.sortingLayer != b.sortingLayer)
                    return SortingLayer.GetLayerValueFromID(b.sortingLayer).CompareTo(SortingLayer.GetLayerValueFromID(a.sortingLayer));
                if (a.sortingOrder != b.sortingOrder) return b.sortingOrder.CompareTo(a.sortingOrder);
                return b.depth.CompareTo(a.depth);
            });
            return results;
        }

        static void VisitForRaycast(Transform node, bool isCanvasRoot, Vector2 screenPosition,
            Camera eventCamera, Canvas canvas, List<RaycastResult> results, ref int renderOrder)
        {
            // A nested canvas sorts its own subtree, and RaycastAt visits it as its own canvas.
            if (!isCanvasRoot && node.TryGetComponent<Canvas>(out _)) return;

            renderOrder++;
            if (node.TryGetComponent<Graphic>(out var graphic)
                && graphic.isActiveAndEnabled
                && graphic.raycastTarget
                && RectTransformUtility.RectangleContainsScreenPoint(graphic.rectTransform, screenPosition, eventCamera)
                && graphic.Raycast(screenPosition, eventCamera))
            {
                results.Add(new RaycastResult
                {
                    gameObject = node.gameObject,
                    depth = renderOrder,
                    sortingLayer = canvas.sortingLayerID,
                    sortingOrder = canvas.sortingOrder,
                    screenPosition = screenPosition
                });
            }

            foreach (Transform child in node)
                VisitForRaycast(child, isCanvasRoot: false, screenPosition, eventCamera, canvas, results, ref renderOrder);
        }

        public static object SerializeRect(Rect rect) =>
            new { x = rect.x, y = rect.y, width = rect.width, height = rect.height };
    }
}
