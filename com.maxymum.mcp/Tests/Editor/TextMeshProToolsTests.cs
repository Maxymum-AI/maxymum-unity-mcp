// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Linq;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class TextMeshProToolsTests : ToolTestBase
    {
        static bool PackageAvailable() =>
            ToolHelpers.FindType("TMPro.TextMeshProUGUI") != null ||
            ToolHelpers.FindType("TMPro.TextMeshPro") != null;

        // TMP without its Essential Resources logs an error when a component is created, which fails the test. A missing default font asset shows that state.
        static bool TmpResourcesAvailable()
        {
            var settingsType = ToolHelpers.FindType("TMPro.TMP_Settings");
            if (settingsType == null) return false;
            var instance = settingsType
                .GetProperty("instance", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
                ?.GetValue(null);
            if (instance == null) return false;
            return settingsType.GetProperty("defaultFontAsset")?.GetValue(instance) != null;
        }

        [Test]
        public void CreateText_WithPackage_AddsTmpComponent()
        {
            if (!PackageAvailable()) Assert.Ignore("TMP not installed");
            if (!TmpResourcesAvailable())
                Assert.Ignore("TMP Essential Resources not imported (Window > TextMeshPro > Import TMP Essential Resources)");
            var parent = Spawn("parent", _root.transform);
            var json = ParseJson(TextMeshProTools.CreateText(PathOf(parent), "hello world",
                name: "Greeting", worldSpace: true, fontSize: 24f));
            var path = json["path"]?.Value<string>();
            Assert.IsNotNull(path);
            var go = ToolHelpers.FindGameObjectByPath(path);
            Assert.IsNotNull(go);
            var tmpType = ToolHelpers.FindType("TMPro.TextMeshPro")
                ?? ToolHelpers.FindType("TMPro.TextMeshProUGUI");
            Assert.IsNotNull(go.GetComponent(tmpType));
        }

        [Test]
        public void CreateText_WithPackage_IsUndoable()
        {
            if (!PackageAvailable()) Assert.Ignore("TMP not installed");
            if (!TmpResourcesAvailable())
                Assert.Ignore("TMP Essential Resources not imported (Window > TextMeshPro > Import TMP Essential Resources)");

            var parent = Spawn("parent", _root.transform);
            var path = ParseJson(TextMeshProTools.CreateText(PathOf(parent), "hello",
                name: "Greeting", worldSpace: true))["path"]?.Value<string>();
            Assert.IsNotNull(ToolHelpers.FindGameObjectByPath(path), "TMP object should exist after create");

            Undo.PerformUndo();
            Assert.IsNull(ToolHelpers.FindGameObjectByPath(path),
                "A single Undo should remove the TMP object the tool created.");
        }

        [Test]
        public void SetText_WithPackage_MissingGameObject_ReturnsNotFound()
        {
            if (!PackageAvailable()) Assert.Ignore("TMP not installed");
            AssertError(TextMeshProTools.SetText("nope_no_tmp", "x"), "NotFound");
        }

        [Test]
        public void ListFontAssets_WithPackage_ReturnsArray()
        {
            if (!PackageAvailable()) Assert.Ignore("TMP not installed");
            var json = ParseJson(TextMeshProTools.ListFontAssets());
            Assert.IsNotNull(json["count"]);
            Assert.IsNotNull(json["fonts"] as JArray);
        }

        [Test]
        public void SetFontAsset_WithPackage_MissingFontAsset_ReturnsNotFound()
        {
            if (!PackageAvailable()) Assert.Ignore("TMP not installed");
            if (!TmpResourcesAvailable())
                Assert.Ignore("TMP Essential Resources not imported");
            var parent = Spawn("parent", _root.transform);
            // A real TMP component gets past the missing component check.
            var createResult = TextMeshProTools.CreateText(PathOf(parent), "x", worldSpace: true);
            if (Normalize(createResult).IsError) Assert.Ignore("CreateText failed under this Unity version");
            var path = ParseJson(createResult)["path"]?.Value<string>();
            AssertError(TextMeshProTools.SetFontAsset(path, "Assets/__no_such_font__.asset"),
                "NotFound");
        }

        // The stale component case needs an asset import during the test, so this pins the other direction. A warning on healthy text teaches the model to ignore it.
        [Test]
        public void SetFontAsset_OnHealthyText_CarriesNoBlankTextWarning()
        {
            if (!PackageAvailable()) Assert.Ignore("TMP not installed");
            if (!TmpResourcesAvailable()) Assert.Ignore("TMP Essential Resources not imported");
            var fonts = ParseJson(TextMeshProTools.ListFontAssets())["fonts"] as JArray;
            if (fonts == null || fonts.Count == 0) Assert.Ignore("no TMP font asset in the project");

            var parent = Spawn("parent", _root.transform);
            var path = ParseJson(TextMeshProTools.CreateText(PathOf(parent), "visible", worldSpace: true))["path"]?.Value<string>();
            var text = ResultText(TextMeshProTools.SetFontAsset(path, fonts[0]["assetPath"].Value<string>()));
            StringAssert.DoesNotContain("WARNING", text);

            var component = ToolHelpers.FindGameObjectByPath(path).GetComponent(ToolHelpers.FindType("TMPro.TMP_Text"));
            Assert.IsFalse(TextMeshProTools.RendersNothing(component));
        }

        // TMP builds no mesh before Awake, so text in an inactive panel has characterCount 0. A warning there sends the person to reopen a scene, which changes nothing.
        [Test]
        public void SetFontAsset_OnTextInAnInactiveHierarchy_CarriesNoBlankTextWarning()
        {
            if (!PackageAvailable()) Assert.Ignore("TMP not installed");
            if (!TmpResourcesAvailable()) Assert.Ignore("TMP Essential Resources not imported");
            var fonts = ParseJson(TextMeshProTools.ListFontAssets())["fonts"] as JArray;
            if (fonts == null || fonts.Count == 0) Assert.Ignore("no TMP font asset in the project");

            var panel = Spawn("panel", _root.transform);
            panel.SetActive(false);
            var path = ParseJson(TextMeshProTools.CreateText(PathOf(panel), "visible", worldSpace: true))["path"]?.Value<string>();
            var text = ResultText(TextMeshProTools.SetFontAsset(path, fonts[0]["assetPath"].Value<string>()));
            StringAssert.DoesNotContain("WARNING", text);

            var component = ToolHelpers.FindGameObjectByPath(path).GetComponent(ToolHelpers.FindType("TMPro.TMP_Text"));
            Assert.IsFalse(TextMeshProTools.RendersNothing(component),
                "text TMP never woke cannot be measured, so it must not be reported as blank");
        }

        // TMP's Awake returns early while TMP Settings are missing, so an active component that never woke is the stale state. Clearing TMP's flag simulates it.
        [Test]
        public void RendersNothing_OnActiveTextTmpNeverWoke_StillReportsIt()
        {
            if (!PackageAvailable()) Assert.Ignore("TMP not installed");
            if (!TmpResourcesAvailable()) Assert.Ignore("TMP Essential Resources not imported");

            var parent = Spawn("parent", _root.transform);
            var path = ParseJson(TextMeshProTools.CreateText(PathOf(parent), "visible", worldSpace: true))["path"]?.Value<string>();
            var component = ToolHelpers.FindGameObjectByPath(path).GetComponent(ToolHelpers.FindType("TMPro.TMP_Text"));
            var awake = ToolHelpers.FindType("TMPro.TMP_Text").GetField("m_isAwake",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            Assert.IsNotNull(awake, "TMP no longer has m_isAwake, which RendersNothing reads to tell never-woken "
                + "text apart; re-check what marks a TMP component awake");

            awake.SetValue(component, false);
            try
            {
                Assert.IsTrue(TextMeshProTools.RendersNothing(component),
                    "an active component TMP never woke renders nothing, and must still be reported");
            }
            finally
            {
                awake.SetValue(component, true);
            }
        }

        // TMP must be usable
        // Without its resources TMP text renders nothing, so the tools are hidden without the package and refuse without the resources.

        /// <summary>Read from the registry, so a new TMP tool cannot skip the package requirement.</summary>
        [Test]
        public void EveryTextMeshProToolIsHiddenWhenTextMeshProIsAbsent()
        {
            var tmp = new Maxymum.Mcp.Editor.Unity.Discovery.MethodRegistry().ScanAll()
                .Where(t => t.Name.StartsWith("textmeshpro_", System.StringComparison.Ordinal)).ToList();
            Assert.GreaterOrEqual(tmp.Count, 5, "found almost no textmeshpro_* tools — this would pass vacuously");

            var missing = tmp.Where(t => !t.Requires.HasFlag(McpToolRequirements.TextMeshPro)).Select(t => t.Name).ToList();
            CollectionAssert.IsEmpty(missing,
                "these tools would be listed in a project without TextMeshPro, where they can only fail: "
                + string.Join(", ", missing));

            Assert.AreEqual(PackageAvailable(), Maxymum.Mcp.Editor.Unity.McpEnvironment.Supports(McpToolRequirements.TextMeshPro),
                "the TextMeshPro requirement disagrees with whether TMP's types are actually loaded");
        }

        [Test]
        public void WithoutEssentialsNewTextIsRefusedNamingTheImport()
        {
            var r = TextMeshProTools.EssentialsMissing(settings: null);
            AssertError(r, "Conflict");
            StringAssert.Contains("Import TMP Essential Resources", r.Content[0].Text,
                "the refusal does not name the menu item that fixes it");
        }

        /// <summary>The missing piece is TMP's shaders, so without the reason the model retries with another font and fails again.</summary>
        [Test]
        public void TheRefusalTellsTheModelWhyAndThatAFontWillNotFixIt()
        {
            var text = TextMeshProTools.EssentialsMissing(settings: null).Content[0].Text;
            StringAssert.Contains("shaders", text, "the refusal does not say what is actually missing");
            StringAssert.Contains("NOT part of the TextMeshPro package", text,
                "the refusal does not say why installing TMP was not enough");
            StringAssert.Contains("adding a font does not help", text,
                "the refusal leaves the model to try another font, which fails the same way");
            StringAssert.Contains("Nothing was changed", text, "the refusal does not say the scene is untouched");
            StringAssert.Contains("Ask the person", text, "the refusal does not say who has to act");
        }

        [Test]
        public void SettingsWithNoDefaultFontAreRefusedToo()
        {
            if (!PackageAvailable()) Assert.Ignore("TMP not installed");
            var settings = ScriptableObject.CreateInstance("TMPro.TMP_Settings");
            try
            {
                Assert.IsNotNull(settings, "could not make a TMP_Settings to test with");
                AssertError(TextMeshProTools.EssentialsMissing(settings), "Conflict");
            }
            finally
            {
                Object.DestroyImmediate(settings);
            }
        }

        [Test]
        public void TheProjectsRealEssentialsPass()
        {
            if (!PackageAvailable()) Assert.Ignore("TMP not installed");
            if (!TmpResourcesAvailable()) Assert.Ignore("TMP Essential Resources not imported");
            Assert.IsNull(TextMeshProTools.EssentialsMissing(Resources.Load("TMP Settings")),
                "Essentials ARE imported here, yet the check refuses — every create_text would fail");
        }

        /// <summary>The check runs before the first change, since afterwards invisible text is already in the scene. set_font_asset is covered because text can stay invisible after a font is added.</summary>
        [Test]
        public void EveryRenderAffectingToolChecksEssentialsBeforeItChangesAnything()
        {
            var root = SceneOnlyToolTests.FindToolsRoot();
            Assert.IsNotNull(root, "package sources not locatable — a skip here would read as a pass");
            var src = TestSourceCache.Text(System.IO.Path.Combine(root, "TextMeshProTools.cs"));

            var tools = new[]
            {
                ("public static object CreateText(", "new GameObject("),
                ("public static object SetText(", "Undo.RecordObject("),
                ("public static object SetStyle(", "Undo.RecordObject("),
                ("public static object SetFontAsset(", "Undo.RecordObject("),
            };
            foreach (var (signature, firstChange) in tools)
            {
                var at = src.IndexOf(signature, System.StringComparison.Ordinal);
                Assert.Greater(at, 0, signature + " is not where this guard looks — re-point it");
                var check = src.IndexOf("EssentialsMissing(", at, System.StringComparison.Ordinal);
                var change = src.IndexOf(firstChange, at, System.StringComparison.Ordinal);
                Assert.Greater(change, at, signature + ": could not find its first change");
                Assert.IsTrue(check > 0 && check < change,
                    signature + " changes the scene before checking TMP Essentials, so without them it reports "
                    + "success for text that renders nothing");
            }
        }

        [Test]
        public void CreateTextReportsTheFontTheTextActuallyGot()
        {
            if (!PackageAvailable()) Assert.Ignore("TMP not installed");
            if (!TmpResourcesAvailable()) Assert.Ignore("TMP Essential Resources not imported");
            var parent = Spawn("parent", _root.transform);
            var json = ParseJson(TextMeshProTools.CreateText(PathOf(parent), "hi", worldSpace: true));
            Assert.IsFalse(string.IsNullOrEmpty(json["font"]?.Value<string>()),
                "the result does not say which font the text got — the one fact that decides whether it renders. " + json);
        }
    }
}
