// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    [McpToolGroup("Editor")]
    internal static class EditorTools
    {
        // Tools

        [McpTool("Get currently selected objects in the Unity editor.")]
        public static object GetSelection()
        {
            return Selection.objects.Select(obj =>
            {
                string path = null;
                string assetPath = null;
                if (obj is GameObject go) path = ToolHelpers.GameObjectToPath(go);
                else
                {
                    var ap = AssetDatabase.GetAssetPath(obj);
                    if (!string.IsNullOrEmpty(ap)) assetPath = ap;
                }
                return new
                {
                    name = obj.name,
                    type = obj.GetType().Name,
                    path,
                    assetPath
                };
            }).ToArray();
        }

        [McpTool("Select objects in the editor by hierarchy paths.", RequiresApproval = true)]
        public static object SetSelection(
            [McpDescription("GameObject hierarchy paths or asset paths to select")] string[] paths)
        {
            var objects = new System.Collections.Generic.List<UnityEngine.Object>();
            var notFound = new System.Collections.Generic.List<string>();
            foreach (var path in paths ?? new string[0])
            {
                var go = ToolHelpers.FindGameObjectByPath(path);
                if (go != null)
                    objects.Add(go);
                else
                {
                    var asset = AssetDatabase.LoadMainAssetAtPath(path);
                    if (asset != null)
                        objects.Add(asset);
                    else
                        notFound.Add(path);
                }
            }
            // Report paths that resolve to nothing so none is dropped silently.
            if (objects.Count == 0 && notFound.Count > 0)
                return ToolError.NotFound("GameObject or asset", string.Join(", ", notFound),
                    hint: "nothing was selected; gameobject_find or asset_find give the paths.");
            Selection.objects = objects.ToArray();
            return notFound.Count == 0
                ? (object)$"Selected {objects.Count} object(s)"
                : new { selected = objects.Count, notFound, note = "These paths resolved to nothing and were left out." };
        }

        [McpTool("Get Unity editor + project info: version, platform, project path, play state.")]
        public static object GetInfo()
        {
            return new
            {
                unityVersion = Application.unityVersion,
                platform = Application.platform,
                projectPath = Application.dataPath.Replace("/Assets", ""),
                companyName = Application.companyName,
                productName = Application.productName,
                isPlaying = EditorApplication.isPlaying,
                isPaused = EditorApplication.isPaused,
                isCompiling = Maxymum.Mcp.Editor.Unity.SafeEditorState.IsCompilingForReport(),
                buildTarget = EditorUserBuildSettings.activeBuildTarget,
                systemLanguage = Application.systemLanguage
            };
        }

        [McpTool("Enter Play mode and wait for transition.", RequiresApproval = true)]
        public static async Task<object> Play(CancellationToken cancellationToken = default)
        {
            if (EditorApplication.isPlaying)
                return "Already in Play mode";

            // Unity will not enter play mode over compile errors, so fail now and skip the timeout.
            if (EditorUtility.scriptCompilationFailed)
                return ToolError.Conflict("Unity does not enter Play mode while scripts have compile errors.",
                    hint: "script_get_compile_errors lists them; fix them first.");

            EditorApplication.isPlaying = true;
            await WaitForPlayModeStateAsync(PlayModeStateChange.EnteredPlayMode, 30, cancellationToken);
            return "Entered Play mode";
        }

        [McpTool("Pause or resume Play mode: paused true pauses, false resumes, omitted toggles.", RequiresApproval = true)]
        public static string Pause(
            [McpDescription("true = pause, false = resume. Omit to toggle — which pauses a running game and resumes a paused one.")] bool? paused = null)
        {
            // An explicit value, not only a toggle, so asking for "paused" on a paused game keeps it paused.
            EditorApplication.isPaused = paused ?? !EditorApplication.isPaused;
            var state = EditorApplication.isPaused ? "Paused" : "Unpaused";
            return EditorApplication.isPlaying
                ? state
                : $"{state} (not in Play mode: the next Play starts {(EditorApplication.isPaused ? "paused" : "running")})";
        }

        [McpTool("Stop Play mode and wait for transition.", RequiresApproval = true)]
        public static async Task<string> Stop(CancellationToken cancellationToken = default)
        {
            if (!EditorApplication.isPlaying)
                return "Not in Play mode";

            EditorApplication.isPlaying = false;
            await WaitForPlayModeStateAsync(PlayModeStateChange.EnteredEditMode, 30, cancellationToken);
            return "Stopped Play mode";
        }

        // The tool returns once the editor reaches the state, not when the flag that schedules it flips.
        private static Task WaitForPlayModeStateAsync(PlayModeStateChange target, int timeoutSeconds, CancellationToken ct)
        {
            var tcs = new TaskCompletionSource<bool>();
            var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

            Action<PlayModeStateChange> handler = null;
            handler = state =>
            {
                if (state != target) return;
                UnityEventBridge.PlayModeChanged -= handler;
                cts.Dispose();
                tcs.TrySetResult(true);
            };

            cts.Token.Register(() =>
            {
                UnityEventBridge.PlayModeChanged -= handler;
                if (ct.IsCancellationRequested) tcs.TrySetCanceled();
                else tcs.TrySetException(new TimeoutException($"Timed out waiting for {target} after {timeoutSeconds}s"));
            });

            UnityEventBridge.PlayModeChanged += handler;
            return tcs.Task;
        }

        /// <summary>Build the output schema for GetPlayModeState, so the server emits structuredContent for it.</summary>
        private static object GetPlayModeStateOutputSchema() => new
        {
            type = "object",
            properties = new
            {
                isPlaying = new { type = "boolean", description = "Editor is in play mode." },
                isPaused = new { type = "boolean", description = "Play mode is paused." },
                isCompiling = new { type = "boolean", description = "A script compile is in progress." },
            },
            required = new[] { "isPlaying", "isPaused", "isCompiling" },
            additionalProperties = false,
        };

        [McpTool("Check Play mode state and whether it's paused.",
                 OutputSchema = nameof(GetPlayModeStateOutputSchema))]
        public static object GetPlayModeState()
        {
            return new
            {
                isPlaying = EditorApplication.isPlaying,
                isPaused = EditorApplication.isPaused,
                isCompiling = Maxymum.Mcp.Editor.Unity.SafeEditorState.IsCompilingForReport()
            };
        }

        [McpTool("Advance one frame in Play mode. A running game is paused first, as Unity's Step button does; the result says so.", RequiresApproval = true)]
        public static object Step()
        {
            var refusal = StepRefusal(EditorApplication.isPlaying, EditorApplication.isPlayingOrWillChangePlaymode);
            if (refusal != null) return refusal;
            var wasPaused = EditorApplication.isPaused;
            EditorApplication.Step();
            return StepReport(wasPaused, Maxymum.Mcp.Editor.Unity.SafeEditorState.IsCompilingForReport(), EditorApplication.isPaused);
        }

        /// <summary>Explain why no frame can be stepped in this play mode state.</summary>
        /// <remarks>Starting and stopping get separate errors, since a starting session only needs a wait.</remarks>
        internal static McpToolResult StepRefusal(bool isPlaying, bool willBePlaying)
        {
            if (!isPlaying && willBePlaying)
                return ToolError.Conflict("Play mode is still starting, so there is no frame to step yet.",
                    hint: "wait until editor_get_play_mode_state reports isPlaying, then step.");
            if (!isPlaying)
                return ToolError.WrongMode("Play mode", "Edit mode",
                    hint: "call editor_play first to enter play mode.");
            if (!willBePlaying)
                return ToolError.Conflict("Play mode is stopping, so there is no frame to step.",
                    hint: "call editor_play to start a new play session, then step.");
            return null;
        }

        /// <summary>Describe the state a step leaves behind.</summary>
        /// <remarks>
        /// No person sees editor_step run, so the note says the game is paused and play mode changes are lost on stop.
        /// play_verify repeats it on every step, so keep it short.
        /// </remarks>
        internal static object StepReport(bool wasPaused, bool compiling, bool isPaused = true)
        {
            var note = !isPaused ? "The game is running."
                : wasPaused ? "Still PAUSED: the game moves on only via editor_step, a stepped play_* input or editor_pause."
                : "The game was running; stepping PAUSED it. It moves on only via editor_step, a stepped play_* input or editor_pause.";
            note += " Play mode: scene changes are discarded when play mode stops, so make lasting scene edits after editor_stop.";
            if (compiling)
                note += " A script compile is running and can reset the playing scene when it finishes.";
            return new { stepped = true, wasPaused, isPaused, note };
        }

        [McpTool("Execute a Unity menu item by full path, e.g. 'GameObject/Create Empty'. Some items open a MODAL dialog: it freezes the editor until a person answers it, this call does not return until then, and every other call waits behind it (reporting progress, when the client asked for it, that the editor is blocked).", RequiresApproval = true)]
        public static object ExecuteMenu(
            [McpDescription("Full path, e.g. 'File/Save' or 'GameObject/3D Object/Cube'")] string menuPath)
        {
            bool result = EditorApplication.ExecuteMenuItem(menuPath);
            if (result)
                return $"Executed menu item: {menuPath}";
            return ToolError.NotFound("Menu item", menuPath,
                hint: $"Menu paths match exactly, e.g. 'GameObject/3D Object/Cube'. Call {ToolName.Of(typeof(EditorTools), nameof(EditorTools.ListMenus))} for the ones that exist.");
        }

        [McpTool("Perform an undo.", RequiresApproval = true)]
        public static object UndoOp()
        {
            // PerformUndo does nothing silently on an empty stack. An unreadable stack lets the call go ahead.
            if (UndoRecords.TryRead(out var undo, out _) && undo.Count == 0)
                return ToolError.Conflict("Nothing to undo: the undo stack is empty.",
                    hint: "editor_get_undo_history shows what the stack holds.");
            var label = undo != null && undo.Count > 0 ? undo[undo.Count - 1] : null;
            Undo.PerformUndo();
            return string.IsNullOrEmpty(label) ? "Undo performed" : $"Undid '{label}'";
        }

        [McpTool("Perform a redo.", RequiresApproval = true)]
        public static object RedoOp()
        {
            if (UndoRecords.TryRead(out _, out var redo) && redo.Count == 0)
                return ToolError.Conflict("Nothing to redo: the redo stack is empty.",
                    hint: "Redo only follows an undo, and any new change after that undo clears it. "
                        + "editor_get_undo_history shows what the stack holds.");
            var label = redo != null && redo.Count > 0 ? redo[redo.Count - 1] : null;
            Undo.PerformRedo();
            return string.IsNullOrEmpty(label) ? "Redo performed" : $"Redid '{label}'";
        }

        [McpTool("Inspect the Unity undo stack: currentGroupName (label of the next Ctrl+Z), currentGroup (int id for editor_revert_to_group), plus undoRecords/redoRecords (newest last, capped). Read-only — call before editor_undo_op/editor_revert_to_group to see what will change.")]
        public static object GetUndoHistory(
            [McpDescription("Max records to return per list (undo + redo). Default 50.")] int limit = 50)
        {
            if (limit < 1) limit = 1;

            var currentGroupName = Undo.GetCurrentGroupName();
            var currentGroup = Undo.GetCurrentGroup();

            // Undo.GetRecords is not public on every version, so reflect it. Without it only the current group is reported.
            var undoRecords = new System.Collections.Generic.List<string>();
            var redoRecords = new System.Collections.Generic.List<string>();
            string note = null;

            var getRecords = typeof(Undo).GetMethod(
                "GetRecords",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static,
                null,
                new[] { typeof(System.Collections.Generic.List<string>), typeof(System.Collections.Generic.List<string>) },
                null);

            if (getRecords != null)
            {
                try { getRecords.Invoke(null, new object[] { undoRecords, redoRecords }); }
                catch (System.Exception ex)
                {
                    undoRecords.Clear();
                    redoRecords.Clear();
                    note = $"Undo.GetRecords threw ({ex.GetType().Name}); only currentGroupName is reliable.";
                }
            }
            else
            {
                note = "Undo.GetRecords is unavailable in this Unity version; only currentGroupName/currentGroup are reported.";
            }

            return new
            {
                currentGroupName,
                currentGroup,
                undoCount = undoRecords.Count,
                redoCount = redoRecords.Count,
                undoRecords = TailCapped(undoRecords, limit),
                redoRecords = TailCapped(redoRecords, limit),
                note
            };
        }

        private static string[] TailCapped(System.Collections.Generic.List<string> records, int limit)
        {
            if (records.Count <= limit) return records.ToArray();
            var start = records.Count - limit;
            var slice = new string[limit];
            records.CopyTo(start, slice, 0, limit);
            return slice;
        }

        [McpTool("Revert every undo operation down to (and including) the given group id, rolling back multiple steps at once. Get the id from editor_get_undo_history's currentGroup. Stronger than editor_undo_op (one step) — use to roll back a whole batch/sequence.",
            RequiresApproval = true)]
        public static string RevertToGroup(
            [McpDescription("Undo group id (int) to revert down to. From editor_get_undo_history.currentGroup.")] int group)
        {
            Undo.RevertAllDownToGroup(group);
            return $"Reverted all undo operations down to group {group}";
        }

        // Attention and discovery

        [McpTool("Flash/highlight a scene GameObject or asset in the Unity editor (EditorGUIUtility.PingObject). Resolves a hierarchy path to a scene object, else an asset path. Cheap collaborative hint — points the user at what you're working on.",
            RequiresApproval = false)]
        public static object PingObject(
            [McpDescription("Scene hierarchy path (e.g. 'Player/Weapon') or asset path (e.g. 'Assets/Prefabs/Enemy.prefab')")] string path)
        {
            if (string.IsNullOrEmpty(path))
                return ToolError.InvalidArgument("path is empty");

            UnityEngine.Object obj = ToolHelpers.FindGameObjectByPath(path);
            string kind = obj != null ? "gameObject" : null;
            if (obj == null)
            {
                obj = AssetDatabase.LoadMainAssetAtPath(path);
                if (obj != null) kind = "asset";
            }

            if (obj == null)
                return ToolError.NotFound("Object or asset", path,
                    hint: "expected a loaded-scene hierarchy path or an Assets/ asset path.");

            EditorGUIUtility.PingObject(obj);
            return new { pinged = path, kind, name = obj.name };
        }

        [McpTool("Open an asset in the Unity editor / external editor (AssetDatabase.OpenAsset). Scripts open at the given line in the user's IDE; scenes/prefabs open in their editors. NotFound if the path doesn't resolve.",
            RequiresApproval = false)]
        public static object OpenAsset(
            [McpDescription("Asset path, e.g. 'Assets/Scripts/Player.cs' or 'Assets/Scenes/Main.unity'")] string path,
            [McpDescription("Line to open at (scripts only). 0 = top. Default 0.")] int line = 0)
        {
            if (string.IsNullOrEmpty(path))
                return ToolError.InvalidArgument("path is empty");

            var obj = AssetDatabase.LoadMainAssetAtPath(path);
            if (obj == null)
                return ToolError.NotFound("Asset", path,
                    hint: "path must be under Assets/ and point at an imported asset.");

            bool opened = line > 0
                ? AssetDatabase.OpenAsset(obj, line)
                : AssetDatabase.OpenAsset(obj);
            return new { assetPath = path, line, opened, name = obj.name };
        }

        [McpTool("List open editor windows: {title, type, hasFocus, maximized}. Use type names with editor_focus_window / editor_maximize_window.")]
        public static object ListWindows()
        {
            var focused = EditorWindow.focusedWindow;
            return Resources.FindObjectsOfTypeAll<EditorWindow>()
                .Select(w => new
                {
                    title = w.titleContent != null ? w.titleContent.text : w.name,
                    type = w.GetType().FullName,
                    hasFocus = w == focused,
                    maximized = w.maximized
                })
                .ToArray();
        }

        [McpTool("Focus an open editor window by type name (full or short, e.g. 'SceneView' or 'UnityEditor.SceneView'). Changes editor UI focus only — non-destructive. NotFound if no open window matches.",
            RequiresApproval = false)]
        public static object FocusWindow(
            [McpDescription("Window type name — full ('UnityEditor.SceneView') or short ('SceneView')")] string typeName)
        {
            if (string.IsNullOrEmpty(typeName))
                return ToolError.InvalidArgument("typeName is empty");

            var window = FindOpenWindow(typeName);
            if (window == null)
                return ToolError.NotFound("Open editor window", typeName,
                    suggestion: ToolName.Of(typeof(EditorTools), nameof(EditorTools.ListWindows)));

            window.Focus();
            return new { focused = window.GetType().FullName };
        }

        [McpTool("Maximize or restore an open editor window by type name. Changes editor UI layout only — non-destructive. NotFound if no open window matches.",
            RequiresApproval = false)]
        public static object MaximizeWindow(
            [McpDescription("Window type name — full or short (see editor_list_windows)")] string typeName,
            [McpDescription("True = maximize, false = restore. Default true.")] bool maximize = true)
        {
            if (string.IsNullOrEmpty(typeName))
                return ToolError.InvalidArgument("typeName is empty");

            var window = FindOpenWindow(typeName);
            if (window == null)
                return ToolError.NotFound("Open editor window", typeName,
                    suggestion: ToolName.Of(typeof(EditorTools), nameof(EditorTools.ListWindows)));

            window.maximized = maximize;
            return new { type = window.GetType().FullName, maximized = window.maximized };
        }

        // Prefer the focused window on a tie, so repeated calls pick the same one.
        private static EditorWindow FindOpenWindow(string typeName)
        {
            EditorWindow match = null;
            foreach (var w in Resources.FindObjectsOfTypeAll<EditorWindow>())
            {
                var t = w.GetType();
                if (string.Equals(t.FullName, typeName, System.StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(t.Name, typeName, System.StringComparison.OrdinalIgnoreCase))
                {
                    if (match == null || w == EditorWindow.focusedWindow)
                        match = w;
                }
            }
            return match;
        }

        [McpTool("List Unity menu item paths registered via [MenuItem] (TypeCache scan), e.g. 'Assets/Create/...'. Pass filter (case-insensitive substring) for the item you want — the full list runs to hundreds of paths and grows with every package. Sorted and paged: totalCount/truncated say whether more exist, offset/limit walk them. Feed a path to editor_execute_menu instead of guessing. Built-in C++-side menus are not enumerable here.")]
        public static object ListMenus(
            [McpDescription("Case-insensitive substring filter on the menu path. Applied BEFORE paging.")] string filter = null,
            [McpDescription("Paths to skip, for paging.")] int offset = 0,
            [McpDescription("Paths to return.")] [McpRange(1, 1000)] int limit = 200)
        {
            if (offset < 0) return ToolError.InvalidArgument("offset", offset, hint: "0 or more");
            // Skip validate functions, since they are not invokable paths.
            var paths = new System.Collections.Generic.SortedSet<string>(System.StringComparer.Ordinal);
            foreach (var method in TypeCache.GetMethodsWithAttribute<MenuItem>())
            {
                foreach (var attr in method.GetCustomAttributes(typeof(MenuItem), false))
                {
                    var mi = attr as MenuItem;
                    if (mi == null || mi.validate) continue;
                    var path = mi.menuItem;
                    if (string.IsNullOrEmpty(path)) continue;
                    if (!string.IsNullOrEmpty(filter) &&
                        path.IndexOf(filter, System.StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    paths.Add(path);
                }
            }

            // Paged, since the unfiltered list runs to hundreds of paths. count is the length of menuPaths.
            var arr = paths.Skip(offset).Take(limit).ToArray();
            return new
            {
                count = arr.Length,
                totalCount = paths.Count,
                offset,
                truncated = offset + arr.Length < paths.Count,
                filter,
                menuPaths = arr,
            };
        }

        [McpTool("List all project tags.")]
        public static object GetTags()
        {
            return UnityEditorInternal.InternalEditorUtility.tags;
        }

        [McpTool("List the project's named layers with their index — the number a layer mask uses (1 << index). Empty slots are left out, so a list position is not an index.")]
        public static object GetLayers()
        {
            return Enumerable.Range(0, 32)
                .Select(i => new { name = LayerMask.LayerToName(i), index = i })
                .Where(l => !string.IsNullOrEmpty(l.name))
                .ToArray();
        }

        [McpTool("Return project identifiers: cloudProjectId (Unity Cloud UPID — empty if not linked), productGUID (local stable id), plus organizationId/userId when available. Prefer cloudProjectId for cross-machine refs.")]
        public static object GetProjectId()
        {
            // CloudProjectSettings changes namespace across versions, so find it by name.
            var cps = ToolHelpers.FindType("UnityEditor.CloudProjectSettings")
                      ?? ToolHelpers.FindType("UnityEditor.Connect.CloudProjectSettings");

            string cloudProjectId = null;
            if (cps != null)
                cloudProjectId = ReadStaticString(cps, "projectId");
            if (string.IsNullOrEmpty(cloudProjectId))
            {
#pragma warning disable CS0618 // cloudProjectId is deprecated in Unity 6 — kept as a fallback for older versions.
                cloudProjectId = PlayerSettings.cloudProjectId;
#pragma warning restore CS0618
            }

            return new
            {
                // Set once the project is linked to Unity Cloud under Project Settings > Services.
                cloudProjectId = cloudProjectId ?? "",
                // Stored in ProjectSettings.asset, so the team shares it and each project has its own.
                productGUID = PlayerSettings.productGUID.ToString(),
                productName = PlayerSettings.productName ?? "",
                companyName = PlayerSettings.companyName ?? "",
                bundleVersion = PlayerSettings.bundleVersion ?? "",
                isLinkedToUnityCloud = !string.IsNullOrEmpty(cloudProjectId),
                // These members vary across Unity versions, so they are read by name. A null drops the field from the output.
                organizationId = cps != null
                    ? (ReadStaticString(cps, "organizationId") ?? ReadStaticString(cps, "organizationKey") ?? "")
                    : null,
                organizationName = cps != null ? (ReadStaticString(cps, "organizationName") ?? "") : null,
                projectNameOnCloud = cps != null ? (ReadStaticString(cps, "projectName") ?? "") : null,
                userName = cps != null ? (ReadStaticString(cps, "userName") ?? "") : null
            };
        }

        private static string ReadStaticString(System.Type type, string memberName)
        {
            try
            {
                var prop = type.GetProperty(memberName,
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                if (prop != null) return prop.GetValue(null) as string;
                var field = type.GetField(memberName,
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                if (field != null) return field.GetValue(null) as string;
            }
            catch { /* A missing or throwing member reads as null. */ }
            return null;
        }
    }
}
