// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.IO;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Maxymum.Mcp.Editor.Tests
{
    // Parse tests read files under Temp/ so Unity's importers never see the malformed UXML.
    // Authoring tests write into an Assets/ scratch folder so the importer and LoadAssetAtPath round trip works.
    [TestFixture]
    public class UIToolkitToolsTests : ToolTestBase
    {
        const string TempFolder = "Temp/__uitoolkit_tests__";
        const string FixtureFolder = "UIToolkitToolsTests";
        string _uxmlPath;
        string _ussPath;
        string _malformedUxmlPath;
        string _scratchFolder;
        bool _previousIgnoreFailingMessages;

        const string ValidUxml =
            "<ui:UXML xmlns:ui=\"UnityEngine.UIElements\">\n" +
            "  <ui:VisualElement name=\"root\">\n" +
            "    <ui:Button text=\"Hi\" />\n" +
            "  </ui:VisualElement>\n" +
            "</ui:UXML>\n";

        // The unclosed VisualElement makes this invalid XML.
        const string MalformedUxml =
            "<ui:UXML xmlns:ui=\"UnityEngine.UIElements\">\n" +
            "  <ui:VisualElement name=\"root\">\n" +
            "</ui:UXML>\n";

        const string ValidUss = ".container { background-color: red; }\n.big { font-size: 24px; }\n";
        // Valid USS with a stray { in a comment. The tool's brace counter also counts braces inside comments, so it reports balanced false, while Unity's importer accepts the file.
        const string ImbalancedUss = ".container { background-color: red; } /* stray { */\n";

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            Directory.CreateDirectory(TempFolder);
            _uxmlPath = TempFolder + "/sample.uxml";
            _ussPath = TempFolder + "/sample.uss";
            _malformedUxmlPath = TempFolder + "/malformed.uxml";

            File.WriteAllText(_uxmlPath,
                "<UXML xmlns:ui=\"UnityEngine.UIElements\">\n" +
                "  <ui:VisualElement name=\"root\" class=\"container big\">\n" +
                "    <ui:Label text=\"Hi\" />\n" +
                "    <ui:Button name=\"go\" text=\"Click\" />\n" +
                "  </ui:VisualElement>\n" +
                "</UXML>\n");
            File.WriteAllText(_ussPath,
                ".container { background-color: red; }\n.big { font-size: 24px; }\n");
            File.WriteAllText(_malformedUxmlPath, "<UXML><not_closed>");

            _scratchFolder = EnsureScratchFolder(FixtureFolder);
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            try { if (Directory.Exists(TempFolder)) Directory.Delete(TempFolder, recursive: true); }
            catch { /* cleanup is best effort */ }
            DeleteScratchFolder(FixtureFolder);
        }

        [SetUp]
        public override void SetUp()
        {
            base.SetUp();
            // UXML and USS imports can log warnings that NUnit would treat as failures.
            _previousIgnoreFailingMessages = LogAssert.ignoreFailingMessages;
            LogAssert.ignoreFailingMessages = true;
        }

        [TearDown]
        public override void TearDown()
        {
            LogAssert.ignoreFailingMessages = _previousIgnoreFailingMessages;
            base.TearDown();
        }

        string AssetPath(string name) => _scratchFolder + "/" + name;

        // Read only parse tools

        /// <summary>uxmlTotal and ussTotal count every asset, not the page.</summary>
        [Test]
        public void ListAssets_ReturnsExpectedShape()
        {
            var json = ParseJson(UIToolkitTools.ListAssets());
            Assert.IsNotNull(json["uxmlTotal"], "the total is gone — a caller cannot tell a full "
                + "page from the whole set without it.");
            Assert.IsNotNull(json["ussTotal"]);
            Assert.IsNotNull(json["truncated"]);
            Assert.IsNotNull(json["uxml"] as JArray);
            Assert.IsNotNull(json["uss"] as JArray);
        }

        [Test]
        public void GetUxmlStructure_EmptyPath_ReturnsInvalidArgument()
        {
            AssertError(UIToolkitTools.GetUxmlStructure(""), "InvalidArgument");
        }

        [Test]
        public void GetUxmlStructure_MissingFile_ReturnsFileNotFound()
        {
            AssertError(UIToolkitTools.GetUxmlStructure("Assets/__no_such__.uxml"), "FileNotFound");
        }

        [Test]
        public void GetUxmlStructure_MalformedXml_ReturnsConflict()
        {
            AssertError(UIToolkitTools.GetUxmlStructure(_malformedUxmlPath), "Conflict");
        }

        [Test]
        public void GetUxmlStructure_HappyPath_ReturnsTree()
        {
            var json = ParseJson(UIToolkitTools.GetUxmlStructure(_uxmlPath));
            Assert.AreEqual(_uxmlPath, json["assetPath"]?.Value<string>());
            var root = json["root"] as JObject;
            Assert.IsNotNull(root);
            Assert.AreEqual("UXML", root["tag"]?.Value<string>());
            var children = root["children"] as JArray;
            Assert.AreEqual(1, children.Count);
            var ve = children[0] as JObject;
            Assert.AreEqual("VisualElement", ve["tag"]?.Value<string>());
            Assert.AreEqual("root", ve["name"]?.Value<string>());
            var classes = ve["classes"] as JArray;
            Assert.AreEqual(2, classes.Count);
            Assert.AreEqual(2, ve["childCount"]?.Value<int>());
        }

        [Test]
        public void GetUss_EmptyPath_ReturnsInvalidArgument()
        {
            AssertError(UIToolkitTools.GetUss(""), "InvalidArgument");
        }

        [Test]
        public void GetUss_MissingFile_ReturnsFileNotFound()
        {
            AssertError(UIToolkitTools.GetUss("Assets/__no_such__.uss"), "FileNotFound");
        }

        [Test]
        public void GetUss_HappyPath_ReturnsText()
        {
            var json = ParseJson(UIToolkitTools.GetUss(_ussPath));
            Assert.AreEqual(_ussPath, json["assetPath"]?.Value<string>());
            Assert.IsFalse(json["truncated"]?.Value<bool>() ?? true);
            var text = json["text"]?.Value<string>();
            StringAssert.Contains(".container", text);
            StringAssert.Contains(".big", text);
        }

        // UXML authoring

        [Test]
        public void Create_ValidUxml_LoadsAsVisualTreeAsset()
        {
            var path = AssetPath("ValidCreate.uxml");
            var json = ParseJson(UIToolkitTools.Create(path, ValidUxml));

            Assert.IsTrue(json["isValidXml"].Value<bool>(), "valid UXML should report isValidXml");
            Assert.IsTrue(json["loadedAsVisualTreeAsset"].Value<bool>(), "Unity should import it as a VisualTreeAsset");
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(path));
        }

        [Test]
        public void Create_MalformedUxml_ReturnsInvalidArgumentAndDoesNotWrite()
        {
            var path = AssetPath("MalformedCreate.uxml");
            AssertError(UIToolkitTools.Create(path, MalformedUxml), "InvalidArgument");
            Assert.IsFalse(File.Exists(Path.GetFullPath(path)),
                "malformed UXML must NOT be written — validation happens before write");
        }

        [Test]
        public void Create_CsPath_ReturnsInvalidArgument()
        {
            AssertError(UIToolkitTools.Create(AssetPath("NotUi.cs"), "class X {}"), "InvalidArgument");
        }

        [Test]
        public void Update_MissingFile_ReturnsFileNotFound()
        {
            AssertError(UIToolkitTools.Update(AssetPath("NoSuch.uxml"), ValidUxml), "FileNotFound");
        }

        // USS authoring

        [Test]
        public void Create_ValidUss_LoadsAsStyleSheet()
        {
            var path = AssetPath("ValidCreate.uss");
            var json = ParseJson(UIToolkitTools.Create(path, ValidUss));

            Assert.IsTrue(json["balanced"].Value<bool>(), "balanced USS should report balanced:true");
            Assert.IsTrue(json["loadedAsStyleSheet"].Value<bool>(), "Unity should import it as a StyleSheet");
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<StyleSheet>(path));
        }

        [Test]
        public void Create_BraceImbalancedUss_SucceedsWithBalancedFalse()
        {
            var path = AssetPath("Imbalanced.uss");
            // The imbalance is a warning and the file is still written.
            var json = ParseJson(UIToolkitTools.Create(path, ImbalancedUss));

            Assert.IsFalse(json["balanced"].Value<bool>(), "brace-imbalanced USS should report balanced:false");
            Assert.IsTrue(File.Exists(Path.GetFullPath(path)), "advisory imbalance must still write the file");
        }

        [Test]
        public void CreatePanelSettings_CreatesAsset_ConflictOnRecreate()
        {
            var path = AssetPath("Panel.asset");
            var json = ParseJson(UIToolkitTools.CreatePanelSettings(path));
            Assert.AreEqual(path, json["assetPath"].Value<string>());
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<PanelSettings>(path));

            AssertError(UIToolkitTools.CreatePanelSettings(path), "Conflict");
        }

        [Test]
        public void AddDocument_AddsComponentAndWiresAssets()
        {
            // A PanelSettings must exist so AddDocument can resolve one.
            var panelPath = AssetPath("AddDocPanel.asset");
            AssertSuccess(UIToolkitTools.CreatePanelSettings(panelPath));
            var panel = AssetDatabase.LoadAssetAtPath<PanelSettings>(panelPath);

            var uxmlPath = AssetPath("AddDoc.uxml");
            AssertSuccess(UIToolkitTools.Create(uxmlPath, ValidUxml));
            var tree = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(uxmlPath);

            var go = Spawn("DocHost", _root.transform);
            var json = ParseJson(UIToolkitTools.AddDocument(go, tree, panel));

            var doc = go.GetComponent<UIDocument>();
            Assert.IsNotNull(doc, "UIDocument component should be present");
            Assert.AreSame(tree, doc.visualTreeAsset);
            Assert.AreSame(panel, doc.panelSettings);
            Assert.AreEqual(uxmlPath, json["visualTreeAsset"].Value<string>());
            Assert.AreEqual(panelPath, json["panelSettings"].Value<string>());
        }

        // Live tree probe

        [Test]
        public void QueryTree_NoUIDocument_ReturnsNotFound()
        {
            var go = Spawn("NoDoc", _root.transform);
            AssertError(UIToolkitTools.QueryTree(go), "NotFound");
        }

        [Test]
        public void QueryTree_WithUIDocument_ReturnsWellFormedProbe()
        {
            var panelPath = AssetPath("QueryPanel.asset");
            AssertSuccess(UIToolkitTools.CreatePanelSettings(panelPath));
            var panel = AssetDatabase.LoadAssetAtPath<PanelSettings>(panelPath);

            var go = Spawn("QueryHost", _root.transform);
            UIToolkitTools.AddDocument(go, null, panel);

            // rootVisualElement may not be live in edit mode, so only the result shape is asserted.
            var json = ParseJson(UIToolkitTools.QueryTree(go));
            Assert.IsNotNull(json["available"], "probe must always report an `available` flag");
            if (json["available"].Value<bool>())
                Assert.IsNotNull(json["elements"] as JArray, "a live panel must list its elements");
            else
                Assert.IsNotNull(json["note"]?.Value<string>(), "a non-live panel must explain why");
        }
    }
}
