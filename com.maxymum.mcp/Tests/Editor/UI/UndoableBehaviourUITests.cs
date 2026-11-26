// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using Maxymum.Mcp.Tools;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>Runs every Undoable tool in com.maxymum.mcp.Tools.UI for real. UITools lives in the MAXYMUM_HAS_UGUI gated assembly, which the base test assembly cannot name.</summary>
    [TestFixture]
    [AutoStaticsCleanup]
    public partial class UndoableBehaviourUITests : ToolTestBase
    {
        private const string UiToolsAssembly = "com.maxymum.mcp.Tools.UI";

        private readonly List<Object> _trash = new List<Object>();

        public static IEnumerable<string> Cases() => UndoBehaviourHarness.UndoableToolsIn(UiToolsAssembly);

        [TearDown]
        public override void TearDown()
        {
            foreach (var o in _trash)
                if (o != null) Object.DestroyImmediate(o, allowDestroyingAssets: false);
            _trash.Clear();
            base.TearDown();
        }

        private T Trash<T>(T o) where T : Object { _trash.Add(o); return o; }

        [Test]
        [TestCaseSource(nameof(Cases))]
        public void OneUndoPutsItBack(string toolName)
        {
            if (!Recipes.TryGetValue(toolName, out var recipe))
                Assert.Fail(toolName + " declares Undoable but has no undo recipe here. Undoable " +
                            "AUTO-APPROVES the tool, so shipping it without proving one Ctrl+Z " +
                            "reverts it hands the user a silent change with no way back. Add a " +
                            "recipe to " + nameof(UndoableBehaviourUITests) + ".");

            UndoBehaviourHarness.AssertOneUndoRestoresEverything(toolName, watched => recipe(this, watched));
        }

        private delegate Func<object> Recipe(UndoableBehaviourUITests f, List<Object> watched);

        // Arrangement helpers

        /// <summary>Create a canvas under the fixture root, since most UI tools need a parent.</summary>
        private GameObject Canvas()
        {
            var go = Spawn("Canvas", _root.transform);
            go.AddComponent<Canvas>();
            go.AddComponent<CanvasScaler>();
            go.AddComponent<GraphicRaycaster>();
            return go;
        }

        private GameObject Child(string name)
        {
            var go = Spawn(name, Canvas().transform);
            go.AddComponent<RectTransform>();
            return go;
        }

        /// <summary>Build a real Button with the tool, so the recipe covers the shipped shape.</summary>
        private Button Button(string name = "Btn")
        {
            var canvas = Canvas();
            AssertSuccess(UITools.CreateButton(canvas, "press me", name));
            var btn = canvas.GetComponentInChildren<Button>();
            Assert.IsNotNull(btn, "arrangement failed: no Button under the canvas");
            return btn;
        }

        // The AutoStaticsCleanup generator copies a field's initializer and breaks on indexed initializers, so a factory method builds this.
        private static Dictionary<string, Recipe> Recipes = BuildRecipes();

        private static Dictionary<string, Recipe> BuildRecipes() =>
            new Dictionary<string, Recipe>
        {
            ["ui_create_canvas"] = (f, w) =>
            {
                return () =>
                {
                    var result = UITools.CreateCanvas("ScreenSpaceOverlay");
                    // FindObjectsByType has no form that compiles on both 6000.0 and 6.7, so walk the scene roots.
                    var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
                    foreach (var root in scene.GetRootGameObjects())
                        if (root != null && root.GetComponent<Canvas>() != null) f.Trash(root);
                    return result;
                };
            },
            ["ui_create_text"] = (f, w) =>
            {
                var canvas = f.Canvas();
                return () => UITools.CreateText(canvas, "hello", "Label");
            },
            ["ui_create_button"] = (f, w) =>
            {
                var canvas = f.Canvas();
                return () => UITools.CreateButton(canvas, "press me", "Btn");
            },
            ["ui_create_image"] = (f, w) =>
            {
                var canvas = f.Canvas();
                return () => UITools.CreateImage(canvas, "Img");
            },
            ["ui_create_input_field"] = (f, w) =>
            {
                var canvas = f.Canvas();
                return () => UITools.CreateInputField(canvas, "type here", "Input");
            },
            ["ui_create_panel"] = (f, w) =>
            {
                var canvas = f.Canvas();
                return () => UITools.CreatePanel(canvas, "Panel");
            },
            ["ui_create_scroll_view"] = (f, w) =>
            {
                var canvas = f.Canvas();
                return () => UITools.CreateScrollView(canvas, "Scroll");
            },
            ["ui_create_layout_group"] = (f, w) =>
            {
                var go = f.Child("LayoutHost");
                return () => UITools.CreateLayoutGroup(go, "Vertical");
            },
            ["ui_set_rect_transform"] = (f, w) =>
            {
                var go = f.Child("Rect");
                var rt = go.GetComponent<RectTransform>();
                return () => UITools.SetRectTransform(rt,
                    anchoredPosition: new Vector2(25f, 40f), sizeDelta: new Vector2(120f, 60f));
            },
            ["ui_set_text"] = (f, w) =>
            {
                var canvas = f.Canvas();
                AssertSuccess(UITools.CreateText(canvas, "before", "Label"));
                var label = canvas.transform.Find("Label")?.gameObject;
                Assert.IsNotNull(label, "arrangement failed: no Label under the canvas");
                return () => UITools.SetText(label, "after");
            },
            ["ui_set_image_color"] = (f, w) =>
            {
                var canvas = f.Canvas();
                AssertSuccess(UITools.CreateImage(canvas, "Img"));
                var image = canvas.GetComponentInChildren<Image>();
                Assert.IsNotNull(image, "arrangement failed: no Image under the canvas");
                return () => UITools.SetImageColor(image, 1f, 0f, 0f);
            },
            ["ui_set_interactable"] = (f, w) =>
            {
                var btn = f.Button();
                return () => UITools.SetInteractable(btn, false);
            },
            ["ui_set_navigation"] = (f, w) =>
            {
                var btn = f.Button();
                return () => UITools.SetNavigation(btn, "Horizontal");
            },
            ["ui_set_color_block"] = (f, w) =>
            {
                var btn = f.Button();
                return () => UITools.SetColorBlock(btn,
                    normalColor: new Color(0.2f, 0.4f, 0.6f, 1f), fadeDuration: 0.25f);
            },
            ["ui_set_first_selected"] = (f, w) =>
            {
                // The selection lives on an EventSystem, created at the scene root.
                var es = f.Trash(new GameObject("EventSystem",
                    typeof(UnityEngine.EventSystems.EventSystem),
                    typeof(UnityEngine.EventSystems.StandaloneInputModule)));
                Assert.IsNotNull(es, "arrangement failed: no EventSystem");
                var btn = f.Button();
                return () => UITools.SetFirstSelected(btn.gameObject);
            },
        };
    }
}
