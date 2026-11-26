// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp.Editor;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.VFX;

namespace Maxymum.Mcp.Tools
{
    /// <summary>VFX Graph tools for exposed properties and events, through the engine's <c>UnityEngine.VFX</c> module.</summary>
    /// <remarks>Graph nodes have no public editing API.</remarks>
    [McpToolGroup("VFX")]
    internal static class VfxTools
    {
        [McpTool("A VFX Graph asset's exposed properties (name and type) and its events. These are what a VisualEffect component can override (vfx_set_property) or trigger (vfx_control). The graph's nodes are not readable through Unity's public API.")]
        public static object GetAssetInfo([McpDescription("VFX Graph asset path (.vfx)")] VisualEffectAsset graph)
        {
            var asset = graph;
            var exposed = new List<VFXExposedProperty>();
            asset.GetExposedProperties(exposed);
            var events = new List<string>();
            asset.GetEvents(events);
            return new
            {
                asset = AssetDatabase.GetAssetPath(asset),
                exposedProperties = exposed.Select(p => new { p.name, type = p.type?.Name }).ToList(),
                events
            };
        }

        [McpTool("VisualEffect components in the loaded scenes, with their asset and live particle count, sorted by hierarchy path, paged.")]
        public static object ListComponents(
            [McpDescription("Index of the first effect to return.")] int offset = 0,
            [McpDescription("Max effects to return.")] [McpRange(1, 500)] int limit = 100)
        {
            if (offset < 0)
                return ToolError.InvalidArgument("offset", offset.ToString(), hint: "offset must be 0 or more.");
            var all = new List<VisualEffect>();
            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                foreach (var root in scene.GetRootGameObjects())
                    all.AddRange(root.GetComponentsInChildren<VisualEffect>(true));
            }
            var rows = all
                .Select(v => new
                {
                    gameObject = ToolHelpers.GameObjectToPath(v.gameObject),
                    asset = v.visualEffectAsset != null ? AssetDatabase.GetAssetPath(v.visualEffectAsset) : null,
                    v.aliveParticleCount,
                    v.pause
                })
                .OrderBy(r => r.gameObject, StringComparer.Ordinal)
                .ToList();
            var page = rows.Skip(offset).Take(limit).ToList();
            return new { totalCount = rows.Count, offset, truncated = offset + page.Count < rows.Count, effects = page };
        }

        [McpTool("A VisualEffect component: its asset, live particle count, pause state, and the current value of every exposed property (textures, meshes and other objects by asset path).")]
        public static object GetComponent(VisualEffect visualEffect)
        {
            var values = new List<object>();
            if (visualEffect.visualEffectAsset != null)
            {
                var exposed = new List<VFXExposedProperty>();
                visualEffect.visualEffectAsset.GetExposedProperties(exposed);
                foreach (var p in exposed)
                    values.Add(new { p.name, type = p.type?.Name, value = ReadValue(visualEffect, p.name, p.type) });
            }
            return new
            {
                gameObject = ToolHelpers.GameObjectToPath(visualEffect.gameObject),
                asset = visualEffect.visualEffectAsset != null ? AssetDatabase.GetAssetPath(visualEffect.visualEffectAsset) : null,
                visualEffect.aliveParticleCount,
                visualEffect.pause,
                exposedProperties = values
            };
        }

        [McpTool("Override one exposed property on a VisualEffect component. Value by type: number for float/int/uint, true/false for bool, {x,y(,z(,w))} for vectors, an asset path for Texture/Mesh.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetProperty(
            VisualEffect visualEffect,
            [McpDescription("Exposed property name, as listed by vfx_get_asset_info.")] string name,
            [McpDescription("New value (see the tool description for each type's shape).")] JToken value)
        {
            var type = ExposedType(visualEffect, name);
            if (type == null)
                return ToolError.NotFound("Exposed property", name,
                    hint: "vfx_get_asset_info lists the effect's exposed properties.");

            Undo.RecordObject(visualEffect, $"Set VFX property {name}");
            var error = Apply(visualEffect, name, type, value);
            if (error != null) return error;
            EditorUtility.SetDirty(visualEffect);
            return new { name, type = type.Name, value = ReadValue(visualEffect, name, type) };
        }

        [McpTool("Remove a VisualEffect component's override of one exposed property, so the asset's default applies again.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object ResetProperty(
            VisualEffect visualEffect,
            [McpDescription("Exposed property name.")] string name)
        {
            var type = ExposedType(visualEffect, name);
            if (type == null)
                return ToolError.NotFound("Exposed property", name,
                    hint: "vfx_get_asset_info lists the effect's exposed properties.");
            Undo.RecordObject(visualEffect, $"Reset VFX property {name}");
            visualEffect.ResetOverride(name);
            EditorUtility.SetDirty(visualEffect);
            return new { name, value = ReadValue(visualEffect, name, type) };
        }

        public enum VfxAction { Play, Stop, Reinit, SendEvent, Pause, Resume }

        [McpTool("Control a VisualEffect: Play, Stop, Reinit (restart from scratch), SendEvent (with eventName), Pause or Resume. Works in edit mode and play mode.",
            Effect = McpToolEffect.Mutates)]
        public static object Control(
            VisualEffect visualEffect,
            [McpDescription("Play, Stop, Reinit, SendEvent, Pause or Resume.")] VfxAction action,
            [McpDescription("Event to send, for SendEvent.")] string eventName = null)
        {
            switch (action)
            {
                case VfxAction.Play: visualEffect.Play(); break;
                case VfxAction.Stop: visualEffect.Stop(); break;
                case VfxAction.Reinit: visualEffect.Reinit(); break;
                case VfxAction.Pause: visualEffect.pause = true; break;
                case VfxAction.Resume: visualEffect.pause = false; break;
                case VfxAction.SendEvent:
                    if (string.IsNullOrEmpty(eventName))
                        return ToolError.InvalidArgument("eventName", "<empty>", hint: "SendEvent needs the event's name.");
                    var events = new List<string>();
                    visualEffect.visualEffectAsset?.GetEvents(events);
                    if (!events.Contains(eventName))
                        return ToolError.NotFound("Event", eventName,
                            hint: events.Count > 0 ? "events: " + string.Join(", ", events) : "the effect's asset declares no events.");
                    visualEffect.SendEvent(eventName);
                    break;
            }
            return new { action = action.ToString(), eventName, visualEffect.aliveParticleCount, visualEffect.pause };
        }

        // Values

        static Type ExposedType(VisualEffect effect, string name)
        {
            if (effect.visualEffectAsset == null || string.IsNullOrEmpty(name)) return null;
            var exposed = new List<VFXExposedProperty>();
            effect.visualEffectAsset.GetExposedProperties(exposed);
            return exposed.FirstOrDefault(p => p.name == name).type;
        }

        internal static object ReadValue(VisualEffect e, string name, Type type)
        {
            if (type == typeof(float)) return e.GetFloat(name);
            if (type == typeof(int)) return e.GetInt(name);
            if (type == typeof(uint)) return e.GetUInt(name);
            if (type == typeof(bool)) return e.GetBool(name);
            if (type == typeof(Vector2)) { var v2 = e.GetVector2(name); return new { v2.x, v2.y }; }
            if (type == typeof(Vector3)) return ToolHelpers.SerializeVector3(e.GetVector3(name));
            if (type == typeof(Vector4)) { var v = e.GetVector4(name); return new { v.x, v.y, v.z, v.w }; }
            if (type == typeof(Texture)) return AssetPathOf(e.GetTexture(name));
            if (type == typeof(Mesh)) return AssetPathOf(e.GetMesh(name));
            return null; // Other types, such as gradients and curves, are not read.
        }

        static string AssetPathOf(UnityEngine.Object o) => o == null ? null : AssetDatabase.GetAssetPath(o);

        /// <summary>Set an exposed property from a JSON value.</summary>
        internal static McpToolResult Apply(VisualEffect e, string name, Type type, JToken value)
        {
            try
            {
                if (type == typeof(float)) { e.SetFloat(name, value.Value<float>()); return null; }
                if (type == typeof(int)) { e.SetInt(name, value.Value<int>()); return null; }
                if (type == typeof(uint)) { e.SetUInt(name, value.Value<uint>()); return null; }
                if (type == typeof(bool)) { e.SetBool(name, value.Value<bool>()); return null; }
                if (type == typeof(Vector2)) { e.SetVector2(name, ToVector(value, 2)); return null; }
                if (type == typeof(Vector3)) { e.SetVector3(name, ToVector(value, 3)); return null; }
                if (type == typeof(Vector4)) { e.SetVector4(name, ToVector(value, 4)); return null; }
                if (type == typeof(Texture) || type == typeof(Mesh))
                {
                    var path = value.Value<string>();
                    var asset = AssetDatabase.LoadAssetAtPath(path, type);
                    if (asset == null) return ToolError.NotFound(type.Name, path);
                    if (asset is Texture t) e.SetTexture(name, t); else e.SetMesh(name, (Mesh)asset);
                    return null;
                }
            }
            catch (Exception ex) when (ex is FormatException || ex is InvalidCastException
                                       || ex is ArgumentException || ex is NullReferenceException)
            {
                return ToolError.InvalidArgument("value", value?.ToString(Newtonsoft.Json.Formatting.None),
                    hint: $"{name} is a {type.Name}; see the tool description for its value shape.");
            }
            return ToolError.Unsupported($"Setting a {type.Name} property is not supported by this tool.");
        }

        internal static Vector4 ToVector(JToken value, int components)
        {
            if (!(value is JObject o)) throw new FormatException("expected an object");
            var names = new[] { "x", "y", "z", "w" };
            var v = Vector4.zero;
            for (var i = 0; i < components; i++)
            {
                var c = o[names[i]];
                if (c == null) throw new FormatException($"missing {names[i]}");
                v[i] = c.Value<float>();
            }
            return v;
        }
    }
}
