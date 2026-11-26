// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Core.Registration
{
    /// <summary>Lets tool parameters take Unity Objects, which the schema shows as string paths and the binder resolves.</summary>
    internal static class UnityObjectResolver
    {
        /// <summary>Check whether the binder resolves this parameter type from a path.</summary>
        public static bool IsResolvable(Type type)
        {
            return type != null && typeof(UnityEngine.Object).IsAssignableFrom(type);
        }

        /// <summary>Check for a base component type, which needs a type name besides the host path.</summary>
        public static bool IsAbstractComponent(Type type)
        {
            return type == typeof(Component) || type == typeof(MonoBehaviour) || type == typeof(Behaviour);
        }

        public static string GetPathFieldName(string paramName)
        {
            if (string.IsNullOrEmpty(paramName)) return "path";
            if (paramName.EndsWith("Path", StringComparison.Ordinal)) return paramName;
            return paramName + "Path";
        }

        /// <summary>
        /// Name the schema field for a parameter. A tool's only concrete component parameter becomes
        /// gameObjectPath, unless another parameter already uses that name. A GameObject parameter keeps its
        /// own name, which says its role.
        /// </summary>
        public static string GetPathFieldName(ParameterInfo param)
        {
            if (param == null) return "path";
            if (!IsConcreteComponent(param.ParameterType)) return GetPathFieldName(param.Name);
            if (!(param.Member is MethodBase method)) return GetPathFieldName(param.Name);
            var others = method.GetParameters();
            var components = 0;
            foreach (var p in others)
            {
                if (IsConcreteComponent(p.ParameterType)) components++;
                else if (p.Name == "gameObject" || p.Name == "gameObjectPath") return GetPathFieldName(param.Name);
            }
            return components == 1 ? GameObjectPathField : GetPathFieldName(param.Name);
        }

        internal const string GameObjectPathField = "gameObjectPath";

        static bool IsConcreteComponent(Type type) =>
            type != null && typeof(Component).IsAssignableFrom(type) && !IsAbstractComponent(type);

        public static (string Host, string TypeName) GetAbstractComponentFieldNames(string paramName)
        {
            var prefix = string.IsNullOrEmpty(paramName) ? "component" : paramName;
            return (prefix + "GameObjectPath", prefix + "TypeName");
        }

        public static string GetDefaultDescription(Type type)
        {
            if (type == typeof(GameObject)) return "Hierarchy path of the GameObject";
            // Name the component the GameObject must carry.
            if (typeof(Component).IsAssignableFrom(type))
                return type == typeof(Transform) ? "Hierarchy path of the GameObject"
                    : $"Hierarchy path of a GameObject with a {type.Name}";
            if (type == typeof(SceneAsset)) return "Asset path of the Scene";
            return $"Asset path of the {type.Name}";
        }

        /// <summary>Resolve a path to a Unity Object of the given type, and name what is missing.</summary>
        public static UnityEngine.Object Resolve(Type type, string path, out string missingKind)
        {
            missingKind = null;
            if (string.IsNullOrEmpty(path))
            {
                missingKind = type.Name;
                return null;
            }

            if (type == typeof(GameObject))
            {
                // Try the scene, then the AssetDatabase so a prefab asset path resolves too.
                var go = FindGameObjectByPath(path);
                if (go != null) return go;
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (prefab != null) return prefab;
                missingKind = "GameObject";
                return null;
            }

            if (typeof(Component).IsAssignableFrom(type))
            {
                var go = FindGameObjectByPath(path);
                if (go == null) { missingKind = "GameObject"; return null; }
                var component = go.GetComponent(type);
                if (component == null) missingKind = $"{type.Name} component on GameObject";
                return component;
            }

            var asset = AssetDatabase.LoadAssetAtPath(path, type);
            if (asset == null) missingKind = type.Name;
            return asset;
        }

        /// <summary>Resolve a host path and component type name to a component, and name what is missing.</summary>
        public static Component ResolveAbstractComponent(string gameObjectPath, string typeName, out string missingKind)
        {
            missingKind = null;
            if (string.IsNullOrEmpty(gameObjectPath))
            {
                missingKind = "GameObject";
                return null;
            }

            var go = FindGameObjectByPath(gameObjectPath);
            if (go == null)
            {
                missingKind = "GameObject";
                return null;
            }

            if (string.IsNullOrEmpty(typeName))
            {
                missingKind = "Component";
                return null;
            }

            var match = go.GetComponents<Component>().FirstOrDefault(c => c != null && c.GetType().Name == typeName);
            if (match == null) missingKind = $"{typeName} component on GameObject";
            return match;
        }

        private static GameObject FindGameObjectByPath(string path)
            => Maxymum.Mcp.Editor.Unity.GameObjectPath.FindByPath(path);
    }
}
