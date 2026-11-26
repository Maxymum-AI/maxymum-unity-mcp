// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using Maxymum.Mcp.Editor.Unity;

namespace Maxymum.Mcp.Tools
{
    [McpToolGroup("Reflection")]
    internal static class ReflectionTools
    {
        // Helpers

        static Type ResolveType(string typeName, out McpToolResult error)
        {
            error = null;
            var type = ToolHelpers.FindType(typeName);
            if (type == null)
                error = ToolError.NotFound("Type", typeName, suggestion: ToolName.Of(typeof(ReflectionTools), nameof(ReflectionTools.ListTypes)));
            return type;
        }

        static Type ResolveAttributeType(string name, out McpToolResult error)
        {
            error = null;
            // Only an Attribute subclass counts, since a short name can also match another type.
            static Type AttributeOrNull(Type t) => t != null && typeof(Attribute).IsAssignableFrom(t) ? t : null;
            var type = AttributeOrNull(ToolHelpers.FindType(name)) ?? AttributeOrNull(ToolHelpers.FindType(name + "Attribute"));
            if (type == null)
                error = ToolError.NotFound("Attribute type", name,
                    hint: $"Attribute class names usually end with 'Attribute'. Call {ToolName.Of(typeof(ReflectionTools), nameof(ReflectionTools.ListTypes))} for the types that exist.");
            return type;
        }

        static IEnumerable<Type> GetSafeTypes(Assembly assembly)
        {
            try { return assembly.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { return ex.Types.Where(t => t != null); }
            catch { return Array.Empty<Type>(); }
        }

        static string GetTypeKind(Type t)
        {
            if (t.IsInterface) return "interface";
            if (t.IsEnum) return "enum";
            if (t.IsValueType) return "struct";
            if (t.BaseType == typeof(MulticastDelegate)) return "delegate";
            return "class";
        }

        static string ShortAttrName(string fullName)
        {
            if (fullName != null && fullName.EndsWith("Attribute"))
                return fullName.Substring(0, fullName.Length - 9);
            return fullName;
        }

        static JObject SerializeAttributeData(CustomAttributeData attr)
        {
            var obj = new JObject();
            obj["name"] = ShortAttrName(attr.AttributeType.Name);
            obj["fullName"] = attr.AttributeType.FullName;

            var ctorArgs = new JArray();
            foreach (var arg in attr.ConstructorArguments)
            {
                if (arg.Value is Type typeVal)
                    ctorArgs.Add(typeVal.FullName);
                else
                    ctorArgs.Add(arg.Value?.ToString());
            }
            if (ctorArgs.Count > 0)
                obj["constructorArgs"] = ctorArgs;

            var namedArgs = new JObject();
            foreach (var arg in attr.NamedArguments)
            {
                if (arg.TypedValue.Value is Type typeVal)
                    namedArgs[arg.MemberName] = typeVal.FullName;
                else
                    namedArgs[arg.MemberName] = arg.TypedValue.Value?.ToString();
            }
            if (namedArgs.Count > 0)
                obj["namedArgs"] = namedArgs;

            return obj;
        }

        static bool IsUnitySerializable(FieldInfo field)
        {
            if (field.IsStatic || field.IsInitOnly) return false;
            if (field.IsDefined(typeof(NonSerializedAttribute), false)) return false;
            bool hasSerializeField = field.IsDefined(typeof(UnityEngine.SerializeField), false);
            if (!field.IsPublic && !hasSerializeField) return false;
            return true;
        }

        static BindingFlags GetBindingFlags(bool includeInherited, bool includePrivate)
        {
            var flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public;
            if (includePrivate) flags |= BindingFlags.NonPublic;
            if (!includeInherited) flags |= BindingFlags.DeclaredOnly;
            return flags;
        }

        // Tools

        [McpTool("Get detailed info about a C# type: base, interfaces, attributes, member counts.")]
        public static object GetTypeInfo(
            [McpDescription("Full or short name, e.g. 'PlayerController', 'UnityEngine.MonoBehaviour'")] string typeName)
        {
            var type = ResolveType(typeName, out var error);
            if (error != null) return error;

            var attrs = new List<string>();
            try
            {
                foreach (var a in type.GetCustomAttributesData())
                    attrs.Add(ShortAttrName(a.AttributeType.Name));
            }
            catch { }

            var flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public
                        | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

            return new
            {
                fullName = type.FullName,
                name = type.Name,
                @namespace = type.Namespace,
                assemblyName = type.Assembly.GetName().Name,
                kind = GetTypeKind(type),
                baseType = ToolHelpers.FormatTypeName(type.BaseType),
                isAbstract = type.IsAbstract,
                isSealed = type.IsSealed,
                isGeneric = type.IsGenericType,
                interfaces = type.GetInterfaces().Select(ToolHelpers.FormatTypeName).ToArray(),
                genericArguments = type.IsGenericType
                    ? type.GetGenericArguments().Select(a => a.Name).ToArray()
                    : null,
                attributes = attrs,
                memberCounts = new
                {
                    fields = type.GetFields(flags).Length,
                    properties = type.GetProperties(flags).Length,
                    methods = type.GetMethods(flags).Count(m => !m.IsSpecialName),
                },
                enumValues = type.IsEnum ? Enum.GetNames(type) : null   // Every name, even for an enum as large as KeyCode.
            };
        }

        [McpTool("Get fields of a type, including Unity serialization info ([SerializeField], [Header], [Range], etc.). Returns { totalCount, returned, offset, truncated, members }; page with offset/limit.")]
        public static object GetFields(
            [McpDescription("Full or short type name")] string typeName,
            [McpDescription("Include inherited fields")] bool includeInherited = false,
            [McpDescription("Include non-public (important for [SerializeField])")] bool includePrivate = true,
            [McpDescription("Fields to skip, for paging")] [McpRange(0, int.MaxValue)] int offset = 0,
            [McpDescription("Fields to return")] [McpRange(1, 200)] int limit = 200)
        {
            var type = ResolveType(typeName, out var error);
            if (error != null) return error;

            var flags = GetBindingFlags(includeInherited, includePrivate);
            var results = new List<object>();
            // totalCount counts every member, so the cap never makes a member look missing.
            const int maxMembers = 200;
            var allMembers = type.GetFields(flags);
            var fieldPage = ToolPaging.Page(allMembers, offset, Math.Min(limit, maxMembers));
            foreach (var field in fieldPage.Items)
            {
                var attrs = new List<JObject>();
                try
                {
                    foreach (var a in field.GetCustomAttributesData())
                        attrs.Add(SerializeAttributeData(a));
                }
                catch { }

                results.Add(new
                {
                    name = field.Name,
                    fieldType = ToolHelpers.FormatTypeName(field.FieldType),
                    isPublic = field.IsPublic,
                    isStatic = field.IsStatic,
                    isReadOnly = field.IsInitOnly,
                    isSerialized = IsUnitySerializable(field),
                    attributes = attrs.Count > 0 ? attrs : null
                });
            }
            return new
            {
                totalCount = allMembers.Length,
                returned = results.Count,
                offset = Math.Max(0, offset),
                truncated = Math.Max(0, offset) + results.Count < allMembers.Length,
                members = results,
            };
        }

        [McpTool("Get properties of a type. Returns { totalCount, returned, offset, truncated, members }; page with offset/limit.")]
        public static object GetProperties(
            [McpDescription("Full or short type name")] string typeName,
            [McpDescription("Include inherited properties")] bool includeInherited = false,
            [McpDescription("Properties to skip, for paging")] [McpRange(0, int.MaxValue)] int offset = 0,
            [McpDescription("Properties to return")] [McpRange(1, 200)] int limit = 200)
        {
            var type = ResolveType(typeName, out var error);
            if (error != null) return error;

            var flags = GetBindingFlags(includeInherited, includePrivate: true);
            var results = new List<object>();
            // totalCount counts every member, so the cap never makes a member look missing.
            const int maxMembers = 200;
            var allMembers = type.GetProperties(flags);
            var propertyPage = ToolPaging.Page(allMembers, offset, Math.Min(limit, maxMembers));
            foreach (var prop in propertyPage.Items)
            {
                var attrs = new List<string>();
                try
                {
                    foreach (var a in prop.GetCustomAttributesData())
                        attrs.Add(ShortAttrName(a.AttributeType.Name));
                }
                catch { }

                results.Add(new
                {
                    name = prop.Name,
                    propertyType = ToolHelpers.FormatTypeName(prop.PropertyType),
                    canRead = prop.CanRead,
                    canWrite = prop.CanWrite,
                    isStatic = (prop.GetMethod ?? prop.SetMethod)?.IsStatic ?? false,
                    attributes = attrs.Count > 0 ? attrs : null
                });
            }
            return new
            {
                totalCount = allMembers.Length,
                returned = results.Count,
                offset = Math.Max(0, offset),
                truncated = Math.Max(0, offset) + results.Count < allMembers.Length,
                members = results,
            };
        }

        [McpTool("Get methods of a type (property accessors + compiler-generated filtered out), sorted by name. Returns { totalCount, returned, offset, truncated, methods }. Pass nameFilter for the method you want — asking UnityEngine.Physics for everything is ~70 KB; nameFilter:'Raycast' is a fraction of that. Page with offset/limit.")]
        public static object GetMethods(
            [McpDescription("Full or short type name")] string typeName,
            [McpDescription("Include inherited methods")] bool includeInherited = false,
            [McpDescription("Case-insensitive substring of the method name, e.g. 'Raycast'. Omit for all.")] string nameFilter = null,
            [McpDescription("Methods to skip, for paging.")] int offset = 0,
            [McpDescription("Methods to return.")] [McpRange(1, 200)] int limit = 200)
        {
            var type = ResolveType(typeName, out var error);
            if (error != null) return error;
            if (offset < 0) return ToolError.InvalidArgument("offset", offset, hint: "0 or more");

            // Order fully so paging through a large type such as UnityEngine.Physics stays stable.
            var flags = GetBindingFlags(includeInherited, includePrivate: true);
            var matching = type.GetMethods(flags)
                .Where(m => !m.IsSpecialName)
                .Where(m => !m.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false))
                .Where(m => string.IsNullOrEmpty(nameFilter)
                            || m.Name.IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(m => m.Name, StringComparer.Ordinal)
                .ThenBy(m => m.GetParameters().Length)
                .ThenBy(m => string.Join(",", m.GetParameters().Select(p => p.ParameterType.FullName)), StringComparer.Ordinal)
                .ToList();

            var results = new List<object>();
            foreach (var method in matching.Skip(offset).Take(limit))
            {
                var parameters = method.GetParameters().Select(p => (object)new
                {
                    name = p.Name,
                    type = ToolHelpers.FormatTypeName(p.ParameterType),
                    hasDefault = p.HasDefaultValue ? (bool?)true : null,
                    defaultValue = p.HasDefaultValue ? p.DefaultValue?.ToString() : null
                }).ToList();

                var attrs = new List<string>();
                try
                {
                    foreach (var a in method.GetCustomAttributesData())
                        attrs.Add(ShortAttrName(a.AttributeType.Name));
                }
                catch { }

                results.Add(new
                {
                    name = method.Name,
                    returnType = ToolHelpers.FormatTypeName(method.ReturnType),
                    isPublic = method.IsPublic,
                    isStatic = method.IsStatic,
                    isVirtual = method.IsVirtual,
                    isAbstract = method.IsAbstract,
                    parameters = parameters.Count > 0 ? parameters : null,
                    attributes = attrs.Count > 0 ? attrs : null
                });
            }
            return new
            {
                totalCount = matching.Count,
                returned = results.Count,
                offset,
                truncated = offset + results.Count < matching.Count,
                methods = results,
            };
        }

        [McpTool("Get detailed custom attributes on a type or member.")]
        public static object GetAttributes(
            [McpDescription("Full or short type name")] string typeName,
            [McpDescription("Member name; if provided, get attributes for member instead of type")] string memberName = null)
        {
            var type = ResolveType(typeName, out var error);
            if (error != null) return error;

            IList<CustomAttributeData> attrData;
            if (string.IsNullOrEmpty(memberName))
            {
                attrData = type.GetCustomAttributesData();
            }
            else
            {
                var flags = BindingFlags.Instance | BindingFlags.Static
                            | BindingFlags.Public | BindingFlags.NonPublic;
                MemberInfo member = (MemberInfo)type.GetField(memberName, flags)
                                    ?? (MemberInfo)type.GetProperty(memberName, flags)
                                    ?? type.GetMethod(memberName, flags);
                if (member == null)
                    return McpToolResult.Error($"{type.Name} has no member '{memberName}'.",
                        hint: $"Call {ToolName.Of(typeof(ReflectionTools), nameof(ReflectionTools.GetFields))}, {ToolName.Of(typeof(ReflectionTools), nameof(ReflectionTools.GetProperties))} or {ToolName.Of(typeof(ReflectionTools), nameof(ReflectionTools.GetMethods))} on '{type.FullName}' for its members.",
                        kind: "NotFound");
                attrData = member.GetCustomAttributesData();
            }

            return attrData.Select(SerializeAttributeData).ToArray();
        }

        [McpTool("Find all types that inherit from a base type or implement an interface. Paginate via offset/limit; totalCount/truncated reveal whether more matches exist.")]
        public static object FindSubclasses(
            [McpDescription("Base type or interface name")] string typeName,
            [McpDescription("Assembly filter, e.g. 'Assembly-CSharp'. Default: all.")] string assemblyFilter = null,
            [McpDescription("Include abstract types")] bool includeAbstract = false,
            [McpDescription("Matching types to skip (pagination)")] int offset = 0,
            [McpDescription("Max types to return")] int limit = 500)
        {
            var baseType = ResolveType(typeName, out var error);
            if (error != null) return error;

            // Collect every match before paging, so totalCount stays exact.
            var all = new List<object>();
            foreach (var asm in LoadedAssemblies.All())
            {
                if (assemblyFilter == null && ToolHelpers.ShouldSkipAssembly(asm, baseType)) continue;
                if (assemblyFilter != null && asm.GetName().Name != assemblyFilter) continue;

                foreach (var t in GetSafeTypes(asm))
                {
                    if (t == baseType) continue;
                    if (t.IsAbstract && !includeAbstract) continue;
                    bool match = baseType.IsInterface
                        ? baseType.IsAssignableFrom(t)
                        : t.IsSubclassOf(baseType);
                    if (!match) continue;

                    all.Add(new
                    {
                        fullName = t.FullName,
                        name = t.Name,
                        assembly = asm.GetName().Name,
                        kind = GetTypeKind(t),
                    });
                }
            }

            var types = all.Skip(offset).Take(limit).ToList();
            return new
            {
                baseType = ToolHelpers.FormatTypeName(baseType),
                totalCount = all.Count,
                offset,
                returned = types.Count,
                truncated = offset + types.Count < all.Count,
                types,
            };
        }

        [McpTool("Find the types decorated with an attribute, sorted by full name. Paged: totalCount/truncated say whether more exist; offset/limit walk them.")]
        public static object FindTypesWithAttribute(
            [McpDescription("Attribute type name, e.g. 'Serializable', 'CreateAssetMenu'")] string attributeTypeName,
            [McpDescription("Assembly name; omit for all")] string assemblyFilter = null,
            [McpDescription("Types to skip, for paging")] [McpRange(0, int.MaxValue)] int offset = 0,
            [McpDescription("Types to return")] [McpRange(1, 1000)] int limit = 200)
        {
            var attrType = ResolveAttributeType(attributeTypeName, out var error);
            if (error != null) return error;

            var results = new List<(string FullName, string Name, string Assembly)>();
            foreach (var asm in LoadedAssemblies.All())
            {
                if (assemblyFilter == null && ToolHelpers.ShouldSkipAssembly(asm, attrType)) continue;
                if (assemblyFilter != null && asm.GetName().Name != assemblyFilter) continue;

                foreach (var t in GetSafeTypes(asm))
                {
                    try
                    {
                        // [Serializable] compiles to a type flag that GetCustomAttributesData never lists.
                        var has = attrType == typeof(SerializableAttribute)
                            ? (t.Attributes & TypeAttributes.Serializable) != 0
                            : t.GetCustomAttributesData().Any(a => a.AttributeType == attrType);
                        if (!has) continue;
                    }
                    catch { continue; }

                    results.Add((t.FullName, t.Name, asm.GetName().Name));
                }
            }

            var ordered = results.OrderBy(x => x.FullName, StringComparer.Ordinal).ToList();
            var page = ToolPaging.Page(ordered, offset, limit);
            return new
            {
                attribute = ShortAttrName(attrType.Name),
                totalCount = page.TotalCount,
                returned = page.Returned,
                offset = page.Offset,
                truncated = page.Truncated,
                types = page.Items.Select(x => new { fullName = x.FullName, name = x.Name, assembly = x.Assembly }).ToList(),
            };
        }

        [McpTool("List types in an assembly or namespace. Paginate via offset/limit; totalCount/truncated reveal whether more matches exist.")]
        public static object ListTypes(
            [McpDescription("Assembly name, e.g. 'Assembly-CSharp'")] string assemblyName = null,
            [McpDescription("Namespace prefix, e.g. 'MyGame.Combat'")] string namespaceName = null,
            [McpDescription("Name substring filter")] string filter = null,
            [McpDescription("Include internal/private types")] bool includeNonPublic = false,
            [McpDescription("Matching types to skip (pagination)")] int offset = 0,
            [McpDescription("Max types to return")] int limit = 500)
        {
            if (string.IsNullOrEmpty(assemblyName) && string.IsNullOrEmpty(namespaceName))
                return ToolError.InvalidArgument("Provide at least one of assemblyName or namespaceName");

            // Collect every match before paging, so totalCount stays exact.
            var all = new List<object>();
            foreach (var asm in LoadedAssemblies.All())
            {
                if (assemblyName != null && asm.GetName().Name != assemblyName) continue;

                foreach (var t in GetSafeTypes(asm))
                {
                    if (!includeNonPublic && !t.IsPublic && !t.IsNestedPublic) continue;
                    if (namespaceName != null && (t.Namespace == null || !t.Namespace.StartsWith(namespaceName))) continue;
                    if (filter != null && !t.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;

                    all.Add(new
                    {
                        fullName = t.FullName,
                        name = t.Name,
                        kind = GetTypeKind(t),
                        baseType = t.BaseType?.Name,
                        isAbstract = t.IsAbstract,
                    });
                }
            }

            var types = all.Skip(offset).Take(limit).ToList();
            return new
            {
                totalCount = all.Count,
                offset,
                returned = types.Count,
                truncated = offset + types.Count < all.Count,
                types,
            };
        }
    }
}
