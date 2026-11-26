// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.IO;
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
    /// <summary>Create, read and edit ScriptableObject assets through SerializedObject, as the inspector does.</summary>
    [McpToolGroup("ScriptableObject")]
    internal static class ScriptableObjectTools
    {
        // Tools

        [McpTool("scriptableobject_create",
            "Create a new ScriptableObject asset. typeName must be a concrete (non-abstract) ScriptableObject subclass (simple or namespace-qualified).",
            RequiresApproval = true,
            Precheck = nameof(CreatePrecheck),
            Effect = McpToolEffect.MutatesAdditively)]
        public static object Create(
            [McpDescription("Subclass type name, e.g. 'MyEnemyStats' or 'Game.Data.EnemyStats'")] string typeName,
            [McpDescription("Asset path, e.g. 'Assets/Data/Enemy1.asset'")] string path)
        {
            var precheck = CreatePrecheck(typeName, path);
            if (precheck != null) return precheck;

            if (!path.EndsWith(".asset")) path += ".asset";
            var type = ToolHelpers.FindType(typeName);

            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

            var so = ScriptableObject.CreateInstance(type);
            AssetDatabase.CreateAsset(so, path);
            AssetDatabase.SaveAssets();

            return new
            {
                path = path,
                type = type.FullName,
                guid = AssetDatabase.AssetPathToGUID(path)
            };
        }

        private static McpToolResult CreatePrecheck(string typeName, string path)
        {
            if (string.IsNullOrEmpty(path)) return ToolError.InvalidArgument("path is empty");
            var normalizedPath = path.EndsWith(".asset") ? path : path + ".asset";

            var type = ToolHelpers.FindType(typeName);
            if (type == null) return ToolError.NotFound("Type", typeName, suggestion: ToolName.Of(typeof(ScriptableObjectTools), nameof(ScriptableObjectTools.ListSubclasses)));
            if (!typeof(ScriptableObject).IsAssignableFrom(type))
                return ToolError.InvalidArgument($"{type.FullName} is not a ScriptableObject");
            if (type.IsAbstract)
                return ToolError.InvalidArgument($"{type.FullName} is abstract",
                    hint: "pick a concrete subclass — see scriptableobject_list_subclasses.");

            if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(normalizedPath) != null)
                return ToolError.Conflict($"Cannot create ScriptableObject '{normalizedPath}' — an asset already exists at that path.",
                    hint: "Pick a different path, or asset_delete the existing asset first.");
            return null;
        }

        [McpTool("scriptableobject_get",
            "Read the top-level serialized properties of a ScriptableObject as JSON, [SerializeField] values included. Nested objects show as one value; component_get_schema-style detail is not given.")]
        public static object Get(ScriptableObject scriptableObject)
        {
            var path = AssetDatabase.GetAssetPath(scriptableObject);
            var serialized = new SerializedObject(scriptableObject);
            var props = new JObject();
            var iter = serialized.GetIterator();
            if (iter.NextVisible(true))
            {
                do
                {
                    if (iter.propertyPath == "m_Script") continue;
                    props[iter.propertyPath] = SerializeProperty(iter);
                } while (iter.NextVisible(false));
            }

            return new
            {
                path = path,
                type = scriptableObject.GetType().FullName,
                guid = AssetDatabase.AssetPathToGUID(path),
                properties = props
            };
        }

        [McpTool("scriptableobject_set_property",
            "Set a serialized property on a ScriptableObject. Supports primitives, strings, enums, Vector2/3/4, Color, Object references (asset path). Registers Undo.",
            RequiresApproval = true, Undoable = true)]
        public static object SetProperty(
            ScriptableObject scriptableObject,
            [McpDescription("Path, e.g. 'health', 'stats.armor', 'items.Array.data[0].name'")] string propertyPath,
            [McpDescription("JSON value matching the property type. Scalars (bool/int/float/string/LayerMask-as-int) pass raw — NOT wrapped in [...]. Enums: name or int. Vector2 {\"x\":,\"y\":}; Vector3 {\"x\":,\"y\":,\"z\":}; Vector4 {\"x\":,\"y\":,\"z\":,\"w\":}; Quaternion: euler degrees {\"x\":,\"y\":,\"z\":} or raw {\"x\":,\"y\":,\"z\":,\"w\":}. Give every component: a partial vector is refused. Color {\"r\":,\"g\":,\"b\":,\"a\":} (0..1, a defaults to 1). Object refs: asset path string, or null to clear. Arrays/lists: JSON array. Gradient: {colorKeys:[{color:[r,g,b],time}],alphaKeys:[{alpha,time}],mode}. AnimationCurve: {keys:[{time,value,inTangent?,outTangent?}],preWrapMode?,postWrapMode?}.")] JToken value)
        {
            Undo.RecordObject(scriptableObject, $"Set {propertyPath}");
            var serialized = new SerializedObject(scriptableObject);
            var prop = serialized.FindProperty(propertyPath);
            if (prop == null) return ToolError.PropertyNotFound(serialized, propertyPath, ToolName.Of(typeof(ScriptableObjectTools), nameof(ScriptableObjectTools.Get)));

            var err = SerializedPropertyHelpers.ApplyValueToProperty(prop, value);
            if (err != null) return ToolError.InvalidArgument(err);

            serialized.ApplyModifiedProperties();
            EditorUtility.SetDirty(scriptableObject);
            // No SaveAssets, since a saved file keeps the new value after undo.
            var path = AssetDatabase.GetAssetPath(scriptableObject);
            return $"Set '{propertyPath}' on {Path.GetFileName(path)}";
        }

        [McpTool("scriptableobject_find_by_type",
            "Find ScriptableObject assets of a type (or subclass), sub-assets included, sorted by path. Paged: totalCount/truncated say whether more exist; offset/limit walk them.")]
        public static object FindByType(
            [McpDescription("Simple or fully-qualified type name")] string typeName,
            [McpDescription("Folder filter, e.g. 'Assets/Data'. Default: whole project.")] string folder = null,
            [McpDescription("Assets to skip, for paging")] [McpRange(0, int.MaxValue)] int offset = 0,
            [McpDescription("Assets to return")] [McpRange(1, 1000)] int limit = 200)
        {
            var type = ToolHelpers.FindType(typeName);
            if (type == null) return ToolError.NotFound("Type", typeName, suggestion: ToolName.Of(typeof(ScriptableObjectTools), nameof(ScriptableObjectTools.ListSubclasses)));
            if (!typeof(ScriptableObject).IsAssignableFrom(type))
                return ToolError.InvalidArgument($"{type.FullName} is not a ScriptableObject");

            // A missing folder is refused, so it never reads as no assets of that type.
            if (!string.IsNullOrEmpty(folder))
            {
                var folderError = ToolError.ValidateSearchFolder(ref folder);
                if (folderError != null) return folderError;
            }

            var filter = "t:" + type.Name;
            var folders = string.IsNullOrEmpty(folder) ? null : new[] { folder };
            var guids = folders == null
                ? AssetDatabase.FindAssets(filter)
                : AssetDatabase.FindAssets(filter, folders);

            // LoadAssetAtPath sees only a file's main asset, so load every object in each file to find subassets.
            var found = guids
                .Select(guid => (guid, path: AssetDatabase.GUIDToAssetPath(guid)))
                .Distinct()
                .OrderBy(g => g.path, StringComparer.Ordinal)
                .SelectMany(g =>
                {
                    var main = AssetDatabase.LoadMainAssetAtPath(g.path);
                    return AssetDatabase.LoadAllAssetsAtPath(g.path)
                        .OfType<ScriptableObject>()
                        .Where(type.IsInstanceOfType)
                        .OrderBy(so => so == main ? 0 : 1)
                        .ThenBy(so => so.name, StringComparer.Ordinal)
                        .Select(so => (g.guid, g.path, so, isSubAsset: so != main));
                })
                .ToList();
            var page = ToolPaging.Page(found, offset, limit);
            return new
            {
                totalCount = page.TotalCount,
                returned = page.Returned,
                offset = page.Offset,
                truncated = page.Truncated,
                assets = page.Items.Select(x => new
                {
                    x.path,
                    name = x.so.name,
                    type = x.so.GetType().FullName,
                    x.guid,
                    isSubAsset = x.isSubAsset ? (bool?)true : null
                }).ToArray(),
            };
        }

        /// <summary>List concrete ScriptableObject subclasses as a paged envelope.</summary>
        /// <remarks>The list grows with installed packages, and the envelope carries the total so a caller can tell a partial answer.</remarks>
        [McpTool("scriptableobject_list_subclasses",
            "List concrete ScriptableObject subclasses in loaded assemblies, for discovering types for scriptableobject_create. Paginated: totalCount/truncated reveal whether more exist. nameFilter narrows before paging and is usually the faster answer.")]
        public static object ListSubclasses(
            [McpDescription("Name substring (case-insensitive). Applied BEFORE paging.")] string nameFilter = null,
            [McpDescription("Matching types to skip (pagination)")] int offset = 0,
            [McpDescription("Max types to return")] int limit = 200)
        {
            if (offset < 0) offset = 0;
            if (limit < 1) limit = 1;

            var all = LoadedAssemblies.All()
                .SelectMany(asm =>
                {
                    Type[] types;
                    try { types = asm.GetTypes(); }
                    catch (System.Reflection.ReflectionTypeLoadException rtle) { types = rtle.Types.Where(t => t != null).ToArray(); }
                    return types
                        .Where(t => t != null && !t.IsAbstract && !t.IsGenericTypeDefinition)
                        .Where(t => typeof(ScriptableObject).IsAssignableFrom(t))
                        .Where(t => !typeof(UnityEditor.Editor).IsAssignableFrom(t))
                        .Where(t => !typeof(EditorWindow).IsAssignableFrom(t))
                        .Where(t => string.IsNullOrEmpty(nameFilter) || t.Name.IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) >= 0)
                        .Select(t => new
                        {
                            name = t.Name,
                            fullName = t.FullName,
                            assembly = asm.GetName().Name
                        });
                })
                // Order by name so an offset returns the same slice every call.
                .OrderBy(t => t.fullName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var items = all.Skip(offset).Take(limit).ToList();

            return new
            {
                totalCount = all.Count,
                offset,
                returned = items.Count,
                truncated = offset + items.Count < all.Count,
                nameFilter,
                types = items
            };
        }

        // SerializedProperty helpers

        static JToken SerializeProperty(SerializedProperty prop)
        {
            switch (prop.propertyType)
            {
                case SerializedPropertyType.Integer: return prop.intValue;
                case SerializedPropertyType.Boolean: return prop.boolValue;
                case SerializedPropertyType.Float: return prop.floatValue;
                case SerializedPropertyType.String: return prop.stringValue;
                case SerializedPropertyType.Color: return ToolHelpers.SerializeColor(prop.colorValue);
                case SerializedPropertyType.Enum:
                    return prop.enumDisplayNames != null && prop.enumValueIndex >= 0 && prop.enumValueIndex < prop.enumDisplayNames.Length
                        ? (JToken)prop.enumDisplayNames[prop.enumValueIndex]
                        : prop.enumValueIndex;
                case SerializedPropertyType.Vector2: return new JObject { ["x"] = prop.vector2Value.x, ["y"] = prop.vector2Value.y };
                case SerializedPropertyType.Vector3: return ToolHelpers.SerializeVector3(prop.vector3Value);
                case SerializedPropertyType.Vector4:
                    return new JObject { ["x"] = prop.vector4Value.x, ["y"] = prop.vector4Value.y, ["z"] = prop.vector4Value.z, ["w"] = prop.vector4Value.w };
                case SerializedPropertyType.Quaternion: return ToolHelpers.SerializeQuaternion(prop.quaternionValue);
                case SerializedPropertyType.ObjectReference:
                {
                    var o = prop.objectReferenceValue;
                    if (o == null) return null;
                    var p = AssetDatabase.GetAssetPath(o);
                    return new JObject { ["name"] = o.name, ["type"] = o.GetType().Name, ["path"] = p };
                }
                case SerializedPropertyType.Bounds:
                    return new JObject
                    {
                        ["center"] = ToolHelpers.SerializeVector3(prop.boundsValue.center),
                        ["extents"] = ToolHelpers.SerializeVector3(prop.boundsValue.extents)
                    };
                case SerializedPropertyType.Rect:
                    return new JObject { ["x"] = prop.rectValue.x, ["y"] = prop.rectValue.y, ["w"] = prop.rectValue.width, ["h"] = prop.rectValue.height };
                case SerializedPropertyType.Generic:
                {
                    if (prop.isArray)
                    {
                        var arr = new JArray();
                        for (int i = 0; i < prop.arraySize; i++)
                            arr.Add(SerializeProperty(prop.GetArrayElementAtIndex(i)));
                        return arr;
                    }
                    var obj = new JObject();
                    var child = prop.Copy();
                    var end = prop.GetEndProperty();
                    if (child.NextVisible(true))
                    {
                        while (!SerializedProperty.EqualContents(child, end))
                        {
                            obj[child.name] = SerializeProperty(child);
                            if (!child.NextVisible(false)) break;
                        }
                    }
                    return obj;
                }
                default:
                    return prop.propertyType.ToString();
            }
        }

    }
}
