// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Create and edit TextMeshPro text through reflection, since com.unity.textmeshpro is optional.</summary>
    [McpToolGroup("TextMeshPro")]
    internal static class TextMeshProTools
    {
        // Tools

        [McpTool("Create a TextMeshPro text element. Default TextMeshProUGUI under Canvas (uGUI); worldSpace=true creates 3D TextMeshPro. Refused, before anything is created, when TMP Essential Resources are not imported — text made then has no font and renders nothing. The result reports the font the text actually got.",
                 RequiresApproval = true, Undoable = true, SceneOnly = true, Requires = McpToolRequirements.TextMeshPro)]
        public static object CreateText(
            [McpDescription("Parent path (Canvas for UI, any Transform for world-space)")] string parentPath,
            [McpDescription("Text content")] string text,
            [McpDescription("GameObject name. Default 'TMP_Text'.")] string name = "TMP_Text",
            [McpDescription("True = 3D TextMeshPro (MeshRenderer), false = UI TextMeshProUGUI")] bool worldSpace = false,
            [McpDescription("Font size")] float fontSize = 36f)
        {
            var typeName = worldSpace ? "TMPro.TextMeshPro" : "TMPro.TextMeshProUGUI";
            var tmpType = ToolHelpers.FindType(typeName);
            if (tmpType == null)
                return ToolError.MissingPackage("com.unity.textmeshpro",
                    hint: "Install TextMeshPro via Package Manager (often bundled with Unity).");

            var parent = ToolHelpers.FindGameObjectByPath(parentPath);
            if (parent == null)
                return ToolError.NotFound("Parent GameObject", parentPath, suggestion: ToolName.Of(typeof(GameObjectTools), nameof(GameObjectTools.Find)));

            // Check first, because without Essentials the text renders nothing and TMP pops its importer.
            var noEssentials = EssentialsMissing(Resources.Load("TMP Settings"));
            if (noEssentials != null) return noEssentials;

            var go = new GameObject(name ?? "TMP_Text");
            go.transform.SetParent(parent.transform, false);
            if (!worldSpace && go.GetComponent<RectTransform>() == null)
                go.AddComponent<RectTransform>();

            var component = go.AddComponent(tmpType);
            tmpType.GetProperty("text")?.SetValue(component, text ?? "");
            tmpType.GetProperty("fontSize")?.SetValue(component, fontSize);

            Undo.RegisterCreatedObjectUndo(go, "Create TMP Text");

            return new
            {
                path = ToolHelpers.GameObjectToPath(go),
                componentType = tmpType.Name,
                text = text,
                // Read the font back, since it decides whether anything renders.
                font = (tmpType.GetProperty("font")?.GetValue(component) as UnityEngine.Object)?.name,
            };
        }

        [McpTool("Set text content on TextMeshProUGUI/TextMeshPro. Refused while TMP Essential Resources are not imported (the text would render nothing).", RequiresApproval = true, Undoable = true, SceneOnly = true, Requires = McpToolRequirements.TextMeshPro)]
        public static object SetText(
            [McpDescription("GameObject path with a TMP component")] string gameObjectPath,
            [McpDescription("New text content")] string text)
        {
            if (!TryFindTmpComponent(gameObjectPath, out var component, out var err)) return err;
            var noEssentials = EssentialsMissing(Resources.Load("TMP Settings"));
            if (noEssentials != null) return noEssentials;
            Undo.RecordObject(component, "Set TMP text");
            component.GetType().GetProperty("text")?.SetValue(component, text ?? "");
            EditorUtility.SetDirty(component);
            return $"Set text on '{gameObjectPath}'";
        }

        [McpTool("Set TMP visual properties: font size, color (RGBA 0-1), alignment, bold/italic/underline/strikethrough. Refused while TMP Essential Resources are not imported (the text would render nothing).",
                 RequiresApproval = true, Undoable = true, SceneOnly = true, Requires = McpToolRequirements.TextMeshPro)]
        public static object SetStyle(
            [McpDescription("GameObject path with a TMP component")] string gameObjectPath,
            [McpDescription("Font size")] float? fontSize = null,
            [McpDescription("Color R (0-1)")] float? colorR = null,
            [McpDescription("Color G (0-1)")] float? colorG = null,
            [McpDescription("Color B (0-1)")] float? colorB = null,
            [McpDescription("Color A (0-1)")] float? colorA = null,
            [McpDescription("e.g. 'Center', 'Left', 'TopLeft', 'MidlineCenter', 'BottomRight'")] string alignment = null,
            [McpDescription("Bold")] bool? bold = null,
            [McpDescription("Italic")] bool? italic = null,
            [McpDescription("Underline")] bool? underline = null,
            [McpDescription("Strikethrough")] bool? strikethrough = null)
        {
            if (!TryFindTmpComponent(gameObjectPath, out var component, out var err)) return err;
            var noEssentials = EssentialsMissing(Resources.Load("TMP Settings"));
            if (noEssentials != null) return noEssentials;
            Undo.RecordObject(component, "Set TMP style");
            var t = component.GetType();

            if (fontSize.HasValue) t.GetProperty("fontSize")?.SetValue(component, fontSize.Value);

            if (colorR.HasValue || colorG.HasValue || colorB.HasValue || colorA.HasValue)
            {
                var prop = t.GetProperty("color");
                var current = prop?.GetValue(component);
                if (current is Color c)
                {
                    var newColor = new Color(
                        colorR ?? c.r,
                        colorG ?? c.g,
                        colorB ?? c.b,
                        colorA ?? c.a);
                    prop.SetValue(component, newColor);
                }
            }

            if (!string.IsNullOrEmpty(alignment))
            {
                var alignProp = t.GetProperty("alignment");
                if (alignProp != null)
                {
                    if (Enum.TryParse(alignProp.PropertyType, alignment, ignoreCase: true, out var aValue))
                        alignProp.SetValue(component, aValue);
                    else
                        return ToolError.InvalidArgument("alignment", alignment,
                            allowed: Enum.GetNames(alignProp.PropertyType));
                }
            }

            if (bold.HasValue || italic.HasValue || underline.HasValue || strikethrough.HasValue)
            {
                var fontStyleProp = t.GetProperty("fontStyle");
                var fsType = fontStyleProp?.PropertyType;
                if (fsType != null)
                {
                    var current = (int)fontStyleProp.GetValue(component);
                    int boldFlag = 1, italicFlag = 2, underlineFlag = 4, strikethroughFlag = 64;
                    if (bold.HasValue) current = bold.Value ? current | boldFlag : current & ~boldFlag;
                    if (italic.HasValue) current = italic.Value ? current | italicFlag : current & ~italicFlag;
                    if (underline.HasValue) current = underline.Value ? current | underlineFlag : current & ~underlineFlag;
                    if (strikethrough.HasValue) current = strikethrough.Value ? current | strikethroughFlag : current & ~strikethroughFlag;
                    fontStyleProp.SetValue(component, Enum.ToObject(fsType, current));
                }
            }

            EditorUtility.SetDirty(component);
            return $"Updated TMP style on '{gameObjectPath}'";
        }

        [McpTool("Assign a TMP_FontAsset to a TMP component by asset path. Refused while TMP Essential Resources are not imported — a font alone does not make the text render.",
                 RequiresApproval = true, Undoable = true, SceneOnly = true, Requires = McpToolRequirements.TextMeshPro)]
        public static object SetFontAsset(
            [McpDescription("GameObject path with a TMP component")] string gameObjectPath,
            [McpDescription("TMP_FontAsset path (.asset)")] string fontAssetPath)
        {
            if (!TryFindTmpComponent(gameObjectPath, out var component, out var err)) return err;
            var noEssentials = EssentialsMissing(Resources.Load("TMP Settings"));
            if (noEssentials != null) return noEssentials;

            var fontAssetType = ToolHelpers.FindType("TMPro.TMP_FontAsset");
            if (fontAssetType == null)
                return ToolError.MissingPackage("com.unity.textmeshpro");

            var fontAsset = AssetDatabase.LoadAssetAtPath(fontAssetPath, fontAssetType) as UnityEngine.Object;
            if (fontAsset == null)
                return ToolError.NotFound("TMP_FontAsset", fontAssetPath, suggestion: ToolName.Of(typeof(TextMeshProTools), nameof(TextMeshProTools.ListFontAssets)));

            Undo.RecordObject(component, "Set TMP font");
            component.GetType().GetProperty("font")?.SetValue(component, fontAsset);
            EditorUtility.SetDirty(component);

            var done = $"Set font asset on '{gameObjectPath}' to '{fontAssetPath}'";
            return RendersNothing(component)
                ? done + ". WARNING: the text still renders no characters (characterCount 0). This happens to TMP "
                  + "text created while TMP Essential Resources were missing: the component keeps stale state that "
                  + "a new font does not reset. Ask the person to save and reopen the scene (File ▸ Open Recent), "
                  + "which rebuilds it; changing fonts again will not help."
                : done;
        }

        /// <summary>Check whether text with content produced no characters after a forced mesh rebuild.</summary>
        /// <remarks>Text created before Essentials stays blank until the scene reopens. A failed measurement answers false.</remarks>
        internal static bool RendersNothing(Component component)
        {
            try
            {
                var type = component.GetType();
                var text = type.GetProperty("text")?.GetValue(component) as string;
                if (string.IsNullOrWhiteSpace(text)) return false;

                // An inactive object that never woke has no mesh yet, so its characterCount 0 proves nothing.
                if (!component.gameObject.activeInHierarchy)
                {
                    var awake = type.GetField("m_isAwake",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    if (awake == null || !(bool)awake.GetValue(component)) return false;
                }

                // ForceMeshUpdate takes up to two bools by TMP version. True for each measures a woken inactive object too.
                var force = type.GetMethods()
                    .Where(m => m.Name == "ForceMeshUpdate" && m.GetParameters().All(p => p.ParameterType == typeof(bool)))
                    .OrderByDescending(m => m.GetParameters().Length)
                    .FirstOrDefault();
                if (force == null) return false;
                force.Invoke(component, force.GetParameters().Select(_ => (object)true).ToArray());

                var textInfo = type.GetProperty("textInfo")?.GetValue(component);
                var countField = textInfo?.GetType().GetField("characterCount");
                if (countField == null) return false;
                return (int)countField.GetValue(textInfo) == 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        [McpTool("List all TMP_FontAsset assets. Use asset path with textmeshpro_set_font_asset.", Requires = McpToolRequirements.TextMeshPro)]
        public static object ListFontAssets()
        {
            var fontAssetType = ToolHelpers.FindType("TMPro.TMP_FontAsset");
            if (fontAssetType == null)
                return ToolError.MissingPackage("com.unity.textmeshpro");

            var fonts = AssetDatabase.FindAssets("t:TMP_FontAsset")
                .Select(guid =>
                {
                    var path = AssetDatabase.GUIDToAssetPath(guid);
                    return new
                    {
                        assetPath = path,
                        name = System.IO.Path.GetFileNameWithoutExtension(path),
                        guid = guid
                    };
                })
                .ToArray();
            return new
            {
                count = fonts.Length,
                fonts = fonts
            };
        }

        // Helpers

        internal const string ImportEssentialsHint =
            "Ask the person to run Window ▸ TextMeshPro ▸ Import TMP Essential Resources and click Import in "
            + "TMP's dialog, then retry. Choosing another font or creating a font asset will not fix this.";

        internal const string SetDefaultFontHint =
            "Ask the person to set a Default Font Asset in Project Settings ▸ TextMesh Pro ▸ Settings (or to "
            + "re-run Window ▸ TextMeshPro ▸ Import TMP Essential Resources), then retry.";

        /// <summary>Reason given to the model, so it does not try another font when TMP's shaders are missing.</summary>
        /// <remarks>The shaders and TMP Settings ship only in TMP Essential Resources.unitypackage, which a person must import into Assets/.</remarks>
        internal const string EssentialsMissingReason =
            "TMP Essential Resources are not imported, so TextMeshPro cannot render text in this project. "
            + "TMP draws text with shaders and a settings asset that are NOT part of the TextMeshPro package: "
            + "Unity ships them as a separate import that copies them into Assets/TextMesh Pro. Without them "
            + "new text gets no font and no working material, and adding a font does not help, because a TMP "
            + "font's material needs those same shaders. Nothing was changed.";

        /// <summary>Refuse when TMP Essential Resources are not imported.</summary>
        /// <remarks>It reads the serialized TMP Settings, since TMP_Settings.instance pops the importer this warns about. Every tool that affects rendering checks it.</remarks>
        internal static McpToolResult EssentialsMissing(UnityEngine.Object settings)
        {
            // Taking the loaded TMP Settings makes this testable without removing the project's Essentials.
            var font = settings == null
                ? null
                : new SerializedObject(settings).FindProperty("m_defaultFontAsset")?.objectReferenceValue;
            if (font != null) return null;

            return settings == null
                ? ToolError.Conflict(EssentialsMissingReason, hint: ImportEssentialsHint)
                : ToolError.Conflict(
                    "TMP Settings has no default font asset, so new text would get no font and render nothing. "
                    + "Nothing was changed.",
                    hint: SetDefaultFontHint);
        }

        private static bool TryFindTmpComponent(string gameObjectPath, out Component component, out McpToolResult err)
        {
            component = null;
            err = null;

            var go = ToolHelpers.FindGameObjectByPath(gameObjectPath);
            if (go == null)
            {
                err = ToolError.NotFound("GameObject", gameObjectPath, suggestion: ToolName.Of(typeof(GameObjectTools), nameof(GameObjectTools.Find)));
                return false;
            }

            foreach (var typeName in new[] { "TMPro.TextMeshProUGUI", "TMPro.TextMeshPro" })
            {
                var t = ToolHelpers.FindType(typeName);
                if (t == null) continue;
                component = go.GetComponent(t);
                if (component != null) return true;
            }

            err = ToolError.MissingComponent("TextMeshPro text", gameObjectPath,
                hint: "Pass a GameObject with a TextMeshProUGUI or TextMeshPro component.");
            return false;
        }
    }
}
