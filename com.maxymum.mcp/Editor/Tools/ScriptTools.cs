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
    [McpToolGroup("Script")]
    internal static partial class ScriptTools
    {
        // A model sometimes routes docs or JSON through script_create, the only file tool that takes content. The hint steers it to answer with the text or use script_evaluate.
        private static object EnsureCsharpScriptPath(string path, string toolName)
        {
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                var ext = path?.LastIndexOf('.') >= 0
                    ? path.Substring(path.LastIndexOf('.'))
                    : "<no extension>";
                return ToolError.InvalidArgument(
                    $"{toolName} only writes C# scripts (.cs). Got '{path}' ({ext}).",
                    hint:
                    "If this was meant to be documentation or notes (README.md, etc.), give the " +
                    "content in your answer instead of writing a file. " +
                    "Only write it as a project file with `script_evaluate` + File.WriteAllText when " +
                    "Unity or another tool genuinely needs the file on disk (.json config consumed " +
                    "at runtime, .asmdef, etc.).");
            }
            return null;
        }

        // Tools

        [McpTool("Create a new C# script file. Triggers recompile and returns its diagnostics. Inside batch_execute, the writes compile once when the batch finishes and the batch result carries the diagnostics. Call script_check_deprecations first — this rejects high-confidence hits, so checking up front saves a round-trip.", RequiresApproval = true, Precheck = nameof(CreatePrecheck),
            Effect = McpToolEffect.MutatesAdditively)]
        public static async Task<object> Create(
            [McpDescription("Script path, e.g. 'Assets/Scripts/MyScript.cs'")] string path,
            [McpDescription("Full C# source")] string content)
        {
            var precheck = CreatePrecheck(path, content);
            if (precheck != null) return precheck;
            var outside = WriteRefusal(path);
            if (outside != null) return outside;

            var fullPath = Path.GetFullPath(path);
            var dir = Path.GetDirectoryName(fullPath);
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            // Skip an identical rewrite so a retry after a reload does not trigger another reload.
            if (File.Exists(fullPath) && File.ReadAllText(fullPath) == content)
                return CreatedMessage("script", path, fullPath, noChange: true) +
                       "(no change — file already exists with identical content).";

            return await WriteAndReportAsync(fullPath, content,
                CreatedMessage("script", path, fullPath, noChange: false));
        }

        /// <summary>Build the success line for a created script.</summary>
        /// <remarks>It carries the absolute path too, for a client whose working directory is not the project root.</remarks>
        internal static string CreatedMessage(string kindLabel, string path, string fullPath, bool noChange)
        {
            var head = $"Created {kindLabel}: '{path}' at {fullPath}";
            return noChange
                ? head + " (no change — file already exists with identical content)."
                : head;
        }
        private static McpToolResult CreatePrecheck(string path, string content)
        {
            var pathErr = EnsureCsharpScriptPath(path, ToolName.Of(typeof(ScriptTools), nameof(ScriptTools.Create)));
            if (pathErr is McpToolResult mtr) return mtr;
            // Identical content falls through to the skip in the body. Only different content is a conflict.
            var fullPath = Path.GetFullPath(path);
            if (File.Exists(fullPath) && File.ReadAllText(fullPath) != content)
                return ToolError.Conflict($"Cannot create script '{path}' — a file already exists at that path with different content.",
                    hint: "Use script_update to overwrite the existing file, or asset_delete it first.");
            return null;
        }

        /// <summary>Most characters one script_read returns.</summary>
        /// <remarks>The cut is announced, because a truncated read mistaken for a whole file can feed a bad script_update.</remarks>
        internal const int MaxReadChars = 50_000;

        /// <summary>Explain why script_read refuses a path.</summary>
        /// <remarks>It runs without approval, so a client steered by a downloaded asset could otherwise read tokens or ~/.ssh and send them on.</remarks>
        internal static McpToolResult ReadRefusal(string path, string fullPath) => PathRefusal(path, fullPath, "script_read reads");

        // The same check for script_create, update and append, so they write only inside this
        // project and its packages.
        internal static McpToolResult WriteRefusal(string path) => PathRefusal(path, Path.GetFullPath(path), "the script tools write");

        private static McpToolResult PathRefusal(string path, string fullPath, string verb)
        {
            if (McpPaths.IsUnder(fullPath, Path.GetFullPath(McpPaths.Persistent()))
                || McpPaths.IsUnder(fullPath, Path.GetFullPath(McpPaths.LibraryRoot("McpAuthToken"))))
                return ToolError.InvalidArgument("path", path,
                    hint: $"that folder holds this plugin's credentials (access tokens); {verb} nothing there.");

            if (McpPaths.IsUnder(fullPath, Path.GetFullPath(McpPaths.ProjectRoot))) return null;
            foreach (var package in UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages())
            {
                if (!string.IsNullOrEmpty(package.resolvedPath) && McpPaths.IsUnder(fullPath, Path.GetFullPath(package.resolvedPath)))
                    return null;
            }
            return ToolError.InvalidArgument("path", path,
                hint: $"{verb} files of this project and of the packages it uses; that path is outside both.");
        }

        [McpTool("Read a text file. Returns at most ~50KB; a longer file is cut at a line boundary and says which line to continue from. Use startLine/maxLines to read a window — e.g. around a script_find_in_file hit.")]
        public static object Read(
            [McpDescription("File path, absolute or relative to the project root. Any text file of this project or of a package it uses — not limited to .cs, and not limited to Assets/. The plugin's own credential folder (Library/MaxymumMcp) and Library/McpAuthToken are not readable.")] string path,
            [McpDescription("First line to return, 1-based. Default 1.")] int startLine = 1,
            [McpDescription("Maximum lines to return. 0 = as many as fit under the size cap.")] int maxLines = 0)
        {
            if (startLine < 1)
                return ToolError.InvalidArgument("startLine", startLine, hint: "lines are 1-based; pass 1 to read from the top");

            var fullPath = Path.GetFullPath(path);
            var refusal = ReadRefusal(path, fullPath);
            if (refusal != null) return refusal;
            if (!File.Exists(fullPath))
                return ToolError.FileNotFound(path);

            var text = File.ReadAllText(fullPath);

            if (startLine == 1 && maxLines <= 0 && text.Length <= MaxReadChars)
                return text;

            // Split and join on '\n' round trips exactly, since each '\r' stays on its line.
            var lines = text.Split('\n');
            if (startLine > lines.Length)
                return ToolError.InvalidArgument("startLine", startLine,
                    hint: $"the file has {lines.Length} lines");

            var sb = new StringBuilder();
            var taken = 0;
            for (int i = startLine - 1; i < lines.Length; i++)
            {
                if (maxLines > 0 && taken >= maxLines) break;
                // Always take the first line, however long, or a huge first line reads as an empty file.
                if (taken > 0 && sb.Length + 1 + lines[i].Length > MaxReadChars) break;
                if (taken > 0) sb.Append('\n');
                sb.Append(lines[i]);
                taken++;
            }

            var cutMidLine = sb.Length > MaxReadChars;
            if (cutMidLine) sb.Length = MaxReadChars;

            var lastLine = startLine + taken - 1;
            var bodyChars = sb.Length;
            if (startLine == 1 && lastLine == lines.Length && !cutMidLine)
                return sb.ToString();

            sb.Append("\n\n===== script_read: PARTIAL =====\n");
            sb.Append($"Lines {startLine}-{lastLine} of {lines.Length} ({bodyChars:N0} chars).\n");
            if (cutMidLine)
                sb.Append($"Line {lastLine} is longer than the {MaxReadChars:N0}-char cap and was cut "
                        + "mid-line; the rest of that line cannot be returned by this tool.\n");
            if (lastLine < lines.Length)
                sb.Append($"Continue with script_read(path: \"{path}\", startLine: {lastLine + 1}).\n");
            sb.Append("This is NOT the whole file. Do not script_update from it — you would write "
                    + "back only the part you saw.");
            return sb.ToString();
        }

        [McpTool("Replace entire content of a script file. Triggers recompile and returns its diagnostics; inside batch_execute the writes compile once when the batch finishes. Call script_check_deprecations first — this rejects high-confidence hits, so checking up front saves a round-trip.", RequiresApproval = true)]
        public static async Task<object> Update(
            [McpDescription("Script asset path")] string path,
            [McpDescription("New full C# source")] string content)
        {
            var pathErr = EnsureCsharpScriptPath(path, ToolName.Of(typeof(ScriptTools), nameof(ScriptTools.Update)));
            if (pathErr != null) return pathErr;
            var outside = WriteRefusal(path);
            if (outside != null) return outside;

            var fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath))
                return ToolError.FileNotFound(path);

            // Skip an identical rewrite so a retry after a reload does not trigger another reload.
            if (File.ReadAllText(fullPath) == content)
                return $"Updated script: '{path}' (no change — file content was already identical).";

            return await WriteAndReportAsync(fullPath, content, $"Updated script: '{path}'");
        }

        [McpTool("Append content to a script before the last closing brace. Triggers recompile; result includes new compile errors + deprecation warnings. Call script_check_deprecations first — this rejects high-confidence hits, so checking up front saves a round-trip.", RequiresApproval = true,
            Effect = McpToolEffect.MutatesAdditively)]
        public static async Task<object> Append(
            [McpDescription("Script asset path")] string path,
            [McpDescription("C# to insert before last closing brace")] string content)
        {
            var pathErr = EnsureCsharpScriptPath(path, ToolName.Of(typeof(ScriptTools), nameof(ScriptTools.Append)));
            if (pathErr != null) return pathErr;
            var outside = WriteRefusal(path);
            if (outside != null) return outside;

            var fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath))
                return ToolError.FileNotFound(path);

            var existing = File.ReadAllText(fullPath);

            // Each '}' at depth 0 overwrites lastBrace, so it ends on the first top level block's brace.
            // Braces inside strings and comments count too.
            int lastBrace = -1;
            int braceDepth = 0;
            for (int i = existing.Length - 1; i >= 0; i--)
            {
                if (existing[i] == '}')
                {
                    if (braceDepth == 0) lastBrace = i;
                    braceDepth++;
                }
                else if (existing[i] == '{')
                {
                    braceDepth--;
                }
            }

            if (lastBrace < 0)
            {
                if (string.IsNullOrWhiteSpace(existing))
                    return ToolError.Conflict("Script file is empty.",
                        hint: "Write the full script via script_update rather than appending to an empty file.");
                return ToolError.Conflict("No closing brace found in script — the file is malformed.",
                    hint: "Fix the brace balance with script_update, then retry append.");
            }

            // Insert before the first '}' from the end that reaches depth 2, else before lastBrace.
            // That is the class brace only when the class sits inside a namespace.
            int insertPos = lastBrace;
            int depth = 0;
            for (int i = existing.Length - 1; i >= 0; i--)
            {
                if (existing[i] == '}')
                {
                    depth++;
                    if (depth == 2)
                    {
                        insertPos = i;
                        break;
                    }
                }
                else if (existing[i] == '{')
                {
                    depth--;
                }
            }

            var newContent = existing.Insert(insertPos, content + "\n");
            return await WriteAndReportAsync(fullPath, newContent, $"Appended to script: '{path}'");
        }

        [McpTool("Replace an exact substring in a script (anchored edit). Fails if 'find' is absent, or matches more than once unless replaceAll. Triggers recompile; inside batch_execute it compiles when the batch finishes. Cheaper than rewriting the whole file with script_update.", RequiresApproval = true)]
        public static async Task<object> ReplaceText(
            [McpDescription("Script asset path")] string path,
            [McpDescription("Exact text to find. Include enough surrounding context to be unique.")] string find,
            [McpDescription("Replacement text")] string replacement,
            [McpDescription("Replace every occurrence instead of requiring a unique match")] bool replaceAll = false)
        {
            var pathErr = EnsureCsharpScriptPath(path, ToolName.Of(typeof(ScriptTools), nameof(ScriptTools.ReplaceText)));
            if (pathErr != null) return pathErr;

            var fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath))
                return ToolError.FileNotFound(path);

            var existing = File.ReadAllText(fullPath);
            var (newContent, error) = ReplaceExact(existing, find, replacement, replaceAll);
            if (error != null) return ToolError.InvalidArgument(error);
            if (newContent == existing)
                return $"Edited script: '{path}' (no change — replacement was identical).";

            return await WriteAndReportAsync(fullPath, newContent, $"Edited script: '{path}'");
        }

        /// <summary>Replace an exact substring once, or everywhere with replaceAll.</summary>
        internal static (string content, string error) ReplaceExact(string content, string find, string replacement, bool replaceAll)
        {
            if (string.IsNullOrEmpty(find)) return (null, "find string is empty");
            content ??= "";
            replacement ??= "";

            if (replaceAll)
            {
                if (!content.Contains(find)) return (null, "find string not found");
                return (content.Replace(find, replacement), null);
            }

            int first = content.IndexOf(find, StringComparison.Ordinal);
            if (first < 0) return (null, "find string not found");
            int second = content.IndexOf(find, first + find.Length, StringComparison.Ordinal);
            if (second >= 0)
                return (null, "find string is not unique (matches more than once) — add surrounding context, or set replaceAll=true");

            return (content.Substring(0, first) + replacement + content.Substring(first + find.Length), null);
        }
    }
}
