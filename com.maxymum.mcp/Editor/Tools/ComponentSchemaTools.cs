// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections.Generic;
using System.Reflection;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Component schema tool, listing field types and Inspector limits so a caller picks valid property paths.</summary>
    [McpToolGroup("Component")]
    internal static class ComponentSchemaTools
    {
        [McpTool("Return full serialized schema of a component: field name, type, current value, Inspector attrs ([Range], [Min], [Tooltip]). Enums include options; arrays include elementType + arraySize; a nested [Serializable] struct or class lists its own fields (two levels deep). Call before component_set_property when unsure of valid fields/values.")]
        public static object GetSchema(
            [McpDescription("GameObject hierarchy path")] string gameObjectPath,
            [McpDescription("Type name, e.g. 'Rigidbody', 'UnityEngine.UI.Button', 'MyNamespace.EnemyController'")] string componentType)
        {
            var go = ToolHelpers.FindGameObjectByPath(gameObjectPath);
            if (go == null)
                return ToolError.NotFound("GameObject", gameObjectPath, suggestion: ToolName.Of(typeof(GameObjectTools), nameof(GameObjectTools.Find)));

            var type = ToolHelpers.FindType(componentType);
            if (type == null)
                return ToolError.NotFound("Type", componentType, suggestion: ToolName.Of(typeof(ComponentTools), nameof(ComponentTools.ListAvailable)));

            var component = go.GetComponent(type);
            if (component == null)
                return ToolError.MissingComponent(componentType, gameObjectPath);

            var serialized = new SerializedObject(component);
            var fields = new List<object>();
            var iter = serialized.GetIterator();
            if (iter.NextVisible(enterChildren: true))
            {
                do
                {
                    if (iter.propertyPath == "m_Script") continue;
                    fields.Add(DescribeProperty(iter, type));
                } while (iter.NextVisible(enterChildren: false));
            }

            return new
            {
                gameObjectPath,
                componentType = component.GetType().FullName,
                fields
            };
        }

        // A ParticleSystem module at level 0 shows its curves at level 1 and their fields at level 2.
        private const int MaxNestedDepth = 2;

        private static object DescribeProperty(SerializedProperty prop, Type rootType, int depth = 0)
        {
            string tooltip = !string.IsNullOrEmpty(prop.tooltip) ? prop.tooltip : null;

            string[] enumValues = null;
            string[] enumDisplayNames = null;
            if (prop.propertyType == SerializedPropertyType.Enum)
            {
                enumValues = prop.enumNames;
                enumDisplayNames = prop.enumDisplayNames;
            }

            bool isArray = prop.isArray && prop.propertyType != SerializedPropertyType.String;
            int? arraySize = isArray ? (int?)prop.arraySize : null;
            string elementType = isArray ? prop.arrayElementType : null;

            // Without this a nested struct reads as currentValue "Generic" with no fields.
            List<object> nested = null;
            if (prop.propertyType == SerializedPropertyType.Generic && !isArray && prop.hasVisibleChildren && depth < MaxNestedDepth)
            {
                nested = new List<object>();
                var child = prop.Copy();
                var end = prop.GetEndProperty();
                if (child.NextVisible(true))
                {
                    do
                    {
                        if (SerializedProperty.EqualContents(child, end)) break;
                        nested.Add(DescribeProperty(child, rootType, depth + 1));
                    } while (child.NextVisible(false));
                }
            }

            string objectReferenceType = prop.propertyType == SerializedPropertyType.ObjectReference
                ? prop.type
                : null;

            string managedReferenceType = (prop.propertyType == SerializedPropertyType.ManagedReference &&
                !string.IsNullOrEmpty(prop.managedReferenceFullTypename))
                ? prop.managedReferenceFullTypename
                : null;

            float? min = null;
            float? max = null;
            string header = null;
            string fieldType = null;
            var field = ResolveFieldInfo(rootType, prop.propertyPath);
            if (field != null)
            {
                var range = field.GetCustomAttribute<RangeAttribute>();
                if (range != null)
                {
                    min = range.min;
                    max = range.max;
                }
                var minAttr = field.GetCustomAttribute<MinAttribute>();
                if (minAttr != null)
                {
                    min = minAttr.min;
                }
                var headerAttr = field.GetCustomAttribute<HeaderAttribute>();
                if (headerAttr != null && !string.IsNullOrEmpty(headerAttr.header))
                {
                    header = headerAttr.header;
                }
                fieldType = field.FieldType.FullName;
            }

            return new
            {
                name = prop.name,
                scriptingName = ToScriptingName(prop.name),
                propertyPath = prop.propertyPath,
                displayName = prop.displayName,
                propertyType = prop.propertyType.ToString(),
                currentValue = SerializedPropertyHelpers.ReadValue(prop),
                tooltip,
                enumValues,
                enumDisplayNames,
                isArray = isArray ? (bool?)true : null,
                arraySize,
                elementType,
                fields = nested,
                objectReferenceType,
                managedReferenceType,
                min,
                max,
                header,
                fieldType
            };
        }

        /// <summary>Convert a serialized name to its C# API name, so m_IsKinematic becomes isKinematic.</summary>
        private static string ToScriptingName(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            if (!name.StartsWith("m_", StringComparison.Ordinal) || name.Length < 3) return name;
            return char.ToLowerInvariant(name[2]) + name.Substring(3);
        }

        private static FieldInfo ResolveFieldInfo(Type type, string propertyPath)
        {
            // Only declared field types are walked, so a field of a managed reference subclass resolves to null.
            var segments = propertyPath.Split('.');
            Type current = type;
            FieldInfo field = null;
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            for (int i = 0; i < segments.Length && current != null; i++)
            {
                var seg = segments[i];
                if (seg == "Array" || seg.StartsWith("data")) continue;

                field = null;
                var t = current;
                while (t != null && field == null)
                {
                    field = t.GetField(seg, flags);
                    t = t.BaseType;
                }
                if (field == null) return null;
                current = field.FieldType;
                if (current.IsArray) current = current.GetElementType();
                else if (current.IsGenericType && current.GetGenericTypeDefinition() == typeof(System.Collections.Generic.List<>))
                    current = current.GetGenericArguments()[0];
            }
            return field;
        }
    }
}
