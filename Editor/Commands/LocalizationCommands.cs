using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace UnityMcpPro
{
    public class LocalizationCommands : BaseCommand
    {
        // All access via reflection since com.unity.localization may not be installed
        private static bool _typesResolved;
        private static Type _localizationEditorSettingsType;
        private static Type _localizationSettingsType;
        private static Type _stringTableCollectionType;
        private static Type _stringTableType;
        private static Type _sharedTableDataType;
        private static Type _localeType;
        private static Type _localeIdentifierType;

        public static void Register(CommandRouter router)
        {
            router.Register("create_string_table", CreateStringTable);
            router.Register("add_locale_entry", AddLocaleEntry);
            router.Register("get_locale_entries", GetLocaleEntries);
            router.Register("set_project_locale", SetProjectLocale);
        }

        private static bool ResolveTypes()
        {
            if (_typesResolved && _localizationEditorSettingsType != null) return true;
            _typesResolved = true;

            foreach (var asm in AssemblyCompat.GetAssemblies())
            {
                try
                {
                    if (_localizationEditorSettingsType == null)
                        _localizationEditorSettingsType = asm.GetType("UnityEditor.Localization.LocalizationEditorSettings");
                    if (_localizationSettingsType == null)
                        _localizationSettingsType = asm.GetType("UnityEngine.Localization.Settings.LocalizationSettings");
                    if (_stringTableCollectionType == null)
                        _stringTableCollectionType = asm.GetType("UnityEditor.Localization.StringTableCollection");
                    if (_stringTableType == null)
                        _stringTableType = asm.GetType("UnityEngine.Localization.Tables.StringTable");
                    if (_sharedTableDataType == null)
                        _sharedTableDataType = asm.GetType("UnityEngine.Localization.Tables.SharedTableData");
                    if (_localeType == null)
                        _localeType = asm.GetType("UnityEngine.Localization.Locale");
                    if (_localeIdentifierType == null)
                        _localeIdentifierType = asm.GetType("UnityEngine.Localization.LocaleIdentifier");
                }
                catch { }
            }

            return _localizationEditorSettingsType != null;
        }

        private static void EnsurePackageAvailable()
        {
            if (!ResolveTypes())
                throw new InvalidOperationException("Localization package is not installed. Install com.unity.localization via Package Manager.");
        }

        private static object CreateStringTable(Dictionary<string, object> p)
        {
            string name = GetStringParam(p, "name");
            string[] locales = GetStringListParam(p, "locales");

            if (string.IsNullOrEmpty(name))
                throw new ArgumentException("name is required");
            if (locales == null || locales.Length == 0)
                throw new ArgumentException("locales is required and must be non-empty");

            EnsurePackageAvailable();

            if (FindStringTableCollection(name) != null)
                throw new ArgumentException($"A string table '{name}' exists already; nothing was changed. add_locale_entry adds texts to it.");

            // Ensure locales exist
            var createdLocales = new List<string>();
            foreach (var localeCode in locales)
            {
                EnsureLocaleExists(localeCode);
                createdLocales.Add(localeCode);
            }

            // Create StringTableCollection
            // Use LocalizationEditorSettings.CreateStringTableCollection(name, assetPath, locales)
            var createMethod = _localizationEditorSettingsType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(m => m.Name == "CreateStringTableCollection" && m.GetParameters().Length >= 2)
                // The one with 2 arguments makes a table for every locale of the project.
                .OrderByDescending(m => m.GetParameters().Length == 3).FirstOrDefault();

            if (createMethod != null)
            {
                string savePath = $"Assets/Localization/Tables";
                if (!System.IO.Directory.Exists(System.IO.Path.Combine(Application.dataPath, "Localization/Tables")))
                {
                    System.IO.Directory.CreateDirectory(System.IO.Path.Combine(Application.dataPath, "Localization/Tables"));
                    AssetRefresh.Asset(savePath);
                }

                try
                {
                    var paramInfos = createMethod.GetParameters();
                    object collection;
                    if (paramInfos.Length == 3)
                    {
                        collection = createMethod.Invoke(null, new object[] { name, savePath, GetLocaleList(locales) });
                    }
                    else
                    {
                        collection = createMethod.Invoke(null, new object[] { name, savePath });
                    }

                    if (collection == null)
                        throw new InvalidOperationException($"Unity made no string table '{name}' (see the console)");
                    createdLocales = GetStringTables(collection).Select(t => t.Key).ToList();
                    AssetDatabase.SaveAssets();

                    return new Dictionary<string, object>
                    {
                        { "success", true },
                        { "tableName", name },
                        { "locales", createdLocales },
                        { "path", savePath },
                        { "message", $"String Table Collection '{name}' created with locales: {string.Join(", ", createdLocales)}" }
                    };
                }
                catch (TargetInvocationException ex)
                {
                    throw new InvalidOperationException($"Failed to create string table: {ex.InnerException?.Message ?? ex.Message}");
                }
            }

            throw new InvalidOperationException("CreateStringTableCollection method not found in LocalizationEditorSettings");
        }

        private static object AddLocaleEntry(Dictionary<string, object> p)
        {
            string tableName = GetStringParam(p, "table_name");
            string key = GetStringParam(p, "key");
            var values = GetDictParam(p, "values");

            if (string.IsNullOrEmpty(tableName))
                throw new ArgumentException("table_name is required");
            if (string.IsNullOrEmpty(key))
                throw new ArgumentException("key is required");
            if (values == null || values.Count == 0)
                throw new ArgumentException("values is required (e.g. {\"en\": \"Hello\", \"ja\": \"こんにちは\"})");

            EnsurePackageAvailable();

            // Find the StringTableCollection
            var collection = FindStringTableCollection(tableName);
            if (collection == null)
                throw new ArgumentException($"String Table Collection '{tableName}' not found");

            var sharedData = _stringTableCollectionType.GetProperty("SharedData",
                BindingFlags.Public | BindingFlags.Instance)?.GetValue(collection) as UnityEngine.Object;
            var containsKey = _sharedTableDataType.GetMethod("Contains", new[] { typeof(string) });
            var addKey = _sharedTableDataType.GetMethod("AddKey", new[] { typeof(string) });
            if (sharedData == null || containsKey == null || addKey == null)
                throw new InvalidOperationException("This version of the Localization package is not supported: its shared table data was not found");

            var tables = GetStringTables(collection);
            // "en" is not "en-GB": each value goes to the table of exactly that locale.
            var matches = values
                .Select(v => new { v.Key, Text = v.Value?.ToString(), Table = tables.FirstOrDefault(t => t.Key.Equals(v.Key, StringComparison.OrdinalIgnoreCase)).Value })
                .ToList();
            var skipped = matches.Where(m => m.Table == null || m.Text == null).Select(m => m.Key).ToList();
            var found = matches.Where(m => m.Table != null && m.Text != null).ToList();
            string available = string.Join(", ", tables.Select(t => t.Key));
            if (found.Count == 0)
                throw new ArgumentException($"'{tableName}' has no table for: {string.Join(", ", skipped)}; nothing was changed. It has: {available}");

            // AddKey on a key that exists would add a second one under another name.
            bool isNewKey = !(bool)containsKey.Invoke(sharedData, new object[] { key });
            if (isNewKey) addKey.Invoke(sharedData, new object[] { key });

            var updatedLocales = new List<string>();
            foreach (var match in found)
            {
                var addEntry = match.Table.GetType().GetMethod("AddEntry", new[] { typeof(string), typeof(string) });
                if (addEntry == null)
                    throw new MissingMethodException(match.Table.GetType().Name, "AddEntry");
                addEntry.Invoke(match.Table, new object[] { key, match.Text });
                EditorUtility.SetDirty(match.Table);
                updatedLocales.Add(match.Key);
            }

            // The key itself lives in a separate asset.
            EditorUtility.SetDirty(sharedData);
            AssetDatabase.SaveAssets();

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "tableName", tableName },
                { "key", key },
                { "keyAdded", isNewKey },
                { "updatedLocales", updatedLocales },
                { "message", $"Entry '{key}' {(isNewKey ? "added" : "updated")} in '{tableName}' for locales: {string.Join(", ", updatedLocales)}" }
            };
            if (skipped.Count > 0)
            {
                result["skippedLocales"] = skipped;
                result["warning"] = $"Not written: {string.Join(", ", skipped)}. '{tableName}' has tables for: {available}.";
            }
            return result;
        }

        /// <summary>Locale code and table of every table in the collection.</summary>
        private static List<KeyValuePair<string, UnityEngine.Object>> GetStringTables(object collection)
        {
            var type = collection.GetType();
            var tables = (type.GetProperty("StringTables", BindingFlags.Public | BindingFlags.Instance)
                ?? type.GetProperty("Tables", BindingFlags.Public | BindingFlags.Instance))?.GetValue(collection) as System.Collections.IEnumerable;
            var codeProp = _localeIdentifierType?.GetProperty("Code", BindingFlags.Public | BindingFlags.Instance);
            if (tables == null || codeProp == null)
                throw new InvalidOperationException("This version of the Localization package is not supported: its string tables were not found");

            var found = new List<KeyValuePair<string, UnityEngine.Object>>();
            foreach (var item in tables)
            {
                if (!(item is UnityEngine.Object table) || table == null) continue;
                var id = table.GetType().GetProperty("LocaleIdentifier", BindingFlags.Public | BindingFlags.Instance)?.GetValue(table);
                found.Add(new KeyValuePair<string, UnityEngine.Object>(id == null ? "" : codeProp.GetValue(id)?.ToString() ?? "", table));
            }
            return found;
        }

        private static object GetLocaleEntries(Dictionary<string, object> p)
        {
            string tableName = GetStringParam(p, "table_name");
            string filterLocale = GetStringParam(p, "locale");

            if (string.IsNullOrEmpty(tableName))
                throw new ArgumentException("table_name is required");

            EnsurePackageAvailable();

            var collection = FindStringTableCollection(tableName);
            if (collection == null)
                throw new ArgumentException($"String Table Collection '{tableName}' not found");

            // Get shared data for keys
            var sharedDataProp = _stringTableCollectionType.GetProperty("SharedData",
                BindingFlags.Public | BindingFlags.Instance);
            var sharedData = sharedDataProp?.GetValue(collection);

            var allKeys = new List<string>();
            if (sharedData != null)
            {
                var entriesProp = _sharedTableDataType.GetProperty("Entries",
                    BindingFlags.Public | BindingFlags.Instance);
                var entries = entriesProp?.GetValue(sharedData) as System.Collections.IList;
                if (entries != null)
                {
                    foreach (var entry in entries)
                    {
                        var keyProp = entry.GetType().GetProperty("Key",
                            BindingFlags.Public | BindingFlags.Instance);
                        string k = keyProp?.GetValue(entry)?.ToString();
                        if (!string.IsNullOrEmpty(k))
                            allKeys.Add(k);
                    }
                }
            }

            // Get values per locale
            var result = new Dictionary<string, object>();
            var stringTablesProp = _stringTableCollectionType.GetProperty("StringTables",
                BindingFlags.Public | BindingFlags.Instance)
                ?? _stringTableCollectionType.GetProperty("Tables",
                    BindingFlags.Public | BindingFlags.Instance);

            var localeData = new List<object>();

            if (stringTablesProp != null)
            {
                var tables = stringTablesProp.GetValue(collection) as System.Collections.IEnumerable;
                if (tables != null)
                {
                    foreach (var table in tables)
                    {
                        if (table == null) continue;

                        var localeIdProp = table.GetType().GetProperty("LocaleIdentifier",
                            BindingFlags.Public | BindingFlags.Instance);
                        var localeId = localeIdProp?.GetValue(table);
                        string code = localeId?.ToString() ?? "";

                        if (_localeIdentifierType != null && localeId != null)
                        {
                            var codeProp = _localeIdentifierType.GetProperty("Code",
                                BindingFlags.Public | BindingFlags.Instance);
                            if (codeProp != null)
                                code = codeProp.GetValue(localeId)?.ToString() ?? code;
                        }

                        // Filter by locale if specified
                        if (!string.IsNullOrEmpty(filterLocale) &&
                            !code.Equals(filterLocale, StringComparison.OrdinalIgnoreCase))
                            continue;

                        var entriesDict = new Dictionary<string, object>();
                        var getEntryMethod = table.GetType().GetMethod("GetEntry",
                            BindingFlags.Public | BindingFlags.Instance,
                            null, new Type[] { typeof(string) }, null);

                        foreach (var key in allKeys)
                        {
                            try
                            {
                                var entry = getEntryMethod?.Invoke(table, new object[] { key });
                                if (entry != null)
                                {
                                    var valueProp = entry.GetType().GetProperty("Value",
                                        BindingFlags.Public | BindingFlags.Instance)
                                        ?? entry.GetType().GetProperty("LocalizedValue",
                                            BindingFlags.Public | BindingFlags.Instance);
                                    entriesDict[key] = valueProp?.GetValue(entry)?.ToString() ?? "";
                                }
                                else
                                {
                                    entriesDict[key] = "";
                                }
                            }
                            catch
                            {
                                entriesDict[key] = "[error]";
                            }
                        }

                        localeData.Add(new Dictionary<string, object>
                        {
                            { "locale", code },
                            { "entries", entriesDict }
                        });
                    }
                }
            }

            return new Dictionary<string, object>
            {
                { "success", true },
                { "tableName", tableName },
                { "keyCount", allKeys.Count },
                { "keys", allKeys },
                { "locales", localeData }
            };
        }

        private static object SetProjectLocale(Dictionary<string, object> p)
        {
            string defaultLocale = GetStringParam(p, "default_locale");
            string[] addLocales = GetStringListParam(p, "add_locales");
            string[] removeLocales = GetStringListParam(p, "remove_locales");

            EnsurePackageAvailable();

            var changes = new List<string>();

            // Add locales
            if (addLocales != null)
            {
                foreach (var code in addLocales)
                {
                    EnsureLocaleExists(code);
                    changes.Add($"Added locale: {code}");
                }
            }

            // Remove locales
            if (removeLocales != null)
            {
                var removeMethod = _localizationEditorSettingsType.GetMethod("RemoveLocale",
                    BindingFlags.Public | BindingFlags.Static);

                if (removeMethod != null)
                {
                    var getLocalesMethod = _localizationEditorSettingsType.GetMethod("GetLocales",
                        BindingFlags.Public | BindingFlags.Static);
                    var localesList = getLocalesMethod?.Invoke(null, null) as System.Collections.IList;

                    if (localesList != null)
                    {
                        foreach (var code in removeLocales)
                        {
                            foreach (var locale in localesList)
                            {
                                var idProp = _localeType.GetProperty("Identifier",
                                    BindingFlags.Public | BindingFlags.Instance);
                                var id = idProp?.GetValue(locale);
                                var codeProp = _localeIdentifierType?.GetProperty("Code",
                                    BindingFlags.Public | BindingFlags.Instance);
                                string localeCode = codeProp?.GetValue(id)?.ToString() ?? "";

                                if (localeCode.Equals(code, StringComparison.OrdinalIgnoreCase))
                                {
                                    removeMethod.Invoke(null, new object[] { locale, true });
                                    changes.Add($"Removed locale: {code}");
                                    break;
                                }
                            }
                        }
                    }
                }
            }

            // Set default locale
            string warning = null;
            if (!string.IsNullOrEmpty(defaultLocale))
            {
                warning = SetDefaultLocale(defaultLocale);
                changes.Add($"Set default locale: {defaultLocale}");
            }

            AssetDatabase.SaveAssets();

            // Get current locale list
            var currentLocales = new List<string>();
            var getLocalesMethod2 = _localizationEditorSettingsType.GetMethod("GetLocales",
                BindingFlags.Public | BindingFlags.Static);
            var allLocales = getLocalesMethod2?.Invoke(null, null) as System.Collections.IList;
            if (allLocales != null)
            {
                foreach (var locale in allLocales)
                {
                    var idProp = _localeType.GetProperty("Identifier",
                        BindingFlags.Public | BindingFlags.Instance);
                    var id = idProp?.GetValue(locale);
                    var codeProp = _localeIdentifierType?.GetProperty("Code",
                        BindingFlags.Public | BindingFlags.Instance);
                    currentLocales.Add(codeProp?.GetValue(id)?.ToString() ?? "");
                }
            }

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "changes", changes },
                { "currentLocales", currentLocales },
                { "message", changes.Count > 0
                    ? $"Locale settings updated: {string.Join("; ", changes)}"
                    : "No changes applied" }
            };
            if (warning != null) result["warning"] = warning;
            return result;
        }

        /// <summary>
        /// The locale a build starts in comes from the startup selectors and then the project
        /// locale; SelectedLocale is only the one in use now. Returns a warning or null.
        /// </summary>
        private static string SetDefaultLocale(string code)
        {
            var settings = _localizationEditorSettingsType.GetProperty("ActiveLocalizationSettings",
                BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as UnityEngine.Object;
            if (settings == null)
                throw new InvalidOperationException("The project has no Localization Settings. Create them in Project Settings > Localization first.");

            var locales = _localizationEditorSettingsType.GetMethod("GetLocales", BindingFlags.Public | BindingFlags.Static)
                ?.Invoke(null, null) as System.Collections.IEnumerable;
            var locale = locales?.Cast<UnityEngine.Object>().FirstOrDefault(l => l != null &&
                string.Equals(Member.Get(l, "Identifier.Code") as string, code, StringComparison.OrdinalIgnoreCase));
            if (locale == null)
                throw new ArgumentException($"The project has no locale '{code}'. Add it with add_locales.");

            var projectLocale = _localizationSettingsType.GetProperty("ProjectLocale", BindingFlags.Public | BindingFlags.Static);
            if (projectLocale == null || !projectLocale.CanWrite)
                throw new InvalidOperationException("This version of the Localization package is not supported: LocalizationSettings.ProjectLocale was not found");
            projectLocale.SetValue(null, locale);

            var getSelectors = _localizationSettingsType.GetMethod("GetStartupLocaleSelectors", Type.EmptyTypes);
            var selectorList = getSelectors?.Invoke(settings, null) as System.Collections.IList;
            var selectorType = _localizationSettingsType.Assembly.GetType("UnityEngine.Localization.Settings.SpecificLocaleSelector");
            if (selectorList == null || selectorType == null)
                throw new InvalidOperationException("This version of the Localization package is not supported: the startup selectors were not found");
            var selectors = selectorList.Cast<object>().Where(s => s != null).ToList();
            var specific = selectors.FirstOrDefault(s => s.GetType() == selectorType);
            if (specific == null)
            {
                // Without it no selector would choose this locale.
                specific = Activator.CreateInstance(selectorType);
                selectorList.Add(specific);
                selectors.Add(specific);
            }
            Member.Set(specific, "LocaleId", Member.Get(locale, "Identifier"));
            EditorUtility.SetDirty(settings);

            var earlier = selectors.TakeWhile(s => s != specific).Select(s => s.GetType().Name).ToList();
            return earlier.Count == 0 ? null
                : $"These startup selectors are asked first and can start the game in another language: {string.Join(", ", earlier)} (Project Settings > Localization).";
        }

        // Helper: ensure a locale asset exists
        private static void EnsureLocaleExists(string code)
        {
            // Check if locale already exists
            var getLocalesMethod = _localizationEditorSettingsType.GetMethod("GetLocales",
                BindingFlags.Public | BindingFlags.Static);
            var localesList = getLocalesMethod?.Invoke(null, null) as System.Collections.IList;

            if (localesList != null)
            {
                foreach (var locale in localesList)
                {
                    var idProp = _localeType.GetProperty("Identifier",
                        BindingFlags.Public | BindingFlags.Instance);
                    var id = idProp?.GetValue(locale);
                    var codeProp = _localeIdentifierType?.GetProperty("Code",
                        BindingFlags.Public | BindingFlags.Instance);
                    string existingCode = codeProp?.GetValue(id)?.ToString() ?? "";
                    if (existingCode.Equals(code, StringComparison.OrdinalIgnoreCase))
                        return; // Already exists
                }
            }

            // Create locale
            // CreateLocale is overloaded (string / LocaleIdentifier / SystemLanguage /
            // CultureInfo); an untyped GetMethod throws "Ambiguous match found".
            var createLocaleMethod = _localeIdentifierType == null ? null : _localeType.GetMethod("CreateLocale",
                BindingFlags.Public | BindingFlags.Static, null, new[] { _localeIdentifierType }, null);

            if (createLocaleMethod == null)
            {
                // Alternative: instantiate and set identifier
                var localeObj = ScriptableObject.CreateInstance(_localeType);

                // Construct LocaleIdentifier from code
                var idCtor = _localeIdentifierType.GetConstructor(new Type[] { typeof(string) });
                if (idCtor != null)
                {
                    var localeId = idCtor.Invoke(new object[] { code });
                    var idProp = _localeType.GetProperty("Identifier",
                        BindingFlags.Public | BindingFlags.Instance);
                    idProp?.SetValue(localeObj, localeId);
                }

                // Save as asset
                string dir = System.IO.Path.Combine(Application.dataPath, "Localization/Locales");
                if (!System.IO.Directory.Exists(dir))
                    System.IO.Directory.CreateDirectory(dir);

                string assetPath = $"Assets/Localization/Locales/{code}.asset";
                localeObj = (ScriptableObject)KeepExistingAsset(localeObj, assetPath);

                // Add to settings
                var addLocaleMethod = _localizationEditorSettingsType.GetMethod("AddLocale",
                    BindingFlags.Public | BindingFlags.Static);
                addLocaleMethod?.Invoke(null, new object[] { localeObj, true });
            }
            else
            {
                // Use static factory
                var idCtor = _localeIdentifierType.GetConstructor(new Type[] { typeof(string) });
                if (idCtor != null)
                {
                    var localeId = idCtor.Invoke(new object[] { code });
                    var localeObj = createLocaleMethod.Invoke(null, new object[] { localeId });

                    string dir = System.IO.Path.Combine(Application.dataPath, "Localization/Locales");
                    if (!System.IO.Directory.Exists(dir))
                        System.IO.Directory.CreateDirectory(dir);

                    string assetPath = $"Assets/Localization/Locales/{code}.asset";
                    localeObj = KeepExistingAsset(localeObj as UnityEngine.Object, assetPath);

                    var addLocaleMethod = _localizationEditorSettingsType.GetMethod("AddLocale",
                        BindingFlags.Public | BindingFlags.Static);
                    addLocaleMethod?.Invoke(null, new object[] { localeObj, true });
                }
            }

            AssetDatabase.SaveAssets();
        }

        // A locale that is on disk but missing from the settings is reused, not replaced.
        private static UnityEngine.Object KeepExistingAsset(UnityEngine.Object created, string assetPath)
        {
            var existing = AssetDatabase.LoadAssetAtPath(assetPath, created.GetType());
            if (existing != null && Equals(Member.Get(existing, "Identifier.Code"), Member.Get(created, "Identifier.Code"))) return existing;
            AssetDatabase.CreateAsset(created, AssetDatabase.GenerateUniqueAssetPath(assetPath));
            return created;
        }

        // Helper: find a StringTableCollection by name
        private static object FindStringTableCollection(string name)
        {
            var getCollectionsMethod = _localizationEditorSettingsType.GetMethod("GetStringTableCollections",
                BindingFlags.Public | BindingFlags.Static);

            if (getCollectionsMethod == null)
            {
                // Try alternative approach via AssetDatabase
                var guids = AssetDatabase.FindAssets($"t:StringTableCollection {name}");
                foreach (var guid in guids)
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    var asset = AssetDatabase.LoadAssetAtPath(path, _stringTableCollectionType);
                    if (asset != null)
                    {
                        var nameProp = _stringTableCollectionType.GetProperty("TableCollectionName",
                            BindingFlags.Public | BindingFlags.Instance)
                            ?? _stringTableCollectionType.GetProperty("name",
                                BindingFlags.Public | BindingFlags.Instance);
                        string collName = nameProp?.GetValue(asset)?.ToString() ?? "";
                        if (collName.Equals(name, StringComparison.OrdinalIgnoreCase))
                            return asset;
                    }
                }
                return null;
            }

            var collections = getCollectionsMethod.Invoke(null, null) as System.Collections.IEnumerable;
            if (collections != null)
            {
                foreach (var coll in collections)
                {
                    var nameProp = _stringTableCollectionType.GetProperty("TableCollectionName",
                        BindingFlags.Public | BindingFlags.Instance)
                        ?? _stringTableCollectionType.GetProperty("name",
                            BindingFlags.Public | BindingFlags.Instance);
                    string collName = nameProp?.GetValue(coll)?.ToString() ?? "";
                    if (collName.Equals(name, StringComparison.OrdinalIgnoreCase))
                        return coll;
                }
            }

            return null;
        }

        // Helper: get IList<Locale> from locale codes
        private static object GetLocaleList(string[] codes)
        {
            var listType = typeof(List<>).MakeGenericType(_localeType);
            var list = Activator.CreateInstance(listType) as System.Collections.IList;

            var getLocalesMethod = _localizationEditorSettingsType.GetMethod("GetLocales",
                BindingFlags.Public | BindingFlags.Static);
            var allLocales = getLocalesMethod?.Invoke(null, null) as System.Collections.IList;

            if (allLocales != null && list != null)
            {
                foreach (var locale in allLocales)
                {
                    var idProp = _localeType.GetProperty("Identifier",
                        BindingFlags.Public | BindingFlags.Instance);
                    var id = idProp?.GetValue(locale);
                    var codeProp = _localeIdentifierType?.GetProperty("Code",
                        BindingFlags.Public | BindingFlags.Instance);
                    string localeCode = codeProp?.GetValue(id)?.ToString() ?? "";

                    if (codes.Any(c => c.Equals(localeCode, StringComparison.OrdinalIgnoreCase)))
                    {
                        list.Add(locale);
                    }
                }
            }

            return list;
        }
    }
}
