// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System;
using System.Linq;
using System.Reflection;
using Maxymum.Mcp.Core.Registration;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Convert between SerializedProperty values and JSON.</summary>
    internal static class SerializedPropertyHelpers
    {
        /// <summary>Write enum names into the Integer property that holds a [Flags] enum.</summary>
        /// <remarks>The property carries no enum type, so it comes from the script field, then a member named like the property, then the one enum on the component that defines every name.</remarks>
        internal static string ApplyEnumNamesToInteger(SerializedProperty prop, string names)
        {
            var parts = names.Split(new[] { ',', '|' }, StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < parts.Length; i++) parts[i] = parts[i].Trim();
            if (parts.Length == 0) return $"Property '{prop.name}' expects an integer or enum name(s), got '{names}'.";

            var enumType = ResolveEnumTypeFor(prop, parts, out var ambiguity);
            if (ambiguity != null) return ambiguity;
            if (enumType == null)
                return $"Property '{prop.name}' is stored as an integer and no enum type defines '{names}'. "
                     + "Pass the integer value instead (for flags, the sum of the values).";

            long combined = 0;
            foreach (var part in parts)
            {
                var match = Enum.GetNames(enumType).FirstOrDefault(n => string.Equals(n, part, StringComparison.OrdinalIgnoreCase));
                if (match == null)
                    return $"'{part}' is not a {enumType.Name} value. Options: [{string.Join(", ", Enum.GetNames(enumType))}]";
                combined |= Convert.ToInt64(Enum.Parse(enumType, match));
            }
            prop.intValue = (int)combined;
            return null;
        }

        /// <summary>Find a component on a prefab asset addressed as Assets/X.prefab or Assets/X.prefab/Child.</summary>
        /// <remarks>miss stays null when the path is no prefab, so the caller's scene miss message stands.</remarks>
        internal static Component ResolvePrefabAssetComponent(Type componentType, string path, out string miss)
        {
            miss = null;
            var at = path.IndexOf(".prefab", StringComparison.OrdinalIgnoreCase);
            if (at < 0) return null;
            var prefabPath = path.Substring(0, at + ".prefab".Length);
            var child = path.Substring(prefabPath.Length).TrimStart('/');

            var root = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            if (root == null) return null;

            // A name two siblings share is ambiguous, so list the indexed spellings.
            string why = null;
            var target = child.Length == 0 ? root : Maxymum.Mcp.Editor.Unity.GameObjectPath.FindRelative(root.transform, child, out why)?.gameObject;
            if (target == null)
            {
                miss = why != null
                    ? $"Prefab '{prefabPath}': {why}"
                    : $"Prefab '{prefabPath}' has no child '{child}' (child paths are relative to the prefab root).";
                return null;
            }
            var component = target.GetComponent(componentType);
            if (component == null)
                miss = $"'{path}' has no {componentType.Name} component (prefab asset).";
            return component;
        }

        private static Type ResolveEnumTypeFor(SerializedProperty prop, string[] names, out string ambiguity)
        {
            ambiguity = null;
            bool Defines(Type t) => t != null && t.IsEnum
                && names.All(n => Enum.GetNames(t).Any(e => string.Equals(e, n, StringComparison.OrdinalIgnoreCase)));

            // 1. A script field, through Unity's internal FieldInfo lookup. If that API moves, steps 2 and 3 still run.
            try
            {
                var util = typeof(UnityEditor.Editor).Assembly.GetType("UnityEditor.ScriptAttributeUtility");
                var get = util?.GetMethod("GetFieldInfoFromProperty", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                if (get != null)
                {
                    var args = new object[] { prop, null };
                    get.Invoke(null, args);
                    if (args[1] is Type fieldType && Defines(fieldType)) return fieldType;
                }
            }
            catch (Exception) { /* fall through to the steps by name */ }

            var target = prop.serializedObject?.targetObject?.GetType();
            if (target == null) return null;
            const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public;

            // 2. Built in naming, where m_Constraints maps to constraints.
            var bare = prop.name.StartsWith("m_") ? prop.name.Substring(2) : prop.name;
            if (bare.Length > 0)
            {
                var camel = char.ToLowerInvariant(bare[0]) + bare.Substring(1);
                var byName = target.GetProperty(camel, Members)?.PropertyType ?? target.GetField(camel, Members)?.FieldType;
                if (Defines(byName)) return byName;
            }

            // 3. The one enum type on the component that defines every name given.
            var candidates = target.GetProperties(Members).Select(p => p.PropertyType)
                .Concat(target.GetFields(Members).Select(f => f.FieldType))
                .Where(Defines).Distinct().ToList();
            if (candidates.Count == 1) return candidates[0];
            if (candidates.Count > 1)
                ambiguity = $"'{string.Join(", ", names)}' is defined by more than one enum on {target.Name} "
                          + $"({string.Join(", ", candidates.Select(c => c.Name))}); pass the integer value instead.";
            return null;
        }

        /// <summary>Read a property as JSON in the shape ApplyValueToProperty takes back.</summary>
        /// <remarks>Unity's ToString rounds and uses the editor culture, so it cannot round trip.</remarks>
        internal static JToken ReadValue(SerializedProperty prop)
        {
            switch (prop.propertyType)
            {
                case SerializedPropertyType.Integer: return prop.longValue;
                case SerializedPropertyType.Boolean: return prop.boolValue;
                case SerializedPropertyType.Float: return prop.type == "double" ? (JToken)prop.doubleValue : prop.floatValue;
                case SerializedPropertyType.String: return prop.stringValue;
                case SerializedPropertyType.Character: return ((char)prop.intValue).ToString();
                case SerializedPropertyType.LayerMask: return prop.intValue;
                case SerializedPropertyType.ArraySize: return prop.intValue;
                case SerializedPropertyType.Color: return ToolHelpers.SerializeColor(prop.colorValue);
                case SerializedPropertyType.Enum:
                    return prop.enumNames != null && prop.enumValueIndex >= 0 && prop.enumValueIndex < prop.enumNames.Length
                        ? (JToken)prop.enumNames[prop.enumValueIndex]
                        : prop.intValue;
                case SerializedPropertyType.Vector2: return ToolHelpers.SerializeVector2(prop.vector2Value);
                case SerializedPropertyType.Vector3: return ToolHelpers.SerializeVector3(prop.vector3Value);
                case SerializedPropertyType.Vector4:
                {
                    var v = prop.vector4Value;
                    return new JObject { ["x"] = v.x, ["y"] = v.y, ["z"] = v.z, ["w"] = v.w };
                }
                case SerializedPropertyType.Vector2Int: return new JObject { ["x"] = prop.vector2IntValue.x, ["y"] = prop.vector2IntValue.y };
                case SerializedPropertyType.Vector3Int:
                    return new JObject { ["x"] = prop.vector3IntValue.x, ["y"] = prop.vector3IntValue.y, ["z"] = prop.vector3IntValue.z };
                case SerializedPropertyType.Quaternion: return ToolHelpers.SerializeQuaternion(prop.quaternionValue);
                case SerializedPropertyType.Rect:
                {
                    var r = prop.rectValue;
                    return new JObject { ["x"] = r.x, ["y"] = r.y, ["width"] = r.width, ["height"] = r.height };
                }
                case SerializedPropertyType.Bounds:
                    return new JObject
                    {
                        ["center"] = ToolHelpers.SerializeVector3(prop.boundsValue.center),
                        ["size"] = ToolHelpers.SerializeVector3(prop.boundsValue.size)
                    };
                case SerializedPropertyType.ObjectReference:
                {
                    var o = prop.objectReferenceValue;
                    if (o == null) return JValue.CreateNull();
                    // An asset reads as its asset path and a scene object as its hierarchy path, the forms a write takes back.
                    var path = AssetDatabase.GetAssetPath(o);
                    if (string.IsNullOrEmpty(path))
                    {
                        var go = o as GameObject ?? (o as Component)?.gameObject;
                        if (go != null) path = Maxymum.Mcp.Editor.Unity.GameObjectPath.ToPath(go);
                    }
                    return new JObject { ["name"] = o.name, ["type"] = o.GetType().Name, ["path"] = path ?? "" };
                }
                case SerializedPropertyType.Generic when prop.isArray: return new JObject { ["arraySize"] = prop.arraySize };
                default: return "(" + prop.propertyType + ")";
            }
        }

        private static string MissingComponents(JObject value, Type type, SerializedProperty prop)
            => Maxymum.Mcp.Editor.Unity.UnityJsonSchemaExtensions.DescribeMissingComponents(value, type, $"Property '{prop.name}'");

        /// <summary>Apply each value through its own SerializedObject, recording which applied and which were skipped.</summary>
        /// <remarks>A shared object would keep an array resize and earlier elements when a later value fails.</remarks>
        public static void ApplyEach(UnityEngine.Object target, JObject values, JArray applied, JArray skipped)
        {
            foreach (var p in values.Properties())
            {
                using (var so = new SerializedObject(target))
                {
                    var prop = so.FindProperty(p.Name);
                    if (prop == null) { skipped.Add($"{p.Name}: not found"); continue; }
                    var err = ApplyValueToProperty(prop, p.Value);
                    if (err != null) { skipped.Add($"{p.Name}: {err}"); continue; }
                    so.ApplyModifiedProperties();
                    applied.Add(p.Name);
                }
            }
        }

        /// <summary>Write a JSON value into a property without applying it.</summary>
        public static string ApplyValueToProperty(SerializedProperty prop, JToken value)
        {
            if (value == null) value = JValue.CreateNull();

            // Catch a primitive given as an array or object, or Newtonsoft's cast error hides the field.
            if (value.Type == JTokenType.Array || value.Type == JTokenType.Object)
            {
                if (IsPrimitivePropertyType(prop.propertyType))
                {
                    return $"Property '{prop.name}' ({prop.propertyType}) expects a primitive value, " +
                           $"got JSON {value.Type}. Pass the value directly, not wrapped in an array/object.";
                }
            }

            try
            {
                switch (prop.propertyType)
                {
                    case SerializedPropertyType.Integer:
                    {
                        // A [Flags] enum serializes as Integer, so parse names such as "FreezeAll" here.
                        if (value.Type == JTokenType.String && !int.TryParse(value.Value<string>(), out _))
                            return ApplyEnumNamesToInteger(prop, value.Value<string>());
                        prop.intValue = value.Value<int>();
                        return null;
                    }
                    case SerializedPropertyType.Boolean: prop.boolValue = value.Value<bool>(); return null;
                    case SerializedPropertyType.Float: prop.floatValue = value.Value<float>(); return null;
                    case SerializedPropertyType.String: prop.stringValue = value.Value<string>() ?? ""; return null;
                    case SerializedPropertyType.LayerMask: prop.intValue = value.Value<int>(); return null;
                    case SerializedPropertyType.Color:
                    {
                        var obj = value as JObject;
                        if (obj == null) return "Color expects {r,g,b} with an optional a";
                        var missing = MissingComponents(obj, typeof(Color), prop);
                        if (missing != null) return missing;
                        prop.colorValue = new Color(
                            obj["r"].Value<float>(), obj["g"].Value<float>(), obj["b"].Value<float>(),
                            obj["a"]?.Value<float>() ?? 1);
                        return null;
                    }
                    case SerializedPropertyType.Enum:
                    {
                        if (value.Type == JTokenType.Integer) { prop.enumValueIndex = value.Value<int>(); return null; }
                        var name = value.Value<string>();
                        if (name == null) return "Enum value must be string or int";
                        for (int i = 0; i < prop.enumDisplayNames.Length; i++)
                        {
                            if (string.Equals(prop.enumDisplayNames[i], name, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(prop.enumNames[i], name, StringComparison.OrdinalIgnoreCase))
                            { prop.enumValueIndex = i; return null; }
                        }
                        return $"Enum value '{name}' not found. Options: [{string.Join(", ", prop.enumNames)}]";
                    }
                    case SerializedPropertyType.Vector2:
                    {
                        var obj = value as JObject;
                        if (obj == null) return "Vector2 expects {x,y}";
                        var missing = MissingComponents(obj, typeof(Vector2), prop);
                        if (missing != null) return missing;
                        prop.vector2Value = new Vector2(obj["x"].Value<float>(), obj["y"].Value<float>());
                        return null;
                    }
                    case SerializedPropertyType.Vector3:
                    {
                        var obj = value as JObject;
                        if (obj == null) return "Vector3 expects {x,y,z}";
                        var missing = MissingComponents(obj, typeof(Vector3), prop);
                        if (missing != null) return missing;
                        prop.vector3Value = new Vector3(obj["x"].Value<float>(), obj["y"].Value<float>(), obj["z"].Value<float>());
                        return null;
                    }
                    case SerializedPropertyType.Vector4:
                    {
                        var obj = value as JObject;
                        if (obj == null) return "Vector4 expects {x,y,z,w}";
                        var missing = MissingComponents(obj, typeof(Vector4), prop);
                        if (missing != null) return missing;
                        prop.vector4Value = new Vector4(
                            obj["x"].Value<float>(), obj["y"].Value<float>(),
                            obj["z"].Value<float>(), obj["w"].Value<float>());
                        return null;
                    }
                    case SerializedPropertyType.Quaternion:
                    {
                        var obj = value as JObject;
                        // Reads return euler degrees, so a write without w means euler.
                        if (obj == null) return "Quaternion expects euler degrees {x,y,z} (the form reads return) or raw components {x,y,z,w}";
                        if (obj["w"] == null)
                        {
                            var missingEuler = MissingComponents(obj, typeof(Vector3), prop);
                            if (missingEuler != null) return missingEuler + " (a rotation without w is read as euler degrees)";
                            prop.quaternionValue = Quaternion.Euler(obj["x"].Value<float>(), obj["y"].Value<float>(), obj["z"].Value<float>());
                            return null;
                        }
                        var missing = MissingComponents(obj, typeof(Quaternion), prop);
                        if (missing != null) return missing;
                        var q = new Quaternion(obj["x"].Value<float>(), obj["y"].Value<float>(), obj["z"].Value<float>(), obj["w"].Value<float>());
                        var length = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
                        if (length < 1e-6f) return "Quaternion {x,y,z,w} is all zeros; pass euler degrees {x,y,z} or a unit quaternion";
                        prop.quaternionValue = new Quaternion(q.x / length, q.y / length, q.z / length, q.w / length);
                        return null;
                    }
                    case SerializedPropertyType.ObjectReference:
                    {
                        if (value.Type == JTokenType.Null) { prop.objectReferenceValue = null; return null; }
                        var path = value.Value<string>();
                        if (string.IsNullOrEmpty(path)) { prop.objectReferenceValue = null; return null; }

                        // The value is a scene hierarchy path or an asset path.
                        var expectedType = ResolveObjectReferenceTargetType(prop) ?? typeof(UnityEngine.Object);
                        var obj = UnityObjectResolver.Resolve(expectedType, path, out var missingKind);

                        // A Component field may point into a prefab asset. The resolver skips those so scene tools cannot edit them.
                        if (obj == null && typeof(Component).IsAssignableFrom(expectedType) && missingKind == "GameObject")
                        {
                            var fromPrefab = ResolvePrefabAssetComponent(expectedType, path, out var prefabMiss);
                            if (fromPrefab != null) { prop.objectReferenceValue = fromPrefab; return null; }
                            if (prefabMiss != null) return prefabMiss;
                        }

                        if (obj == null)
                        {
                            // Word the suffix by missingKind, so a Component miss does not mention AssetDatabase.
                            string where;
                            if (missingKind == "GameObject")
                                where = path.IndexOf(".prefab", StringComparison.OrdinalIgnoreCase) >= 0
                                    ? "looked in scene hierarchy and for a prefab asset at that path"
                                    : "looked in scene hierarchy";
                            else if (missingKind != null && missingKind.EndsWith(" component on GameObject", StringComparison.Ordinal))
                                where = $"GameObject '{path}' exists but has no component of this type — verify with component_list";
                            else
                                where = "looked in AssetDatabase";
                            return $"{missingKind ?? expectedType.Name} not found at '{path}' ({where})";
                        }
                        prop.objectReferenceValue = obj;
                        return null;
                    }
                    case SerializedPropertyType.Generic when prop.isArray:
                    {
                        var arr = value as JArray;
                        if (arr == null) return "Array expects a JSON array";
                        prop.arraySize = arr.Count;
                        for (int i = 0; i < arr.Count; i++)
                        {
                            var elemErr = ApplyValueToProperty(prop.GetArrayElementAtIndex(i), arr[i]);
                            if (elemErr != null) return $"element [{i}]: {elemErr}";
                        }
                        return null;
                    }
                    case SerializedPropertyType.Generic:
                    {
                        // A nested [Serializable] struct or class, including each element of an array of structs.
                        var obj = value as JObject;
                        if (obj == null)
                            return $"Property '{prop.name}' is a nested serialized object; expected a " +
                                   "JSON object of its fields";
                        foreach (var field in obj.Properties())
                        {
                            // Relative to this struct, so nesting recurses to any depth.
                            var child = prop.FindPropertyRelative(field.Name);
                            if (child == null)
                                return $"field '{field.Name}' not found on '{prop.name}' — call " +
                                       "component_get_schema to list the serialized fields";
                            var childErr = ApplyValueToProperty(child, field.Value);
                            if (childErr != null) return $"field '{field.Name}': {childErr}";
                        }
                        return null;
                    }
                    // Sets someArray.Array.size directly, to grow or truncate an array.
                    case SerializedPropertyType.ArraySize: prop.intValue = value.Value<int>(); return null;
                    case SerializedPropertyType.Gradient:
                    {
                        var obj = value as JObject;
                        if (obj == null) return "Gradient expects { colorKeys:[{color:[r,g,b],time}], alphaKeys:[{alpha,time}], mode }";
                        var gradient = BuildGradient(obj, out var gErr);
                        if (gErr != null) return gErr;
                        prop.gradientValue = gradient;
                        return null;
                    }
                    case SerializedPropertyType.AnimationCurve:
                    {
                        var obj = value as JObject;
                        if (obj == null) return "AnimationCurve expects { keys:[{time,value,inTangent?,outTangent?}], preWrapMode?, postWrapMode? }";
                        var curve = BuildAnimationCurve(obj, out var cErr);
                        if (cErr != null) return cErr;
                        prop.animationCurveValue = curve;
                        return null;
                    }
                    default:
                        return $"Setting property type {prop.propertyType} is not supported yet";
                }
            }
            catch (Exception ex)
            {
                return $"Conversion failed for property '{prop.name}' ({prop.propertyType}): {ex.Message}";
            }
        }

        // Reflect on the host's field for the exact type. prop.type carries only a short name, which loses the namespace of user types, so it is the fallback.
        private static Type ResolveObjectReferenceTargetType(SerializedProperty prop)
        {
            if (prop == null) return null;

            var target = prop.serializedObject?.targetObject;
            if (target != null)
            {
                var fieldType = ResolveFieldTypeAtPath(target.GetType(), prop.propertyPath);
                if (fieldType != null && typeof(UnityEngine.Object).IsAssignableFrom(fieldType))
                    return fieldType;
            }

            var raw = prop.type;
            if (string.IsNullOrEmpty(raw)) return null;
            var open = raw.IndexOf('<');
            var close = raw.LastIndexOf('>');
            string stripped = (open >= 0 && close > open)
                ? raw.Substring(open + 1, close - open - 1)
                : raw;
            if (stripped.StartsWith("$")) stripped = stripped.Substring(1);
            return ToolHelpers.FindType(stripped);
        }

        // Walk a propertyPath such as "m_Targets.Array.data[2].component" to the declared CLR type at that path.
        private static Type ResolveFieldTypeAtPath(Type hostType, string path)
        {
            if (hostType == null || string.IsNullOrEmpty(path)) return null;

            const BindingFlags fieldFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            var current = hostType;
            var parts = path.Split('.');

            for (int i = 0; i < parts.Length; i++)
            {
                if (current == null) return null;
                var part = parts[i];

                // "Array.data[N]" is a collection element, so step into the element type and skip the indexer.
                if (part == "Array" && i + 1 < parts.Length && parts[i + 1].StartsWith("data[", StringComparison.Ordinal))
                {
                    if (current.IsArray) current = current.GetElementType();
                    else if (current.IsGenericType) current = current.GetGenericArguments()[0];
                    else return null; // not an array or List<T>, so the path is malformed
                    i++;
                    continue;
                }

                // Walk base types, since Unity serializes inherited private fields and GetField does not return them.
                FieldInfo field = null;
                for (var t = current; t != null && field == null; t = t.BaseType)
                {
                    field = t.GetField(part, fieldFlags);
                }
                if (field == null) return null;
                current = field.FieldType;
            }

            return current;
        }

        /// <summary>Build an AnimationCurve from { keys:[{time,value,inTangent?,outTangent?}], preWrapMode?, postWrapMode? }.</summary>
        public static AnimationCurve BuildAnimationCurve(JObject spec, out string err)
        {
            err = null;
            var keysToken = spec["keys"] as JArray;
            if (keysToken == null) { err = "AnimationCurve 'keys' must be a JSON array of {time,value,inTangent?,outTangent?}"; return null; }

            var keys = new Keyframe[keysToken.Count];
            for (int i = 0; i < keysToken.Count; i++)
            {
                if (!(keysToken[i] is JObject ko)) { err = $"keys[{i}] must be an object {{time,value,...}}"; return null; }
                float time = ko["time"]?.Value<float>() ?? 0f;
                float val = ko["value"]?.Value<float>() ?? 0f;
                if (ko["inTangent"] != null || ko["outTangent"] != null)
                {
                    keys[i] = new Keyframe(time, val,
                        ko["inTangent"]?.Value<float>() ?? 0f,
                        ko["outTangent"]?.Value<float>() ?? 0f);
                }
                else
                {
                    keys[i] = new Keyframe(time, val);
                }
            }

            var curve = new AnimationCurve(keys);
            if (spec["preWrapMode"] != null)
            {
                if (!TryParseWrapMode(spec["preWrapMode"], out var pre, out err)) return null;
                curve.preWrapMode = pre;
            }
            if (spec["postWrapMode"] != null)
            {
                if (!TryParseWrapMode(spec["postWrapMode"], out var post, out err)) return null;
                curve.postWrapMode = post;
            }
            return curve;
        }

        // Build a Gradient from { colorKeys:[{color:[r,g,b],time}], alphaKeys:[{alpha,time}], mode }.
        private static Gradient BuildGradient(JObject spec, out string err)
        {
            err = null;
            var colorKeysT = spec["colorKeys"] as JArray;
            var alphaKeysT = spec["alphaKeys"] as JArray;
            if (colorKeysT == null || alphaKeysT == null)
            {
                err = "Gradient expects 'colorKeys':[{color:[r,g,b],time}] and 'alphaKeys':[{alpha,time}]";
                return null;
            }
            if (colorKeysT.Count > 8 || alphaKeysT.Count > 8)
            {
                err = "Gradient supports at most 8 color keys and 8 alpha keys";
                return null;
            }

            var colorKeys = new GradientColorKey[colorKeysT.Count];
            for (int i = 0; i < colorKeysT.Count; i++)
            {
                var ko = colorKeysT[i] as JObject;
                var rgb = ko?["color"] as JArray;
                if (ko == null || rgb == null || rgb.Count < 3)
                {
                    err = $"colorKeys[{i}] must be {{ color:[r,g,b], time }}";
                    return null;
                }
                colorKeys[i] = new GradientColorKey(
                    new Color(rgb[0].Value<float>(), rgb[1].Value<float>(), rgb[2].Value<float>()),
                    ko["time"]?.Value<float>() ?? 0f);
            }

            var alphaKeys = new GradientAlphaKey[alphaKeysT.Count];
            for (int i = 0; i < alphaKeysT.Count; i++)
            {
                if (!(alphaKeysT[i] is JObject ao)) { err = $"alphaKeys[{i}] must be {{ alpha, time }}"; return null; }
                alphaKeys[i] = new GradientAlphaKey(ao["alpha"]?.Value<float>() ?? 1f, ao["time"]?.Value<float>() ?? 0f);
            }

            var gradient = new Gradient();
            gradient.SetKeys(colorKeys, alphaKeys);
            if (spec["mode"] != null)
            {
                var modeToken = spec["mode"];
                if (modeToken.Type == JTokenType.Integer) gradient.mode = (GradientMode)modeToken.Value<int>();
                else if (Enum.TryParse<GradientMode>(modeToken.Value<string>(), true, out var gm)) gradient.mode = gm;
                else { err = $"Invalid gradient mode '{modeToken}'. Options: Blend, Fixed, PerceptualBlend."; return null; }
            }
            return gradient;
        }

        private static bool TryParseWrapMode(JToken token, out WrapMode mode, out string err)
        {
            mode = WrapMode.Default;
            err = null;
            if (token.Type == JTokenType.Integer) { mode = (WrapMode)token.Value<int>(); return true; }
            var name = token.Value<string>();
            if (!string.IsNullOrEmpty(name) && Enum.TryParse(name, true, out mode)) return true;
            err = $"Invalid wrap mode '{token}'. Options: Default, Once, Clamp, Loop, PingPong, ClampForever.";
            return false;
        }

        // Types whose value is one JSON number, string or bool.
        private static bool IsPrimitivePropertyType(SerializedPropertyType type)
        {
            switch (type)
            {
                case SerializedPropertyType.Integer:
                case SerializedPropertyType.Boolean:
                case SerializedPropertyType.Float:
                case SerializedPropertyType.String:
                case SerializedPropertyType.LayerMask:
                case SerializedPropertyType.Enum:
                case SerializedPropertyType.ObjectReference:
                    return true;
                default:
                    return false;
            }
        }
    }
}
