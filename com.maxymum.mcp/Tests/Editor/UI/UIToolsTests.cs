// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class UIToolsTests : ToolTestBase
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

        // The label's text, whichever kind ui_create_* made (TextMeshPro when available, else legacy).
        static string LabelText(Transform t)
        {
            var legacy = t.GetComponent<Text>();
            if (legacy != null) return legacy.text;
            var tmp = t.GetComponents<Component>().First(c => c != null && c.GetType().FullName.StartsWith("TMPro."));
            return (string)tmp.GetType().GetProperty("text").GetValue(tmp);
        }

        static bool HasInputField(Transform t) =>
            t.GetComponent<InputField>() != null || t.GetComponents<Component>().Any(c => c != null && c.GetType().FullName == "TMPro.TMP_InputField");

        GameObject CreateCanvasAndCapture()
        {
            var info = ParseJson(UITools.CreateCanvas("ScreenSpaceOverlay"));
            var canvasGo = GameObject.Find(info["name"].Value<string>());
            _canvas = canvasGo.GetComponent<Canvas>();
            return canvasGo;
        }

        [Test]
        public void CreateCanvas_AddsCanvasAndEventSystem()
        {
            var canvasGo = CreateCanvasAndCapture();
            Assert.IsNotNull(canvasGo.GetComponent<Canvas>());
            Assert.IsNotNull(canvasGo.GetComponent<CanvasScaler>());
            Assert.IsNotNull(canvasGo.GetComponent<GraphicRaycaster>());
            Assert.IsNotNull(GameObject.Find("EventSystem"));
        }

        [Test]
        public void CreatePanel_UnderCanvas_AddsImage()
        {
            var canvasGo = CreateCanvasAndCapture();
            var info = ParseJson(UITools.CreatePanel(canvasGo, "TestPanel"));

            Assert.AreEqual("TestPanel", info["name"].Value<string>());
            var panel = canvasGo.transform.Find("TestPanel");
            Assert.IsNotNull(panel);
            Assert.IsNotNull(panel.GetComponent<Image>());
        }

        [Test]
        public async Task CreatePanel_MissingParent_ReturnsNotFound()
        {
            var result = await InvokeAsync(
                typeof(UITools).GetMethod(nameof(UITools.CreatePanel)),
                new { parentPath = "nope" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void CreateText_SetsTextValue()
        {
            var canvasGo = CreateCanvasAndCapture();
            ParseJson(UITools.CreateText(canvasGo, "hello", "MyText"));

            Assert.AreEqual("hello", LabelText(canvasGo.transform.Find("MyText")));
        }

        [Test]
        public void CreateButton_AddsButtonAndImageWithChildText()
        {
            var canvasGo = CreateCanvasAndCapture();
            ParseJson(UITools.CreateButton(canvasGo, "Click", "MyButton"));

            var btn = canvasGo.transform.Find("MyButton");
            Assert.IsNotNull(btn.GetComponent<Button>());
            Assert.IsNotNull(btn.GetComponent<Image>());
            Assert.IsNotNull(btn.Find("Text"));
        }

        [Test]
        public void CreateImage_AddsImage()
        {
            var canvasGo = CreateCanvasAndCapture();
            ParseJson(UITools.CreateImage(canvasGo, "MyImage"));

            Assert.IsNotNull(canvasGo.transform.Find("MyImage").GetComponent<Image>());
        }

        [Test]
        public void CreateInputField_AddsInputField()
        {
            var canvasGo = CreateCanvasAndCapture();
            ParseJson(UITools.CreateInputField(canvasGo, "type here", "MyInput"));

            Assert.IsTrue(HasInputField(canvasGo.transform.Find("MyInput")));
        }

        [Test]
        public void CreateScrollView_AddsScrollRect()
        {
            var canvasGo = CreateCanvasAndCapture();
            ParseJson(UITools.CreateScrollView(canvasGo, "MyScroll"));

            var sv = canvasGo.transform.Find("MyScroll");
            Assert.IsNotNull(sv.GetComponent<ScrollRect>());
            Assert.IsNotNull(sv.Find("Viewport"));
        }

        [Test]
        public async Task SetRectTransform_NonUIObject_ReturnsNotFound()
        {
            var go = Spawn("plain", _root.transform);
            // A plain GameObject has no RectTransform, so the resolver returns NotFound.
            var result = await InvokeAsync(
                typeof(UITools).GetMethod(nameof(UITools.SetRectTransform)),
                new { gameObjectPath = PathOf(go) });
            AssertError(result, "NotFound");
        }

        RectTransform CreatePanelRect()
        {
            var canvasGo = CreateCanvasAndCapture();
            ParseJson(UITools.CreatePanel(canvasGo, "RectPanel"));
            return canvasGo.transform.Find("RectPanel").GetComponent<RectTransform>();
        }

        [Test]
        public void SetRectTransform_StretchAllPreset_SetsAnchorsAndZeroesOffsets()
        {
            var rect = CreatePanelRect();
            rect.anchorMin = new Vector2(0.3f, 0.3f);
            rect.anchorMax = new Vector2(0.6f, 0.6f);
            rect.offsetMin = new Vector2(5, 5);

            AssertSuccess(UITools.SetRectTransform(rect, preset: "StretchAll"));

            Assert.AreEqual(Vector2.zero, rect.anchorMin);
            Assert.AreEqual(Vector2.one, rect.anchorMax);
            Assert.AreEqual(Vector2.zero, rect.offsetMin);
            Assert.AreEqual(Vector2.zero, rect.offsetMax);
        }

        [Test]
        public void SetRectTransform_PartialUpdate_LeavesOtherFieldsUntouched()
        {
            var rect = CreatePanelRect();
            rect.anchorMin = new Vector2(0.25f, 0.25f);
            var sizeBefore = rect.sizeDelta;

            AssertSuccess(UITools.SetRectTransform(rect, anchorMax: new Vector2(0.9f, 0.9f)));

            Assert.AreEqual(new Vector2(0.9f, 0.9f), rect.anchorMax);
            Assert.AreEqual(new Vector2(0.25f, 0.25f), rect.anchorMin, "anchorMin must be untouched");
            Assert.AreEqual(sizeBefore, rect.sizeDelta, "sizeDelta must be untouched");
        }

        [Test]
        public void SetRectTransform_ExplicitPivot_OverridesPreset()
        {
            var rect = CreatePanelRect();

            AssertSuccess(UITools.SetRectTransform(rect, preset: "TopLeft", pivot: new Vector2(0.5f, 0.5f)));

            Assert.AreEqual(new Vector2(0, 1), rect.anchorMin, "preset anchors applied");
            Assert.AreEqual(new Vector2(0.5f, 0.5f), rect.pivot, "explicit pivot wins over preset pivot");
        }

        [Test]
        public void SetRectTransform_InvalidPreset_ReturnsInvalidArgument()
        {
            var rect = CreatePanelRect();
            AssertError(UITools.SetRectTransform(rect, preset: "UpperMiddleish"), "InvalidArgument");
        }

        [Test]
        public void SetRectTransform_NothingPassed_ReturnsInvalidArgument()
        {
            var rect = CreatePanelRect();
            AssertError(UITools.SetRectTransform(rect), "InvalidArgument");
        }

        [Test]
        public void CreateCanvas_EventSystem_UsesInputModuleMatchingActiveBackend()
        {
            if (_eventSystemBefore != null)
                Assert.Ignore("scene already had an EventSystem — module choice not exercised");

            CreateCanvasAndCapture();
            var es = GameObject.Find("EventSystem");
            Assert.IsNotNull(es);

            // With the Input System active, the EventSystem gets InputSystemUIInputModule,
            // or StandaloneInputModule when that type fails to resolve.
#if ENABLE_INPUT_SYSTEM
            var hasInputSystemModule = false;
            foreach (var component in es.GetComponents<Component>())
            {
                if (component != null &&
                    component.GetType().FullName == "UnityEngine.InputSystem.UI.InputSystemUIInputModule")
                {
                    hasInputSystemModule = true;
                    break;
                }
            }
            if (!hasInputSystemModule)
                Assert.IsNotNull(es.GetComponent<UnityEngine.EventSystems.StandaloneInputModule>());
#else
            Assert.IsNotNull(es.GetComponent<UnityEngine.EventSystems.StandaloneInputModule>());
#endif
        }

        [Test]
        public void SetText_ValidPath_UpdatesText()
        {
            var canvasGo = CreateCanvasAndCapture();
            ParseJson(UITools.CreateText(canvasGo, "before", "Txt"));
            var label = canvasGo.transform.Find("Txt").gameObject;

            AssertSuccess(UITools.SetText(label, "after"));
            Assert.AreEqual("after", LabelText(label.transform));
        }

        [Test]
        public async Task SetText_NoTextComponent_ReturnsNotFound()
        {
            var go = Spawn("plain", _root.transform);
            var result = await InvokeAsync(
                typeof(UITools).GetMethod(nameof(UITools.SetText)),
                new { textComponentPath = PathOf(go), text = "x" });
            AssertError(result, "NotFound");
        }

        [Test]
        public void SetImageColor_AppliesColor()
        {
            var canvasGo = CreateCanvasAndCapture();
            ParseJson(UITools.CreateImage(canvasGo, "Img"));
            var image = canvasGo.transform.Find("Img").GetComponent<Image>();

            AssertSuccess(UITools.SetImageColor(image, 1f, 0f, 0f, 1f));
            Assert.AreEqual(1f, image.color.r, 0.0001f);
        }

        [Test]
        public void CreateLayoutGroup_Vertical_AddsVerticalLayoutGroup()
        {
            var canvasGo = CreateCanvasAndCapture();
            AssertSuccess(UITools.CreateLayoutGroup(canvasGo, "Vertical"));
            Assert.IsNotNull(canvasGo.GetComponent<VerticalLayoutGroup>());
        }

        [Test]
        public void CreateLayoutGroup_BadType_ReturnsInvalidArgument()
        {
            var canvasGo = CreateCanvasAndCapture();
            AssertError(UITools.CreateLayoutGroup(canvasGo, "Diagonal"), "InvalidArgument");
        }

        [Test]
        public void GetCanvasInfo_ReturnsArrayContainingOurCanvas()
        {
            var canvasGo = CreateCanvasAndCapture();
            var arr = ParseJsonArray(UITools.GetCanvasInfo());

            bool foundCanvas = false;
            foreach (var item in arr)
                if (item["name"].Value<string>() == canvasGo.name) { foundCanvas = true; break; }
            Assert.IsTrue(foundCanvas);
        }

        // Screen space geometry

        [Test]
        public void GetScreenRect_PanelUnderCanvas_ReturnsExpectedKeys()
        {
            var rect = CreatePanelRect();

            var info = ParseJson(UITools.GetScreenRect(rect));

            Assert.IsNotNull(info["screenRect"]);
            Assert.IsNotNull(info["screenRect"]["width"]);
            Assert.IsNotNull(info["center"]);
            Assert.IsNotNull(info["isOnScreen"]);
            Assert.IsNotNull(info["screenSize"]);
        }

        [Test]
        public void GetScreenRect_NotUnderCanvas_ReturnsInvalidArgument()
        {
            var go = Spawn("bareRect", _root.transform);
            var rect = go.AddComponent<RectTransform>();

            AssertError(UITools.GetScreenRect(rect), "InvalidArgument");
        }

        [Test]
        public void Raycast_WithCanvasPresent_ReturnsShapeWithoutEventSystem()
        {
            var rect = CreatePanelRect();
            var rectInfo = ParseJson(UITools.GetScreenRect(rect));
            var x = rectInfo["center"]["x"].Value<float>();
            var y = rectInfo["center"]["y"].Value<float>();

            var info = ParseJson(UITools.Raycast(x, y));

            Assert.GreaterOrEqual(info["hitCount"].Value<int>(), 0);
            Assert.IsNotNull(info["hits"]);
            // An EventSystem never runs in edit mode, so it reports as not present.
            Assert.IsFalse(info["eventSystemPresent"].Value<bool>());
        }

        // Through the dispatcher
        // These cover path resolution, which the direct calls above skip.

        [Test]
        public async Task CreateText_ViaDispatcher_WithParentPath_AddsText()
        {
            var canvasGo = CreateCanvasAndCapture();

            var result = await InvokeAsync(
                typeof(UITools).GetMethod(nameof(UITools.CreateText)),
                new { parentPath = PathOf(canvasGo), text = "hello", name = "DispText" });

            AssertSuccess(result);
            Assert.AreEqual("hello", LabelText(canvasGo.transform.Find("DispText")));
        }

        [Test]
        public async Task CreateButton_ViaDispatcher_WithParentPath_AddsButton()
        {
            var canvasGo = CreateCanvasAndCapture();

            var result = await InvokeAsync(
                typeof(UITools).GetMethod(nameof(UITools.CreateButton)),
                new { parentPath = PathOf(canvasGo), text = "Click", name = "DispButton" });

            AssertSuccess(result);
            var btn = canvasGo.transform.Find("DispButton");
            Assert.IsNotNull(btn);
            Assert.IsNotNull(btn.GetComponent<Button>());
            Assert.IsNotNull(btn.GetComponent<Image>());
        }

        [Test]
        public async Task CreateImage_ViaDispatcher_WithParentPath_AddsImage()
        {
            var canvasGo = CreateCanvasAndCapture();

            var result = await InvokeAsync(
                typeof(UITools).GetMethod(nameof(UITools.CreateImage)),
                new { parentPath = PathOf(canvasGo), name = "DispImage" });

            AssertSuccess(result);
            Assert.IsNotNull(canvasGo.transform.Find("DispImage").GetComponent<Image>());
        }

        [Test]
        public async Task CreateInputField_ViaDispatcher_WithParentPath_AddsInputField()
        {
            var canvasGo = CreateCanvasAndCapture();

            var result = await InvokeAsync(
                typeof(UITools).GetMethod(nameof(UITools.CreateInputField)),
                new { parentPath = PathOf(canvasGo), placeholder = "type", name = "DispInput" });

            AssertSuccess(result);
            Assert.IsTrue(HasInputField(canvasGo.transform.Find("DispInput")));
        }

        [Test]
        public async Task CreatePanel_ViaDispatcher_WithParentPath_AddsPanel()
        {
            var canvasGo = CreateCanvasAndCapture();

            var result = await InvokeAsync(
                typeof(UITools).GetMethod(nameof(UITools.CreatePanel)),
                new { parentPath = PathOf(canvasGo), name = "DispPanel" });

            AssertSuccess(result);
            var panel = canvasGo.transform.Find("DispPanel");
            Assert.IsNotNull(panel);
            Assert.IsNotNull(panel.GetComponent<Image>());
        }

        [Test]
        public async Task CreateScrollView_ViaDispatcher_WithParentPath_AddsScrollRect()
        {
            var canvasGo = CreateCanvasAndCapture();

            var result = await InvokeAsync(
                typeof(UITools).GetMethod(nameof(UITools.CreateScrollView)),
                new { parentPath = PathOf(canvasGo), name = "DispScroll" });

            AssertSuccess(result);
            var sv = canvasGo.transform.Find("DispScroll");
            Assert.IsNotNull(sv);
            Assert.IsNotNull(sv.GetComponent<ScrollRect>());
        }

        [Test]
        public async Task SetRectTransform_ViaDispatcher_WithRectTransformPath_AppliesSize()
        {
            var canvasGo = CreateCanvasAndCapture();
            ParseJson(UITools.CreatePanel(canvasGo, "RectPanel"));
            var panel = canvasGo.transform.Find("RectPanel");

            var result = await InvokeAsync(
                typeof(UITools).GetMethod(nameof(UITools.SetRectTransform)),
                new
                {
                    gameObjectPath = PathOf(panel.gameObject),
                    anchoredPosition = new { x = 10f, y = 20f },
                    sizeDelta = new { x = 200f, y = 50f }
                });

            AssertSuccess(result);
            var rt = panel.GetComponent<RectTransform>();
            Assert.AreEqual(new Vector2(10, 20), rt.anchoredPosition);
            Assert.AreEqual(new Vector2(200, 50), rt.sizeDelta);
        }

        [Test]
        public async Task SetText_ViaDispatcher_WithTextComponentPath_UpdatesText()
        {
            var canvasGo = CreateCanvasAndCapture();
            ParseJson(UITools.CreateText(canvasGo, "before", "DispSetText"));
            var textGo = canvasGo.transform.Find("DispSetText").gameObject;

            var result = await InvokeAsync(
                typeof(UITools).GetMethod(nameof(UITools.SetText)),
                new { textComponentPath = PathOf(textGo), text = "after" });

            AssertSuccess(result);
            Assert.AreEqual("after", LabelText(textGo.transform));
        }

        [Test]
        public async Task SetImageColor_ViaDispatcher_WithImagePath_AppliesColor()
        {
            var canvasGo = CreateCanvasAndCapture();
            ParseJson(UITools.CreateImage(canvasGo, "DispColorImg"));
            var imgGo = canvasGo.transform.Find("DispColorImg").gameObject;

            var result = await InvokeAsync(
                typeof(UITools).GetMethod(nameof(UITools.SetImageColor)),
                new { gameObjectPath = PathOf(imgGo), r = 0f, g = 1f, b = 0f, a = 1f });

            AssertSuccess(result);
            Assert.AreEqual(1f, imgGo.GetComponent<Image>().color.g, 0.0001f);
        }

        [Test]
        public async Task CreateLayoutGroup_ViaDispatcher_WithGameObjectPath_AddsLayoutGroup()
        {
            var canvasGo = CreateCanvasAndCapture();

            var result = await InvokeAsync(
                typeof(UITools).GetMethod(nameof(UITools.CreateLayoutGroup)),
                new { gameObjectPath = PathOf(canvasGo), type = "Horizontal" });

            AssertSuccess(result);
            Assert.IsNotNull(canvasGo.GetComponent<HorizontalLayoutGroup>());
        }

        // Selectable state

        (Button a, Button b) CreateTwoButtons()
        {
            var canvasGo = CreateCanvasAndCapture();
            ParseJson(UITools.CreateButton(canvasGo, "A", "ButtonA"));
            ParseJson(UITools.CreateButton(canvasGo, "B", "ButtonB"));
            return (canvasGo.transform.Find("ButtonA").GetComponent<Button>(),
                    canvasGo.transform.Find("ButtonB").GetComponent<Button>());
        }

        [Test]
        public void SetNavigation_Explicit_RoundTrip()
        {
            var (btnA, btnB) = CreateTwoButtons();

            var json = ParseJson(UITools.SetNavigation(btnA, mode: "Explicit",
                selectOnDown: btnB, wrapAround: false));

            Assert.AreEqual(UnityEngine.UI.Navigation.Mode.Explicit, btnA.navigation.mode);
            Assert.AreEqual(btnB, btnA.navigation.selectOnDown);
            Assert.AreEqual("Explicit", json["mode"].Value<string>());
            Assert.AreEqual(PathOf(btnB.gameObject), json["selectOnDown"].Value<string>());
            Assert.IsNull(json["selectOnUp"], "unset target must be omitted from the read-back");
        }

        [Test]
        public void SetNavigation_TargetWithoutMode_AutoExplicit()
        {
            var (btnA, btnB) = CreateTwoButtons();

            AssertSuccess(UITools.SetNavigation(btnA, selectOnUp: btnB));

            Assert.AreEqual(UnityEngine.UI.Navigation.Mode.Explicit, btnA.navigation.mode,
                "passing an explicit target without a mode must switch to Explicit");
            Assert.AreEqual(btnB, btnA.navigation.selectOnUp);
        }

        [Test]
        public void SetNavigation_BadMode_ReturnsInvalidArgument()
        {
            var (btnA, _) = CreateTwoButtons();
            AssertError(UITools.SetNavigation(btnA, mode: "Diagonal"), "InvalidArgument");
        }

        [Test]
        public async Task SetNavigation_ViaDispatcher_MissingTargetPath_ReturnsNotFound()
        {
            var (btnA, _) = CreateTwoButtons();

            var result = await InvokeAsync(
                typeof(UITools).GetMethod(nameof(UITools.SetNavigation)),
                new { selectablePath = PathOf(btnA.gameObject), selectOnUpPath = "no/such/button" });

            AssertError(result, "NotFound");
        }

        [Test]
        public void SetInteractable_False_RoundTrip()
        {
            var (btnA, _) = CreateTwoButtons();

            AssertSuccess(UITools.SetInteractable(btnA, false));
            Assert.IsFalse(btnA.interactable);

            AssertSuccess(UITools.SetInteractable(btnA, true));
            Assert.IsTrue(btnA.interactable);
        }

        [Test]
        public void SetColorBlock_PartialUpdate_PreservesUntouched()
        {
            var (btnA, _) = CreateTwoButtons();
            var highlightedBefore = btnA.colors.highlightedColor;
            var fadeBefore = btnA.colors.fadeDuration;

            AssertSuccess(UITools.SetColorBlock(btnA, normalColor: new Color(1f, 0f, 0f, 1f)));

            Assert.AreEqual(new Color(1f, 0f, 0f, 1f), btnA.colors.normalColor);
            Assert.AreEqual(highlightedBefore, btnA.colors.highlightedColor, "highlightedColor must be untouched");
            Assert.AreEqual(fadeBefore, btnA.colors.fadeDuration, "fadeDuration must be untouched");
        }

        [Test]
        public void SetColorBlock_NothingToSet_ReturnsInvalidArgument()
        {
            var (btnA, _) = CreateTwoButtons();
            AssertError(UITools.SetColorBlock(btnA), "InvalidArgument");
        }

        [Test]
        public void SetColorBlock_BadTransition_ReturnsInvalidArgument()
        {
            var (btnA, _) = CreateTwoButtons();
            AssertError(UITools.SetColorBlock(btnA, transition: "Wobble"), "InvalidArgument");
        }

        [Test]
        public void SetFirstSelected_RoundTrip()
        {
            var (btnA, _) = CreateTwoButtons();

            var json = ParseJson(UITools.SetFirstSelected(btnA.gameObject));

            var es = GameObject.Find("EventSystem");
            Assert.IsNotNull(es, "canvas creation provides an EventSystem");
            Assert.AreEqual(btnA.gameObject,
                es.GetComponent<UnityEngine.EventSystems.EventSystem>().firstSelectedGameObject);
            Assert.AreEqual(PathOf(btnA.gameObject), json["firstSelected"].Value<string>());
        }

        [Test]
        public void SetFirstSelected_NoEventSystem_ReturnsConflict()
        {
            if (_eventSystemBefore != null)
                Assert.Ignore("scene already had an EventSystem — the no-EventSystem case can't be staged");

            var (btnA, _) = CreateTwoButtons();
            // Remove the canvas's EventSystem so the Conflict path is reachable.
            var es = GameObject.Find("EventSystem");
            if (es != null) Object.DestroyImmediate(es);

            AssertError(UITools.SetFirstSelected(btnA.gameObject), "Conflict");
        }

        [Test]
        public void GetSelectable_ReturnsNavigationAndColors()
        {
            var (btnA, btnB) = CreateTwoButtons();
            AssertSuccess(UITools.SetNavigation(btnA, selectOnRight: btnB));

            var json = ParseJson(UITools.GetSelectable(btnA));

            Assert.AreEqual("Button", json["type"].Value<string>());
            Assert.IsTrue(json["interactable"].Value<bool>());
            Assert.AreEqual("Explicit", json["navigation"]["mode"].Value<string>());
            Assert.AreEqual(PathOf(btnB.gameObject), json["navigation"]["selectOnRight"].Value<string>());
            Assert.IsNotNull(json["colors"]["normalColor"]["r"]);
            Assert.IsNotNull(json["colors"]["disabledColor"]);
            Assert.IsNotNull(json["colors"]["colorMultiplier"]);
        }

        [Test]
        public void CreatingUiOutsideACanvasIsRefused()
        {
            var parent = Spawn("NotACanvas", _root.transform);

            AssertError(UITools.CreateImage(parent));
            Assert.AreEqual(0, parent.transform.childCount, "an element was created where it can never render");
        }

        // Labels use TextMeshPro when it is available

        // TMP counts only once its Essential Resources are imported, since without them its text renders nothing.
        static System.Type UsableTmp(string typeName) =>
            TextMeshProTools.EssentialsMissing(Resources.Load("TMP Settings")) == null ? ToolHelpers.FindType(typeName) : null;

        [Test]
        public void LabelsAreTextMeshProWhenItIsAvailable()
        {
            var canvasGo = CreateCanvasAndCapture();
            AssertSuccess(UITools.CreateText(canvasGo, "hi", "TmpText"));
            AssertSuccess(UITools.CreateButton(canvasGo, "Go", "TmpButton"));
            AssertSuccess(UITools.CreateInputField(canvasGo, "type here", "TmpInput"));

            var tmpText = UsableTmp("TMPro.TextMeshProUGUI");
            if (tmpText == null)
            {
                Assert.IsNotNull(canvasGo.transform.Find("TmpText").GetComponent<Text>());
                Assert.IsNotNull(canvasGo.transform.Find("TmpButton").GetComponentInChildren<Text>());
                Assert.IsNotNull(canvasGo.transform.Find("TmpInput").GetComponent<InputField>());
                return;
            }
            Assert.IsNotNull(canvasGo.transform.Find("TmpText").GetComponent(tmpText), "ui_create_text made legacy Text although TextMeshPro is available");
            Assert.IsNotNull(canvasGo.transform.Find("TmpButton").GetComponentInChildren(tmpText), "the button label is legacy Text");
            Assert.IsNotNull(canvasGo.transform.Find("TmpInput").GetComponent(ToolHelpers.FindType("TMPro.TMP_InputField")), "the input field is legacy");
        }

        [Test]
        public async Task SetTextWritesATextMeshProLabel()
        {
            var tmpText = UsableTmp("TMPro.TextMeshProUGUI");
            if (tmpText == null) Assert.Ignore("TextMeshPro is not usable in this project");
            var canvasGo = CreateCanvasAndCapture();
            var label = new GameObject("TmpLabel", typeof(RectTransform));
            label.transform.SetParent(canvasGo.transform, false);
            var component = label.AddComponent(tmpText);

            var result = await InvokeAsync(typeof(UITools).GetMethod(nameof(UITools.SetText)),
                new JObject { ["textComponentPath"] = PathOf(label), ["text"] = "after" });

            AssertSuccess(result);
            Assert.AreEqual("after", tmpText.GetProperty("text").GetValue(component));
        }
    }
}
