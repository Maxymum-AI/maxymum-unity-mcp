// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Tools
{
    /// <summary>UI Toolkit tools that author and inspect UXML and USS assets and live panels.</summary>
    [McpToolGroup("UIToolkit")]
    [NoAutoStaticsCleanup]
    internal static partial class UIToolkitTools
    {
        // Tools

        /// <summary>List UXML and USS assets, paging each list separately because it can reach hundreds of KB.</summary>
        [McpTool("List UXML (VisualTreeAsset) and USS (StyleSheet) assets. Paginated per list: uxmlTotal/ussTotal and truncated reveal whether more exist, and offset/limit apply to each independently. nameFilter narrows by substring before paging.")]
        public static object ListAssets(
            [McpDescription("Case-insensitive substring match on the file name. Applied BEFORE paging.")] string nameFilter = null,
            [McpDescription("Matching assets to skip, per list (pagination)")] int offset = 0,
            [McpDescription("Max assets to return per list")] int limit = 100)
        {
            if (offset < 0) offset = 0;
            if (limit < 1) limit = 1;

            var uxmlAll = CollectUiAssets("t:VisualTreeAsset", ".uxml", nameFilter);
            var ussAll = CollectUiAssets("t:StyleSheet", ".uss", nameFilter);

            var uxml = uxmlAll.Skip(offset).Take(limit).ToArray();
            var uss = ussAll.Skip(offset).Take(limit).ToArray();

            return new
            {
                uxmlTotal = uxmlAll.Length,
                ussTotal = ussAll.Length,
                offset,
                returnedUxml = uxml.Length,
                returnedUss = uss.Length,
                truncated = offset + uxml.Length < uxmlAll.Length
                         || offset + uss.Length < ussAll.Length,
                nameFilter,
                uxml,
                uss
            };
        }

        private static object[] CollectUiAssets(string filter, string extension, string nameFilter) =>
            AssetDatabase.FindAssets(filter)
                .Select(guid => AssetDatabase.GUIDToAssetPath(guid))
                .Where(path => path.EndsWith(extension, System.StringComparison.OrdinalIgnoreCase))
                .Where(path => string.IsNullOrEmpty(nameFilter)
                            || Path.GetFileNameWithoutExtension(path)
                                   .IndexOf(nameFilter, System.StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(path => path, System.StringComparer.OrdinalIgnoreCase)   // stable paging
                .Select(path =>
                {
                    long size = 0;
                    try { size = new FileInfo(path).Length; } catch { }
                    return (object)new
                    {
                        assetPath = path,
                        name = Path.GetFileNameWithoutExtension(path),
                        sizeBytes = size
                    };
                })
                .ToArray();

        [McpTool("Parse a .uxml and return element tree as JSON: each element with tag, name, class list, child count.")]
        public static object GetUxmlStructure(
            [McpDescription(".uxml asset path")] string path)
        {
            if (string.IsNullOrEmpty(path))
                return ToolError.InvalidArgument("path", path, hint: "provide a path to a .uxml file");

            var projectRoot = Path.GetDirectoryName(Application.dataPath);
            var fullPath = Path.IsPathRooted(path) ? path : Path.Combine(projectRoot, path);
            if (!File.Exists(fullPath))
                return ToolError.FileNotFound(path, hint: "use uitoolkit_list_assets to enumerate available UXML files.");

            XDocument doc;
            try { doc = XDocument.Load(fullPath); }
            catch (System.Exception ex)
            {
                return ToolError.Conflict($"Failed to parse UXML: {ex.Message}", hint: $"file: {fullPath}");
            }

            return new
            {
                assetPath = path,
                root = ConvertElement(doc.Root)
            };
        }

        [McpTool("Return raw text of a .uss stylesheet (truncated at ~50KB). Use Read or script_read for non-USS files.")]
        public static object GetUss(
            [McpDescription(".uss asset path")] string path)
        {
            if (string.IsNullOrEmpty(path))
                return ToolError.InvalidArgument("path", path, hint: "provide a path to a .uss file");

            var projectRoot = Path.GetDirectoryName(Application.dataPath);
            var fullPath = Path.IsPathRooted(path) ? path : Path.Combine(projectRoot, path);
            if (!File.Exists(fullPath))
                return ToolError.FileNotFound(path, hint: "use uitoolkit_list_assets");

            var raw = File.ReadAllText(fullPath);
            const int maxLen = 50_000;
            var truncated = raw.Length > maxLen;
            return new
            {
                assetPath = path,
                lengthChars = raw.Length,
                truncated,
                text = truncated ? raw.Substring(0, maxLen) + "\n/* ... truncated */" : raw
            };
        }

        // Authoring

        static readonly string[] s_writableExtensions = { ".uxml", ".uss" };

        [McpTool("Create a .uxml/.uss file and import it synchronously. UXML is XML-validated before write; USS has no parser API, so it is written as-is (importer issues land in the console).",
            RequiresApproval = true, Precheck = nameof(CreatePrecheck),
            Effect = McpToolEffect.MutatesAdditively)]
        public static object Create(
            [McpDescription("Asset path, e.g. 'Assets/UI/HUD.uxml' or 'Assets/UI/HUD.uss'")] string path,
            [McpDescription("Full file content")] string content)
        {
            var precheck = CreatePrecheck(path, content);
            if (precheck != null) return precheck;

            return WriteAndImport(path, content, $"Created '{path}'");
        }

        private static McpToolResult CreatePrecheck(string path, string content)
        {
            var pathError = EnsureUiToolkitPath(path, ToolName.Of(typeof(UIToolkitTools), nameof(UIToolkitTools.Create)));
            if (pathError != null) return pathError;

            var xmlError = ValidateUxmlSyntax(path, content);
            if (xmlError != null) return xmlError;

            // Identical content is allowed because WriteAndImport skips it.
            var fullPath = Path.GetFullPath(path);
            if (File.Exists(fullPath) && File.ReadAllText(fullPath) != content)
                return ToolError.Conflict($"Cannot create '{path}' — a file already exists at that path with different content.",
                    hint: "Use uitoolkit_update to overwrite the existing file, or asset_delete it first.");
            return null;
        }

        [McpTool("Replace entire content of a .uxml/.uss file and reimport synchronously. UXML is XML-validated before write; USS has no parser API, so it is written as-is.",
            RequiresApproval = true)]
        public static object Update(
            [McpDescription("Asset path (.uxml/.uss)")] string path,
            [McpDescription("Full file content")] string content)
        {
            var pathError = EnsureUiToolkitPath(path, ToolName.Of(typeof(UIToolkitTools), nameof(UIToolkitTools.Update)));
            if (pathError != null) return pathError;

            var fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath))
                return ToolError.FileNotFound(path, hint: "use uitoolkit_create for new files");

            var xmlError = ValidateUxmlSyntax(path, content);
            if (xmlError != null) return xmlError;

            return WriteAndImport(path, content, $"Updated '{path}'");
        }

        [McpTool("Create a PanelSettings asset (the render config a runtime UIDocument needs to show on screen). Conflicts if an asset already exists at path.",
            RequiresApproval = true,
            Effect = McpToolEffect.MutatesAdditively)]
        public static object CreatePanelSettings(
            [McpDescription("Asset path, e.g. 'Assets/UI/PanelSettings.asset'")] string path)
        {
            if (string.IsNullOrEmpty(path))
                return ToolError.InvalidArgument("path", path, hint: "provide a path ending in .asset, e.g. 'Assets/UI/PanelSettings.asset'");

            var assetPath = path;
            if (!assetPath.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
                assetPath += ".asset";

            if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(assetPath) != null)
                return ToolError.Conflict($"Cannot create PanelSettings '{assetPath}' — an asset already exists at that path.",
                    hint: "pick a different path, or asset_delete the existing asset first.");

            var dir = Path.GetDirectoryName(assetPath);
            if (!string.IsNullOrEmpty(dir) && !AssetDatabase.IsValidFolder(dir))
                Directory.CreateDirectory(Path.GetFullPath(dir));

            var settings = ScriptableObject.CreateInstance<PanelSettings>();
            AssetDatabase.CreateAsset(settings, assetPath);
            AssetDatabase.SaveAssets();

            return new
            {
                note = $"Created PanelSettings: '{assetPath}'",
                assetPath
            };
        }

        [McpTool("Ensure a UIDocument component on a GameObject and wire its VisualTreeAsset + PanelSettings. Without an explicit panelSettings: keeps the component's current one, else creates one at createPanelSettingsPath when given, else uses the first PanelSettings asset in the project.",
            RequiresApproval = true, SceneOnly = true,
            Effect = McpToolEffect.MutatesAdditively)]
        public static object AddDocument(
            GameObject gameObject,
            VisualTreeAsset uxml = null,
            PanelSettings panelSettings = null,
            [McpDescription("Where to create a PanelSettings asset when the project has none, e.g. 'Assets/UI/PanelSettings.asset'")] string createPanelSettingsPath = null)
        {
            var document = gameObject.GetComponent<UIDocument>();
            var panelSettingsCreated = false;

            // Resolve PanelSettings first so a failure leaves the scene unchanged.
            var resolved = panelSettings;
            if (resolved == null && document != null && document.panelSettings != null)
                resolved = document.panelSettings;
            if (resolved == null && !string.IsNullOrEmpty(createPanelSettingsPath))
            {
                var assetPath = createPanelSettingsPath;
                if (!assetPath.EndsWith(".asset", StringComparison.OrdinalIgnoreCase)) assetPath += ".asset";
                if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(assetPath) != null)
                    return ToolError.Conflict($"Cannot create PanelSettings '{assetPath}' — an asset already exists at that path.",
                        hint: "pass it via panelSettingsPath instead, or pick a different createPanelSettingsPath.");
                var missingFolder = AssetFolders.EnsureParentFolder(assetPath);
                if (missingFolder != null) return missingFolder;
                resolved = ScriptableObject.CreateInstance<PanelSettings>();
                AssetDatabase.CreateAsset(resolved, assetPath);
                AssetDatabase.SaveAssets();
                panelSettingsCreated = true;
            }
            if (resolved == null)
            {
                var guids = AssetDatabase.FindAssets("t:PanelSettings");
                if (guids.Length == 0)
                    return ToolError.Conflict("No PanelSettings asset found in the project — a UIDocument needs one to render.",
                        hint: "pass createPanelSettingsPath (e.g. 'Assets/UI/PanelSettings.asset') to create one.");
                resolved = AssetDatabase.LoadAssetAtPath<PanelSettings>(AssetDatabase.GUIDToAssetPath(guids[0]));
            }

            if (document == null)
                document = Undo.AddComponent<UIDocument>(gameObject);
            Undo.RecordObject(document, "Configure UIDocument");
            document.panelSettings = resolved;
            if (uxml != null)
                document.visualTreeAsset = uxml;

            return new
            {
                path = ToolHelpers.GameObjectToPath(gameObject),
                visualTreeAsset = document.visualTreeAsset != null ? AssetDatabase.GetAssetPath(document.visualTreeAsset) : null,
                panelSettings = AssetDatabase.GetAssetPath(resolved),
                panelSettingsCreated
            };
        }

        // Live panel inspection

        [McpTool("Query LIVE UI Toolkit panels: walk every UIDocument's runtime element tree with optional name/class/type filters. Panels only exist while a document is enabled with an active panel — in edit mode the result is typically empty (play mode is the real probe).")]
        public static object QueryLive(
            [McpDescription("Element name substring filter (case-insensitive). Omit for all.")] string nameFilter = null,
            [McpDescription("USS class filter (exact). Omit for all.")] string classFilter = null,
            [McpDescription("Element C# type name substring filter, e.g. 'Button' (case-insensitive). Omit for all.")] string typeFilter = null,
            [McpDescription("Max matches")] int maxResults = 50)
        {
            var documents = ObjectFindCompat.All<UIDocument>(FindObjectsInactive.Exclude);
            var results = new List<object>();
            var liveDocuments = 0;
            var matchCount = 0;

            foreach (var document in documents)
            {
                var root = document.rootVisualElement;
                if (root == null) continue; // No live panel in edit mode or on a disabled document.
                liveDocuments++;
                var documentPath = ToolHelpers.GameObjectToPath(document.gameObject);
                WalkLiveTree(root, documentPath, nameFilter, classFilter, typeFilter, maxResults, results, ref matchCount);
            }

            return new
            {
                documentCount = documents.Length,
                liveDocuments,
                matchCount,
                truncated = matchCount > results.Count,
                results,
                note = liveDocuments == 0
                    ? "UIDocument panels only exist in play mode (or while a runtime panel is active) — rootVisualElement is null in edit mode, so an empty result outside play mode is expected, not an error."
                    : null
            };
        }

        [McpTool("Inspect ONE GameObject's UIDocument live element tree — the 'why is my element 0x0' probe (resolvedWidth/Height + worldBound + displayed per element). NotFound if the GameObject has no UIDocument. rootVisualElement is null in edit mode / before the panel runs, so outside play mode this honestly returns available:false with a note rather than erroring.")]
        public static object QueryTree(
            GameObject gameObject,
            [McpDescription("Element name substring filter (case-insensitive). Omit for all.")] string nameFilter = null,
            [McpDescription("USS class filter (exact). Omit for all.")] string classFilter = null,
            [McpDescription("Max matches")] int maxResults = 100)
        {
            var document = gameObject.GetComponent<UIDocument>();
            if (document == null)
                return ToolError.NotFound("UIDocument", ToolHelpers.GameObjectToPath(gameObject),
                    hint: "add one with uitoolkit_add_document first, then query in play mode.");

            var root = document.rootVisualElement;
            if (root == null)
                return new
                {
                    available = false,
                    gameObject = ToolHelpers.GameObjectToPath(gameObject),
                    note = "The UIDocument has no live panel — rootVisualElement is null. Panels only build while the document is enabled with an active PanelSettings (typically play mode). This is expected outside play mode, not an error.",
                    panelSettings = document.panelSettings != null ? AssetDatabase.GetAssetPath(document.panelSettings) : null,
                    visualTreeAsset = document.visualTreeAsset != null ? AssetDatabase.GetAssetPath(document.visualTreeAsset) : null
                };

            var results = new List<object>();
            var matchCount = 0;
            WalkTree(root, nameFilter, classFilter, maxResults, results, ref matchCount);

            return new
            {
                available = true,
                gameObject = ToolHelpers.GameObjectToPath(gameObject),
                matchCount,
                truncated = matchCount > results.Count,
                elements = results
            };
        }

        // Helpers

        static void WalkTree(VisualElement element, string nameFilter, string classFilter,
            int maxResults, List<object> results, ref int matchCount)
        {
            var nameOk = string.IsNullOrEmpty(nameFilter) ||
                (!string.IsNullOrEmpty(element.name) && element.name.IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) >= 0);
            var classOk = string.IsNullOrEmpty(classFilter) || element.ClassListContains(classFilter);

            if (nameOk && classOk)
            {
                matchCount++;
                if (results.Count < maxResults)
                    results.Add(DescribeElement(element));
            }

            var hierarchy = element.hierarchy;
            for (var i = 0; i < hierarchy.childCount; i++)
                WalkTree(hierarchy[i], nameFilter, classFilter, maxResults, results, ref matchCount);
        }

        static object DescribeElement(VisualElement element)
        {
            var bound = element.worldBound;
            return new
            {
                name = string.IsNullOrEmpty(element.name) ? null : element.name,
                typeName = element.GetType().Name,
                classes = element.GetClasses().ToArray(),
                displayed = element.resolvedStyle.display != DisplayStyle.None,
                worldBound = new { x = bound.x, y = bound.y, width = bound.width, height = bound.height },
                resolvedWidth = element.resolvedStyle.width,
                resolvedHeight = element.resolvedStyle.height
            };
        }

        static McpToolResult EnsureUiToolkitPath(string path, string toolName)
        {
            if (!string.IsNullOrEmpty(path))
            {
                if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    return ToolError.InvalidArgument(
                        $"{toolName} only writes UI Toolkit files. Got a C# path: '{path}'.",
                        hint: "use script_create / script_update for C# scripts");
                foreach (var ext in s_writableExtensions)
                    if (path.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                        return null;
            }
            return ToolError.InvalidArgument(
                $"{toolName} only writes {string.Join("/", s_writableExtensions)} files. Got '{path}'.");
        }

        static McpToolResult ValidateUxmlSyntax(string path, string content)
        {
            if (!path.EndsWith(".uxml", StringComparison.OrdinalIgnoreCase))
                return null; // USS has no editor parser API, so the importer checks it.
            try
            {
                XDocument.Parse(content);
            }
            catch (System.Xml.XmlException ex)
            {
                return ToolError.InvalidArgument(
                    $"Malformed UXML (not well-formed XML): {ex.Message}",
                    hint: $"line {ex.LineNumber}, position {ex.LinePosition} — nothing was written; fix the XML and retry.");
            }
            return null;
        }

        static object WriteAndImport(string path, string content, string successPrefix)
        {
            var fullPath = Path.GetFullPath(path);
            var isUxml = path.EndsWith(".uxml", StringComparison.OrdinalIgnoreCase);

            if (File.Exists(fullPath) && File.ReadAllText(fullPath) == content)
                return $"{successPrefix} (no change — file already has identical content).";

            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllText(fullPath, content);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);

            if (isUxml)
            {
                // Valid XML can still fail the UXML import, for example on an unknown element type.
                var tree = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(path);
                if (tree == null)
                    return ToolError.Conflict($"{successPrefix} — but Unity did not import it as a VisualTreeAsset.",
                        hint: "ensure the path is under Assets/ and the root element is <ui:UXML xmlns:ui=\"UnityEngine.UIElements\">; check the console for importer errors.");
                return new
                {
                    note = successPrefix,
                    assetPath = path,
                    isValidXml = true, // ValidateUxmlSyntax ran before the write.
                    loadedAsVisualTreeAsset = true,
                    importedAs = nameof(VisualTreeAsset)
                };
            }

            var balanced = BracesBalanced(content);
            var styleSheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(path);
            return new
            {
                note = successPrefix,
                assetPath = path,
                balanced,
                loadedAsStyleSheet = styleSheet != null,
                importedAs = styleSheet != null ? nameof(StyleSheet) : null
            };
        }

        // Advisory only, so it never refuses a write. It counts every brace, including those in strings and comments.
        static bool BracesBalanced(string content)
        {
            if (string.IsNullOrEmpty(content)) return true;
            var open = 0;
            var close = 0;
            foreach (var c in content)
            {
                if (c == '{') open++;
                else if (c == '}') close++;
            }
            return open == close;
        }

        static void WalkLiveTree(VisualElement element, string documentPath, string nameFilter, string classFilter,
            string typeFilter, int maxResults, List<object> results, ref int matchCount)
        {
            if (MatchesLiveFilters(element, nameFilter, classFilter, typeFilter))
            {
                matchCount++;
                if (results.Count < maxResults)
                    results.Add(DescribeLiveElement(element, documentPath));
            }

            var hierarchy = element.hierarchy;
            for (var i = 0; i < hierarchy.childCount; i++)
                WalkLiveTree(hierarchy[i], documentPath, nameFilter, classFilter, typeFilter, maxResults, results, ref matchCount);
        }

        static bool MatchesLiveFilters(VisualElement element, string nameFilter, string classFilter, string typeFilter)
        {
            if (!string.IsNullOrEmpty(nameFilter) &&
                (string.IsNullOrEmpty(element.name) || element.name.IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) < 0))
                return false;
            if (!string.IsNullOrEmpty(classFilter) && !element.ClassListContains(classFilter))
                return false;
            if (!string.IsNullOrEmpty(typeFilter) &&
                element.GetType().Name.IndexOf(typeFilter, StringComparison.OrdinalIgnoreCase) < 0)
                return false;
            return true;
        }

        static object DescribeLiveElement(VisualElement element, string documentPath)
        {
            var bound = element.worldBound;
            return new
            {
                document = documentPath,
                elementName = string.IsNullOrEmpty(element.name) ? null : element.name,
                type = element.GetType().Name,
                classes = element.GetClasses().ToArray(),
                childCount = element.hierarchy.childCount,
                worldBound = new { x = bound.x, y = bound.y, width = bound.width, height = bound.height },
                resolvedStyle = new
                {
                    display = element.resolvedStyle.display,
                    visibility = element.resolvedStyle.visibility,
                    opacity = element.resolvedStyle.opacity,
                    width = element.resolvedStyle.width,
                    height = element.resolvedStyle.height
                },
                text = (element as TextElement)?.text
            };
        }

        private static object ConvertElement(XElement element)
        {
            if (element == null) return null;
            var name = element.Attribute("name")?.Value;
            var classAttr = element.Attribute("class")?.Value;
            var classes = string.IsNullOrEmpty(classAttr)
                ? System.Array.Empty<string>()
                : classAttr.Split(' ').Where(s => s.Length > 0).ToArray();

            var attrs = new System.Collections.Generic.Dictionary<string, string>();
            foreach (var a in element.Attributes())
            {
                if (a.Name.LocalName == "name" || a.Name.LocalName == "class") continue;
                attrs[a.Name.LocalName] = a.Value;
            }

            var children = element.Elements().Select(ConvertElement).ToList();

            return new
            {
                tag = element.Name.LocalName,
                name,
                classes,
                attributes = attrs,
                childCount = children.Count,
                children
            };
        }
    }
}
