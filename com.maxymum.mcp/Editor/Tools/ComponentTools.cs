// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Maxymum.Mcp.Editor.Unity;

namespace Maxymum.Mcp.Tools
{
    [McpToolGroup("Component")]
    internal static class ComponentTools
    {
        /// <summary>Build the type not found error, with a hint to wait for the compile when a script of that name exists.</summary>
        private static object ComponentTypeNotFound(string componentType)
        {
            if (!string.IsNullOrEmpty(componentType))
            {
                var shortName = componentType;
                var dot = componentType.LastIndexOf('.');
                if (dot >= 0 && dot < componentType.Length - 1)
                    shortName = componentType.Substring(dot + 1);
                foreach (var guid in AssetDatabase.FindAssets($"t:MonoScript {shortName}"))
                {
                    var scriptPath = AssetDatabase.GUIDToAssetPath(guid);
                    if (System.IO.Path.GetFileNameWithoutExtension(scriptPath) == shortName)
                    {
                        return ToolError.NotFound("Component type", componentType,
                            hint: $"Script file exists at '{scriptPath}' but the type isn't in any loaded assembly — it likely hasn't compiled yet. Wait for the compile to finish (debug_wait_for_compilation), then retry. Script writes inside batch_execute compile only when the batch finishes.");
                    }
                }
            }
            return ToolError.NotFound("Component type", componentType, suggestion: ToolName.Of(typeof(ComponentTools), nameof(ComponentTools.ListAvailable)));
        }

        [McpTool("Add a component to a GameObject by type name, e.g. 'Rigidbody', 'BoxCollider', 'AudioSource'.", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object Add(
            [McpDescription("GameObject hierarchy path")] string gameObjectPath,
            [McpDescription("Type name, e.g. 'Rigidbody', 'BoxCollider', 'Light'")] string componentType)
        {
            var go = ToolHelpers.FindGameObjectByPath(gameObjectPath);
            if (go == null)
                return ToolError.NotFound("GameObject", gameObjectPath, suggestion: ToolName.Of(typeof(GameObjectTools), nameof(GameObjectTools.Find)));

            var type = ToolHelpers.FindType(componentType);
            if (type == null)
                return ComponentTypeNotFound(componentType);

            // Unity rejects a second DisallowMultipleComponent silently, so name the cause here.
            if (Attribute.IsDefined(type, typeof(DisallowMultipleComponent), inherit: true) && go.GetComponent(type) != null)
                return ToolError.Conflict(
                    $"GameObject '{gameObjectPath}' already has a {type.Name} and the type is marked [DisallowMultipleComponent].",
                    hint: $"Remove the existing {type.Name} first via component_remove, or skip this add.");

            var missing = new List<Type>();
            foreach (var attr in Attribute.GetCustomAttributes(type, typeof(RequireComponent), inherit: true))
            {
                var rc = (RequireComponent)attr;
                foreach (var reqType in new[] { rc.m_Type0, rc.m_Type1, rc.m_Type2 })
                {
                    if (reqType != null && !missing.Contains(reqType) && go.GetComponent(reqType) == null)
                        missing.Add(reqType);
                }
            }
            if (missing.Count > 0)
            {
                var names = string.Join(", ", missing.Select(t => t.Name));
                return ToolError.Conflict(
                    $"Cannot add {type.Name} to '{gameObjectPath}': missing required component(s) [{names}].",
                    hint: $"Add {names} first via component_add, then retry.");
            }

            // Read before the add, since afterwards the found component may be the new one.
            var existing = go.GetComponent(type);
            var component = Undo.AddComponent(go, type);
            if (component == null)
            {
                // Unity also refuses a second Rigidbody, Renderer and other built-ins that carry no DisallowMultipleComponent.
                if (existing != null)
                    return ToolError.Conflict(
                        $"'{gameObjectPath}' already has a {existing.GetType().Name}, and Unity allows only one per GameObject.",
                        hint: $"Use the existing {existing.GetType().Name} (component_get_properties / component_set_property), or remove it first via component_remove.");
                return ToolError.Conflict(
                    $"Failed to add component '{componentType}' to {gameObjectPath}: Unity refused it.",
                    hint: "Unity logs the reason to the Console — check console_get_logs. Common causes: the type conflicts with a component already on the GameObject, or it is abstract/editor-only.");
            }
            return $"Added {component.GetType().Name} to {gameObjectPath}";
        }

        // Lost: the component and every value serialized on it.
        [McpTool("Remove a component from a GameObject.", RequiresApproval = true, Undoable = true,
                 SceneOnly = true, Effect = McpToolEffect.Mutates)]
        public static object Remove(
            [McpDescription("GameObject hierarchy path")] string gameObjectPath,
            [McpDescription("Component type name")] string componentType,
            [McpDescription("Index if multiple of same type (0-based)")] int index = 0)
        {
            var go = ToolHelpers.FindGameObjectByPath(gameObjectPath);
            if (go == null)
                return ToolError.NotFound("GameObject", gameObjectPath, suggestion: ToolName.Of(typeof(GameObjectTools), nameof(GameObjectTools.Find)));

            var type = ToolHelpers.FindType(componentType);
            if (type == null)
                return ComponentTypeNotFound(componentType);

            var components = go.GetComponents(type);
            if (index < 0 || index >= components.Length)
                return ToolError.InvalidArgument($"Component index {index} out of range (found {components.Length})");

            var target = components[index];

            // Unity refuses to remove a required component without throwing, so check before and after.
            var dependents = DependentsOf(go, target);
            if (dependents.Count > 0)
                return ToolError.Conflict(
                    $"Cannot remove {target.GetType().Name} from '{gameObjectPath}': {string.Join(", ", dependents)} require{(dependents.Count == 1 ? "s" : "")} it ([RequireComponent]).",
                    hint: $"Remove {string.Join(", ", dependents)} first, then retry.");

            Undo.DestroyObjectImmediate(target);
            if (target != null)
                return ToolError.Conflict(
                    $"Unity refused to remove {target.GetType().Name} from '{gameObjectPath}'; it is still there.",
                    hint: "Unity logs the reason to the Console — check console_get_logs.");
            return $"Removed {componentType} from {gameObjectPath}";
        }

        // A requirement another component also meets does not block the removal.
        private static List<string> DependentsOf(GameObject go, Component target)
        {
            var result = new List<string>();
            var all = go.GetComponents<Component>();
            foreach (var other in all)
            {
                if (other == null || other == target) continue;
                foreach (RequireComponent rc in Attribute.GetCustomAttributes(other.GetType(), typeof(RequireComponent), inherit: true))
                {
                    foreach (var req in new[] { rc.m_Type0, rc.m_Type1, rc.m_Type2 })
                    {
                        if (req == null || !req.IsInstanceOfType(target)) continue;
                        if (all.Any(c => c != null && c != target && req.IsInstanceOfType(c))) continue;
                        var name = other.GetType().Name;
                        if (!result.Contains(name)) result.Add(name);
                    }
                }
            }
            return result;
        }

        [McpTool("List all components on a GameObject. 'index' is the component's index among those of its type — the index the other component tools take; 'position' is its place in the inspector.")]
        public static object List(GameObject gameObject)
        {
            // index counts components of the same type, as the other component tools do.
            var perType = new Dictionary<System.Type, int>();
            return gameObject.GetComponents<Component>()
                .Select((comp, i) => new { comp, i })
                .Where(x => x.comp != null)
                .Select(x =>
                {
                    var t = x.comp.GetType();
                    perType.TryGetValue(t, out var n);
                    perType[t] = n + 1;
                    return new
                    {
                        type = t.Name,
                        fullType = t.FullName,
                        index = n,
                        position = x.i,
                        enabled = x.comp is Behaviour behaviour ? (bool?)behaviour.enabled : null
                    };
                })
                .ToList();
        }

        [McpTool("Get all serialized properties of a component. Paginate components with many properties via offset/limit; totalCount/truncated reveal whether more properties exist.")]
        public static object GetProperties(
            [McpDescription("GameObject hierarchy path")] string gameObjectPath,
            [McpDescription("Component type name")] string componentType,
            [McpDescription("Index if multiple of same type (0-based)")] int index = 0,
            [McpDescription("Matching properties to skip (pagination)")] int offset = 0,
            [McpDescription("Max properties to return")] int limit = 200)
        {
            var go = ToolHelpers.FindGameObjectByPath(gameObjectPath);
            if (go == null)
                return ToolError.NotFound("GameObject", gameObjectPath, suggestion: ToolName.Of(typeof(GameObjectTools), nameof(GameObjectTools.Find)));

            var type = ToolHelpers.FindType(componentType);
            if (type == null)
                return ComponentTypeNotFound(componentType);

            var components = go.GetComponents(type);
            if (index < 0 || index >= components.Length)
                return ToolError.InvalidArgument($"Component index {index} out of range (found {components.Length})");

            var so = new SerializedObject(components[index]);
            // Walk every property so totalCount is exact.
            var items = new JObject();
            int totalCount = 0;
            int returned = 0;
            var iterator = so.GetIterator();
            iterator.Next(true);
            do
            {
                if (iterator.name == "m_Script") continue;

                int matchIndex = totalCount++;
                if (matchIndex < offset || returned >= limit) continue;

                items[iterator.propertyPath] = new JObject
                {
                    ["type"] = iterator.propertyType.ToString(),
                    ["value"] = SerializedPropertyHelpers.ReadValue(iterator),
                    ["editable"] = iterator.editable
                };
                returned++;
            } while (iterator.NextVisible(iterator.depth < 3));

            so.Dispose();
            return new JObject
            {
                ["totalCount"] = totalCount,
                ["offset"] = offset,
                ["returned"] = returned,
                ["truncated"] = offset + returned < totalCount,
                ["items"] = items
            };
        }

        [McpTool("Get a specific property value from a component.")]
        public static object GetProperty(
            [McpDescription("GameObject hierarchy path")] string gameObjectPath,
            [McpDescription("Component type name")] string componentType,
            [McpDescription("SerializedProperty path. Unity built-ins use `m_`-prefixed names (`m_Mass`, `m_IsKinematic`, `m_Constraints`); custom MonoBehaviour fields use C# field name as declared. Call component_get_schema to list.")] string propertyName,
            [McpDescription("Index if multiple of same type (0-based)")] int index = 0)
        {
            var go = ToolHelpers.FindGameObjectByPath(gameObjectPath);
            if (go == null)
                return ToolError.NotFound("GameObject", gameObjectPath, suggestion: ToolName.Of(typeof(GameObjectTools), nameof(GameObjectTools.Find)));

            var type = ToolHelpers.FindType(componentType);
            if (type == null)
                return ComponentTypeNotFound(componentType);

            var components = go.GetComponents(type);
            if (index < 0 || index >= components.Length)
                return ToolError.InvalidArgument($"Component index {index} out of range: '{go.name}' has {components.Length} {type.Name}.");

            var so = new SerializedObject(components[index]);
            var prop = so.FindProperty(propertyName);
            if (prop == null)
            {
                var missing = ToolError.PropertyNotFound(so, propertyName, ToolName.Of(typeof(ComponentSchemaTools), nameof(ComponentSchemaTools.GetSchema)));
                so.Dispose();
                return missing;
            }

            var result = new
            {
                propertyPath = prop.propertyPath,
                type = prop.propertyType,
                value = SerializedPropertyHelpers.ReadValue(prop)
            };

            so.Dispose();
            return result;
        }

        [McpTool("Set a serialized property on a component. Supports primitives, enums (flag enums by name too: 'FreezePositionX, FreezeRotationZ'), Vector2/3/4, Quaternion, Color, LayerMask, Object refs (asset path for assets, scene path for GameObject/Component refs, 'Assets/X.prefab' or 'Assets/X.prefab/Child' for a component on a prefab asset, null to clear), arrays (JSON array of matching element type).",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetProperty(
            [McpDescription("GameObject hierarchy path")] string gameObjectPath,
            [McpDescription("Component type name")] string componentType,
            [McpDescription("SerializedProperty path. Unity built-ins use `m_`-prefixed names (`m_Mass`, `m_IsKinematic`, `m_Constraints`); custom MonoBehaviour fields use C# field name as declared. Call component_get_schema to list.")] string propertyName,
            [McpDescription("JSON value matching property type. Scalars (bool/int/float/string/LayerMask-as-int) pass as-is — never wrap in `[...]`. Enums: name (\"FreezeAll\") or int. Vector2: {x,y}; Vector3: {x,y,z}; Vector4: {x,y,z,w}; Quaternion: euler degrees {x,y,z} (the form component_get_property returns) or raw {x,y,z,w}. Give every component: a partial vector is refused. Colors: {r,g,b,a} (0..1 floats, a defaults 1). Object refs: asset path for asset types (Material/Mesh/AudioClip/ScriptableObject/InputActionAsset/prefab GameObjects/...) OR scene hierarchy path for GameObject/Component/MonoBehaviour refs (e.g. \"FPSPlayer/Head\" for Camera ref, \"FPSPlayer\" for self-Rigidbody ref) OR \"Assets/X.prefab\" / \"Assets/X.prefab/Child\" for a component on a prefab asset. Flag enums take names too: \"FreezePositionX, FreezeRotationZ\". null to clear. Arrays/lists: JSON array of matching element type. Gradient: {colorKeys:[{color:[r,g,b],time}],alphaKeys:[{alpha,time}],mode}. AnimationCurve: {keys:[{time,value,inTangent?,outTangent?}],preWrapMode?,postWrapMode?}.")] JToken value,
            [McpDescription("Index if multiple of same type (0-based)")] int index = 0)
        {
            var go = ToolHelpers.FindGameObjectByPath(gameObjectPath);
            if (go == null)
                return ToolError.NotFound("GameObject", gameObjectPath, suggestion: ToolName.Of(typeof(GameObjectTools), nameof(GameObjectTools.Find)));

            var type = ToolHelpers.FindType(componentType);
            if (type == null)
                return ComponentTypeNotFound(componentType);

            var components = go.GetComponents(type);
            if (index < 0 || index >= components.Length)
                return ToolError.InvalidArgument($"Component index {index} out of range: '{go.name}' has {components.Length} {type.Name}.");

            var component = components[index];
            Undo.RecordObject(component, $"Set {propertyName}");

            var so = new SerializedObject(component);
            var prop = so.FindProperty(propertyName);
            if (prop == null)
            {
                var missing = ToolError.PropertyNotFound(so, propertyName, ToolName.Of(typeof(ComponentSchemaTools), nameof(ComponentSchemaTools.GetSchema)));
                so.Dispose();
                return missing;
            }

            var err = SerializedPropertyHelpers.ApplyValueToProperty(prop, value);
            if (err != null)
            {
                so.Dispose();
                return ToolError.InvalidArgument(err);
            }

            so.ApplyModifiedProperties();
            // Read the stored value back so the caller sees how an enum, flag or vector converted.
            so.Update();
            var stored = so.FindProperty(propertyName);
            var result = new { propertyPath = propertyName, value = stored != null ? SerializedPropertyHelpers.ReadValue(stored) : null };
            so.Dispose();
            return result;
        }

        [McpTool("Set a whole array or list serialized property on a component from a JSON array, resizing it to match. " +
            "Elements may be primitives, enums, Vector/Color, Object refs, or nested [Serializable] structs written as " +
            "JSON objects of their fields — including structs that themselves contain arrays, to any depth. " +
            "Use component_set_property for a single scalar field, and this when the field is the array itself.",
            RequiresApproval = true, Undoable = true, SceneOnly = true,
            // Lost: the elements past the end of a shorter array.
            Effect = McpToolEffect.Mutates)]
        public static object SetArray(
            [McpDescription("GameObject hierarchy path")] string gameObjectPath,
            [McpDescription("Component type name")] string componentType,
            [McpDescription("SerializedProperty path of the array field itself, e.g. `waves` — not an element path like `waves.Array.data[0]`. Call component_get_schema to list fields (arrays report isArray:true).")] string propertyName,
            [McpDescription("JSON array of elements; the array is resized to its length, so this replaces the whole contents. Element formats match component_set_property: scalars as-is, Object refs as an asset path or scene path, nested structs as {field: value} objects — e.g. [{\"enemy\":\"Sapper\",\"count\":3},{\"enemy\":\"Sniper\",\"count\":1}].")] JArray value,
            [McpDescription("Index if multiple of same type (0-based)")] int index = 0)
        {
            if (value == null)
                return ToolError.InvalidArgument("value must be a list.",
                    hint: $"Pass a JSON array; to clear a single reference use {ToolName.Of(typeof(ComponentTools), nameof(SetProperty))}.");

            var go = ToolHelpers.FindGameObjectByPath(gameObjectPath);
            if (go == null)
                return ToolError.NotFound("GameObject", gameObjectPath, suggestion: ToolName.Of(typeof(GameObjectTools), nameof(GameObjectTools.Find)));

            var type = ToolHelpers.FindType(componentType);
            if (type == null)
                return ComponentTypeNotFound(componentType);

            var components = go.GetComponents(type);
            if (index < 0 || index >= components.Length)
                return ToolError.InvalidArgument($"Component index {index} out of range: '{go.name}' has {components.Length} {type.Name}.");

            var component = components[index];
            Undo.RecordObject(component, $"Set {propertyName}");

            var so = new SerializedObject(component);
            var prop = so.FindProperty(propertyName);
            if (prop == null)
            {
                var missing = ToolError.PropertyNotFound(so, propertyName, ToolName.Of(typeof(ComponentSchemaTools), nameof(ComponentSchemaTools.GetSchema)));
                so.Dispose();
                return missing;
            }

            // Refuse a scalar so the error names the right tool. The property dies with its SerializedObject.
            var propertyType = prop.propertyType;
            var isArray = prop.isArray && propertyType != SerializedPropertyType.String;
            if (!isArray)
            {
                so.Dispose();
                return ToolError.InvalidArgument(
                    $"'{propertyName}' is not a list ({propertyType}).",
                    hint: $"Set it with {ToolName.Of(typeof(ComponentTools), nameof(SetProperty))}.");
            }

            var previousSize = prop.arraySize;
            var err = SerializedPropertyHelpers.ApplyValueToProperty(prop, value);
            if (err != null)
            {
                so.Dispose();
                return ToolError.InvalidArgument(err);
            }

            so.ApplyModifiedProperties();
            so.Dispose();
            return $"Set {propertyName} ({previousSize} -> {value.Count} elements)";
        }

        [McpTool("Set MULTIPLE serialized properties on a component in one idempotent call, all under a single " +
            "Undo. `values` is a map of SerializedProperty path → value (same formats as " +
            "component_set_property); unknown names are skipped and reported in `skipped` rather than failing " +
            "the call, so it is safe to repeat with changing values.",
            RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetProperties(
            [McpDescription("GameObject hierarchy path")] string gameObjectPath,
            [McpDescription("Component type name (e.g. 'Light', 'Camera', 'Transform')")] string componentType,
            [McpDescription("Map of SerializedProperty path → JSON value (same formats as component_set_property), applied together under one Undo.")] JObject values,
            [McpDescription("Index if multiple of same type (0-based)")] int index = 0)
        {
            var go = ToolHelpers.FindGameObjectByPath(gameObjectPath);
            if (go == null)
                return ToolError.NotFound("GameObject", gameObjectPath, suggestion: ToolName.Of(typeof(GameObjectTools), nameof(GameObjectTools.Find)));

            var type = ToolHelpers.FindType(componentType);
            if (type == null)
                return ComponentTypeNotFound(componentType);

            var components = go.GetComponents(type);
            if (index < 0 || index >= components.Length)
                return ToolError.InvalidArgument($"Component index {index} out of range: '{go.name}' has {components.Length} {type.Name}.");

            if (values == null || values.Count == 0)
                return ToolError.InvalidArgument("values must contain at least one property.");

            var component = components[index];
            Undo.RecordObject(component, "Set properties");

            var applied = new JArray();
            var skipped = new JArray();
            SerializedPropertyHelpers.ApplyEach(component, values, applied, skipped);

            // Fail only when nothing applied. A partial mismatch is reported in skipped.
            if (applied.Count == 0)
                return ToolError.InvalidArgument(
                    "No properties applied. Skipped: " + string.Join("; ", skipped.ToObject<string[]>()),
                    hint: $"Check the property names with {ToolName.Of(typeof(ComponentSchemaTools), nameof(ComponentSchemaTools.GetSchema))}.");

            return new { applied, skipped };
        }

        [McpTool("Enable or disable a Behaviour component (MonoBehaviour, Collider, Renderer).", RequiresApproval = true, Undoable = true, SceneOnly = true)]
        public static object SetEnabled(
            [McpDescription("GameObject hierarchy path")] string gameObjectPath,
            [McpDescription("Component type name")] string componentType,
            [McpDescription("Enable or disable")] bool enabled,
            [McpDescription("Index if multiple of same type (0-based)")] int index = 0)
        {
            var go = ToolHelpers.FindGameObjectByPath(gameObjectPath);
            if (go == null)
                return ToolError.NotFound("GameObject", gameObjectPath, suggestion: ToolName.Of(typeof(GameObjectTools), nameof(GameObjectTools.Find)));

            var type = ToolHelpers.FindType(componentType);
            if (type == null)
                return ComponentTypeNotFound(componentType);

            var components = go.GetComponents(type);
            if (index < 0 || index >= components.Length)
                return ToolError.InvalidArgument($"Component index {index} out of range: '{go.name}' has {components.Length} {type.Name}.");

            if (components[index] is Behaviour behaviour)
            {
                Undo.RecordObject(behaviour, $"Set enabled {componentType}");
                behaviour.enabled = enabled;
                return $"Set {componentType} enabled = {enabled}";
            }
            else if (components[index] is Collider collider)
            {
                Undo.RecordObject(collider, $"Set enabled {componentType}");
                collider.enabled = enabled;
                return $"Set {componentType} enabled = {enabled}";
            }
            else if (components[index] is Renderer renderer)
            {
                Undo.RecordObject(renderer, $"Set enabled {componentType}");
                renderer.enabled = enabled;
                return $"Set {componentType} enabled = {enabled}";
            }

            return ToolError.Unsupported($"{componentType} does not support enable/disable");
        }

        [McpTool("Copy a component's serialized values for later pasting.", RequiresApproval = true)]
        public static object Copy(
            [McpDescription("Source GameObject hierarchy path")] string sourceGameObjectPath,
            [McpDescription("Component type name")] string componentType,
            [McpDescription("Index if multiple of same type (0-based)")] int index = 0)
        {
            var go = ToolHelpers.FindGameObjectByPath(sourceGameObjectPath);
            if (go == null)
                return ToolError.NotFound("GameObject", sourceGameObjectPath, suggestion: ToolName.Of(typeof(GameObjectTools), nameof(GameObjectTools.Find)));

            var type = ToolHelpers.FindType(componentType);
            if (type == null)
                return ComponentTypeNotFound(componentType);

            var components = go.GetComponents(type);
            if (index < 0 || index >= components.Length)
                return ToolError.InvalidArgument($"Component index {index} out of range: '{go.name}' has {components.Length} {type.Name}.");

            UnityEditorInternal.ComponentUtility.CopyComponent(components[index]);
            return $"Copied {componentType} from {sourceGameObjectPath}";
        }

        [McpTool("Paste previously copied component values onto a target GameObject as a new component.", RequiresApproval = true)]
        public static object Paste(
            [McpDescription("Target GameObject")] GameObject targetGameObject)
        {
            bool success = UnityEditorInternal.ComponentUtility.PasteComponentAsNew(targetGameObject);
            return success
                ? (object)$"Pasted component onto {targetGameObject.name}"
                : ToolError.Conflict("Failed to paste component",
                    hint: "Use component_copy first, or the copied component is incompatible with the target.");
        }

        [McpTool("List the Component types (in every loaded assembly) that can be added to GameObjects, sorted by full name. Paged: totalCount/truncated say whether more exist; filter narrows first.")]
        public static object ListAvailable(
            [McpDescription("Case-insensitive substring of the type name")] string filter = "",
            [McpDescription("Types to skip, for paging")] [McpRange(0, int.MaxValue)] int offset = 0,
            [McpDescription("Types to return")] [McpRange(1, 1000)] int limit = 200)
        {
            var componentTypes = new List<string>();
            foreach (var assembly in LoadedAssemblies.All())
            {
                try
                {
                    foreach (var type in assembly.GetTypes())
                    {
                        if (type.IsAbstract || !type.IsPublic) continue;
                        if (!typeof(Component).IsAssignableFrom(type)) continue;
                        if (type.IsSubclassOf(typeof(MonoBehaviour)) || type.IsSubclassOf(typeof(Behaviour)) ||
                            typeof(Collider).IsAssignableFrom(type) || typeof(Renderer).IsAssignableFrom(type) ||
                            typeof(Rigidbody).IsAssignableFrom(type) || typeof(Joint).IsAssignableFrom(type) ||
                            typeof(AudioSource).IsAssignableFrom(type) || typeof(Light).IsAssignableFrom(type) ||
                            typeof(Camera).IsAssignableFrom(type))
                        {
                            if (string.IsNullOrEmpty(filter) ||
                                type.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                componentTypes.Add(type.FullName);
                            }
                        }
                    }
                }
                catch { }
            }

            componentTypes.Sort(StringComparer.Ordinal);
            var page = ToolPaging.Page(componentTypes, offset, limit);
            return new
            {
                totalCount = page.TotalCount,
                returned = page.Returned,
                offset = page.Offset,
                truncated = page.Truncated,
                types = page.Items,
            };
        }

    }
}
