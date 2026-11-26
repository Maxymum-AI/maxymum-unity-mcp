// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Create a script from a built-in template.</summary>
    internal static partial class ScriptTools
    {
        [McpTool("Create a C# script from a template (MonoBehaviour, ScriptableObject, or EditorWindow). Triggers recompile; result includes new compile errors + deprecation warnings. Built-in templates are clean for current Unity, so script_check_deprecations not usually needed.", RequiresApproval = true, Precheck = nameof(CreateFromTemplatePrecheck),
            Effect = McpToolEffect.MutatesAdditively)]
        public static async Task<object> CreateFromTemplate(
            [McpDescription("New script asset path")] string path,
            [McpDescription("Class name")] string className,
            [McpDescription("'MonoBehaviour', 'ScriptableObject', or 'EditorWindow'")] string templateType = "MonoBehaviour")
        {
            var precheck = CreateFromTemplatePrecheck(path, className, templateType);
            if (precheck != null) return precheck;

            var content = RenderScriptTemplate(className, templateType);
            var fullPath = Path.GetFullPath(path);
            var dir = Path.GetDirectoryName(fullPath);
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            // Skip the write and its recompile when a retry brings the same rendered template.
            if (File.Exists(fullPath) && File.ReadAllText(fullPath) == content)
                return CreatedMessage(templateType + " script", path, fullPath, noChange: true) +
                       "(no change — file already exists with identical content).";

            return await WriteAndReportAsync(fullPath, content,
                CreatedMessage(templateType + " script", path, fullPath, noChange: false));
        }

        private static McpToolResult CreateFromTemplatePrecheck(string path, string className, string templateType)
        {
            var pathErr = EnsureCsharpScriptPath(path, ToolName.Of(typeof(ScriptTools), nameof(ScriptTools.CreateFromTemplate)));
            if (pathErr is McpToolResult mtr) return mtr;

            var content = RenderScriptTemplate(className, templateType);
            if (content == null)
                return ToolError.InvalidArgument("templateType", templateType,
                    allowed: new[] { "MonoBehaviour", "ScriptableObject", "EditorWindow" });

            var fullPath = Path.GetFullPath(path);
            if (File.Exists(fullPath) && File.ReadAllText(fullPath) != content)
                return ToolError.Conflict($"Cannot create script '{path}' — a file already exists at that path with different content.",
                    hint: "Use script_update to overwrite the existing file, or asset_delete it first.");
            return null;
        }

        private static string RenderScriptTemplate(string className, string templateType)
        {
            switch (templateType)
            {
                case "ScriptableObject":
                    return $@"using UnityEngine;

[CreateAssetMenu(fileName = ""{className}"", menuName = ""ScriptableObjects/{className}"")]
public class {className} : ScriptableObject
{{
}}
";
                case "EditorWindow":
                    return $@"using UnityEditor;
using UnityEngine;

public class {className} : EditorWindow
{{
    [MenuItem(""Window/{className}"")]
    public static void ShowWindow()
    {{
        GetWindow<{className}>(""{className}"");
    }}

    void OnGUI()
    {{
    }}
}}
";
                case "MonoBehaviour":
                    return $@"using UnityEngine;

public class {className} : MonoBehaviour
{{
    void Start()
    {{
    }}

    void Update()
    {{
    }}
}}
";
                default:
                    return null;
            }
        }
    }
}
