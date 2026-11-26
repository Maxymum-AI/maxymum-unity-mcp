// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity;
using UnityEditor;
using UnityEditorInternal;
using Object = UnityEngine.Object;

namespace Maxymum.Mcp.Tools
{
    /// <summary>
    /// Read Unity's Frame Debugger through its internal FrameDebuggerUtility, bound by reflection.
    /// Each call captures one frame and switches the debugger off again, since leaving it on freezes the editor views.
    /// A debugger already on belongs to the user, so a call reads that frame and leaves it as found.
    /// </summary>
    [McpToolGroup("FrameDebugger")]
    internal static class FrameDebuggerTools
    {
        const string UtilityTypeName =
            "UnityEditorInternal.FrameDebuggerInternal.FrameDebuggerUtility, UnityEditor.CoreModule";
        const string EventDataTypeName =
            "UnityEditorInternal.FrameDebuggerInternal.FrameDebuggerEventData, UnityEditor.CoreModule";
        const BindingFlags StaticAny = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags InstanceAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        sealed class Api
        {
            public MethodInfo SetEnabled, GetFrameEvents, GetFrameEventData, GetFrameEventInfoName,
                GetFrameEventObject, GetBatchBreakCauseStrings;
            public PropertyInfo Count, Limit, LocallySupported, Enabled;
            public Type EventDataType;

            public int EventCount => (int)Count.GetValue(null);
            public bool IsOn => (bool)Enabled.GetValue(null);
            public int CurrentLimit => (int)Limit.GetValue(null);
        }

        internal static bool CanBind() => Bind() != null;

        /// <summary>Test stand-ins for Unity's two internal types, set only through <see cref="UseInternalsForTests"/>.</summary>
        [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
        static (Type Utility, Type EventData)? s_internalsForTests;

        internal static IDisposable UseInternalsForTests(Type utility, Type eventData)
        {
            var prior = s_internalsForTests;
            s_internalsForTests = (utility, eventData);
            return new RestoreInternals(prior);
        }

        sealed class RestoreInternals : IDisposable
        {
            readonly (Type Utility, Type EventData)? _prior;
            public RestoreInternals((Type Utility, Type EventData)? prior) => _prior = prior;
            public void Dispose() => s_internalsForTests = _prior;
        }

        static Api Bind()
        {
            var t = s_internalsForTests?.Utility ?? Type.GetType(UtilityTypeName);
            var dataType = s_internalsForTests?.EventData ?? Type.GetType(EventDataTypeName);
            if (t == null || dataType == null) return null;
            var api = new Api
            {
                SetEnabled = t.GetMethod("SetEnabled", StaticAny, null, new[] { typeof(bool), typeof(int) }, null),
                GetFrameEvents = t.GetMethod("GetFrameEvents", StaticAny, null, Type.EmptyTypes, null),
                GetFrameEventData = t.GetMethod("GetFrameEventData", StaticAny, null, new[] { typeof(int), dataType }, null),
                GetFrameEventInfoName = t.GetMethod("GetFrameEventInfoName", StaticAny, null, new[] { typeof(int) }, null),
                GetFrameEventObject = t.GetMethod("GetFrameEventObject", StaticAny, null, new[] { typeof(int) }, null),
                GetBatchBreakCauseStrings = t.GetMethod("GetBatchBreakCauseStrings", StaticAny, null, Type.EmptyTypes, null),
                Count = t.GetProperty("count", StaticAny),
                Limit = t.GetProperty("limit", StaticAny),
                LocallySupported = t.GetProperty("locallySupported", StaticAny),
                // Public, but read through the seam so a test's stand-in answers it too.
                Enabled = (s_internalsForTests?.Utility ?? typeof(UnityEngine.FrameDebugger))
                    .GetProperty("enabled", StaticAny),
                EventDataType = dataType,
            };
            return api.SetEnabled == null || api.GetFrameEvents == null || api.GetFrameEventData == null
                   || api.GetFrameEventInfoName == null || api.GetFrameEventObject == null
                   || api.Count == null || api.Limit == null || api.LocallySupported == null
                   || api.Enabled == null
                ? null
                : api;
        }

        static McpToolResult Unavailable(Api api)
        {
            if (api == null)
                return ToolError.UnsupportedVersion("Unity", "The Frame Debugger's internal API is not available in this Unity version.");
            if (!(bool)api.LocallySupported.GetValue(null))
                return ToolError.Unsupported("This graphics device does not support the Frame Debugger.");
            return null;
        }

        static void Enable(Api api, bool on)
            => api.SetEnabled.Invoke(null, new object[] { on, ProfilerDriver.connectedProfiler });

        /// <summary>
        /// The latest call to take the debugger. Each call awaits the one before it.
        /// The switch, limit and pause are process wide, and parallel calls would interleave at every await and undo each other.
        /// A chain, not a lock, because every call runs on the main thread. It survives play mode changes since a call can span one.
        /// </summary>
        [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
        static Task s_lastCall = Task.CompletedTask;

        /// <summary>The debugger state one call found, which <see cref="Restore"/> puts back.</summary>
        sealed class Turn
        {
            /// <summary>The user already had the debugger on, so the call leaves it on at their selected <see cref="Limit"/>.</summary>
            public bool WasOn;
            public int Limit;
            public bool PausedByUs;
            public readonly TaskCompletionSource<bool> Done = new TaskCompletionSource<bool>();
        }

        /// <summary>
        /// Wait for earlier calls, then switch the debugger on as FrameDebuggerWindow does, pausing play mode first.
        /// An unfocused editor captures only while play mode is paused. The wait comes before the caller's clock starts.
        /// A debugger already on is left alone. The turn is saved before any switch, in case a reload kills the call.
        /// </summary>
        static async Task<Turn> BeginAsync(Api api)
        {
            var turn = new Turn();
            var previous = s_lastCall;
            s_lastCall = turn.Done.Task;
            await previous;
            try
            {
                turn.WasOn = api.IsOn;
                if (turn.WasOn) turn.Limit = api.CurrentLimit;
                else turn.PausedByUs = EditorApplication.isPlaying && !EditorApplication.isPaused;
                Remember(turn);
                if (turn.PausedByUs) EditorApplication.isPaused = true;
                if (!turn.WasOn) Enable(api, true);
                return turn;
            }
            catch
            {
                End(api, turn);   // switched off again, and the next call still gets its turn
                throw;
            }
        }

        /// <summary>Restore the debugger and hand it to the next call. The hand off sits in a finally, since a stuck turn stalls every later call. The saved record is cleared first because the next call writes its own.</summary>
        static void End(Api api, Turn turn)
        {
            try
            {
                Restore(api, turn);
            }
            finally
            {
                Forget();
                turn.Done.TrySetResult(true);
            }
        }

        /// <summary>Switch the debugger off and resume a game we paused, or put back the user's selected event in their own session.</summary>
        static void Restore(Api api, Turn turn)
        {
            if (turn.WasOn)
            {
                if (api.CurrentLimit != turn.Limit) api.Limit.SetValue(null, turn.Limit);
                return;
            }
            Enable(api, false);
            if (turn.PausedByUs && EditorApplication.isPlaying) EditorApplication.isPaused = false;
        }

        /// <summary>
        /// SessionState keys for the current turn. A domain reload kills a call before its finally runs, and only Unity's own window switches the debugger off.
        /// SessionState survives a reload and clears on restart, which matches how long such a leftover lasts.
        /// </summary>
        const string HeldKey = "MaxymumMcp.FrameDebugger.Held";
        const string WasOnKey = "MaxymumMcp.FrameDebugger.WasOn";
        const string LimitKey = "MaxymumMcp.FrameDebugger.Limit";
        const string PausedKey = "MaxymumMcp.FrameDebugger.PausedByUs";

        static void Remember(Turn turn)
        {
            SessionState.SetBool(WasOnKey, turn.WasOn);
            SessionState.SetInt(LimitKey, turn.Limit);
            SessionState.SetBool(PausedKey, turn.PausedByUs);
            SessionState.SetBool(HeldKey, true);
        }

        static void Forget()
        {
            SessionState.EraseBool(HeldKey);
            SessionState.EraseBool(WasOnKey);
            SessionState.EraseInt(LimitKey);
            SessionState.EraseBool(PausedKey);
        }

        /// <summary>
        /// Restore the debugger state that a call killed by a domain reload had found.
        /// Runs before each assembly reload and again on each domain load, so a debugger a dead call left on never reads as the user's.
        /// Never throws, since it runs among other reload handlers.
        /// </summary>
        internal static void RestoreInterruptedCall()
        {
            if (!SessionState.GetBool(HeldKey, false)) return;
            try
            {
                var api = Bind();
                if (api != null)
                    Restore(api, new Turn
                    {
                        WasOn = SessionState.GetBool(WasOnKey, false),
                        Limit = SessionState.GetInt(LimitKey, 0),
                        PausedByUs = SessionState.GetBool(PausedKey, false),
                    });
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning(
                    $"[Maxymum MCP] Could not restore the Frame Debugger after a reload: {ex.GetBaseException().Message}");
            }
            finally
            {
                Forget();
            }
        }

        [InitializeOnLoadMethod]
        static void RestoreAcrossReloads()
        {
            RestoreInterruptedCall();
            AssemblyReloadEvents.beforeAssemblyReload -= RestoreInterruptedCall;
            AssemblyReloadEvents.beforeAssemblyReload += RestoreInterruptedCall;
        }

        /// <summary>Repaint the editor views until the debugger reports events or time runs out.</summary>
        static async Task<int> WaitForEventsAsync(Api api, int timeoutSeconds)
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < timeoutSeconds)
            {
                InternalEditorUtility.RepaintAllViews();
                await ScreenshotHelpers.NextEditorUpdateAsync();
                var count = api.EventCount;
                if (count > 0) return count;
            }
            return 0;
        }

        static McpToolResult NothingCaptured(int timeoutSeconds)
            => ToolError.Conflict($"No rendering events were captured within {timeoutSeconds}s.",
                hint: EditorApplication.isPlaying
                    ? "keep the Game view open; raise timeoutSeconds if the editor is slow to render."
                    : "in edit mode the editor only renders while it is focused. Enter play mode (editor_play) " +
                      "and call this again: it pauses the game and captures that frame.");

        [McpTool("List the rendering events (draw calls, clears, blits, compute dispatches) of one frame, captured with Unity's Frame Debugger. Captures the next frame the editor's views render, reads it, and switches the Frame Debugger off again. If the Frame Debugger is already on (its window), reads the frame captured there and leaves it as it was. In play mode the game is paused for the capture and resumed after; in edit mode the editor must be focused to render. Use framedebugger_get_event for one event's details. Calls sent together run one after another, each with its own timeoutSeconds.")]
        public static async Task<object> ListEvents(
            [McpDescription("Index of the first event to return.")] int offset = 0,
            [McpDescription("Max events to return.")] [McpRange(1, 500)] int limit = 100,
            [McpDescription("Seconds to wait for a frame to be captured.")] [McpRange(1, 60)] int timeoutSeconds = 10)
        {
            var api = Bind();
            var unavailable = Unavailable(api);
            if (unavailable != null) return unavailable;
            if (offset < 0)
                return ToolError.InvalidArgument("offset", offset.ToString(), hint: "offset must be 0 or more.");

            var turn = await BeginAsync(api);
            try
            {
                var count = await WaitForEventsAsync(api, timeoutSeconds);
                if (count == 0) return NothingCaptured(timeoutSeconds);

                var frameEvents = api.GetFrameEvents.Invoke(null, null) as Array;
                var events = new List<object>();
                for (var i = offset; i < count && events.Count < limit; i++)
                {
                    var type = frameEvents != null && i < frameEvents.Length
                        ? ReadField(frameEvents.GetValue(i), "m_Type")
                        : null;
                    events.Add(new
                    {
                        index = i,
                        name = api.GetFrameEventInfoName.Invoke(null, new object[] { i }) as string,
                        type,
                        target = DescribeObject(api.GetFrameEventObject.Invoke(null, new object[] { i }) as Object)
                    });
                }

                return new
                {
                    totalEvents = count,
                    offset,
                    returned = events.Count,
                    truncated = offset + events.Count < count,
                    events
                };
            }
            finally
            {
                End(api, turn);
            }
        }

        [McpTool("Details of one Frame Debugger event: shader, pass, keywords, render target, vertex/index/instance counts, and why it could not be batched with the previous one. Captures a frame, steps the Frame Debugger to that event, reads it, and switches it off again. If it is already on (its window), reads the frame captured there and steps back to the event selected there. Calls sent together run one after another, each with its own timeoutSeconds.")]
        public static async Task<object> GetEvent(
            [McpDescription("Event index, as listed by framedebugger_list_events.")] int index,
            [McpDescription("Seconds to wait for the frame and the event data.")] [McpRange(1, 60)] int timeoutSeconds = 10)
        {
            var api = Bind();
            var unavailable = Unavailable(api);
            if (unavailable != null) return unavailable;

            var turn = await BeginAsync(api);
            try
            {
                var count = await WaitForEventsAsync(api, timeoutSeconds);
                if (count == 0) return NothingCaptured(timeoutSeconds);
                if (index < 0 || index >= count)
                    return ToolError.InvalidArgument("index", index.ToString(),
                        hint: $"the captured frame has {count} events (0..{count - 1}).");

                // limit counts from 1, so event N needs limit N+1.
                api.Limit.SetValue(null, index + 1);
                var data = Activator.CreateInstance(api.EventDataType, true);
                var clock = Stopwatch.StartNew();
                var ready = false;
                while (!ready && clock.Elapsed.TotalSeconds < timeoutSeconds)
                {
                    InternalEditorUtility.RepaintAllViews();
                    await ScreenshotHelpers.NextEditorUpdateAsync();
                    ready = api.GetFrameEventData.Invoke(null, new[] { (object)index, data }) is bool ok && ok;
                }
                if (!ready)
                    return ToolError.Conflict($"The Frame Debugger did not deliver event {index}'s data within {timeoutSeconds}s.",
                        hint: "raise timeoutSeconds, or keep a Scene or Game view visible.");

                var fields = DumpFields(data);
                var causes = api.GetBatchBreakCauseStrings?.Invoke(null, null) as string[];
                if (causes != null && fields.TryGetValue("batchBreakCause", out var cause) && cause is int c
                    && c >= 0 && c < causes.Length)
                    fields["batchBreakReason"] = causes[c];

                return new
                {
                    index,
                    totalEvents = count,
                    name = api.GetFrameEventInfoName.Invoke(null, new object[] { index }) as string,
                    target = DescribeObject(api.GetFrameEventObject.Invoke(null, new object[] { index }) as Object),
                    data = fields
                };
            }
            finally
            {
                End(api, turn);
            }
        }

        static object ReadField(object instance, string name)
        {
            var value = instance?.GetType().GetField(name, InstanceAny)?.GetValue(instance);
            return value is Enum ? value.ToString() : value;
        }

        static object DescribeObject(Object obj)
        {
            if (obj == null) return null;
            if (obj is UnityEngine.GameObject go) return ToolHelpers.GameObjectToPath(go);
            if (obj is UnityEngine.Component c) return $"{ToolHelpers.GameObjectToPath(c.gameObject)} ({c.GetType().Name})";
            return $"{obj.name} ({obj.GetType().Name})";
        }

        /// <summary>
        /// Read the event data's fields by name, so a field Unity adds or drops changes the output and does not break the tool.
        /// Drop the m_ prefix and skip unset values, since most fields apply to one kind of event only.
        /// </summary>
        internal static Dictionary<string, object> DumpFields(object data)
        {
            var result = new Dictionary<string, object>();
            foreach (var field in data.GetType().GetFields(InstanceAny))
            {
                object value;
                try { value = field.GetValue(data); }
                catch { continue; }
                var name = field.Name.StartsWith("m_") && field.Name.Length > 2
                    ? char.ToLowerInvariant(field.Name[2]) + field.Name.Substring(3)
                    : field.Name;
                switch (value)
                {
                    case null:
                    case false:
                    case 0:
                    case 0u:
                    case 0L:
                    case 0f:
                    case 0d:
                    case "":
                    case "0:0":
                        continue;
                    case string _:
                    case bool _:
                    case int _:
                    case uint _:
                    case long _:
                    case float _:
                    case double _:
                        result[name] = value; break;
                    case Enum e:
                        result[name] = e.ToString(); break;
                    case string[] strings:
                        if (strings.Length > 0) result[name] = strings;
                        break;
                    case IEnumerable _:
                        continue; // arrays of structs (shader property tables) are too large to be useful here
                    case Object unityObject:
                        result[name] = DescribeObject(unityObject); break;
                    default:
                        var text = value.ToString();
                        if (text != "0:0") result[name] = text;
                        break;
                }
            }
            return result;
        }
    }
}
