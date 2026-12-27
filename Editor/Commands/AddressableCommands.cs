using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace UnityMcpPro
{
    public class AddressableCommands : BaseCommand
    {
        // All access via reflection since com.unity.addressables may not be installed
        private static Type _settingsType;
        private static Type _defaultObjectType;
        private static Type _entryType;
        private static Type _groupType;
        private static Type _groupSchemaType;
        private static Type _bundledSchemaType;
        private static bool _typesResolved;

        public static void Register(CommandRouter router)
        {
            router.Register("create_addressable_group", CreateAddressableGroup);
            router.Register("set_addressable_address", SetAddressableAddress);
            router.Register("build_addressables", BuildAddressables);
            router.Register("get_addressable_info", GetAddressableInfo);
            router.Register("analyze_addressables", AnalyzeAddressables);
        }

        private static bool ResolveTypes()
        {
            // Only cache a positive result: the package may be installed later in the
            // same editor session.
            if (_typesResolved && _settingsType != null) return true;

            _typesResolved = true;

            foreach (var asm in AssemblyCompat.GetAssemblies())
            {
                try
                {
                    if (_settingsType == null)
                        _settingsType = asm.GetType("UnityEditor.AddressableAssets.Settings.AddressableAssetSettings");
                    if (_defaultObjectType == null)
                        _defaultObjectType = asm.GetType("UnityEditor.AddressableAssets.AddressableAssetSettingsDefaultObject");
                    if (_entryType == null)
                        _entryType = asm.GetType("UnityEditor.AddressableAssets.Settings.AddressableAssetEntry");
                    if (_groupType == null)
                        _groupType = asm.GetType("UnityEditor.AddressableAssets.Settings.AddressableAssetGroup");
                    if (_groupSchemaType == null)
                        _groupSchemaType = asm.GetType("UnityEditor.AddressableAssets.Settings.AddressableAssetGroupSchema");
                    if (_bundledSchemaType == null)
                        _bundledSchemaType = asm.GetType("UnityEditor.AddressableAssets.Settings.GroupSchemas.BundledAssetGroupSchema");
                }
                catch { }
            }

            return _settingsType != null;
        }

        private static object GetSettings()
        {
            if (!ResolveTypes())
                throw new InvalidOperationException("Addressables package is not installed. Install com.unity.addressables via Package Manager.");

            var settingsProp = _defaultObjectType.GetProperty("Settings", BindingFlags.Public | BindingFlags.Static);
            var settings = settingsProp?.GetValue(null);

            if (settings == null)
                throw new InvalidOperationException("Addressable Asset Settings not initialized. Open Window > Asset Management > Addressables > Groups to initialize.");

            return settings;
        }

        private static object CreateAddressableGroup(Dictionary<string, object> p)
        {
            string name = GetStringParam(p, "name");
            string schema = GetStringParam(p, "schema", "PackedAssets");

            if (string.IsNullOrEmpty(name))
                throw new ArgumentException("name is required");

            var settings = GetSettings();

            // Unity would make a second one with another name ("Enemies1").
            var groups = _settingsType.GetProperty("groups", BindingFlags.Public | BindingFlags.Instance)?.GetValue(settings) as System.Collections.IEnumerable;
            if (groups != null && groups.Cast<object>().Any(g => g as UnityEngine.Object != null && Member.Get(g, "Name") as string == name))
                return new Dictionary<string, object>
                {
                    { "success", true },
                    { "groupName", name },
                    { "created", false },
                    { "message", $"The group '{name}' exists already; it was left as it is" }
                };

            // CreateGroup(string name, bool setAsDefaultGroup, bool readOnly, bool postEvent, List<AddressableAssetGroupSchema> schemas, params Type[] types)
            var createGroupMethod = _settingsType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m => m.Name == "CreateGroup" && m.GetParameters().Length >= 3);

            if (createGroupMethod == null)
                throw new InvalidOperationException("CreateGroup method not found on AddressableAssetSettings");

            // Determine schema types to add
            var schemaTypes = new List<Type>();
            if (schema == "PackedAssets" && _bundledSchemaType != null)
            {
                schemaTypes.Add(_bundledSchemaType);
            }
            else if (schema == "PlayerData")
            {
                schemaTypes.Add(_settingsType.Assembly.GetType("UnityEditor.AddressableAssets.Settings.GroupSchemas.PlayerDataGroupSchema")
                    ?? throw new InvalidOperationException("This version of Addressables has no PlayerData schema; nothing was created"));
            }
            else
                throw new ArgumentException($"Unknown schema: {schema}. Use PackedAssets or PlayerData. Nothing was created.");

            object group;
            try
            {
                // Try the common overload: CreateGroup(string, bool, bool, bool, List<Schema>, Type[])
                var listType = typeof(List<>).MakeGenericType(_groupSchemaType);
                var schemaList = Activator.CreateInstance(listType);
                var typeArray = Array.CreateInstance(typeof(Type), schemaTypes.Count);
                for (int i = 0; i < schemaTypes.Count; i++)
                    typeArray.SetValue(schemaTypes[i], i);

                group = createGroupMethod.Invoke(settings, new object[] { name, false, false, true, schemaList, typeArray });
            }
            catch (TargetInvocationException ex)
            {
                throw new InvalidOperationException($"Addressables could not create the group: {ex.InnerException?.Message ?? ex.Message}");
            }

            if (group == null)
                throw new InvalidOperationException("Failed to create Addressable group");

            EditorUtility.SetDirty(settings as UnityEngine.Object);
            AssetDatabase.SaveAssets();

            // Unity replaces characters that a file name can't have.
            string made = Member.Get(group, "Name") as string ?? name;
            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "groupName", made },
                { "created", true },
                { "schema", schema },
                { "message", $"Addressable group '{made}' created with {schema} schema" }
            };
            if (schema == "PlayerData")
                result["warning"] = "A PlayerData group is for what the player build contains. Assets added to it are not packed into bundles; use PackedAssets for those.";
            return result;
        }

        private static object SetAddressableAddress(Dictionary<string, object> p)
        {
            string path = GetStringParam(p, "path");
            string address = GetStringParam(p, "address");
            string groupName = GetStringParam(p, "group");
            string[] labels = GetStringListParam(p, "labels");

            if (string.IsNullOrEmpty(path))
                throw new ArgumentException("path is required");

            var settings = GetSettings();

            // Get GUID
            string guid = AssetDatabase.AssetPathToGUID(path);
            if (string.IsNullOrEmpty(guid))
                throw new ArgumentException($"Asset not found at path: {path}");

            // An asset that is already registered keeps what the call leaves out; the path and the
            // default group are only for a new registration.
            var addressProp = _entryType.GetProperty("address", BindingFlags.Public | BindingFlags.Instance);
            var parentGroupProp = _entryType.GetProperty("parentGroup", BindingFlags.Public | BindingFlags.Instance);
            var groupNameProp = _groupType.GetProperty("Name", BindingFlags.Public | BindingFlags.Instance);
            var findEntryMethod = _settingsType.GetMethod("FindAssetEntry", new[] { typeof(string) });
            if (addressProp == null || parentGroupProp == null || groupNameProp == null || findEntryMethod == null)
                throw new InvalidOperationException("This version of Addressables is not supported: its settings API was not found");

            object existing = findEntryMethod.Invoke(settings, new object[] { guid });
            string previousAddress = existing != null ? addressProp.GetValue(existing) as string : null;
            object previousGroup = existing != null ? parentGroupProp.GetValue(existing) : null;
            string previousGroupName = previousGroup != null ? groupNameProp.GetValue(previousGroup)?.ToString() : null;

            if (string.IsNullOrEmpty(address))
                address = string.IsNullOrEmpty(previousAddress) ? path : previousAddress;

            object targetGroup = null;
            if (!string.IsNullOrEmpty(groupName))
            {
                // Find group by name
                var groupsProp = _settingsType.GetProperty("groups", BindingFlags.Public | BindingFlags.Instance);
                var groups = groupsProp?.GetValue(settings) as System.Collections.IList;
                if (groups != null)
                {
                    foreach (var g in groups)
                    {
                        if (g as UnityEngine.Object == null) continue;
                        var gNameProp = _groupType.GetProperty("Name", BindingFlags.Public | BindingFlags.Instance);
                        if (gNameProp?.GetValue(g)?.ToString() == groupName)
                        {
                            targetGroup = g;
                            break;
                        }
                    }
                }
                if (targetGroup == null)
                    throw new ArgumentException($"Addressable group '{groupName}' not found");
            }
            else if (previousGroup != null)
            {
                targetGroup = previousGroup;
            }
            else
            {
                var defaultGroupProp = _settingsType.GetProperty("DefaultGroup", BindingFlags.Public | BindingFlags.Instance);
                targetGroup = defaultGroupProp?.GetValue(settings);
            }

            // CreateOrMoveEntry(string guid, AddressableAssetGroup group, bool readOnly = false, bool postEvent = true)
            var createEntryMethod = _settingsType.GetMethod("CreateOrMoveEntry",
                BindingFlags.Public | BindingFlags.Instance,
                null, new Type[] { typeof(string), _groupType, typeof(bool), typeof(bool) }, null);

            if (createEntryMethod == null)
            {
                // Try simpler overload
                createEntryMethod = _settingsType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .FirstOrDefault(m => m.Name == "CreateOrMoveEntry");
            }

            object entry = createEntryMethod?.Invoke(settings, new object[] { guid, targetGroup, false, true });
            if (entry == null)
                throw new InvalidOperationException("Failed to create addressable entry");

            // Set address
            addressProp.SetValue(entry, address);

            // Set labels
            if (labels != null && labels.Length > 0)
            {
                var setLabelMethod = _entryType.GetMethod("SetLabel", BindingFlags.Public | BindingFlags.Instance);
                // Also need to add labels to settings
                var addLabelMethod = _settingsType.GetMethod("AddLabel", BindingFlags.Public | BindingFlags.Instance);

                foreach (var label in labels)
                {
                    addLabelMethod?.Invoke(settings, new object[] { label, true });
                    setLabelMethod?.Invoke(entry, new object[] { label, true, true, true });
                }
            }

            EditorUtility.SetDirty(settings as UnityEngine.Object);
            AssetDatabase.SaveAssets();

            string newGroupName = groupNameProp.GetValue(parentGroupProp.GetValue(entry))?.ToString();
            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "path", path },
                { "address", addressProp.GetValue(entry) },
                { "group", newGroupName },
                { "labels", labels ?? new string[0] },
                { "message", $"Asset '{path}' marked as Addressable with address '{address}'" }
            };
            if (existing != null && previousAddress != address) result["previous_address"] = previousAddress;
            if (existing != null && previousGroupName != newGroupName) result["previous_group"] = previousGroupName;
            return result;
        }

        private static object BuildAddressables(Dictionary<string, object> p)
        {
            bool clean = GetBoolParam(p, "clean", false);

            GetSettings();

            var statics = _settingsType.GetMethods(BindingFlags.Public | BindingFlags.Static);
            // The version without the out result can't tell a failed build from a good one.
            var buildMethod = statics.FirstOrDefault(m => m.Name == "BuildPlayerContent" &&
                m.GetParameters().Length == 1 && m.GetParameters()[0].IsOut);
            var cleanMethod = statics.FirstOrDefault(m => m.Name == "CleanPlayerContent");
            if (buildMethod == null || (clean && cleanMethod == null))
                throw new InvalidOperationException("This version of Addressables is not supported: its build method was not found");

            object build;
            try
            {
                if (clean) cleanMethod.Invoke(null, new object[cleanMethod.GetParameters().Length]);
                var args = new object[1];
                buildMethod.Invoke(null, args);
                build = args[0];
            }
            catch (TargetInvocationException ex)
            {
                throw new InvalidOperationException($"Addressables build failed: {ex.InnerException?.Message ?? ex.Message}");
            }

            string error = build == null ? "Unity returned no build result (see the console)" : Member.Get(build, "Error") as string;
            if (!string.IsNullOrEmpty(error))
                throw new InvalidOperationException($"Addressables build failed: {error}");

            return new Dictionary<string, object>
            {
                { "success", true },
                { "clean", clean },
                { "result", build.ToString() },
                { "output_path", Member.Get(build, "OutputPath") },
                { "duration_seconds", Member.Get(build, "Duration") },
                { "message", $"Addressables build completed{(clean ? " (clean)" : "")}" }
            };
        }

        private static object GetAddressableInfo(Dictionary<string, object> p)
        {
            var settings = GetSettings();

            var groupsProp = _settingsType.GetProperty("groups", BindingFlags.Public | BindingFlags.Instance);
            var groups = groupsProp?.GetValue(settings) as System.Collections.IList;

            var labelsProp = _settingsType.GetMethod("GetLabels", BindingFlags.Public | BindingFlags.Instance);
            var allLabels = labelsProp?.Invoke(settings, null) as System.Collections.IList;

            var groupList = new List<object>();
            if (groups != null)
            {
                foreach (var group in groups)
                {
                    // The file of a group can be gone while the settings still name it.
                    if (group as UnityEngine.Object == null) continue;

                    var gNameProp = _groupType.GetProperty("Name", BindingFlags.Public | BindingFlags.Instance);
                    var entriesProp = _groupType.GetProperty("entries", BindingFlags.Public | BindingFlags.Instance);
                    var isDefaultProp = _groupType.GetProperty("IsDefaultGroup", BindingFlags.Public | BindingFlags.Instance);

                    var entries = entriesProp?.GetValue(group) as System.Collections.IEnumerable /* ICollection, not IList */;

                    var entryList = new List<object>();
                    if (entries != null)
                    {
                        foreach (var entry in entries)
                        {
                            if (entry == null) continue;

                            var addrProp = _entryType.GetProperty("address", BindingFlags.Public | BindingFlags.Instance);
                            var guidProp = _entryType.GetProperty("guid", BindingFlags.Public | BindingFlags.Instance);
                            var assetPathProp = _entryType.GetProperty("AssetPath", BindingFlags.Public | BindingFlags.Instance);

                            var entryLabels = new List<string>();
                            var entryLabelsProp = _entryType.GetProperty("labels", BindingFlags.Public | BindingFlags.Instance);
                            var elabels = entryLabelsProp?.GetValue(entry) as System.Collections.IEnumerable;
                            if (elabels != null)
                            {
                                foreach (var l in elabels)
                                    entryLabels.Add(l.ToString());
                            }

                            entryList.Add(new Dictionary<string, object>
                            {
                                { "address", addrProp?.GetValue(entry)?.ToString() ?? "" },
                                { "guid", guidProp?.GetValue(entry)?.ToString() ?? "" },
                                { "assetPath", assetPathProp?.GetValue(entry)?.ToString() ?? "" },
                                { "labels", entryLabels }
                            });
                        }
                    }

                    groupList.Add(new Dictionary<string, object>
                    {
                        { "name", gNameProp?.GetValue(group)?.ToString() ?? "" },
                        { "isDefault", _groupType.GetMethod("IsDefaultGroup", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null)?.Invoke(group, null) ?? false },
                        { "entryCount", entryList.Count },
                        { "entries", entryList }
                    });
                }
            }

            var labelList = new List<string>();
            if (allLabels != null)
            {
                foreach (var l in allLabels)
                    labelList.Add(l.ToString());
            }

            return new Dictionary<string, object>
            {
                { "success", true },
                { "groupCount", groupList.Count },
                { "groups", groupList },
                { "labels", labelList }
            };
        }

        private static object AnalyzeAddressables(Dictionary<string, object> p)
        {
            var settings = GetSettings();
            var groupsProp = _settingsType.GetProperty("groups", BindingFlags.Public | BindingFlags.Instance);
            var groups = groupsProp?.GetValue(settings) as System.Collections.IList;

            var issues = new List<object>();
            var allEntries = new Dictionary<string, List<string>>(); // guid -> group names
            int totalEntries = 0;
            var filesOfGroups = new Dictionary<string, HashSet<string>>(); // group -> addressable files, those in folders too
            var folders = new List<(string group, string folder)>();
            var withEntry = new HashSet<string>();

            if (groups != null)
            {
                foreach (var group in groups)
                {
                    // The file of a group can be gone while the settings still name it.
                    if (group as UnityEngine.Object == null) continue;

                    var gNameProp = _groupType.GetProperty("Name", BindingFlags.Public | BindingFlags.Instance);
                    string gName = gNameProp?.GetValue(group)?.ToString() ?? "Unknown";

                    var entriesProp = _groupType.GetProperty("entries", BindingFlags.Public | BindingFlags.Instance);
                    var entries = entriesProp?.GetValue(group) as System.Collections.IEnumerable /* ICollection, not IList */;

                    if (entries == null) continue;

                    long groupSize = 0;
                    foreach (var entry in entries)
                    {
                        if (entry == null) continue;
                        totalEntries++;

                        var guidProp = _entryType.GetProperty("guid", BindingFlags.Public | BindingFlags.Instance);
                        var assetPathProp = _entryType.GetProperty("AssetPath", BindingFlags.Public | BindingFlags.Instance);
                        string guid = guidProp?.GetValue(entry)?.ToString() ?? "";
                        string assetPath = assetPathProp?.GetValue(entry)?.ToString() ?? "";

                        // Track for duplicate detection
                        if (!string.IsNullOrEmpty(guid))
                        {
                            if (!allEntries.ContainsKey(guid))
                                allEntries[guid] = new List<string>();
                            allEntries[guid].Add(gName);
                        }

                        // "Resources" and "EditorSceneList" are entries of Unity's own, without an asset
                        if (guid.Length != 32) continue;

                        string onDisk = string.IsNullOrEmpty(assetPath) ? null : System.IO.Path.Combine(ProjectRoot, assetPath);
                        bool missing = onDisk == null || (assetPath.StartsWith("Assets/") && !System.IO.File.Exists(onDisk) && !System.IO.Directory.Exists(onDisk));
                        // The path of a deleted asset is empty; its address is what is left.
                        string label = string.IsNullOrEmpty(assetPath) ? Member.Get(entry, "address") as string : assetPath;
                        {
                            if (missing)
                            {
                                issues.Add(new Dictionary<string, object>
                                {
                                    { "type", "missing_asset" },
                                    { "severity", "error" },
                                    { "group", gName },
                                    { "path", assetPath },
                                    { "guid", guid },
                                    { "message", $"Asset missing: {label} in group '{gName}'" }
                                });
                            }
                            else
                            {
                                if (!filesOfGroups.TryGetValue(gName, out var inGroup)) filesOfGroups[gName] = inGroup = new HashSet<string>();
                                withEntry.Add(assetPath);
                                if (System.IO.Directory.Exists(onDisk)) folders.Add((gName, assetPath));
                                else inGroup.Add(assetPath);

                                // Estimate size
                                var importer = AssetImporter.GetAtPath(assetPath);
                                if (importer != null)
                                {
                                    var fileInfo = new System.IO.FileInfo(System.IO.Path.Combine(Application.dataPath, "..", assetPath));
                                    if (fileInfo.Exists)
                                        groupSize += fileInfo.Length;
                                }
                            }
                        }
                    }

                    // Large bundle warning
                    double groupSizeMB = groupSize / (1024.0 * 1024.0);
                    if (groupSizeMB > 50)
                    {
                        issues.Add(new Dictionary<string, object>
                        {
                            { "type", "large_bundle" },
                            { "severity", "warning" },
                            { "group", gName },
                            { "estimatedSizeMB", Math.Round(groupSizeMB, 1) },
                            { "message", $"Group '{gName}' estimated size {groupSizeMB:F1} MB (consider splitting)" }
                        });
                    }
                }
            }

            foreach (var (group, folder) in folders)
                filesOfGroups[group].UnionWith(FilesOfFolder(folder, AssetDatabase.FindAssets("", new[] { folder }).Select(AssetDatabase.GUIDToAssetPath).Where(f => !AssetDatabase.IsValidFolder(f)), withEntry));

            // Detect duplicates
            foreach (var kvp in allEntries)
            {
                if (kvp.Value.Count > 1)
                {
                    string assetPath = AssetDatabase.GUIDToAssetPath(kvp.Key);
                    issues.Add(new Dictionary<string, object>
                    {
                        { "type", "duplicate_entry" },
                        { "severity", "warning" },
                        { "guid", kvp.Key },
                        { "assetPath", assetPath },
                        { "groups", kvp.Value },
                        { "message", $"Asset '{assetPath}' appears in {kvp.Value.Count} groups: {string.Join(", ", kvp.Value)}" }
                    });
                }
            }

            // What several groups need without being addressable is packed into the bundles of each.
            foreach (var shared in PackedWith(filesOfGroups, path => AssetDatabase.GetDependencies(path, false)).Where(d => d.Value.Count > 1).OrderByDescending(d => d.Value.Count).Take(100))
                issues.Add(new Dictionary<string, object>
                {
                    { "type", "duplicate_dependency" },
                    { "severity", "warning" },
                    { "assetPath", shared.Key },
                    { "groups", shared.Value.ToList() },
                    { "message", $"'{shared.Key}' is packed into the bundles of {shared.Value.Count} groups: {string.Join(", ", shared.Value)}. Make it addressable to have it once." }
                });

            return new Dictionary<string, object>
            {
                { "success", true },
                { "totalEntries", totalEntries },
                { "issueCount", issues.Count },
                { "issues", issues },
                { "errors", issues.Count(i => (i as Dictionary<string, object>)?["severity"]?.ToString() == "error") },
                { "warnings", issues.Count(i => (i as Dictionary<string, object>)?["severity"]?.ToString() == "warning") }
            };
        }

        /// <summary>The files that are addressable through this folder. What has an entry of its own in it, a file or a folder, belongs to that one.</summary>
        public static IEnumerable<string> FilesOfFolder(string folder, IEnumerable<string> files, HashSet<string> withEntry)
        {
            return files.Where(file =>
            {
                for (string at = file; at.Length > folder.Length; at = at.Substring(0, Math.Max(0, at.LastIndexOf('/'))))
                    if (withEntry.Contains(at)) return false;
                return true;
            });
        }

        /// <summary>
        /// The assets that are not addressable, with the groups whose bundles get a copy because
        /// something in them needs it. What an addressable asset needs is in the bundle of that asset only.
        /// </summary>
        public static Dictionary<string, HashSet<string>> PackedWith(Dictionary<string, HashSet<string>> filesOfGroups, Func<string, string[]> directDependencies)
        {
            var addressable = new HashSet<string>(filesOfGroups.Values.SelectMany(files => files));
            var needs = new Dictionary<string, string[]>();
            var packed = new Dictionary<string, HashSet<string>>();
            foreach (var group in filesOfGroups)
            {
                var open = new Stack<string>(group.Value);
                while (open.Count > 0)
                {
                    string path = open.Pop();
                    if (!needs.TryGetValue(path, out var direct)) needs[path] = direct = directDependencies(path);
                    foreach (string dependency in direct)
                    {
                        if (addressable.Contains(dependency) || dependency.EndsWith(".cs") || dependency.EndsWith(".dll") || dependency.EndsWith(".asmdef")) continue;
                        if (!packed.TryGetValue(dependency, out var groups)) packed[dependency] = groups = new HashSet<string>();
                        if (groups.Add(group.Key)) open.Push(dependency);
                    }
                }
            }
            return packed;
        }
    }
}
