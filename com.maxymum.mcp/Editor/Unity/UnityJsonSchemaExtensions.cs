// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections.Generic;
using System.Linq;
using Maxymum.Mcp.Core.Registration;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Unity
{
    internal static class UnityJsonSchemaExtensions
    {
        public static void RegisterUnityTypes()
        {
            JsonSchemaGenerator.RegisterTypeOverride(typeof(Vector2), () => VectorSchema("x", "y"));
            JsonSchemaGenerator.RegisterTypeOverride(typeof(Vector3), () => VectorSchema("x", "y", "z"));
            JsonSchemaGenerator.RegisterTypeOverride(typeof(Vector4), () => VectorSchema("x", "y", "z", "w"));
            JsonSchemaGenerator.RegisterTypeOverride(typeof(Vector2Int), () => VectorIntSchema("x", "y"));
            JsonSchemaGenerator.RegisterTypeOverride(typeof(Vector3Int), () => VectorIntSchema("x", "y", "z"));
            JsonSchemaGenerator.RegisterTypeOverride(typeof(Quaternion), () => VectorSchema("x", "y", "z", "w"));
            // Alpha is optional and means opaque when left out. Every other component is required.
            JsonSchemaGenerator.RegisterTypeOverride(typeof(Color), () => Optional(VectorSchema("r", "g", "b", "a"), "a"));
            JsonSchemaGenerator.RegisterTypeOverride(typeof(Color32), () => Optional(VectorIntSchema("r", "g", "b", "a"), "a"));
            JsonSchemaGenerator.RegisterTypeOverride(typeof(Rect), () => VectorSchema("x", "y", "width", "height"));
            JsonSchemaGenerator.RegisterTypeOverride(typeof(Bounds), () => BoundsSchema());
        }

        private static JObject Optional(JObject schema, string field)
        {
            var req = (JArray)schema["required"];
            foreach (var r in req.Where(r => r.Value<string>() == field).ToList()) r.Remove();
            schema["properties"][field]["description"] = "Optional; defaults to opaque.";
            return schema;
        }

        /// <summary>List the components a Unity value type must be given in full. A missing component deserializes as 0, which would move an object to the origin on that axis.</summary>
        internal static string[] RequiredComponents(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (type == typeof(Vector2) || type == typeof(Vector2Int)) return new[] { "x", "y" };
            if (type == typeof(Vector3) || type == typeof(Vector3Int)) return new[] { "x", "y", "z" };
            if (type == typeof(Vector4) || type == typeof(Quaternion)) return new[] { "x", "y", "z", "w" };
            if (type == typeof(Color) || type == typeof(Color32)) return new[] { "r", "g", "b" };
            if (type == typeof(Rect)) return new[] { "x", "y", "width", "height" };
            return null;
        }

        /// <summary>Describe the components a value is missing, for an argument error.</summary>
        /// <param name="what">Names the value, such as "Parameter 'position'".</param>
        internal static string DescribeMissingComponents(JToken value, Type type, string what)
        {
            var bare = Nullable.GetUnderlyingType(type) ?? type;
            if (!(value is JObject obj)) return null;
            if (bare == typeof(Bounds))
            {
                foreach (var part in new[] { "center", "size" })
                {
                    if (obj[part] == null)
                        return $"{what} is missing '{part}': a Bounds needs both center {{x,y,z}} and size {{x,y,z}}.";
                    var inner = DescribeMissingComponents(obj[part], typeof(Vector3), $"{what}.{part}");
                    if (inner != null) return inner;
                }
                return null;
            }
            var required = RequiredComponents(bare);
            if (required == null) return null;
            var missing = required.Where(c => obj[c] == null || obj[c].Type == JTokenType.Null).ToList();
            if (missing.Count == 0) return null;
            return $"{what} is missing {string.Join(", ", missing)}: a {bare.Name} needs all of {string.Join(", ", required)}"
                 + (bare == typeof(Color) || bare == typeof(Color32) ? " (alpha may be left out)" : "")
                 + ", and a missing one would be read as 0. Pass every component; to change only some, read the current value first.";
        }

        /// <summary>Fill an omitted alpha as opaque.</summary>
        internal static JToken WithDefaults(JToken value, Type type)
        {
            var bare = Nullable.GetUnderlyingType(type) ?? type;
            if (!(value is JObject obj) || obj["a"] != null) return value;
            if (bare == typeof(Color)) { var copy = (JObject)obj.DeepClone(); copy["a"] = 1f; return copy; }
            if (bare == typeof(Color32)) { var copy = (JObject)obj.DeepClone(); copy["a"] = 255; return copy; }
            return value;
        }

        private static JObject VectorSchema(params string[] fields)
        {
            var props = new JObject();
            var req = new JArray();
            foreach (var f in fields)
            {
                props[f] = new JObject { ["type"] = "number" };
                req.Add(f);
            }
            return new JObject
            {
                ["type"] = "object",
                ["properties"] = props,
                ["required"] = req
            };
        }

        private static JObject VectorIntSchema(params string[] fields)
        {
            var props = new JObject();
            var req = new JArray();
            foreach (var f in fields)
            {
                props[f] = new JObject { ["type"] = "integer" };
                req.Add(f);
            }
            return new JObject
            {
                ["type"] = "object",
                ["properties"] = props,
                ["required"] = req
            };
        }

        private static JObject BoundsSchema()
        {
            return new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["center"] = VectorSchema("x", "y", "z"),
                    ["size"] = VectorSchema("x", "y", "z")
                },
                ["required"] = new JArray("center", "size")
            };
        }
    }
}
