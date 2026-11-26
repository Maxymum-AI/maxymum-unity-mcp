// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using Maxymum.Mcp.Core;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Core.Registration
{
    [NoAutoStaticsCleanup]
    internal static partial class JsonSchemaGenerator
    {
        private static readonly ConcurrentDictionary<Type, JObject> s_cache = new ConcurrentDictionary<Type, JObject>();
        private static readonly ConcurrentDictionary<Type, Func<JObject>> s_typeOverrides = new ConcurrentDictionary<Type, Func<JObject>>();
        private const int MaxDepth = 5;

        public static void ClearCache()
        {
            s_cache.Clear();
        }

        public static void RegisterTypeOverride(Type type, Func<JObject> schemaFactory)
        {
            s_typeOverrides[type] = schemaFactory;
        }

        /// <summary>Remove a type's schema override so the built-in schema applies again.</summary>
        public static bool RemoveTypeOverride(Type type)
        {
            return s_typeOverrides.TryRemove(type, out _);
        }

        public static JObject GenerateToolSchema(ParameterInfo[] parameters, string toolName = null)
        {
            var schema = new JObject
            {
                ["type"] = "object"
            };

            var properties = new JObject();
            var required = new JArray();

            foreach (var param in parameters)
            {
                // The binder supplies the CancellationToken, so clients never see it.
                if (param.ParameterType == typeof(System.Threading.CancellationToken))
                    continue;

                // An abstract Component parameter becomes a host path and a type name, which the binder resolves.
                if (UnityObjectResolver.IsAbstractComponent(param.ParameterType))
                {
                    var (hostField, typeField) = UnityObjectResolver.GetAbstractComponentFieldNames(param.Name);
                    var hostSchema = new JObject
                    {
                        ["type"] = "string",
                        ["description"] = "Hierarchy path of the GameObject hosting the component"
                    };
                    ApplyParameterAttributes(param, hostSchema); // [McpDescription] override applies to the host field
                    var typeSchema = new JObject
                    {
                        ["type"] = "string",
                        ["description"] = "Short component type name (e.g. 'AudioSource', 'Rigidbody')"
                    };
                    if (param.HasDefaultValue) AnnotateOptional(hostSchema);
                    properties[hostField] = hostSchema;
                    properties[typeField] = typeSchema;
                    if (!param.HasDefaultValue)
                    {
                        required.Add(hostField);
                        required.Add(typeField);
                    }
                    continue;
                }

                if (UnityObjectResolver.IsResolvable(param.ParameterType))
                {
                    var fieldName = UnityObjectResolver.GetPathFieldName(param);
                    var pathSchema = new JObject
                    {
                        ["type"] = "string",
                        ["description"] = UnityObjectResolver.GetDefaultDescription(param.ParameterType)
                    };
                    ApplyParameterAttributes(param, pathSchema);
                    if (param.HasDefaultValue) AnnotateOptional(pathSchema);
                    properties[fieldName] = pathSchema;
                    if (!param.HasDefaultValue)
                    {
                        required.Add(fieldName);
                    }
                    continue;
                }

                var paramSchema = GenerateTypeSchema(param.ParameterType, 0, toolName, param.Name);
                ApplyParameterAttributes(param, paramSchema);

                // A reference type without a default counts as required, or the model leaves it out.
                var nullableValueType = param.ParameterType.IsGenericType
                    && param.ParameterType.GetGenericTypeDefinition() == typeof(Nullable<>);
                if (param.HasDefaultValue || nullableValueType)
                    AnnotateOptional(paramSchema, param);
                properties[param.Name] = paramSchema;

                // Must match the binder's rule in UnityToolRegistration.ValidateInput.
                if (!param.HasDefaultValue && !nullableValueType)
                {
                    required.Add(param.Name);
                }
            }

            schema["properties"] = properties;
            if (required.Count > 0)
            {
                schema["required"] = required;
            }

            return schema;
        }

        // Matches a description that states its default, such as "Defaults to X". The bare word is not enough, since "One of 'Default', 'Sprite'" states none.
        private static readonly System.Text.RegularExpressions.Regex s_statesADefault =
            new System.Text.RegularExpressions.Regex(@"\bdefaults?(\s+(is|to)\b|:|\s+[-\d""'(]|\s+(true|false|null)\b)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>Append "(default X)" or "(optional)" to a description that does not already say so.</summary>
        private static void AnnotateOptional(JObject paramSchema, ParameterInfo param = null)
        {
            var spelled = param != null && param.HasDefaultValue ? FormatDefault(param.DefaultValue) : null;
            var suffix = spelled != null ? $"(default {spelled})" : "(optional)";
            var existing = paramSchema["description"]?.Value<string>();
            if (string.IsNullOrEmpty(existing))
            {
                paramSchema["description"] = suffix;
                return;
            }
            if (existing.IndexOf("optional", StringComparison.OrdinalIgnoreCase) >= 0
                || s_statesADefault.IsMatch(existing))
                return;
            paramSchema["description"] = existing.TrimEnd('.', ' ') + " " + suffix;
        }

        /// <summary>Spell a default value as the model would write it in JSON.</summary>
        internal static string FormatDefault(object value)
        {
            switch (value)
            {
                case null: return null;
                case bool b: return b ? "true" : "false";
                case string str: return str.Length == 0 ? null : "\"" + str + "\"";
                case Enum e: return e.ToString();
                case IFormattable f: return f.ToString(null, System.Globalization.CultureInfo.InvariantCulture);
                default: return null;
            }
        }

        /// <summary>Merge a parameter's description and constraint attributes into its schema.</summary>
        private static void ApplyParameterAttributes(ParameterInfo param, JObject paramSchema)
        {
            var descAttr = param.GetCustomAttribute<McpDescriptionAttribute>();
            if (descAttr != null)
            {
                paramSchema["description"] = descAttr.Description;
            }
            else
            {
                var tooltip = param.GetCustomAttribute<TooltipAttribute>();
                if (tooltip != null) paramSchema["description"] = tooltip.tooltip;
            }

            var mcpRange = param.GetCustomAttribute<McpRangeAttribute>();
            if (mcpRange != null)
            {
                paramSchema["minimum"] = mcpRange.Min;
                paramSchema["maximum"] = mcpRange.Max;
            }

            // Match DataAnnotations by name, because Unity often does not reference that assembly.
            foreach (var attr in param.GetCustomAttributes(inherit: false))
            {
                var attrType = attr.GetType();
                switch (attrType.Name)
                {
                    case "RegularExpressionAttribute":
                        var pattern = attrType.GetProperty("Pattern")?.GetValue(attr) as string;
                        if (!string.IsNullOrEmpty(pattern)) paramSchema["pattern"] = pattern;
                        break;
                    case "MinLengthAttribute":
                        var minLen = attrType.GetProperty("Length")?.GetValue(attr);
                        if (minLen != null) paramSchema["minLength"] = Convert.ToInt32(minLen);
                        break;
                    case "MaxLengthAttribute":
                        var maxLen = attrType.GetProperty("Length")?.GetValue(attr);
                        if (maxLen != null) paramSchema["maxLength"] = Convert.ToInt32(maxLen);
                        break;
                }
            }
        }

        public static JObject GenerateTypeSchema(Type type, int depth, string toolName = null, string paramName = null)
        {
            if (depth >= MaxDepth)
            {
                if (!string.IsNullOrEmpty(toolName))
                {
                    McpLogger.Warn($"[Maxymum MCP] Schema depth limit reached for {toolName}.{paramName} (type {type?.Name}) — nested structure degraded to plain object");
                }
                return new JObject { ["type"] = "object" };
            }

            type = UnwrapNullable(type);

            if (s_cache.TryGetValue(type, out var cached))
            {
                return (JObject)cached.DeepClone();
            }

            var schema = GenerateTypeSchemaCore(type, depth, toolName, paramName);

            if (depth == 0)
            {
                s_cache[type] = (JObject)schema.DeepClone();
            }

            return schema;
        }

        private static JObject GenerateTypeSchemaCore(Type type, int depth, string toolName, string paramName)
        {
            if (type == typeof(bool))
                return new JObject { ["type"] = "boolean" };
            if (type == typeof(int) || type == typeof(long) || type == typeof(short) ||
                type == typeof(byte) || type == typeof(sbyte) || type == typeof(uint) ||
                type == typeof(ulong) || type == typeof(ushort))
                return new JObject { ["type"] = "integer" };
            if (type == typeof(float) || type == typeof(double) || type == typeof(decimal))
                return new JObject { ["type"] = "number" };
            if (type == typeof(string))
                return new JObject { ["type"] = "string" };
            if (type == typeof(char))
                return new JObject { ["type"] = "string", ["maxLength"] = 1 };

            if (type.IsEnum)
            {
                // A [Flags] enum takes several values, so it is an array of names.
                if (type.IsDefined(typeof(FlagsAttribute), inherit: false))
                {
                    var itemValues = new JArray();
                    foreach (var name in Enum.GetNames(type))
                    {
                        itemValues.Add(name);
                    }
                    return new JObject
                    {
                        ["type"] = "array",
                        ["items"] = new JObject
                        {
                            ["type"] = "string",
                            ["enum"] = itemValues
                        }
                    };
                }

                var schema = new JObject { ["type"] = "string" };
                var values = new JArray();
                foreach (var name in Enum.GetNames(type))
                {
                    values.Add(name);
                }
                schema["enum"] = values;
                return schema;
            }

            if (s_typeOverrides.TryGetValue(type, out var factory))
                return factory();

            // JToken types implement IEnumerable, so they must precede the array fallback.
            if (type == typeof(JObject))
                return new JObject { ["type"] = "object" };
            if (type == typeof(JArray))
                return new JObject { ["type"] = "array" };
            if (type == typeof(JValue))
                return new JObject { ["type"] = new JArray("string", "number", "boolean", "null") };
            if (typeof(JToken).IsAssignableFrom(type))
                return new JObject { ["type"] = new JArray("object", "array", "string", "number", "boolean", "null") };

            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Dictionary<,>))
            {
                var args = type.GetGenericArguments();
                if (args[0] == typeof(string))
                {
                    return new JObject
                    {
                        ["type"] = "object",
                        ["additionalProperties"] = GenerateTypeSchema(args[1], depth + 1, toolName, paramName)
                    };
                }
                return new JObject { ["type"] = "object" };
            }

            if (type.IsArray)
            {
                return new JObject
                {
                    ["type"] = "array",
                    ["items"] = GenerateTypeSchema(type.GetElementType(), depth + 1, toolName, paramName)
                };
            }
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
            {
                return new JObject
                {
                    ["type"] = "array",
                    ["items"] = GenerateTypeSchema(type.GetGenericArguments()[0], depth + 1, toolName, paramName)
                };
            }
            if (typeof(IEnumerable).IsAssignableFrom(type) && type != typeof(string))
            {
                return new JObject { ["type"] = "array" };
            }

            if (type.IsClass || type.IsValueType)
            {
                return GenerateObjectSchema(type, depth, toolName, paramName);
            }

            return new JObject { ["type"] = "object" };
        }

        private static JObject GenerateObjectSchema(Type type, int depth, string toolName, string paramName)
        {
            var schema = new JObject { ["type"] = "object" };
            var properties = new JObject();
            var required = new JArray();

            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                if (field.IsInitOnly) continue;
                properties[field.Name] = GenerateTypeSchema(field.FieldType, depth + 1, toolName, paramName);
                if (!IsNullableType(field.FieldType) && field.FieldType.IsValueType)
                {
                    required.Add(field.Name);
                }
            }

            foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!prop.CanRead || !prop.CanWrite) continue;
                if (prop.GetIndexParameters().Length > 0) continue;
                properties[prop.Name] = GenerateTypeSchema(prop.PropertyType, depth + 1, toolName, paramName);
                if (!IsNullableType(prop.PropertyType) && prop.PropertyType.IsValueType)
                {
                    required.Add(prop.Name);
                }
            }

            if (properties.Count > 0)
            {
                schema["properties"] = properties;
            }
            if (required.Count > 0)
            {
                schema["required"] = required;
            }

            return schema;
        }

        private static Type UnwrapNullable(Type type)
        {
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Nullable<>))
            {
                return Nullable.GetUnderlyingType(type);
            }
            return type;
        }

        private static bool IsNullableType(Type type)
        {
            if (!type.IsValueType) return true;
            return type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Nullable<>);
        }
    }
}
