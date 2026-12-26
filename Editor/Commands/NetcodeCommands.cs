using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace UnityMcpPro
{
    public class NetcodeCommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            router.Register("setup_network_manager", SetupNetworkManager);
            router.Register("add_network_object", AddNetworkObject);
            router.Register("create_network_behaviour", CreateNetworkBehaviour);
            router.Register("get_network_info", GetNetworkInfo);
        }

        /// <summary>Unity's own type. With `anyMaker` one from elsewhere will do when Unity has none.</summary>
        private static Type FindNetcodeType(string typeName, bool anyMaker = false)
        {
            Type other = null;
            foreach (var assembly in AssemblyCompat.GetAssemblies())
            {
                foreach (var type in assembly.GetTypes())
                {
                    // Mirror and others have a NetworkManager too.
                    if (type.FullName == typeName || (type.Name == typeName && (type.Namespace ?? "").StartsWith("Unity.")))
                        return type;
                    if (anyMaker && type.Name == typeName && typeof(Component).IsAssignableFrom(type)) other = type;
                }
            }
            return other;
        }

        private static object SetupNetworkManager(Dictionary<string, object> p)
        {
            ThrowIfPlaying("setup_network_manager");

            string transport = GetStringParam(p, "transport", "UnityTransport");
            int port = GetIntParam(p, "port", 7777);
            int tickRate = GetIntParam(p, "tick_rate", 30);
            if (port < 1 || port > ushort.MaxValue) throw new ArgumentException("port must be 1 to 65535");
            if (tickRate < 1) throw new ArgumentException("tick_rate must be 1 or more");

            var networkManagerType = FindNetcodeType("Unity.Netcode.NetworkManager");
            if (networkManagerType == null)
                throw new InvalidOperationException(
                    "Netcode for GameObjects not found. Install 'com.unity.netcode.gameobjects' via Package Manager.");
            var transportType = FindNetcodeType(transport, true);
            if (transportType == null || !typeof(Component).IsAssignableFrom(transportType))
                throw new ArgumentException($"Transport '{transport}' not found; nothing was changed");

            // Find existing NetworkManager or create one
            var managerComp = FindObjectsByTypeCompat(networkManagerType).FirstOrDefault() as Component;
            // The transport in use stays unless the call names another one.
            var inUse = managerComp == null || p.ContainsKey("transport") || Member.Get(managerComp, "NetworkConfig") == null
                ? null : Member.Get(managerComp, "NetworkConfig.NetworkTransport") as Component;
            if (inUse != null) transportType = inUse.GetType();
            var connectionType = Member.TypeOf(transportType, "ConnectionData");
            var present = inUse != null ? inUse : managerComp != null ? managerComp.GetComponent(transportType) : null;
            bool readable = connectionType != null && (connectionType.IsValueType || (present != null && Member.Get(present, "ConnectionData") != null));
            var portType = readable ? Member.TypeOf(connectionType, "Port") : null;
            bool hasPort = portType == typeof(ushort) || portType == typeof(int) || portType == typeof(uint);
            if (p.ContainsKey("port") && !hasPort)
                throw new ArgumentException($"{transportType.Name} has no port that this tool can set; nothing was changed. Use update_component.");
            bool created = managerComp == null;
            if (created)
            {
                var newGo = new GameObject("NetworkManager");
                Undo.RegisterCreatedObjectUndo(newGo, "Create NetworkManager");
                managerComp = Undo.AddComponent(newGo, networkManagerType);
            }
            else
                RecordUndo(managerComp, "Configure NetworkManager");
            var managerGo = managerComp.gameObject;

            var transportComp = inUse != null ? inUse : managerGo.GetComponent(transportType);
            bool transportAdded = transportComp == null;
            if (transportAdded)
                transportComp = Undo.AddComponent(managerGo, transportType);
            else
                RecordUndo(transportComp, "Configure transport");

            // What is already set up keeps the settings that the call leaves out.
            if (hasPort && (transportAdded || p.ContainsKey("port")))
            {
                object before = Member.Get(transportComp, "ConnectionData.Port");
                Member.Set(transportComp, "ConnectionData.Port", port);
                if (Convert.ToInt64(Member.Get(transportComp, "ConnectionData.Port")) != port)
                {
                    Member.Set(transportComp, "ConnectionData.Port", before);
                    if (created) Undo.DestroyObjectImmediate(managerGo);
                    else if (transportAdded) Undo.DestroyObjectImmediate(transportComp);
                    throw new InvalidOperationException($"{transportType.Name} did not keep port {port}; nothing was changed. Set it on the component.");
                }
            }

            // Right after AddComponent the config can still be missing.
            if (Member.Get(managerComp, "NetworkConfig") == null)
            {
                var configType = FindNetcodeType("Unity.Netcode.NetworkConfig")
                    ?? throw new InvalidOperationException("NetworkConfig not found in this version of Netcode for GameObjects");
                Member.Set(managerComp, "NetworkConfig", Activator.CreateInstance(configType));
            }
            Member.Set(managerComp, "NetworkConfig.NetworkTransport", transportComp);
            if (created || p.ContainsKey("tick_rate"))
                Member.Set(managerComp, "NetworkConfig.TickRate", (uint)tickRate);

            EditorUtility.SetDirty(managerComp);
            EditorUtility.SetDirty(transportComp);

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "created", created },
                { "gameObject", managerGo.name },
                { "transport", Member.Get(managerComp, "NetworkConfig.NetworkTransport").GetType().Name },
                { "port", hasPort ? (object)Convert.ToInt64(Member.Get(transportComp, "ConnectionData.Port")) : null },
                { "max_players", null },
                { "tick_rate", Convert.ToInt32(Member.Get(managerComp, "NetworkConfig.TickRate")) }
            };
            if (p.ContainsKey("max_players"))
                result["warning"] = "max_players was not applied: Netcode for GameObjects has no such setting. " +
                    "To limit players, turn on Connection Approval and refuse connections in NetworkManager.ConnectionApprovalCallback.";
            return result;
        }

        private static object AddNetworkObject(Dictionary<string, object> p)
        {
            ThrowIfPlaying("add_network_object");

            string targetPath = GetStringParam(p, "target");
            if (string.IsNullOrEmpty(targetPath))
                throw new ArgumentException("target is required");

            bool autoParentSync = GetBoolParam(p, "auto_object_parent_sync", true);
            bool dontDestroyWithOwner = GetBoolParam(p, "dont_destroy_with_owner", false);

            var networkObjectType = FindNetcodeType("Unity.Netcode.NetworkObject");
            if (networkObjectType == null)
                throw new InvalidOperationException(
                    "Netcode for GameObjects not found. Install 'com.unity.netcode.gameobjects' via Package Manager.");

            var go = FindGameObject(targetPath);
            var networkObj = go.GetComponent(networkObjectType);
            bool added = networkObj == null;

            if (added)
                networkObj = Undo.AddComponent(go, networkObjectType);
            else
                RecordUndo(networkObj, "Configure NetworkObject");

            // An object that already had one keeps the setting that the call leaves out.
            if (added || p.ContainsKey("auto_object_parent_sync"))
                Member.Set(networkObj, "AutoObjectParentSync", autoParentSync);
            if (added || p.ContainsKey("dont_destroy_with_owner"))
                Member.Set(networkObj, "DontDestroyWithOwner", dontDestroyWithOwner);
            EditorUtility.SetDirty(networkObj);

            return new Dictionary<string, object>
            {
                { "success", true },
                { "gameObject", go.name },
                { "path", GetGameObjectPath(go) },
                { "auto_object_parent_sync", Member.Get(networkObj, "AutoObjectParentSync") },
                { "dont_destroy_with_owner", Member.Get(networkObj, "DontDestroyWithOwner") }
            };
        }

        private static object CreateNetworkBehaviour(Dictionary<string, object> p)
        {
            ThrowIfPlaying("create_network_behaviour");
            RequirePackageType("Unity.Netcode.NetworkBehaviour, Unity.Netcode.Runtime", "com.unity.netcode.gameobjects", "create_network_behaviour");

            string name = GetStringParam(p, "name");
            if (string.IsNullOrEmpty(name))
                throw new ArgumentException("name is required");

            string scriptPath = GetStringParam(p, "script_path", $"Assets/Scripts/Network/{name}.cs");
            if (!scriptPath.EndsWith(".cs"))
                scriptPath += ".cs";

            var networkVars = p.ContainsKey("network_variables") ? p["network_variables"] as List<object> : null;
            var rpcsList = p.ContainsKey("rpcs") ? p["rpcs"] as List<object> : null;

            // Determine using statements
            bool needsCollections = false;
            if (networkVars != null)
            {
                foreach (var varObj in networkVars)
                {
                    var nv = varObj as Dictionary<string, object>;
                    if (nv == null) continue;
                    string varType = nv.ContainsKey("type") ? nv["type"].ToString() : "float";
                    if (varType.Contains("FixedString"))
                        needsCollections = true;
                }
            }

            var texts = (networkVars ?? new List<object>()).OfType<Dictionary<string, object>>().Where(v => IsText(GetStringParam(v, "type", ""))).ToList();
            if (texts.Count > 0)
                throw new ArgumentException($"A NetworkVariable can't hold a string ({GetStringParam(texts[0], "name")}); nothing was written. Use FixedString64Bytes (or 32, 128, 512).");
            needsCollections |= (rpcsList ?? new List<object>()).OfType<Dictionary<string, object>>()
                .SelectMany(r => r.TryGetValue("params", out var list) && list is List<object> given ? given.OfType<Dictionary<string, object>>() : Enumerable.Empty<Dictionary<string, object>>())
                .Any(a => GetStringParam(a, "type", "").StartsWith("FixedString"));

            var sb = new StringBuilder();
            sb.AppendLine("using Unity.Netcode;");
            sb.AppendLine("using UnityEngine;");
            if (needsCollections)
                sb.AppendLine("using Unity.Collections;");
            sb.AppendLine();
            sb.AppendLine($"public class {name} : NetworkBehaviour");
            sb.AppendLine("{");

            // Generate NetworkVariable fields
            if (networkVars != null)
            {
                foreach (var varObj in networkVars)
                {
                    var nv = varObj as Dictionary<string, object>;
                    if (nv == null) continue;
                    string varName = nv.ContainsKey("name") ? nv["name"].ToString() : "";
                    string varType = nv.ContainsKey("type") ? nv["type"].ToString() : "float";
                    string writePerm = nv.ContainsKey("write_permission") ? nv["write_permission"].ToString() : "Server";
                    if (string.IsNullOrEmpty(varName)) continue;

                    string permissionValue = writePerm == "Owner"
                        ? "NetworkVariableWritePermission.Owner"
                        : "NetworkVariableWritePermission.Server";

                    sb.AppendLine($"    public NetworkVariable<{varType}> {varName} = new NetworkVariable<{varType}>(");
                    sb.AppendLine($"        default, NetworkVariableReadPermission.Everyone, {permissionValue});");
                    sb.AppendLine();
                }
            }

            // OnNetworkSpawn
            sb.AppendLine("    public override void OnNetworkSpawn()");
            sb.AppendLine("    {");
            sb.AppendLine("        base.OnNetworkSpawn();");

            if (networkVars != null)
            {
                foreach (var varObj in networkVars)
                {
                    var nv = varObj as Dictionary<string, object>;
                    if (nv == null) continue;
                    string varName = nv.ContainsKey("name") ? nv["name"].ToString() : "";
                    if (string.IsNullOrEmpty(varName)) continue;

                    sb.AppendLine($"        {varName}.OnValueChanged += On{varName}Changed;");
                }
            }

            sb.AppendLine("    }");
            sb.AppendLine();

            // OnNetworkDespawn
            sb.AppendLine("    public override void OnNetworkDespawn()");
            sb.AppendLine("    {");

            if (networkVars != null)
            {
                foreach (var varObj in networkVars)
                {
                    var nv = varObj as Dictionary<string, object>;
                    if (nv == null) continue;
                    string varName = nv.ContainsKey("name") ? nv["name"].ToString() : "";
                    if (string.IsNullOrEmpty(varName)) continue;

                    sb.AppendLine($"        {varName}.OnValueChanged -= On{varName}Changed;");
                }
            }

            sb.AppendLine("        base.OnNetworkDespawn();");
            sb.AppendLine("    }");
            sb.AppendLine();

            // NetworkVariable change callbacks
            if (networkVars != null)
            {
                foreach (var varObj in networkVars)
                {
                    var nv = varObj as Dictionary<string, object>;
                    if (nv == null) continue;
                    string varName = nv.ContainsKey("name") ? nv["name"].ToString() : "";
                    string varType = nv.ContainsKey("type") ? nv["type"].ToString() : "float";
                    if (string.IsNullOrEmpty(varName)) continue;

                    sb.AppendLine($"    private void On{varName}Changed({varType} previousValue, {varType} newValue)");
                    sb.AppendLine("    {");
                    sb.AppendLine($"        // TODO: Handle {varName} change");
                    sb.AppendLine("    }");
                    sb.AppendLine();
                }
            }

            // Generate RPCs
            if (rpcsList != null)
            {
                foreach (var rpcObj in rpcsList)
                {
                    var rpc = rpcObj as Dictionary<string, object>;
                    if (rpc == null) continue;
                    string rpcName = rpc.ContainsKey("name") ? rpc["name"].ToString() : "";
                    string rpcType = rpc.ContainsKey("type") ? rpc["type"].ToString() : "ServerRpc";
                    var rpcParams = rpc.ContainsKey("params") ? rpc["params"] as List<object> : null;
                    if (string.IsNullOrEmpty(rpcName)) continue;

                    // Ensure method name ends with Rpc suffix
                    string methodName = rpcName;
                    if (rpcType == "ServerRpc" && !methodName.EndsWith("ServerRpc"))
                        methodName += "ServerRpc";
                    else if (rpcType == "ClientRpc" && !methodName.EndsWith("ClientRpc"))
                        methodName += "ClientRpc";

                    sb.AppendLine($"    [{rpcType}]");

                    // Build parameter list
                    var paramStrings = new List<string>();
                    if (rpcParams != null)
                    {
                        foreach (var paramObj in rpcParams)
                        {
                            var rpcParam = paramObj as Dictionary<string, object>;
                            if (rpcParam == null) continue;
                            string pName = rpcParam.ContainsKey("name") ? rpcParam["name"].ToString() : "";
                            string pType = rpcParam.ContainsKey("type") ? rpcParam["type"].ToString() : "float";
                            if (!string.IsNullOrEmpty(pName))
                                paramStrings.Add($"{pType} {pName}");
                        }
                    }

                    // ServerRpc can have ServerRpcParams
                    if (rpcType == "ServerRpc")
                        paramStrings.Add("ServerRpcParams serverRpcParams = default");
                    else if (rpcType == "ClientRpc")
                        paramStrings.Add("ClientRpcParams clientRpcParams = default");

                    sb.AppendLine($"    public void {methodName}({string.Join(", ", paramStrings)})");
                    sb.AppendLine("    {");
                    sb.AppendLine($"        // TODO: Implement {rpcName} logic");
                    sb.AppendLine("    }");
                    sb.AppendLine();
                }
            }

            sb.AppendLine("}");

            // Write file
            if (!scriptPath.StartsWith("Assets/"))
                scriptPath = "Assets/" + scriptPath;

            RefuseTakenTypeNames(new[] { name }, scriptPath);
            RefuseOverwrite(p, scriptPath, sb.ToString());
            RefuseUncompilableAt(scriptPath, sb.ToString());
            string fullPath = Path.Combine(ProjectRoot, scriptPath);
            string dir = Path.GetDirectoryName(fullPath);
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllText(fullPath, sb.ToString());
            AssetRefresh.Scripts(fullPath);

            return new Dictionary<string, object>
            {
                { "success", true },
                { "path", scriptPath },
                { "name", name },
                { "network_variables", networkVars?.Count ?? 0 },
                { "rpcs", rpcsList?.Count ?? 0 }
            };
        }

        /// <summary>string, String, System.String and global::System.String are the same type.</summary>
        public static bool IsText(string type) => System.Text.RegularExpressions.Regex.IsMatch(type.Trim(), @"^((global::)?System\s*\.\s*)?string$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        private static object GetNetworkInfo(Dictionary<string, object> p)
        {
            var networkManagerType = FindNetcodeType("Unity.Netcode.NetworkManager");
            var networkObjectType = FindNetcodeType("Unity.Netcode.NetworkObject");

            bool netcodeInstalled = networkManagerType != null;
            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "netcode_installed", netcodeInstalled }
            };

            if (!netcodeInstalled)
            {
                result["message"] = "Netcode for GameObjects package not installed";
                return result;
            }

            // Find NetworkManager
            var managers = FindObjectsByTypeCompat(networkManagerType);
            if (managers.Length > 0)
            {
                var manager = managers[0] as Component;
                var managerInfo = new Dictionary<string, object>
                {
                    { "gameObject", manager.gameObject.name },
                    { "path", GetGameObjectPath(manager.gameObject) }
                };

                // Get NetworkConfig
                try
                {
                    var configProp = networkManagerType.GetProperty("NetworkConfig");
                    if (configProp == null)
                    {
                        var configField = networkManagerType.GetField("NetworkConfig",
                            BindingFlags.Instance | BindingFlags.Public);
                        if (configField != null)
                        {
                            var config = configField.GetValue(manager);
                            if (config != null)
                            {
                                var tickRateField = config.GetType().GetField("TickRate",
                                    BindingFlags.Instance | BindingFlags.Public);
                                if (tickRateField != null)
                                    managerInfo["tick_rate"] = tickRateField.GetValue(config);

                                var transportField = config.GetType().GetField("NetworkTransport",
                                    BindingFlags.Instance | BindingFlags.Public);
                                if (transportField != null)
                                {
                                    var transport = transportField.GetValue(config);
                                    if (transport != null)
                                        managerInfo["transport"] = transport.GetType().Name;
                                }
                            }
                        }
                    }
                }
                catch { /* Best effort */ }

                result["network_manager"] = managerInfo;
            }
            else
            {
                result["network_manager"] = null;
            }

            // Find all NetworkObjects
            if (networkObjectType != null)
            {
                var networkObjects = FindObjectsByTypeCompat(networkObjectType);
                var netObjList = new List<object>();

                foreach (var netObj in networkObjects)
                {
                    var comp = netObj as Component;
                    if (comp == null) continue;

                    var objInfo = new Dictionary<string, object>
                    {
                        { "name", comp.gameObject.name },
                        { "path", GetGameObjectPath(comp.gameObject) }
                    };

                    // Check for NetworkBehaviour components
                    var networkBehaviourType = FindNetcodeType("Unity.Netcode.NetworkBehaviour");
                    if (networkBehaviourType != null)
                    {
                        var behaviours = comp.gameObject.GetComponents(networkBehaviourType);
                        var behaviourNames = behaviours.Select(b => b.GetType().Name).ToArray();
                        objInfo["network_behaviours"] = behaviourNames;
                    }

                    netObjList.Add(objInfo);
                }

                result["network_objects"] = netObjList;
                result["network_object_count"] = netObjList.Count;
            }

            return result;
        }
    }
}
