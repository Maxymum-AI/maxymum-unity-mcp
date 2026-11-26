// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Maxymum.Mcp.Editor.Unity;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    [McpToolGroup("UI")]
    [AutoStaticsCleanup]
    internal static partial class UITools
    {
        private static Font GetDefaultFont()
        {
            return Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf")
                ?? Resources.GetBuiltinResource<Font>("Arial.ttf")
                ?? Font.CreateDynamicFontFromOSFont("Arial", 14);
        }

        [McpTool("Create a Canvas with an EventSystem (if none exists).", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object CreateCanvas(
            [McpDescription("'ScreenSpaceOverlay', 'ScreenSpaceCamera', or 'WorldSpace'")] string renderMode = "ScreenSpaceOverlay")
        {
            var canvasGo = new GameObject("Canvas");
            var canvas = canvasGo.AddComponent<Canvas>();
            canvasGo.AddComponent<CanvasScaler>();
            canvasGo.AddComponent<GraphicRaycaster>();

            switch (renderMode.ToLower())
            {
                case "screenspacecamera":
                    canvas.renderMode = RenderMode.ScreenSpaceCamera;
                    break;
                case "worldspace":
                    canvas.renderMode = RenderMode.WorldSpace;
                    break;
                default:
                    canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                    break;
            }

            Undo.RegisterCreatedObjectUndo(canvasGo, "Create Canvas");

            string inputModule = null;
            // FindFirstObjectByType is deprecated on 6000.5, and only existence matters here.
            if (UnityEngine.Object.FindAnyObjectByType<EventSystem>() == null)
            {
                var eventSystemGo = new GameObject("EventSystem");
                eventSystemGo.AddComponent<EventSystem>();
                inputModule = AddInputModule(eventSystemGo);
                Undo.RegisterCreatedObjectUndo(eventSystemGo, "Create EventSystem");
            }

            var info = ToolHelpers.SerializeGameObjectInfo(canvasGo);
            if (inputModule != null) info["inputModule"] = inputModule;
            return info;
        }

        /// <summary>Add the input module that matches the project's Active Input Handling.</summary>
        /// <remarks>StandaloneInputModule gets no input when the legacy Input Manager is off. With Both active this picks InputSystemUIInputModule, as Unity's UI menu does. The type is found by reflection because this assembly does not reference Unity.InputSystem.</remarks>
        static string AddInputModule(GameObject eventSystemGo)
        {
#if ENABLE_INPUT_SYSTEM
            var inputModuleType = FindInputSystemUIModuleType();
            if (inputModuleType != null)
            {
                eventSystemGo.AddComponent(inputModuleType);
                return inputModuleType.Name;
            }
            // The define is set but the type is missing. A legacy module beats none.
            eventSystemGo.AddComponent<StandaloneInputModule>();
            return nameof(StandaloneInputModule);
#else
            eventSystemGo.AddComponent<StandaloneInputModule>();
            return nameof(StandaloneInputModule);
#endif
        }

#if ENABLE_INPUT_SYSTEM
        static System.Type FindInputSystemUIModuleType()
        {
            foreach (var assembly in LoadedAssemblies.All())
            {
                var type = assembly.GetType("UnityEngine.InputSystem.UI.InputSystemUIInputModule");
                if (type != null) return type;
            }
            return null;
        }
#endif

        // Labels
        // TextMeshPro is usable only when its types load and its Essential Resources are imported. TMP text made without Essentials has no font and renders nothing. It is reached by reflection because TextMeshPro is optional.
        private static Type UsableTmpType(string typeName)
        {
            var type = ToolHelpers.FindType(typeName);
            if (type == null) return null;
            return TextMeshProTools.EssentialsMissing(Resources.Load("TMP Settings")) == null ? type : null;
        }

        private static void SetMember(Component component, string name, object value)
        {
            var p = component.GetType().GetProperty(name);
            if (p == null || !p.CanWrite) return;
            if (value is string s && p.PropertyType.IsEnum) value = Enum.Parse(p.PropertyType, s);
            p.SetValue(component, value);
        }

        /// <summary>Add a TextMeshProUGUI label to <paramref name="go"/>, or a legacy Text when TextMeshPro is not usable.</summary>
        private static Component AddLabel(GameObject go, string text, Color color, float fontSize, bool center, bool italic, out bool isTmp)
        {
            var tmp = UsableTmpType("TMPro.TextMeshProUGUI");
            isTmp = tmp != null;
            if (isTmp)
            {
                // TMP sets these Canvas shader channels on first draw outside Undo, so set them in this undo step.
                var canvas = go.GetComponentInParent<Canvas>(true);
                var channels = AdditionalCanvasShaderChannels.TexCoord1 | AdditionalCanvasShaderChannels.Normal | AdditionalCanvasShaderChannels.Tangent;
                if (canvas != null && (canvas.additionalShaderChannels & channels) != channels)
                {
                    Undo.RecordObject(canvas, "Enable TextMeshPro canvas channels");
                    canvas.additionalShaderChannels |= channels;
                }
                var label = go.AddComponent(tmp);
                SetMember(label, "text", text ?? "");
                SetMember(label, "color", color);
                SetMember(label, "fontSize", fontSize);
                if (center) SetMember(label, "alignment", "Center");
                if (italic) SetMember(label, "fontStyle", "Italic");
                return label;
            }
            var legacy = go.AddComponent<Text>();
            legacy.text = text ?? "";
            legacy.color = color;
            legacy.font = GetDefaultFont();
            if (center) legacy.alignment = TextAnchor.MiddleCenter;
            if (italic) legacy.fontStyle = FontStyle.Italic;
            return legacy;
        }

        private static void Stretch(RectTransform rect, Vector2 offsetMin, Vector2 offsetMax)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.sizeDelta = Vector2.zero;
            rect.offsetMin = offsetMin;
            rect.offsetMax = offsetMax;
        }

        // GetBuiltinExtraResource throws when this Unity version lacks the sprite.
        private static Sprite BuiltinSprite(string path)
        {
            try { return AssetDatabase.GetBuiltinExtraResource<Sprite>(path); }
            catch (Exception) { return null; }
        }

        private static JObject WithLabelKind(GameObject go, bool isTmp)
        {
            var info = ToolHelpers.SerializeGameObjectInfo(go);
            info["textComponent"] = isTmp ? "TextMeshProUGUI" : "Text (legacy)";
            if (!isTmp)
                info["note"] = ToolHelpers.FindType("TMPro.TextMeshProUGUI") == null
                    ? "TextMeshPro is not installed, so legacy uGUI Text was used."
                    : "TextMeshPro's Essential Resources are not imported, so legacy uGUI Text was used (TMP text would render nothing).";
            return info;
        }

        // uGUI renders only under a Canvas. Created anywhere else, the element is invisible.
        private static McpToolResult RequireCanvas(GameObject parent)
        {
            if (parent != null && parent.GetComponentInParent<Canvas>(true) != null) return null;
            return ToolError.InvalidArgument($"'{(parent != null ? parent.name : "null")}' is not under a Canvas, so UI created there never renders",
                hint: "create one with ui_create_canvas and pass it (or an object under it) as parent. Nothing was created.");
        }

        [McpTool("Create a UI text element under a parent: TextMeshProUGUI when TextMeshPro is available (installed, Essentials imported), legacy uGUI Text otherwise; textComponent in the result says which.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object CreateText(
            [McpDescription("Parent path (must be under a Canvas)")] GameObject parent,
            [McpDescription("Text content")] string text,
            [McpDescription("GameObject name")] string name = "Text")
        {
            var noCanvas = RequireCanvas(parent);
            if (noCanvas != null) return noCanvas;
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent.transform, false);
            AddLabel(go, text, Color.black, 24f, center: false, italic: false, out var isTmp);

            var rect = go.GetComponent<RectTransform>();
            rect.sizeDelta = new Vector2(160, 30);

            Undo.RegisterCreatedObjectUndo(go, "Create UI Text");
            return WithLabelKind(go, isTmp);
        }

        [McpTool("Create a UI Button with a label under a parent, with Unity's default button sprite. The label is TextMeshProUGUI when TextMeshPro is available, legacy Text otherwise.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object CreateButton(
            [McpDescription("Parent hierarchy path")] GameObject parent,
            [McpDescription("Button label")] string text,
            [McpDescription("GameObject name")] string name = "Button")
        {
            var noCanvas = RequireCanvas(parent);
            if (noCanvas != null) return noCanvas;
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent.transform, false);
            var image = go.AddComponent<Image>();
            image.color = Color.white;
            // Unity's own Button uses this sliced sprite.
            var sprite = BuiltinSprite("UI/Skin/UISprite.psd");
            if (sprite != null) { image.sprite = sprite; image.type = Image.Type.Sliced; }
            go.AddComponent<Button>();

            var rect = go.GetComponent<RectTransform>();
            rect.sizeDelta = new Vector2(160, 30);

            var textGo = new GameObject("Text", typeof(RectTransform));
            textGo.transform.SetParent(go.transform, false);
            AddLabel(textGo, text, new Color(0.196f, 0.196f, 0.196f), 24f, center: true, italic: false, out var isTmp);
            Stretch(textGo.GetComponent<RectTransform>(), Vector2.zero, Vector2.zero);

            Undo.RegisterCreatedObjectUndo(go, "Create UI Button");
            return WithLabelKind(go, isTmp);
        }

        [McpTool("Create a UI Image under a parent.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object CreateImage(
            [McpDescription("Parent hierarchy path")] GameObject parent,
            [McpDescription("GameObject name")] string name = "Image",
            [McpDescription("Sprite asset path")] Sprite sprite = null)
        {
            var noCanvas = RequireCanvas(parent);
            if (noCanvas != null) return noCanvas;
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent.transform, false);
            var image = go.AddComponent<Image>();

            var rect = go.GetComponent<RectTransform>();
            rect.sizeDelta = new Vector2(100, 100);

            if (sprite != null)
                image.sprite = sprite;

            Undo.RegisterCreatedObjectUndo(go, "Create UI Image");
            return ToolHelpers.SerializeGameObjectInfo(go);
        }

        [McpTool("Create a UI input field under a parent: TMP_InputField when TextMeshPro is available, legacy InputField otherwise; textComponent in the result says which.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object CreateInputField(
            [McpDescription("Parent hierarchy path")] GameObject parent,
            [McpDescription("Placeholder text")] string placeholder = "Enter text...",
            [McpDescription("GameObject name")] string name = "InputField")
        {
            var noCanvas = RequireCanvas(parent);
            if (noCanvas != null) return noCanvas;
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent.transform, false);
            var image = go.AddComponent<Image>();
            image.color = Color.white;
            var background = BuiltinSprite("UI/Skin/InputFieldBackground.psd");
            if (background != null) { image.sprite = background; image.type = Image.Type.Sliced; }
            go.GetComponent<RectTransform>().sizeDelta = new Vector2(160, 30);

            var tmpInputType = UsableTmpType("TMPro.TMP_InputField");
            if (tmpInputType != null && UsableTmpType("TMPro.TextMeshProUGUI") != null)
            {
                // Match TMP's own layout, a masked Text Area holding the placeholder and the text.
                var input = go.AddComponent(tmpInputType);
                var area = new GameObject("Text Area", typeof(RectTransform), typeof(RectMask2D));
                area.transform.SetParent(go.transform, false);
                Stretch(area.GetComponent<RectTransform>(), new Vector2(10, 6), new Vector2(-10, -7));

                var placeholderGo = new GameObject("Placeholder", typeof(RectTransform));
                placeholderGo.transform.SetParent(area.transform, false);
                var placeholderLabel = AddLabel(placeholderGo, placeholder, new Color(0, 0, 0, 0.5f), 14f, center: false, italic: true, out _);
                Stretch(placeholderGo.GetComponent<RectTransform>(), Vector2.zero, Vector2.zero);

                var textGo = new GameObject("Text", typeof(RectTransform));
                textGo.transform.SetParent(area.transform, false);
                var textLabel = AddLabel(textGo, "", Color.black, 14f, center: false, italic: false, out _);
                Stretch(textGo.GetComponent<RectTransform>(), Vector2.zero, Vector2.zero);

                SetMember(input, "textViewport", area.GetComponent<RectTransform>());
                SetMember(input, "textComponent", textLabel);
                SetMember(input, "placeholder", placeholderLabel);

                Undo.RegisterCreatedObjectUndo(go, "Create UI InputField");
                return WithLabelKind(go, isTmp: true);
            }

            var legacyInput = go.AddComponent<InputField>();
            var legacyTextGo = new GameObject("Text", typeof(RectTransform));
            legacyTextGo.transform.SetParent(go.transform, false);
            var legacyText = (Text)AddLabel(legacyTextGo, "", Color.black, 14f, center: false, italic: false, out _);
            legacyText.supportRichText = false;
            Stretch(legacyTextGo.GetComponent<RectTransform>(), new Vector2(10, 6), new Vector2(-10, -7));
            legacyInput.textComponent = legacyText;

            var legacyPlaceholderGo = new GameObject("Placeholder", typeof(RectTransform));
            legacyPlaceholderGo.transform.SetParent(go.transform, false);
            var legacyPlaceholder = (Text)AddLabel(legacyPlaceholderGo, placeholder, new Color(0, 0, 0, 0.5f), 14f, center: false, italic: true, out _);
            Stretch(legacyPlaceholderGo.GetComponent<RectTransform>(), new Vector2(10, 6), new Vector2(-10, -7));
            legacyInput.placeholder = legacyPlaceholder;

            Undo.RegisterCreatedObjectUndo(go, "Create UI InputField");
            return WithLabelKind(go, isTmp: false);
        }

        [McpTool("Create a UI Panel (Image with background color) under a parent.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object CreatePanel(
            [McpDescription("Parent hierarchy path")] GameObject parent,
            [McpDescription("Panel name")] string name = "Panel")
        {
            var noCanvas = RequireCanvas(parent);
            if (noCanvas != null) return noCanvas;
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent.transform, false);
            var image = go.AddComponent<Image>();
            image.color = new Color(1, 1, 1, 0.4f);

            var rect = go.GetComponent<RectTransform>();
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.sizeDelta = Vector2.zero;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;

            Undo.RegisterCreatedObjectUndo(go, "Create UI Panel");
            return ToolHelpers.SerializeGameObjectInfo(go);
        }

        [McpTool("Create a ScrollView under a parent.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object CreateScrollView(
            [McpDescription("Parent hierarchy path")] GameObject parent,
            [McpDescription("ScrollView name")] string name = "ScrollView")
        {
            var noCanvas = RequireCanvas(parent);
            if (noCanvas != null) return noCanvas;
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent.transform, false);
            var image = go.AddComponent<Image>();
            image.color = new Color(1, 1, 1, 0.4f);
            var scrollRect = go.AddComponent<ScrollRect>();

            var rect = go.GetComponent<RectTransform>();
            rect.sizeDelta = new Vector2(200, 200);

            var viewportGo = new GameObject("Viewport", typeof(RectTransform));
            viewportGo.transform.SetParent(go.transform, false);
            viewportGo.AddComponent<Image>();
            viewportGo.AddComponent<Mask>().showMaskGraphic = false;
            var viewRect = viewportGo.GetComponent<RectTransform>();
            viewRect.anchorMin = Vector2.zero;
            viewRect.anchorMax = Vector2.one;
            viewRect.sizeDelta = Vector2.zero;
            viewRect.offsetMin = Vector2.zero;
            viewRect.offsetMax = Vector2.zero;

            var contentGo = new GameObject("Content", typeof(RectTransform));
            contentGo.transform.SetParent(viewportGo.transform, false);
            var contentRect = contentGo.GetComponent<RectTransform>();
            contentRect.anchorMin = new Vector2(0, 1);
            contentRect.anchorMax = Vector2.one;
            contentRect.sizeDelta = new Vector2(0, 300);
            contentRect.pivot = new Vector2(0.5f, 1);

            scrollRect.content = contentRect;
            scrollRect.viewport = viewRect;

            Undo.RegisterCreatedObjectUndo(go, "Create ScrollView");
            return ToolHelpers.SerializeGameObjectInfo(go);
        }

        // [AutoStaticsCleanup]'s generator mangles an indexed dictionary initializer, so a method builds this one.
        static System.Collections.Generic.Dictionary<string, (Vector2 min, Vector2 max, Vector2 pivot)> s_anchorPresets =
            BuildAnchorPresets();

        static System.Collections.Generic.Dictionary<string, (Vector2 min, Vector2 max, Vector2 pivot)> BuildAnchorPresets() =>
            new System.Collections.Generic.Dictionary<string, (Vector2, Vector2, Vector2)>(System.StringComparer.OrdinalIgnoreCase)
            {
                ["TopLeft"]           = (new Vector2(0, 1),     new Vector2(0, 1),     new Vector2(0, 1)),
                ["TopCenter"]         = (new Vector2(0.5f, 1),  new Vector2(0.5f, 1),  new Vector2(0.5f, 1)),
                ["TopRight"]          = (new Vector2(1, 1),     new Vector2(1, 1),     new Vector2(1, 1)),
                ["MiddleLeft"]        = (new Vector2(0, 0.5f),  new Vector2(0, 0.5f),  new Vector2(0, 0.5f)),
                ["Center"]            = (new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f)),
                ["MiddleRight"]       = (new Vector2(1, 0.5f),  new Vector2(1, 0.5f),  new Vector2(1, 0.5f)),
                ["BottomLeft"]        = (new Vector2(0, 0),     new Vector2(0, 0),     new Vector2(0, 0)),
                ["BottomCenter"]      = (new Vector2(0.5f, 0),  new Vector2(0.5f, 0),  new Vector2(0.5f, 0)),
                ["BottomRight"]       = (new Vector2(1, 0),     new Vector2(1, 0),     new Vector2(1, 0)),
                ["StretchAll"]        = (new Vector2(0, 0),     new Vector2(1, 1),     new Vector2(0.5f, 0.5f)),
                ["StretchHorizontal"] = (new Vector2(0, 0.5f),  new Vector2(1, 0.5f),  new Vector2(0.5f, 0.5f)),
                ["StretchVertical"]   = (new Vector2(0.5f, 0),  new Vector2(0.5f, 1),  new Vector2(0.5f, 0.5f)),
            };

        [McpTool("Set RectTransform properties on a UI element. Omit a field to leave it unchanged. preset applies anchorMin/anchorMax/pivot (Stretch presets also zero the offsets); explicit fields override the preset.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetRectTransform(
            RectTransform rectTransform,
            [McpDescription("Anchor preset: 'TopLeft','TopCenter','TopRight','MiddleLeft','Center','MiddleRight','BottomLeft','BottomCenter','BottomRight','StretchAll','StretchHorizontal','StretchVertical'")] string preset = null,
            [McpDescription("Position offset from anchor {x,y}")] Vector2? anchoredPosition = null,
            [McpDescription("Width/height in px {x,y} (ignored on stretched axes)")] Vector2? sizeDelta = null,
            [McpDescription("Anchor min {x,y}, 0-1")] Vector2? anchorMin = null,
            [McpDescription("Anchor max {x,y}, 0-1")] Vector2? anchorMax = null,
            [McpDescription("Pivot {x,y}, 0-1")] Vector2? pivot = null,
            [McpDescription("Offset of lower-left corner from anchor min {x,y}")] Vector2? offsetMin = null,
            [McpDescription("Offset of upper-right corner from anchor max {x,y}")] Vector2? offsetMax = null)
        {
            if (preset == null && anchoredPosition == null && sizeDelta == null && anchorMin == null &&
                anchorMax == null && pivot == null && offsetMin == null && offsetMax == null)
            {
                return ToolError.InvalidArgument("Nothing to set",
                    hint: "pass a preset or at least one RectTransform field");
            }

            (Vector2 min, Vector2 max, Vector2 pivot) presetValues = default;
            var hasPreset = preset != null;
            if (hasPreset && !s_anchorPresets.TryGetValue(preset, out presetValues))
                return ToolError.InvalidArgument("preset", preset, allowed: s_anchorPresets.Keys);

            Undo.RecordObject(rectTransform, "Set RectTransform");

            if (hasPreset)
            {
                rectTransform.anchorMin = presetValues.min;
                rectTransform.anchorMax = presetValues.max;
                rectTransform.pivot = presetValues.pivot;
                if (preset.StartsWith("Stretch", System.StringComparison.OrdinalIgnoreCase))
                {
                    rectTransform.offsetMin = Vector2.zero;
                    rectTransform.offsetMax = Vector2.zero;
                }
            }

            if (anchorMin.HasValue) rectTransform.anchorMin = anchorMin.Value;
            if (anchorMax.HasValue) rectTransform.anchorMax = anchorMax.Value;
            if (pivot.HasValue) rectTransform.pivot = pivot.Value;
            if (anchoredPosition.HasValue) rectTransform.anchoredPosition = anchoredPosition.Value;
            if (sizeDelta.HasValue) rectTransform.sizeDelta = sizeDelta.Value;
            if (offsetMin.HasValue) rectTransform.offsetMin = offsetMin.Value;
            if (offsetMax.HasValue) rectTransform.offsetMax = offsetMax.Value;

            return new
            {
                anchoredPosition = ToolHelpers.SerializeVector2(rectTransform.anchoredPosition),
                sizeDelta = ToolHelpers.SerializeVector2(rectTransform.sizeDelta),
                anchorMin = ToolHelpers.SerializeVector2(rectTransform.anchorMin),
                anchorMax = ToolHelpers.SerializeVector2(rectTransform.anchorMax),
                pivot = ToolHelpers.SerializeVector2(rectTransform.pivot),
                offsetMin = ToolHelpers.SerializeVector2(rectTransform.offsetMin),
                offsetMax = ToolHelpers.SerializeVector2(rectTransform.offsetMax)
            };
        }

        [McpTool("Get a UI element's on-screen rect and center in Unity screen space (origin BOTTOM-LEFT — flip Y vs a top-left screenshot). Coords feed straight into play_click / play_click_element. Works in edit and play mode.")]
        public static object GetScreenRect(RectTransform rectTransform)
        {
            if (!UiGeometry.TryGetScreenRect(rectTransform, out var screenRect, out var canvas, out var eventCamera, out var error))
                return ToolError.InvalidArgument(error,
                    hint: "UI elements must live under a Canvas (ui_create_canvas)");

            var screenSize = UiGeometry.ScreenSizeFor(canvas, eventCamera);
            var center = screenRect.center;
            var isOnScreen = screenRect.xMax > 0 && screenRect.yMax > 0
                && screenRect.xMin < screenSize.x && screenRect.yMin < screenSize.y;

            return new
            {
                screenRect = UiGeometry.SerializeRect(screenRect),
                center = new { x = center.x, y = center.y },
                isOnScreen,
                canvasRenderMode = canvas.renderMode,
                canvas = ToolHelpers.GameObjectToPath(canvas.gameObject),
                screenSize = new { width = screenSize.x, height = screenSize.y },
                activeInHierarchy = rectTransform.gameObject.activeInHierarchy
            };
        }

        [McpTool("Raycast the uGUI event system at screen coords (bottom-left origin) and list every element hit, topmost first — diagnoses 'my click hit the invisible panel'. Edit mode falls back to direct GraphicRaycaster enumeration.")]
        public static object Raycast(
            [McpDescription("Screen X in pixels (0 = left)")] float x,
            [McpDescription("Screen Y in pixels (0 = bottom)")] float y)
        {
            if (ObjectFindCompat.All<UnityEngine.EventSystems.BaseRaycaster>(FindObjectsInactive.Exclude).Length == 0)
            {
                return ToolError.Conflict("No GraphicRaycaster in any loaded scene",
                    hint: "add a Canvas (ui_create_canvas) — UI raycasting needs a GraphicRaycaster");
            }

            var results = UiGeometry.RaycastAt(new Vector2(x, y), out var usedEventSystem);
            return new
            {
                hitCount = results.Count,
                usedEventSystem,
                // Without an EventSystem the hits still receive no runtime clicks.
                eventSystemPresent = EventSystem.current != null,
                hits = results.Select((result, index) =>
                {
                    var graphic = result.gameObject.GetComponent<Graphic>();
                    var interesting = result.gameObject.GetComponents<Component>()
                        .Where(c => c is Graphic || c is Selectable)
                        .Select(c => c.GetType().Name)
                        .ToArray();
                    return new
                    {
                        path = ToolHelpers.GameObjectToPath(result.gameObject),
                        componentTypes = interesting,
                        raycastTarget = graphic != null ? (bool?)graphic.raycastTarget : null,
                        blocksFirst = index == 0,
                        sortingOrder = result.sortingOrder,
                        distance = result.distance
                    };
                }).ToList()
            };
        }

        [McpTool("Set the text of a UI label: a legacy uGUI Text or a TextMeshPro text on the GameObject.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetText(
            [McpDescription("GameObject holding the Text or TextMeshPro label")] GameObject textComponent,
            [McpDescription("Text content")] string text)
        {
            var label = (Component)textComponent.GetComponent<Text>()
                ?? textComponent.GetComponents<Component>().FirstOrDefault(c => c != null && IsTmpText(c.GetType()));
            if (label == null)
                return ToolError.MissingComponent("Text or TextMeshPro", ToolHelpers.GameObjectToPath(textComponent),
                    hint: $"Pass a label made by {ToolName.Of(typeof(UITools), nameof(UITools.CreateText))}, or another object with a Text or TextMeshPro component.");
            Undo.RecordObject(label, "Set text");
            if (label is Text legacy) legacy.text = text;
            else SetMember(label, "text", text ?? "");
            return $"Set text: {text}";
        }

        private static bool IsTmpText(Type type)
        {
            for (var t = type; t != null; t = t.BaseType)
                if (t.FullName == "TMPro.TMP_Text") return true;
            return false;
        }

        [McpTool("Set color of a UI Image component.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static string SetImageColor(
            Image image,
            [McpDescription("Red (0-1)")] [McpRange(0f, 1f)] float r,
            [McpDescription("Green (0-1)")] [McpRange(0f, 1f)] float g,
            [McpDescription("Blue (0-1)")] [McpRange(0f, 1f)] float b,
            [McpDescription("Alpha (0-1)")] [McpRange(0f, 1f)] float a = 1f)
        {
            Undo.RecordObject(image, "Set image color");
            image.color = new Color(r, g, b, a);
            return $"Set image color to ({r}, {g}, {b}, {a})";
        }

        [McpTool("Add a layout group component to a GameObject.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object CreateLayoutGroup(
            GameObject gameObject,
            [McpDescription("'Horizontal', 'Vertical', or 'Grid'")] string type)
        {
            switch (type.ToLower())
            {
                case "horizontal":
                    Undo.AddComponent<HorizontalLayoutGroup>(gameObject);
                    break;
                case "vertical":
                    Undo.AddComponent<VerticalLayoutGroup>(gameObject);
                    break;
                case "grid":
                    Undo.AddComponent<GridLayoutGroup>(gameObject);
                    break;
                default:
                    return ToolError.InvalidArgument("type", type,
                        allowed: new[] { "Horizontal", "Vertical", "Grid" });
            }

            return $"Added {type}LayoutGroup to {gameObject.name}";
        }

        [McpTool("Get info about all Canvas components in the scene.")]
        public static object GetCanvasInfo()
        {
            var canvases = ObjectFindCompat.All<Canvas>();
            return canvases.Select(canvas => new
            {
                name = canvas.gameObject.name,
                path = ToolHelpers.GameObjectToPath(canvas.gameObject),
                renderMode = canvas.renderMode,
                sortingOrder = canvas.sortingOrder,
                sortingLayerName = canvas.sortingLayerName,
                worldCamera = canvas.worldCamera != null ? canvas.worldCamera.name : "null",
                scaleFactor = canvas.scaleFactor,
                childCount = canvas.transform.childCount
            }).ToArray();
        }

        // Selectable state

        [McpTool("Set uGUI navigation on a Selectable. Passing any explicit target without mode auto-sets mode='Explicit'. Omit field to leave unchanged.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetNavigation(
            Selectable selectable,
            [McpDescription("'None', 'Horizontal', 'Vertical', 'Automatic', 'Explicit'")] string mode = null,
            Selectable selectOnUp = null,
            Selectable selectOnDown = null,
            Selectable selectOnLeft = null,
            Selectable selectOnRight = null,
            [McpDescription("Wrap around at edges (Horizontal/Vertical modes)")] bool? wrapAround = null)
        {
            var nav = selectable.navigation;
            if (mode != null)
            {
                if (!System.Enum.TryParse<Navigation.Mode>(mode, ignoreCase: true, result: out var m))
                    return ToolError.InvalidArgument("mode", mode,
                        allowed: System.Enum.GetNames(typeof(Navigation.Mode)));
                nav.mode = m;
            }
            else if (selectOnUp != null || selectOnDown != null || selectOnLeft != null || selectOnRight != null)
            {
                // Explicit targets work only in Explicit mode.
                nav.mode = Navigation.Mode.Explicit;
            }
            if (selectOnUp != null) nav.selectOnUp = selectOnUp;
            if (selectOnDown != null) nav.selectOnDown = selectOnDown;
            if (selectOnLeft != null) nav.selectOnLeft = selectOnLeft;
            if (selectOnRight != null) nav.selectOnRight = selectOnRight;
            if (wrapAround.HasValue) nav.wrapAround = wrapAround.Value;

            Undo.RecordObject(selectable, "Set navigation");
            selectable.navigation = nav;
            EditorUtility.SetDirty(selectable);

            return new
            {
                path = ToolHelpers.GameObjectToPath(selectable.gameObject),
                mode = selectable.navigation.mode,
                selectOnUp = SelectablePathOrNull(selectable.navigation.selectOnUp),
                selectOnDown = SelectablePathOrNull(selectable.navigation.selectOnDown),
                selectOnLeft = SelectablePathOrNull(selectable.navigation.selectOnLeft),
                selectOnRight = SelectablePathOrNull(selectable.navigation.selectOnRight),
                wrapAround = selectable.navigation.wrapAround
            };
        }

        [McpTool("Enable/disable interaction on a Selectable (Button, Toggle, Slider, InputField, ...).",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static string SetInteractable(
            Selectable selectable,
            [McpDescription("Whether the element accepts input")] bool interactable)
        {
            Undo.RecordObject(selectable, "Set interactable");
            selectable.interactable = interactable;
            EditorUtility.SetDirty(selectable);
            return $"Set interactable={interactable} on '{ToolHelpers.GameObjectToPath(selectable.gameObject)}'";
        }

        [McpTool("Set a Selectable's transition and ColorBlock tint colors. Omit field to leave unchanged.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetColorBlock(
            Selectable selectable,
            [McpDescription("'None', 'ColorTint', 'SpriteSwap', 'Animation'")] string transition = null,
            [McpDescription("Normal color {r,g,b,a}")] Color? normalColor = null,
            [McpDescription("Highlighted (hover) color {r,g,b,a}")] Color? highlightedColor = null,
            [McpDescription("Pressed color {r,g,b,a}")] Color? pressedColor = null,
            [McpDescription("Selected (focused) color {r,g,b,a}")] Color? selectedColor = null,
            [McpDescription("Disabled color {r,g,b,a}")] Color? disabledColor = null,
            [McpDescription("Multiplier applied to all tint colors")] float? colorMultiplier = null,
            [McpDescription("Tint crossfade duration in seconds")] float? fadeDuration = null)
        {
            if (transition == null && normalColor == null && highlightedColor == null &&
                pressedColor == null && selectedColor == null && disabledColor == null &&
                colorMultiplier == null && fadeDuration == null)
            {
                return ToolError.InvalidArgument("Nothing to set",
                    hint: "pass transition or at least one ColorBlock field");
            }

            var parsedTransition = Selectable.Transition.ColorTint;
            if (transition != null &&
                !System.Enum.TryParse(transition, ignoreCase: true, result: out parsedTransition))
            {
                return ToolError.InvalidArgument("transition", transition,
                    allowed: System.Enum.GetNames(typeof(Selectable.Transition)));
            }

            var colors = selectable.colors;
            if (normalColor.HasValue) colors.normalColor = normalColor.Value;
            if (highlightedColor.HasValue) colors.highlightedColor = highlightedColor.Value;
            if (pressedColor.HasValue) colors.pressedColor = pressedColor.Value;
            if (selectedColor.HasValue) colors.selectedColor = selectedColor.Value;
            if (disabledColor.HasValue) colors.disabledColor = disabledColor.Value;
            if (colorMultiplier.HasValue) colors.colorMultiplier = colorMultiplier.Value;
            if (fadeDuration.HasValue) colors.fadeDuration = fadeDuration.Value;

            Undo.RecordObject(selectable, "Set color block");
            if (transition != null) selectable.transition = parsedTransition;
            selectable.colors = colors;
            EditorUtility.SetDirty(selectable);

            return new
            {
                path = ToolHelpers.GameObjectToPath(selectable.gameObject),
                transition = selectable.transition,
                normalColor = ToolHelpers.SerializeColor(colors.normalColor),
                highlightedColor = ToolHelpers.SerializeColor(colors.highlightedColor),
                pressedColor = ToolHelpers.SerializeColor(colors.pressedColor),
                selectedColor = ToolHelpers.SerializeColor(colors.selectedColor),
                disabledColor = ToolHelpers.SerializeColor(colors.disabledColor),
                colorMultiplier = colors.colorMultiplier,
                fadeDuration = colors.fadeDuration
            };
        }

        [McpTool("Set the EventSystem's first-selected GameObject (initial gamepad/keyboard focus).",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetFirstSelected(
            [McpDescription("Hierarchy path of the GameObject to focus first (usually a Selectable)")] GameObject selected)
        {
            var eventSystem = UnityEngine.Object.FindAnyObjectByType<EventSystem>(FindObjectsInactive.Include);
            if (eventSystem == null)
                return ToolError.Conflict("No EventSystem in any loaded scene",
                    hint: "ui_create_canvas creates one automatically");

            Undo.RecordObject(eventSystem, "Set first selected");
            eventSystem.firstSelectedGameObject = selected;
            EditorUtility.SetDirty(eventSystem);

            return new
            {
                eventSystem = ToolHelpers.GameObjectToPath(eventSystem.gameObject),
                firstSelected = ToolHelpers.GameObjectToPath(selected)
            };
        }

        [McpTool("Inspect a Selectable: interactable, transition, navigation targets, ColorBlock.")]
        public static object GetSelectable(Selectable selectable)
        {
            var nav = selectable.navigation;
            var colors = selectable.colors;
            return new
            {
                path = ToolHelpers.GameObjectToPath(selectable.gameObject),
                type = selectable.GetType().Name,
                interactable = selectable.interactable,
                transition = selectable.transition,
                navigation = new
                {
                    mode = nav.mode,
                    selectOnUp = SelectablePathOrNull(nav.selectOnUp),
                    selectOnDown = SelectablePathOrNull(nav.selectOnDown),
                    selectOnLeft = SelectablePathOrNull(nav.selectOnLeft),
                    selectOnRight = SelectablePathOrNull(nav.selectOnRight),
                    wrapAround = nav.wrapAround
                },
                colors = new
                {
                    normalColor = ToolHelpers.SerializeColor(colors.normalColor),
                    highlightedColor = ToolHelpers.SerializeColor(colors.highlightedColor),
                    pressedColor = ToolHelpers.SerializeColor(colors.pressedColor),
                    selectedColor = ToolHelpers.SerializeColor(colors.selectedColor),
                    disabledColor = ToolHelpers.SerializeColor(colors.disabledColor),
                    colorMultiplier = colors.colorMultiplier,
                    fadeDuration = colors.fadeDuration
                }
            };
        }

        static string SelectablePathOrNull(Selectable selectable)
            => selectable != null ? ToolHelpers.GameObjectToPath(selectable.gameObject) : null;
    }
}
