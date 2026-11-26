// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Maxymum.Mcp;
using Maxymum.Mcp.Core.Registration;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Events;
using UnityEngine;
using UnityEngine.Events;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Wire UnityEvents to target methods as persistent listeners that survive save and reload.</summary>
    [McpToolGroup("Event")]
    internal static class EventTools
    {
        private const BindingFlags InstanceMembers = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        // Tools

        [McpTool("Add a persistent listener to a UnityEvent: when the source event fires, call a method on the target. Mirrors the Inspector event list: a static listener passes a fixed staticArgument; a dynamic one (dynamic: true) passes the event's own value, e.g. a Slider's float or a Toggle's bool.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object AddListener(
            [McpDescription("Source GameObject hierarchy path (owns the UnityEvent)")] string sourceGameObjectPath,
            [McpDescription("Source component type, e.g. 'Button' or a MonoBehaviour type name")] string sourceComponentType,
            [McpDescription("UnityEvent field/property name, e.g. 'onClick', 'onValueChanged', or a custom UnityEvent field")] string eventFieldName,
            [McpDescription("Target GameObject hierarchy path (its method is invoked)")] string targetGameObjectPath,
            [McpDescription("Target component type, or 'GameObject' for built-ins like SetActive")] string targetComponentType,
            [McpDescription("Public method name on the target, e.g. 'SetActive'")] string targetMethod,
            [McpDescription("Optional static argument for a single-parameter target method. bool/int/float/string pass raw; an asset/scene path for an Object parameter. Omit for no-arg methods.")] JToken staticArgument = null,
            [McpDescription("Index if multiple of the source component type (0-based)")] int sourceIndex = 0,
            [McpDescription("Pass the event's own value to the method (a Slider's float, a Toggle's bool, an InputField's string) instead of a fixed argument")] bool dynamic = false)
        {
            if (!TryResolveEvent(sourceGameObjectPath, sourceComponentType, eventFieldName, sourceIndex, out var sourceComp, out var ev, out var err))
                return err;
            if (!TryResolveTarget(targetGameObjectPath, targetComponentType, out var targetInstance, out err))
                return err;

            var candidates = targetInstance.GetType()
                .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => m.Name == targetMethod && m.GetParameters().Length <= 1
                            && (m.ReturnType == typeof(void)))
                .ToArray();
            if (candidates.Length == 0)
                return ToolError.NotFound("Public void method", $"{targetComponentType}.{targetMethod}",
                    hint: "persistent listeners require a public, void-returning method with 0 or 1 parameters.");

            var wantArg = staticArgument != null && staticArgument.Type != JTokenType.Null;
            var valueType = EventValueType(ev.GetType());
            if (dynamic)
            {
                if (wantArg)
                    return ToolError.InvalidArgument("A listener is either dynamic or given a staticArgument, not both.",
                        hint: "Drop staticArgument to pass the event's value, or drop dynamic to pass a fixed one.");
                if (valueType == null)
                    return ToolError.InvalidArgument($"'{eventFieldName}' passes no value to its listeners, so a dynamic listener has nothing to receive.",
                        hint: "Leave dynamic out: give staticArgument for a one-parameter method, or nothing for a method without parameters.");
                var receiver = candidates.FirstOrDefault(m => m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == valueType);
                if (receiver == null)
                    return ToolError.InvalidArgument($"'{targetMethod}' has no {valueType.Name} parameter to receive the value '{eventFieldName}' passes.",
                        hint: $"The event passes a {valueType.Name}; pick a method on the target that takes one.");

                Undo.RecordObject(sourceComp, "Add UnityEvent listener");
                var addDynamic = typeof(UnityEventTools).GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .First(m => m.Name == nameof(UnityEventTools.AddPersistentListener) && m.IsGenericMethodDefinition
                                && m.GetGenericArguments().Length == 1);
                var call = Delegate.CreateDelegate(typeof(UnityAction<>).MakeGenericType(valueType), targetInstance, receiver);
                addDynamic.MakeGenericMethod(valueType).Invoke(null, new object[] { ev, call });
                return Wired(sourceComp, sourceComponentType, eventFieldName, targetGameObjectPath, targetMethod, ev, dynamicValue: valueType.Name);
            }

            var method = wantArg
                ? candidates.FirstOrDefault(m => m.GetParameters().Length == 1)
                : candidates.FirstOrDefault(m => m.GetParameters().Length == 0);
            if (method == null)
            {
                return wantArg
                    ? ToolError.InvalidArgument($"No 1-parameter overload of '{targetMethod}' to receive the static argument.",
                        hint: "omit staticArgument to bind a no-arg method.")
                    : ToolError.InvalidArgument($"'{targetMethod}' takes a parameter — provide staticArgument.",
                        hint: valueType != null
                            ? $"Give staticArgument for a fixed value, or dynamic: true to pass the {valueType.Name} '{eventFieldName}' carries."
                            : "single-parameter methods need a staticArgument value.");
            }

            // The persistent call list lives on the source component, so record it before the change.
            Undo.RecordObject(sourceComp, "Add UnityEvent listener");

            var bindErr = BindAndAdd(ev, targetInstance, method, staticArgument);
            if (bindErr != null) return bindErr;

            return Wired(sourceComp, sourceComponentType, eventFieldName, targetGameObjectPath, targetMethod, ev, dynamicValue: null);
        }

        static object Wired(Component sourceComp, string sourceComponentType, string eventFieldName, string targetGameObjectPath,
            string targetMethod, UnityEventBase ev, string dynamicValue)
        {
            EditorUtility.SetDirty(sourceComp);
            if (PrefabUtility.IsPartOfPrefabInstance(sourceComp))
                PrefabUtility.RecordPrefabInstancePropertyModifications(sourceComp);

            return new
            {
                source = $"{ToolHelpers.GameObjectToPath(sourceComp.gameObject)}/{sourceComponentType}",
                @event = eventFieldName,
                target = targetGameObjectPath,
                method = targetMethod,
                passes = dynamicValue,
                listenerCount = ev.GetPersistentEventCount()
            };
        }

        // Find the T of the UnityEvent<T> an event derives from, such as bool for Toggle.ToggleEvent.
        static Type EventValueType(Type eventType)
        {
            for (var t = eventType; t != null; t = t.BaseType)
                if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(UnityEvent<>))
                    return t.GetGenericArguments()[0];
            return null;
        }

        [McpTool("List persistent listeners on a UnityEvent: target, method, and call state per entry.")]
        public static object ListListeners(
            [McpDescription("GameObject hierarchy path")] string gameObjectPath,
            [McpDescription("Component type that owns the event")] string componentType,
            [McpDescription("UnityEvent field/property name, e.g. 'onClick'")] string eventFieldName,
            [McpDescription("Index if multiple of the component type")] int index = 0)
        {
            if (!TryResolveEvent(gameObjectPath, componentType, eventFieldName, index, out _, out var ev, out var err))
                return err;

            var listeners = new List<object>();
            for (int i = 0; i < ev.GetPersistentEventCount(); i++)
            {
                var target = ev.GetPersistentTarget(i);
                listeners.Add(new
                {
                    index = i,
                    target = target != null ? target.name : null,
                    targetType = target != null ? target.GetType().Name : null,
                    method = ev.GetPersistentMethodName(i),
                    state = ev.GetPersistentListenerState(i).ToString()
                });
            }
            return new { count = listeners.Count, listeners };
        }

        // Lost: the target, method and any serialized argument.
        [McpTool("Remove a persistent listener from a UnityEvent by index (see event_list_listeners).",
            RequiresApproval = true, Undoable = true, SceneOnly = true,
            Effect = McpToolEffect.Mutates)]
        public static object RemoveListener(
            [McpDescription("GameObject hierarchy path")] string gameObjectPath,
            [McpDescription("Component type that owns the event")] string componentType,
            [McpDescription("UnityEvent field/property name")] string eventFieldName,
            [McpDescription("Listener index to remove (0-based)")] int listenerIndex,
            [McpDescription("Index if multiple of the component type")] int index = 0)
        {
            if (!TryResolveEvent(gameObjectPath, componentType, eventFieldName, index, out var comp, out var ev, out var err))
                return err;
            if (listenerIndex < 0 || listenerIndex >= ev.GetPersistentEventCount())
                return ToolError.InvalidArgument("listenerIndex", listenerIndex,
                    hint: $"event has {ev.GetPersistentEventCount()} persistent listener(s).");

            Undo.RecordObject(comp, "Remove UnityEvent listener");
            UnityEventTools.RemovePersistentListener(ev, listenerIndex);
            EditorUtility.SetDirty(comp);
            if (PrefabUtility.IsPartOfPrefabInstance(comp))
                PrefabUtility.RecordPrefabInstancePropertyModifications(comp);

            return $"Removed listener {listenerIndex}; {ev.GetPersistentEventCount()} remain.";
        }

        [McpTool("Set a persistent listener's call state: 'Off', 'EditorAndRuntime', or 'RuntimeOnly'.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetListenerState(
            [McpDescription("GameObject hierarchy path")] string gameObjectPath,
            [McpDescription("Component type that owns the event")] string componentType,
            [McpDescription("UnityEvent field/property name")] string eventFieldName,
            [McpDescription("Listener index (0-based)")] int listenerIndex,
            [McpDescription("'Off', 'EditorAndRuntime', or 'RuntimeOnly'")] string state,
            [McpDescription("Index if multiple of the component type")] int index = 0)
        {
            if (!Enum.TryParse<UnityEventCallState>(state, true, out var callState))
                return ToolError.InvalidArgument("state", state,
                    allowed: new[] { "Off", "EditorAndRuntime", "RuntimeOnly" });
            if (!TryResolveEvent(gameObjectPath, componentType, eventFieldName, index, out var comp, out var ev, out var err))
                return err;
            if (listenerIndex < 0 || listenerIndex >= ev.GetPersistentEventCount())
                return ToolError.InvalidArgument("listenerIndex", listenerIndex,
                    hint: $"event has {ev.GetPersistentEventCount()} persistent listener(s).");

            Undo.RecordObject(comp, "Set UnityEvent listener state");
            ev.SetPersistentListenerState(listenerIndex, callState);
            EditorUtility.SetDirty(comp);
            if (PrefabUtility.IsPartOfPrefabInstance(comp))
                PrefabUtility.RecordPrefabInstancePropertyModifications(comp);

            return $"Set listener {listenerIndex} state to {callState}";
        }

        // Helpers

        private static McpToolResult BindAndAdd(UnityEventBase ev, object targetInstance, MethodInfo method, JToken staticArgument)
        {
            var ps = method.GetParameters();
            if (ps.Length == 0)
            {
                var action = (UnityAction)Delegate.CreateDelegate(typeof(UnityAction), targetInstance, method);
                UnityEventTools.AddVoidPersistentListener(ev, action);
                return null;
            }

            var pType = ps[0].ParameterType;
            // Convert first so a mismatched JSON type fails before anything is wired.
            if (pType == typeof(int) || pType == typeof(float) || pType == typeof(bool))
            {
                try
                {
                    if (pType == typeof(int)) staticArgument.Value<int>();
                    else if (pType == typeof(float)) staticArgument.Value<float>();
                    else staticArgument.Value<bool>();
                }
                catch (Exception ex) when (ex is FormatException || ex is InvalidCastException || ex is OverflowException)
                {
                    return ToolError.InvalidArgument("staticArgument", staticArgument.ToString(Newtonsoft.Json.Formatting.None),
                        hint: $"'{method.Name}' takes a {(pType == typeof(bool) ? "bool (true/false)" : pType == typeof(int) ? "int" : "float")}. Nothing was wired.");
                }
            }
            if (pType == typeof(int))
            {
                var a = (UnityAction<int>)Delegate.CreateDelegate(typeof(UnityAction<int>), targetInstance, method);
                UnityEventTools.AddIntPersistentListener(ev, a, staticArgument.Value<int>());
            }
            else if (pType == typeof(float))
            {
                var a = (UnityAction<float>)Delegate.CreateDelegate(typeof(UnityAction<float>), targetInstance, method);
                UnityEventTools.AddFloatPersistentListener(ev, a, staticArgument.Value<float>());
            }
            else if (pType == typeof(bool))
            {
                var a = (UnityAction<bool>)Delegate.CreateDelegate(typeof(UnityAction<bool>), targetInstance, method);
                UnityEventTools.AddBoolPersistentListener(ev, a, staticArgument.Value<bool>());
            }
            else if (pType == typeof(string))
            {
                var a = (UnityAction<string>)Delegate.CreateDelegate(typeof(UnityAction<string>), targetInstance, method);
                UnityEventTools.AddStringPersistentListener(ev, a, staticArgument.Value<string>() ?? "");
            }
            else if (typeof(UnityEngine.Object).IsAssignableFrom(pType))
            {
                var path = staticArgument.Value<string>();
                var arg = UnityObjectResolver.Resolve(pType, path, out _);
                if (arg == null)
                    return ToolError.NotFound(pType.Name, path ?? "<null>",
                        hint: "Object-parameter listeners need an asset or scene path resolving to that type.");
                var actionType = typeof(UnityAction<>).MakeGenericType(pType);
                var action = Delegate.CreateDelegate(actionType, targetInstance, method);
                var add = typeof(UnityEventTools).GetMethod(nameof(UnityEventTools.AddObjectPersistentListener))
                    .MakeGenericMethod(pType);
                add.Invoke(null, new object[] { ev, action, arg });
            }
            else
            {
                return ToolError.Unsupported($"Parameter type {pType.Name} is not supported for persistent listeners.",
                    hint: "supported: void (no arg), int, float, bool, string, or a UnityEngine.Object subtype.");
            }
            return null;
        }

        private static bool TryResolveEvent(string goPath, string compType, string eventField, int index,
            out Component comp, out UnityEventBase ev, out McpToolResult err)
        {
            comp = null; ev = null; err = null;

            var go = ToolHelpers.FindGameObjectByPath(goPath);
            if (go == null) { err = ToolError.NotFound("GameObject", goPath, suggestion: ToolName.Of(typeof(GameObjectTools), nameof(GameObjectTools.Find))); return false; }

            var type = ToolHelpers.FindType(compType);
            if (type == null) { err = ToolError.NotFound("Type", compType, suggestion: ToolName.Of(typeof(ComponentTools), nameof(ComponentTools.List))); return false; }

            var components = go.GetComponents(type);
            if (index < 0 || index >= components.Length)
            {
                err = ToolError.InvalidArgument($"Component index {index} out of range",
                    hint: $"GameObject has {components.Length} component(s) of type {type.Name}.");
                return false;
            }
            comp = components[index];

            ev = FindUnityEvent(comp, eventField);
            if (ev == null)
            {
                err = ToolError.NotFound("UnityEvent field", eventField,
                    hint: $"no UnityEvent named '{eventField}' on {type.Name}. Common: onClick, onValueChanged, onEndEdit, or a [SerializeField] UnityEvent field.");
                return false;
            }
            return true;
        }

        private static bool TryResolveTarget(string goPath, string compType, out object instance, out McpToolResult err)
        {
            instance = null; err = null;
            var go = ToolHelpers.FindGameObjectByPath(goPath);
            if (go == null) { err = ToolError.NotFound("Target GameObject", goPath, suggestion: ToolName.Of(typeof(GameObjectTools), nameof(GameObjectTools.Find))); return false; }

            if (string.Equals(compType, "GameObject", StringComparison.OrdinalIgnoreCase))
            {
                instance = go;
                return true;
            }

            var type = ToolHelpers.FindType(compType);
            if (type == null) { err = ToolError.NotFound("Target type", compType, suggestion: ToolName.Of(typeof(ComponentTools), nameof(ComponentTools.List))); return false; }
            var c = go.GetComponent(type);
            if (c == null)
            {
                err = ToolError.MissingComponent(type.Name, goPath);
                return false;
            }
            instance = c;
            return true;
        }

        // Properties match the name exactly. Fields match ignoring case and an m_ prefix, so onClick also finds m_OnClick.
        private static UnityEventBase FindUnityEvent(Component comp, string fieldName)
        {
            var type = comp.GetType();

            for (var t = type; t != null; t = t.BaseType)
            {
                var prop = t.GetProperty(fieldName, InstanceMembers);
                if (prop != null && typeof(UnityEventBase).IsAssignableFrom(prop.PropertyType)
                    && prop.GetValue(comp) is UnityEventBase pev)
                    return pev;
            }

            for (var t = type; t != null; t = t.BaseType)
            {
                foreach (var f in t.GetFields(InstanceMembers))
                {
                    if (!typeof(UnityEventBase).IsAssignableFrom(f.FieldType)) continue;
                    if (string.Equals(f.Name, fieldName, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(f.Name, "m_" + fieldName, StringComparison.OrdinalIgnoreCase)
                        || string.Equals("m_" + f.Name, fieldName, StringComparison.OrdinalIgnoreCase))
                    {
                        if (f.GetValue(comp) is UnityEventBase fev)
                            return fev;
                    }
                }
            }
            return null;
        }
    }
}
