// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Maxymum.Mcp.Editor;
using System;
using System.Collections;
using System.Linq;
using Maxymum.Mcp;
using Maxymum.Mcp.Editor.Unity.Discovery;
using Newtonsoft.Json.Linq;
using UnityEditor;
using Maxymum.Mcp.Editor.Unity;

namespace Maxymum.Mcp.Tools
{
    /// <summary>Tools that read and edit Unity Localization locales and string tables. The package is optional, so every type is reached by reflection.</summary>
    [McpToolGroup("Localization")]
    internal static class LocalizationTools
    {
        // Tools

        [McpTool("List all configured locales (Locale assets). Returns identifier ('en', 'fr-FR') and name.")]
        public static object ListLocales()
        {
            var localeType = FindType("UnityEngine.Localization.Locale");
            if (localeType == null)
                return ToolError.MissingPackage("com.unity.localization",
                    hint: "Install via Package Manager: Window > Package Manager > Unity Registry > Localization.");

            var locales = AssetDatabase.FindAssets("t:Locale")
                .Select(guid => AssetDatabase.GUIDToAssetPath(guid))
                .Select(path => new { path, asset = AssetDatabase.LoadMainAssetAtPath(path) })
                .Where(x => x.asset != null)
                .Select(x =>
                {
                    var idObj = localeType.GetProperty("Identifier")?.GetValue(x.asset);
                    var code = idObj?.GetType().GetProperty("Code")?.GetValue(idObj) as string;
                    var name = x.asset.GetType().GetProperty("LocaleName")?.GetValue(x.asset) as string ?? x.asset.name;
                    return new { assetPath = x.path, code, name };
                })
                .ToArray();

            return new
            {
                count = locales.Length,
                locales
            };
        }

        [McpTool("List all StringTableCollection assets with table count and shared-table-data name.")]
        public static object ListStringTables()
        {
            var collectionType = FindType("UnityEditor.Localization.StringTableCollection");
            if (collectionType == null)
                return ToolError.MissingPackage("com.unity.localization");

            var tables = AssetDatabase.FindAssets("t:StringTableCollection")
                .Select(guid => AssetDatabase.GUIDToAssetPath(guid))
                .Select(path => new { path, asset = AssetDatabase.LoadMainAssetAtPath(path) })
                .Where(x => x.asset != null)
                .Select(x =>
                {
                    var name = x.asset.GetType().GetProperty("TableCollectionName")?.GetValue(x.asset) as string;
                    var tableEnum = x.asset.GetType().GetProperty("StringTables")?.GetValue(x.asset) as IEnumerable
                                 ?? x.asset.GetType().GetProperty("Tables")?.GetValue(x.asset) as IEnumerable;
                    int tableCount = 0;
                    if (tableEnum != null)
                        foreach (var _ in tableEnum) tableCount++;
                    return new
                    {
                        assetPath = x.path,
                        name = name ?? x.asset.name,
                        tableCount
                    };
                })
                .ToArray();

            return new
            {
                count = tables.Length,
                tables
            };
        }

        [McpTool("Read entries (key + per-locale value) of a StringTableCollection, in table order. Paged: totalCount/truncated say whether more exist; offset/limit walk them.")]
        public static object GetStrings(
            [McpDescription("Asset path of the StringTableCollection, or its TableCollectionName.")] string tableNameOrPath,
            [McpDescription("Entries to skip, for paging")] [McpRange(0, int.MaxValue)] int offset = 0,
            [McpDescription("Entries to return")] [McpRange(1, 1000)] int limit = 500)
        {
            var collectionType = FindType("UnityEditor.Localization.StringTableCollection");
            if (collectionType == null)
                return ToolError.MissingPackage("com.unity.localization");

            var collection = FindCollection(tableNameOrPath, out var assetPath);
            if (collection == null)
                return ToolError.NotFound("StringTableCollection", tableNameOrPath,
                    suggestion: ToolName.Of(typeof(LocalizationTools), nameof(LocalizationTools.ListStringTables)));

            // SharedTableData holds the keys. Each locale's StringTable holds the values by entry id.
            var sharedData = collection.GetType().GetProperty("SharedData")?.GetValue(collection);
            var entries = sharedData?.GetType().GetProperty("Entries")?.GetValue(sharedData) as IEnumerable;

            var tables = collection.GetType().GetProperty("StringTables")?.GetValue(collection) as IEnumerable
                      ?? collection.GetType().GetProperty("Tables")?.GetValue(collection) as IEnumerable;

            var result = new System.Collections.Generic.List<object>();
            var page = ToolPaging.Page(entries?.Cast<object>().ToList() ?? new System.Collections.Generic.List<object>(), offset, limit);
            if (tables != null)
            {
                var tablesList = tables.Cast<object>().ToList();
                foreach (var sharedEntry in page.Items)
                {
                    var key = sharedEntry.GetType().GetProperty("Key")?.GetValue(sharedEntry) as string;
                    var id = sharedEntry.GetType().GetProperty("Id")?.GetValue(sharedEntry);

                    // A JObject because its keys are locale codes.
                    var perLocale = new JObject();
                    foreach (var t in tablesList)
                    {
                        var localeId = t.GetType().GetProperty("LocaleIdentifier")?.GetValue(t);
                        var code = localeId?.GetType().GetProperty("Code")?.GetValue(localeId) as string ?? "?";

                        var getEntry = t.GetType().GetMethod("GetEntry", new[] { typeof(long) });
                        object entry = null;
                        if (getEntry != null && id != null)
                        {
                            try { entry = getEntry.Invoke(t, new[] { id }); }
                            catch { /* Another GetEntry signature. */ }
                        }
                        var value = entry?.GetType().GetProperty("Value")?.GetValue(entry) as string;
                        perLocale[code] = value;
                    }

                    result.Add(new
                    {
                        key,
                        values = perLocale
                    });
                }
            }

            return new
            {
                assetPath,
                totalCount = page.TotalCount,
                returned = result.Count,
                offset = page.Offset,
                truncated = page.Offset + result.Count < page.TotalCount,
                entries = result
            };
        }

        // Writes

        const string LocalizationEditorSettingsType = "UnityEditor.Localization.LocalizationEditorSettings";

        [McpTool("Create a string table collection: the shared keys plus one table per project locale, saved in a folder. Refused when a collection of that name exists.",
            RequiresApproval = true, Effect = McpToolEffect.MutatesAdditively)]
        public static object CreateStringTable(
            [McpDescription("Table collection name, e.g. 'UI'")] string name,
            [McpDescription("Folder for its assets; created when missing")] string folder = "Assets/Localization/Tables")
        {
            var settings = FindType(LocalizationEditorSettingsType);
            if (settings == null) return ToolError.MissingPackage("com.unity.localization");
            if (string.IsNullOrWhiteSpace(name) || name.Trim() != name || name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
                return ToolError.InvalidArgument("name", name, hint: "Use a plain name that can also be a file name. Nothing was changed.");
            folder = (folder ?? "").Replace('\\', '/').TrimEnd('/');
            if (FindCollection(name, out var existing) != null)
                return ToolError.Conflict($"There is already a string table called '{name}', at {existing}. Nothing was changed.",
                    hint: $"Add keys to it with {ToolName.Of(typeof(LocalizationTools), nameof(SetString))}, or pick another name.");
            // The package writes both files with CreateAsset, which replaces whatever is at those paths.
            foreach (var file in new[] { $"{folder}/{name} Shared Data.asset", $"{folder}/{name}.asset" })
                if (!string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(file, AssetPathToGUIDOptions.OnlyExistingAssets)))
                    return ToolError.Conflict($"'{file}' already exists, and creating the table there would replace it. Nothing was changed.",
                        hint: "Pass another folder or name.");
            var folderError = AssetFolders.EnsureParentFolder(folder + "/x");
            if (folderError != null) return folderError;

            var create = settings.GetMethod("CreateStringTableCollection", new[] { typeof(string), typeof(string) });
            if (create == null) return ToolError.UnsupportedVersion("Localization", "LocalizationEditorSettings.CreateStringTableCollection(string, string)");
            object collection;
            try { collection = create.Invoke(null, new object[] { name, folder }); }
            catch (System.Reflection.TargetInvocationException e) when (e.InnerException is ArgumentException)
            {
                return ToolError.InvalidArgument($"The Localization package refused the name '{name}': {e.InnerException.Message}");
            }
            if (collection == null) return ToolError.UnityRefused($"Unity did not create the string table '{name}'.");
            AssetDatabase.SaveAssets();
            return new
            {
                name,
                path = AssetDatabase.GetAssetPath((UnityEngine.Object)collection),
                locales = TablesOf(collection).Select(t => LocaleCodeOf(t)).ToArray(),
            };
        }

        [McpTool("Add a locale to the project, e.g. 'fr' or 'pt-BR': its Locale asset is created and registered with the Localization settings. Existing string tables get its table when a string is first set for it.",
            RequiresApproval = true, Effect = McpToolEffect.MutatesAdditively)]
        public static object AddLocale(
            [McpDescription("Culture code, e.g. 'en', 'fr-FR', 'zh-Hans'")] string code,
            [McpDescription("Folder for the Locale asset; created when missing")] string folder = "Assets/Localization/Locales")
        {
            var settings = FindType(LocalizationEditorSettingsType);
            var localeType = FindType("UnityEngine.Localization.Locale");
            var identifierType = FindType("UnityEngine.Localization.LocaleIdentifier");
            if (settings == null || localeType == null || identifierType == null) return ToolError.MissingPackage("com.unity.localization");
            if (string.IsNullOrWhiteSpace(code))
                return ToolError.InvalidArgument("code", code, hint: "Pass a culture code such as 'en' or 'fr-FR'.");

            // LocaleIdentifier takes any string. Its CultureInfo is null for a code no culture has.
            var identifier = Activator.CreateInstance(identifierType, code);
            if (identifierType.GetProperty("CultureInfo")?.GetValue(identifier) == null)
                return ToolError.InvalidArgument("code", code, hint: "Not a culture code this system knows. Use one like 'en', 'fr-FR', 'zh-Hans'. Nothing was changed.");
            var existing = FindProjectLocale(code);
            if (existing != null)
                return ToolError.Conflict($"The project already has the locale '{code}', at {AssetDatabase.GetAssetPath(existing)}. Nothing was changed.");

            var createLocale = localeType.GetMethod("CreateLocale", new[] { typeof(string) });
            var addLocale = settings.GetMethod("AddLocale", new[] { localeType, typeof(bool) });
            if (createLocale == null || addLocale == null)
                return ToolError.UnsupportedVersion("Localization", "Locale.CreateLocale(string) and LocalizationEditorSettings.AddLocale(Locale, bool)");
            var locale = (UnityEngine.Object)createLocale.Invoke(null, new object[] { code });
            var codeOut = LocaleCodeOf(locale) ?? code;
            // The name the Locale Generator window gives it.
            var path = $"{(folder ?? "").Replace('\\', '/').TrimEnd('/')}/{locale.name} ({codeOut}).asset";
            if (!string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets)))
            {
                UnityEngine.Object.DestroyImmediate(locale);
                return ToolError.Conflict($"'{path}' already exists. Nothing was changed.", hint: "Pass another folder.");
            }
            var folderError = AssetFolders.EnsureParentFolder(path);
            if (folderError != null) { UnityEngine.Object.DestroyImmediate(locale); return folderError; }
            AssetDatabase.CreateAsset(locale, path);
            addLocale.Invoke(null, new object[] { locale, false });
            AssetDatabase.SaveAssets();
            return new { code = codeOut, name = locale.name, path };
        }

        [McpTool("Set the text of a key in one locale of a string table. A key the table does not have is added; a locale whose table is missing gets one.",
            RequiresApproval = true)]
        public static object SetString(
            [McpDescription("String table collection name or asset path")] string table,
            [McpDescription("Key, e.g. 'menu.start'")] string key,
            [McpDescription("Locale code of a project locale, e.g. 'fr'")] string locale,
            [McpDescription("The text")] string value)
        {
            if (FindType(LocalizationEditorSettingsType) == null) return ToolError.MissingPackage("com.unity.localization");
            if (string.IsNullOrEmpty(key)) return ToolError.InvalidArgument("key", key, hint: "Pass the key to set.");
            var collection = FindCollection(table, out var collectionPath);
            if (collection == null)
                return ToolError.NotFound("StringTableCollection", table, suggestion: ToolName.Of(typeof(LocalizationTools), nameof(ListStringTables)));
            var projectLocale = FindProjectLocale(locale);
            if (projectLocale == null)
                return ToolError.NotFound("Locale", locale,
                    hint: $"The project's locales are: {string.Join(", ", ProjectLocales().Select(l => LocaleCodeOf(l)))}. Add one with {ToolName.Of(typeof(LocalizationTools), nameof(AddLocale))}.");

            var identifier = projectLocale.GetType().GetProperty("Identifier")?.GetValue(projectLocale);
            var tableAsset = TablesOf(collection).FirstOrDefault(t => string.Equals(LocaleCodeOf(t), LocaleCodeOf(projectLocale), StringComparison.OrdinalIgnoreCase));
            var tableAdded = false;
            if (tableAsset == null)
            {
                var addNewTable = collection.GetType().GetMethod("AddNewTable", new[] { identifier.GetType() });
                if (addNewTable == null) return ToolError.UnsupportedVersion("Localization", "LocalizationTableCollection.AddNewTable(LocaleIdentifier)");
                tableAsset = addNewTable.Invoke(collection, new[] { identifier });
                if (tableAsset == null) return ToolError.UnityRefused($"Unity did not add a '{locale}' table to '{table}'.");
                tableAdded = true;
            }

            var shared = collection.GetType().GetProperty("SharedData")?.GetValue(collection);
            var keyAdded = !(bool)(shared.GetType().GetMethod("Contains", new[] { typeof(string) })?.Invoke(shared, new object[] { key }) ?? false);
            if (keyAdded) shared.GetType().GetMethod("AddKey", new[] { typeof(string) })?.Invoke(shared, new object[] { key });
            var addEntry = tableAsset.GetType().GetMethod("AddEntry", new[] { typeof(string), typeof(string) });
            if (addEntry == null) return ToolError.UnsupportedVersion("Localization", "StringTable.AddEntry(string, string)");
            if (addEntry.Invoke(tableAsset, new object[] { key, value ?? "" }) == null)
                return ToolError.UnityRefused($"Unity did not set '{key}' in the '{locale}' table of '{table}'.");

            EditorUtility.SetDirty((UnityEngine.Object)tableAsset);
            EditorUtility.SetDirty((UnityEngine.Object)shared);
            AssetDatabase.SaveAssets();
            return new { table = collectionPath, key, locale = LocaleCodeOf(projectLocale), value, keyAdded, tableAdded };
        }

        [McpTool("Remove a key from a string table, with its text in every locale.",
            RequiresApproval = true)]
        public static object RemoveKey(
            [McpDescription("String table collection name or asset path")] string table,
            [McpDescription("The key to remove")] string key)
        {
            var entryReferenceType = FindType("UnityEngine.Localization.Tables.TableEntryReference");
            if (FindType(LocalizationEditorSettingsType) == null || entryReferenceType == null) return ToolError.MissingPackage("com.unity.localization");
            var collection = FindCollection(table, out var collectionPath);
            if (collection == null)
                return ToolError.NotFound("StringTableCollection", table, suggestion: ToolName.Of(typeof(LocalizationTools), nameof(ListStringTables)));
            var shared = collection.GetType().GetProperty("SharedData")?.GetValue(collection);
            if (!(bool)(shared?.GetType().GetMethod("Contains", new[] { typeof(string) })?.Invoke(shared, new object[] { key ?? "" }) ?? false))
                return ToolError.NotFound("Key", key, suggestion: ToolName.Of(typeof(LocalizationTools), nameof(GetStrings)));

            var reference = entryReferenceType.GetMethod("op_Implicit", new[] { typeof(string) })?.Invoke(null, new object[] { key });
            var remove = collection.GetType().GetMethod("RemoveEntry", new[] { entryReferenceType });
            if (reference == null || remove == null) return ToolError.UnsupportedVersion("Localization", "LocalizationTableCollection.RemoveEntry(TableEntryReference)");
            remove.Invoke(collection, new[] { reference });

            EditorUtility.SetDirty((UnityEngine.Object)shared);
            foreach (var t in TablesOf(collection)) EditorUtility.SetDirty((UnityEngine.Object)t);
            AssetDatabase.SaveAssets();
            return new { table = collectionPath, removed = key };
        }

        /// <summary>Find a StringTableCollection by asset path or TableCollectionName.</summary>
        private static UnityEngine.Object FindCollection(string tableNameOrPath, out string assetPath)
        {
            assetPath = null;
            if (string.IsNullOrEmpty(tableNameOrPath)) return null;
            if (tableNameOrPath.StartsWith("Assets/", StringComparison.Ordinal))
            {
                var asset = AssetDatabase.LoadMainAssetAtPath(tableNameOrPath);
                if (asset == null || asset.GetType().FullName != "UnityEditor.Localization.StringTableCollection") return null;
                assetPath = tableNameOrPath;
                return asset;
            }
            foreach (var guid in AssetDatabase.FindAssets("t:StringTableCollection"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var candidate = AssetDatabase.LoadMainAssetAtPath(path);
                var name = candidate?.GetType().GetProperty("TableCollectionName")?.GetValue(candidate) as string;
                if (string.Equals(name, tableNameOrPath, StringComparison.Ordinal))
                {
                    assetPath = path;
                    return candidate;
                }
            }
            return null;
        }

        private static System.Collections.Generic.List<object> TablesOf(object collection) =>
            ((collection.GetType().GetProperty("StringTables")?.GetValue(collection)
              ?? collection.GetType().GetProperty("Tables")?.GetValue(collection)) as IEnumerable)
            ?.Cast<object>().Where(t => t != null).ToList() ?? new System.Collections.Generic.List<object>();

        /// <summary>Read the locale code of a Locale or a string table.</summary>
        private static string LocaleCodeOf(object localeOrTable)
        {
            var type = localeOrTable?.GetType();
            var id = type?.GetProperty("Identifier")?.GetValue(localeOrTable) ?? type?.GetProperty("LocaleIdentifier")?.GetValue(localeOrTable);
            return id?.GetType().GetProperty("Code")?.GetValue(id) as string;
        }

        private static System.Collections.Generic.List<UnityEngine.Object> ProjectLocales() =>
            (FindType(LocalizationEditorSettingsType)?.GetMethod("GetLocales", Type.EmptyTypes)?.Invoke(null, null) as IEnumerable)
            ?.Cast<UnityEngine.Object>().Where(l => l != null).ToList() ?? new System.Collections.Generic.List<UnityEngine.Object>();

        private static UnityEngine.Object FindProjectLocale(string code) =>
            string.IsNullOrEmpty(code) ? null
                : ProjectLocales().FirstOrDefault(l => string.Equals(LocaleCodeOf(l), code, StringComparison.OrdinalIgnoreCase));

        private static Type FindType(string name)
        {
            foreach (var assembly in LoadedAssemblies.All())
            {
                var t = assembly.GetType(name);
                if (t != null) return t;
            }
            return null;
        }
    }
}
