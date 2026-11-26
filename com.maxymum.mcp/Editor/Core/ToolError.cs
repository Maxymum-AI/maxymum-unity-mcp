// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace Maxymum.Mcp.Editor
{
    // Factories for McpToolResult errors with consistent `kind` values so AI clients
    // can branch on error class. Use these instead of raw McpToolResult.Error when
    // the failure matches one of the well-known categories below.
    //
    // It lives in the Editor assembly, not in Tools, because the argument binder
    // (UnityToolRegistration) returns errors on behalf of every tool call, and Tools depends on
    // Editor rather than the reverse.
    //
    // Kinds (closed set: a new one goes on this list, which ToolErrorKindsTests holds the code to):
    //   NotFound         — a named entity (GameObject, asset, type, etc.) was not found
    //   InvalidArgument  — an argument was malformed, out of range, or not in an allowed set
    //   WrongMode        — the editor is in the wrong state (e.g. play mode vs edit mode)
    //   Conflict         — the operation conflicts with current state (e.g. name collision)
    //   FileNotFound     — a file or asset path does not exist on disk
    //   MissingPackage   — a required Unity package is not installed
    //   Unsupported      — the operation isn't supported in this context or Unity version
    //   Failed           — Unity refused or reported failure (UnityRefused's default)
    //   BuildFailed      — a build ran and failed
    //   LoadFailed       — a file exists but could not be read as what it should be
    //   CaptureFailed    — Unity reported that a capture failed
    //   Timeout          — a wait ran out before the thing waited for happened
    //   Cancelled        — the caller, the person, or a teardown stopped the call
    //   PermissionDenied — the user did not approve the call
    //
    // ToolsHandler and batch_execute wrap an uncaught exception with
    // Unexpected (kind = exception type name), so tools should NOT wrap generic try/catch blocks
    // just to produce "Failed to X: {ex.Message}" errors — let the handler do it.
    [global::Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
    internal static class ToolError
    {
        /// <summary>Hook that explains why a bare type name is ambiguous, set by the Tools assembly at load.</summary>
        internal static Func<string, string> TypeAmbiguity;

        public static McpToolResult NotFound(string what, string value, string suggestion = null, string hint = null)
        {
            // Call an ambiguous path ambiguous, not missing. Every GameObject lookup ends here.
            if (what == "GameObject")
            {
                // The caller's hint assumes a missing object, so it is replaced.
                var why = Maxymum.Mcp.Editor.Unity.GameObjectPath.Explain(value);
                if (why != null)
                    return McpToolResult.Error($"GameObject path does not name one object: {why}",
                        hint: "Fix the path as the message says and retry; " + McpToolNames.GameObjectFind
                              + " returns exact paths, with a [n] after a name where siblings share it.",
                        kind: "InvalidArgument");
            }

            // An ambiguous type name resolves to nothing, so say so and replace the caller's missing type hint.
            if (what != null && what.EndsWith("type", StringComparison.OrdinalIgnoreCase) && TypeAmbiguity?.Invoke(value) is string ambiguous)
                return McpToolResult.Error(ambiguous,
                    hint: "Retry with the full name (namespace included) of the type meant.", kind: "InvalidArgument");

            var message = $"{what} not found: '{value}'";
            // The caller's hint wins. suggestion is the name of a tool that lists what exists.
            if (hint == null && suggestion != null)
                hint = $"Call {suggestion} to see what exists, then retry with an exact name.";
            if (what == "GameObject")
                hint = GameObjectLookupHint(value, hint);
            else if (hint == null && what != null && what.IndexOf("asset", StringComparison.OrdinalIgnoreCase) >= 0)
                hint = $"Call {McpToolNames.AssetFind} for the path of an asset that exists (paths start with Assets/ or Packages/).";
            return McpToolResult.Error(message, hint: hint, kind: "NotFound");
        }

        // Hint for a path that names nothing. Objects in an open prefab are on no scene path.
        static string GameObjectLookupHint(string path, string hint)
        {
            path = path ?? "";
            var parts = new List<string>();
            var trimmed = path.TrimStart('/');
            if (trimmed.Length > 0 && trimmed != path && Maxymum.Mcp.Editor.Unity.GameObjectPath.FindByPath(trimmed) != null)
                parts.Add($"Hierarchy paths have no leading '/': use '{trimmed}'.");
            else
            {
                var near = NearGameObjectPaths(path);
                if (near.Count > 0) parts.Add("Did you mean " + string.Join(" or ", near.Select(p => $"'{p}'")) + "?");
            }
            var stage = UnityEditor.SceneManagement.PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null)
                parts.Add($"A prefab is open in prefab mode ('{stage.assetPath}'); its objects are addressed from its root, '{stage.prefabContentsRoot?.name}'.");
            parts.Add(hint ?? $"Call {McpToolNames.GameObjectFind} or {McpToolNames.SceneGetHierarchy} for the exact path.");
            return string.Join(" ", parts);
        }

        // Up to three loaded objects named like the path's last segment. The walk is capped, so a huge scene costs little.
        static List<string> NearGameObjectPaths(string path)
        {
            var leaf = path.Substring(path.LastIndexOf('/') + 1).ToLowerInvariant();
            if (leaf.Length == 0) return new List<string>();
            int maxDistance = Math.Max(1, leaf.Length / 4), budget = 20000;
            var cache = new Maxymum.Mcp.Editor.Unity.GameObjectPath.Cache();
            var same = new List<string>();
            var close = new List<(int distance, string path)>();
            var pending = new Stack<Transform>(Maxymum.Mcp.Editor.Unity.GameObjectPath.AllRoots().Select(r => r.transform));
            while (pending.Count > 0 && budget-- > 0)
            {
                var t = pending.Pop();
                for (int i = 0; i < t.childCount; i++) pending.Push(t.GetChild(i));
                var name = t.name.ToLowerInvariant();
                if (name == leaf) same.Add(cache.ToPath(t));
                else if (Math.Abs(name.Length - leaf.Length) <= maxDistance)
                {
                    int d = ToolNameSuggester.Distance(name, leaf);
                    if (d <= maxDistance) close.Add((d, cache.ToPath(t)));
                }
            }
            return same.Count > 0
                ? same.Where(p => p != path).Take(3).ToList()
                : close.OrderBy(c => c.distance).Select(c => c.path).Take(3).ToList();
        }

        /// <summary>Report a GameObject that lacks a component, listing the ones it has.</summary>
        public static McpToolResult MissingComponent(string componentType, string gameObjectPath, string hint = null)
        {
            var go = Maxymum.Mcp.Editor.Unity.GameObjectPath.FindByPath(gameObjectPath);
            if (go == null) return NotFound("GameObject", gameObjectPath);
            var has = string.Join(", ", go.GetComponents<Component>().Where(c => c != null).Select(c => c.GetType().Name));
            return McpToolResult.Error($"'{gameObjectPath}' has no {componentType} component.",
                hint: $"Its components: {has}. " + (hint ?? $"Pass a GameObject that has a {componentType}, or add one first with {McpToolNames.ComponentAdd}."),
                kind: "NotFound");
        }

        /// <summary>Report an asset path that names the wrong kind of asset. expected is the caller's own phrase, such as "an image".</summary>
        public static McpToolResult WrongAssetType(string path, string expected, string hint = null)
        {
            var type = UnityEditor.AssetDatabase.GetMainAssetTypeAtPath(path);
            if (type == null) return NotFound("Asset", path, hint: hint);
            return McpToolResult.Error($"'{path}' is not {expected} (its type is {type.Name}).", hint: hint, kind: "InvalidArgument");
        }

        /// <summary>Report a missing serialized property and suggest the serialized name, since callers often pass the scripting name.</summary>
        public static McpToolResult PropertyNotFound(UnityEditor.SerializedObject so, string name, string listTool)
        {
            var near = NearPropertyNames(so, name ?? "");
            var owner = so.targetObject != null ? so.targetObject.GetType().Name : "The object";
            return McpToolResult.Error($"{owner} has no property '{name}'.",
                hint: (near.Count > 0 ? "Did you mean " + string.Join(" or ", near.Select(p => $"'{p}'")) + "? " : "")
                    + $"Properties go by their serialized names (Unity's own start with m_, e.g. m_Mass). Call {listTool} for every name this object has.",
                kind: "NotFound");
        }

        static List<string> NearPropertyNames(UnityEditor.SerializedObject so, string name)
        {
            string Squash(string s)
            {
                if (s.StartsWith("m_", StringComparison.Ordinal)) s = s.Substring(2);
                return s.Replace(" ", "").Replace("_", "").ToLowerInvariant();
            }
            var props = new List<(string path, string display)>();
            var it = so.GetIterator();
            if (it.Next(true))
                do props.Add((it.propertyPath, it.displayName)); while (it.Next(false));
            var want = Squash(name);
            var same = props.Where(p => Squash(p.path) == want || Squash(p.display) == want).Select(p => p.path).Distinct().Take(3).ToList();
            if (same.Count > 0) return same;
            return props.Select(p => (distance: ToolNameSuggester.Distance(Squash(p.path), want), p.path))
                .Where(x => x.distance <= 2).OrderBy(x => x.distance).Select(x => x.path).Distinct().Take(3).ToList();
        }

        /// <summary>
        /// Normalize a caller's search folder and check that it exists.
        /// AssetDatabase.FindAssets logs a console error for a missing folder and returns nothing.
        /// </summary>
        public static McpToolResult ValidateSearchFolder(ref string folder)
        {
            const string defaultFolder = "Assets";
            if (string.IsNullOrWhiteSpace(folder)) folder = defaultFolder;
            folder = folder.Replace('\\', '/').TrimEnd('/');
            if (folder.Length == 0) folder = defaultFolder;

            if (UnityEditor.AssetDatabase.IsValidFolder(folder)) return null;

            return NotFound("Folder", folder,
                hint: "Pass an existing project folder (default 'Assets'), or call asset_list_folder " +
                      "to see what exists. Note assets don't have to be in the conventional " +
                      "locations — this project may organise them differently.");
        }

        /// <summary>
        /// Check that the editor is not playing, because the EditorSceneManager scene APIs throw in play mode.
        /// isPlaying is passed in so an EditMode test can cover both modes.
        /// </summary>
        public static McpToolResult RequireEditMode(bool isPlaying, string what, string message = null, string hint = null)
        {
            if (!isPlaying) return null;
            return McpToolResult.Error(
                message ?? "Operation requires edit mode; editor is in play mode",
                hint: hint ?? $"{what} cannot run while the editor is playing. Call editor_stop first. "
                    + "Note scene and GameObject changes made in play mode are discarded when play "
                    + "stops, so work done there does not persist — asset and script writes do.",
                kind: "WrongMode");
        }

        public static McpToolResult InvalidArgument(string name, object value, IEnumerable<string> allowed = null, string hint = null)
        {
            var sb = new StringBuilder();
            sb.Append("Invalid ").Append(name).Append(": '").Append(value).Append('\'');
            if (allowed != null)
            {
                sb.Append(". Allowed: ");
                bool first = true;
                foreach (var a in allowed)
                {
                    if (!first) sb.Append(", ");
                    sb.Append(a);
                    first = false;
                }
            }
            return McpToolResult.Error(sb.ToString(), hint: hint, kind: "InvalidArgument");
        }

        public static McpToolResult InvalidArgument(string message, string hint = null)
        {
            return McpToolResult.Error(message, hint: hint, kind: "InvalidArgument");
        }

        public static McpToolResult WrongMode(string expected, string actual, string hint = null)
        {
            var message = $"Operation requires {expected}; editor is in {actual}";
            return McpToolResult.Error(message, hint: hint, kind: "WrongMode");
        }

        public static McpToolResult Conflict(string message, string hint = null)
        {
            return McpToolResult.Error(message, hint: hint, kind: "Conflict");
        }

        public static McpToolResult FileNotFound(string path, string hint = null)
        {
            return McpToolResult.Error($"File not found: '{path}'",
                hint: hint ?? "Check the path: it is relative to the project folder (e.g. 'Assets/…') or absolute, and the file must exist on disk.",
                kind: "FileNotFound");
        }

        public static McpToolResult MissingPackage(string package, string hint = null)
        {
            var message = $"Required Unity package is not installed: {package}";
            return McpToolResult.Error(message, hint: hint ?? $"Install '{package}' via Package Manager.", kind: "MissingPackage");
        }

        public static McpToolResult Unsupported(string message, string hint = null)
        {
            return McpToolResult.Error(message, hint: hint, kind: "Unsupported");
        }

        /// <summary>Report that the installed package lacks an API this tool reaches by reflection.</summary>
        public static McpToolResult UnsupportedVersion(string package, string missing, string hint = null) =>
            McpToolResult.Error($"This tool does not support the installed {package} version.",
                hint: $"{Sentence(missing)} Nothing was changed. " +
                      (hint ?? $"Tell the user this tool needs a different {package} version, or reach the goal another way."),
                kind: "Unsupported");

        /// <summary>Report that Unity refused without a reason, and send the caller to the Console.</summary>
        public static McpToolResult UnityRefused(string message, string hint = null, string kind = "Failed") =>
            McpToolResult.Error(Sentence(message),
                hint: hint ?? $"Unity gave no reason here; anything it logged is in the Console ({McpToolNames.ConsoleGetLogs}). " +
                      "Check the arguments, try another way, or tell the user what failed.",
                kind: kind);

        /// <summary>Turn an exception a tool threw into an error for the person and the caller.</summary>
        public static McpToolResult Unexpected(Exception cause, string tool = null) =>
            McpToolResult.Error(UnexpectedMessage(cause), hint: UnexpectedHint(cause), kind: UnexpectedKind(cause), tool: tool);

        // Callers handle requested cancels first, so a cancel here is the tool's own time limit.
        static bool GaveUpWaiting(Exception cause) => cause is OperationCanceledException || cause is TimeoutException;

        public static string UnexpectedKind(Exception cause) => GaveUpWaiting(cause) ? "Timeout" : cause.GetType().Name;

        // The person can fix a file the OS would not let us touch, and the OS message names it.
        public static string UnexpectedMessage(Exception cause) =>
            GaveUpWaiting(cause) ? "The tool stopped waiting before it finished."
            : cause is IOException || cause is UnauthorizedAccessException
                ? "A file could not be read or written: " + Sentence(cause.Message)
                : "Something went wrong inside the tool. The details are in the Unity Console.";

        // The binder's rollback note travels on the exception.
        public static string UnexpectedHint(Exception cause) =>
            GaveUpWaiting(cause)
                ? $"It gave up on its own ({cause.GetType().Name}: {Sentence(cause.Message)}); nobody cancelled it. Call it " +
                  "again once; if it stops again, what it waits for is not happening: check the editor's state " +
                  "(compiling, play mode, a dialog) or tell the user." +
                  (Unity.CallRollback.NoteOn(cause) is string waitNote ? " " + waitNote : "")
            : $"The tool threw {cause.GetType().Name}: {Sentence(cause.Message)} This is a fault inside the tool, not a " +
            "refusal of your request: do not repeat the identical call. If the exception points at one of your arguments, " +
            "correct it and try once more; otherwise reach the goal another way, or tell the user what you were trying " +
            "to do and that this tool failed." +
            (Unity.CallRollback.NoteOn(cause) is string note ? " " + note : "");

        static string Sentence(string text)
        {
            text = (text ?? "").Trim();
            return text.Length == 0 || ".!?".IndexOf(text[text.Length - 1]) >= 0 ? text : text + ".";
        }

    }
}
