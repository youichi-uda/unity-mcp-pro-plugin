using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace UnityMcpPro
{
    /// <summary>
    /// Shader Graph tools. Graphs are built and edited through the Shader Graph package's own
    /// editor API (GraphData / MultiJson / FileUtilities), reached by reflection so the plugin
    /// has no hard dependency on the package.
    ///
    /// Earlier versions hand-wrote .shadergraph JSON. That format is multi-document JSON with
    /// cross-referenced object ids, and the hand-written files failed to import (NullReference
    /// in GraphData.OnAfterMultiDeserialize), so every graph created by these tools was broken.
    /// </summary>
    public class ShaderGraphCommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            router.Register("create_shader_graph", CreateShaderGraph);
            router.Register("add_shader_node", AddShaderNode);
            router.Register("connect_shader_nodes", ConnectShaderNodes);
            router.Register("set_shader_property", SetShaderProperty);
            router.Register("get_shader_graph_info", GetShaderGraphInfo);
        }

        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        // ───────────────────────── reflection access ─────────────────────────

        private static Assembly _sgAssembly;

        private static Assembly SG
        {
            get
            {
                if (_sgAssembly != null) return _sgAssembly;
                _sgAssembly = AssemblyCompat.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Unity.ShaderGraph.Editor");
                if (_sgAssembly == null)
                    throw new InvalidOperationException("Shader Graph package is not installed. Install com.unity.shadergraph via Package Manager.");
                return _sgAssembly;
            }
        }

        private static Type SGType(string fullName)
        {
            var t = SG.GetType(fullName);
            if (t == null)
                throw new InvalidOperationException($"Shader Graph type '{fullName}' not found (unsupported Shader Graph version).");
            return t;
        }

        private static Type FindTypeAnywhere(string fullName)
        {
            foreach (var a in AssemblyCompat.GetAssemblies())
            {
                var t = a.GetType(fullName);
                if (t != null) return t;
            }
            return null;
        }

        private static object Invoke(object target, string method, params object[] args)
        {
            var type = target as Type ?? target.GetType();
            var inst = target is Type ? null : target;
            var m = type.GetMethods(All).FirstOrDefault(x => x.Name == method && !x.IsGenericMethodDefinition
                && x.GetParameters().Length >= args.Length
                && x.GetParameters().Skip(args.Length).All(pp => pp.IsOptional));
            if (m == null)
                throw new MissingMethodException(type.FullName, method);
            var full = new object[m.GetParameters().Length];
            for (int i = 0; i < full.Length; i++)
                full[i] = i < args.Length ? args[i] : m.GetParameters()[i].DefaultValue;
            return m.Invoke(inst, full);
        }

        private static object Get(object target, string member)
        {
            var t = target.GetType();
            var prop = t.GetProperty(member, All);
            if (prop != null) return prop.GetValue(target);
            for (var bt = t; bt != null; bt = bt.BaseType)
            {
                var field = bt.GetField(member, All);
                if (field != null) return field.GetValue(target);
            }
            throw new MissingMemberException(t.FullName, member);
        }

        private static void Set(object target, string member, object value)
        {
            var t = target.GetType();
            var prop = t.GetProperty(member, All);
            if (prop != null && prop.CanWrite) { prop.SetValue(target, value); return; }
            for (var bt = t; bt != null; bt = bt.BaseType)
            {
                var field = bt.GetField(member, All);
                if (field != null) { field.SetValue(target, value); return; }
            }
            throw new MissingMemberException(t.FullName, member);
        }

        private static string FullPath(string assetPath) =>
            Path.Combine(Path.GetDirectoryName(Application.dataPath), assetPath);

        private static object LoadGraph(string path)
        {
            if (!File.Exists(FullPath(path)))
                throw new ArgumentException($"Shader Graph file not found: {path}");
            var graphType = SGType("UnityEditor.ShaderGraph.GraphData");
            var graph = Activator.CreateInstance(graphType, true);
            Set(graph, "messageManager", Activator.CreateInstance(SGType("UnityEditor.Graphing.Util.MessageManager"), true));
            Set(graph, "assetGuid", AssetDatabase.AssetPathToGUID(path));
            var multiJson = SGType("UnityEditor.ShaderGraph.Serialization.MultiJson");
            var deserialize = multiJson.GetMethods(All).First(m => m.Name == "Deserialize" && m.IsGenericMethodDefinition)
                .MakeGenericMethod(graphType);
            deserialize.Invoke(null, new object[] { graph, File.ReadAllText(FullPath(path)), null, false });
            Invoke(graph, "OnEnable");
            Invoke(graph, "ValidateGraph");
            return graph;
        }

        private static void SaveGraph(string path, object graph)
        {
            Invoke(SGType("UnityEditor.ShaderGraph.FileUtilities"), "WriteShaderGraphToDisk", path, graph);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        }

        /// <summary>Import result for the response: does the generated shader compile?</summary>
        private static Dictionary<string, object> ImportStatus(string path)
        {
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
            return new Dictionary<string, object>
            {
                { "imported", shader != null },
                { "shader_name", shader != null ? shader.name : null },
                { "shader_has_errors", shader != null && ShaderUtil.ShaderHasError(shader) }
            };
        }

        private static IEnumerable<object> Nodes(object graph)
        {
            var abstractNode = SGType("UnityEditor.ShaderGraph.AbstractMaterialNode");
            var getNodes = graph.GetType().GetMethods(All).First(m => m.Name == "GetNodes" && m.IsGenericMethodDefinition)
                .MakeGenericMethod(abstractNode);
            return ((IEnumerable)getNodes.Invoke(graph, null)).Cast<object>();
        }

        private static List<object> Slots(object node)
        {
            var slotType = SGType("UnityEditor.ShaderGraph.MaterialSlot");
            var listType = typeof(List<>).MakeGenericType(slotType);
            var list = (IList)Activator.CreateInstance(listType);
            node.GetType().GetMethods(All).First(m => m.Name == "GetSlots" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1)
                .MakeGenericMethod(slotType).Invoke(node, new object[] { list });
            return list.Cast<object>().ToList();
        }

        private static string SlotName(object slot)
        {
            try { return (string)Invoke(slot, "RawDisplayName"); }
            catch { return (string)Get(slot, "displayName"); }
        }

        private static string NodeId(object node) => (string)Get(node, "objectId");
        private static string NodeName(object node) => (string)Get(node, "name");

        /// <summary>Find a node by object id, by name, or (for outputs) by block name such as "BaseColor".</summary>
        private static object FindNode(object graph, string idOrName)
        {
            var nodes = Nodes(graph).ToList();
            var byId = nodes.FirstOrDefault(n => NodeId(n) == idOrName);
            if (byId != null) return byId;
            var block = nodes.FirstOrDefault(n => n.GetType().Name == "BlockNode" &&
                (NodeName(n).Equals(idOrName, StringComparison.OrdinalIgnoreCase) ||
                 NodeName(n).EndsWith("." + idOrName, StringComparison.OrdinalIgnoreCase)));
            if (block != null) return block;
            var byName = nodes.Where(n => NodeName(n).Equals(idOrName, StringComparison.OrdinalIgnoreCase)).ToList();
            if (byName.Count == 1) return byName[0];
            if (byName.Count > 1)
                throw new ArgumentException($"Node name '{idOrName}' is ambiguous ({byName.Count} nodes); use the node_id.");
            throw new ArgumentException($"Node not found: {idOrName}. Use get_shader_graph_info to list node ids and output blocks.");
        }

        private static object FindSlot(object node, string port, bool output)
        {
            var slots = Slots(node).Where(s => (bool)Get(s, output ? "isOutputSlot" : "isInputSlot")).ToList();
            if (slots.Count == 0)
                throw new ArgumentException($"Node '{NodeName(node)}' has no {(output ? "output" : "input")} ports.");
            if (string.IsNullOrEmpty(port) && slots.Count == 1) return slots[0];
            foreach (var s in slots)
            {
                if (port == ((int)Get(s, "id")).ToString(CultureInfo.InvariantCulture)) return s;
                if (SlotName(s).Equals(port, StringComparison.OrdinalIgnoreCase)) return s;
                if (((string)Get(s, "shaderOutputName")).Equals(port, StringComparison.OrdinalIgnoreCase)) return s;
            }
            if (slots.Count == 1 && node.GetType().Name == "BlockNode") return slots[0];
            throw new ArgumentException(
                $"{(output ? "Output" : "Input")} port '{port}' not found on '{NodeName(node)}'. Available: " +
                string.Join(", ", slots.Select(s => $"{SlotName(s)} ({Get(s, "id")})")));
        }

        private static Vector2 ParsePosition(string pos)
        {
            if (string.IsNullOrEmpty(pos)) return Vector2.zero;
            var parts = pos.Split(',');
            float x = parts.Length > 0 ? float.Parse(parts[0].Trim(), CultureInfo.InvariantCulture) : 0f;
            float y = parts.Length > 1 ? float.Parse(parts[1].Trim(), CultureInfo.InvariantCulture) : 0f;
            return new Vector2(x, y);
        }

        // ───────────────────────── node types ─────────────────────────

        private static readonly Dictionary<string, string> NodeTypeIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Color",           "UnityEditor.ShaderGraph.ColorNode" },
            { "Texture2D",       "UnityEditor.ShaderGraph.Texture2DAssetNode" },
            { "UV",              "UnityEditor.ShaderGraph.UVNode" },
            { "Multiply",        "UnityEditor.ShaderGraph.MultiplyNode" },
            { "Add",             "UnityEditor.ShaderGraph.AddNode" },
            { "Subtract",        "UnityEditor.ShaderGraph.SubtractNode" },
            { "Lerp",            "UnityEditor.ShaderGraph.LerpNode" },
            { "Normal",          "UnityEditor.ShaderGraph.NormalVectorNode" },
            { "Fresnel",         "UnityEditor.ShaderGraph.FresnelNode" },
            { "Time",            "UnityEditor.ShaderGraph.TimeNode" },
            { "SampleTexture2D", "UnityEditor.ShaderGraph.SampleTexture2DNode" },
            { "Split",           "UnityEditor.ShaderGraph.SplitNode" },
            { "Combine",         "UnityEditor.ShaderGraph.CombineNode" },
            { "OneMinus",        "UnityEditor.ShaderGraph.OneMinusNode" },
            { "Saturate",        "UnityEditor.ShaderGraph.SaturateNode" },
            { "Power",           "UnityEditor.ShaderGraph.PowerNode" },
            { "Step",            "UnityEditor.ShaderGraph.StepNode" },
            { "SmoothStep",      "UnityEditor.ShaderGraph.SmoothstepNode" },
            { "Float",           "UnityEditor.ShaderGraph.Vector1Node" },
            { "Vector2",         "UnityEditor.ShaderGraph.Vector2Node" },
            { "Vector3",         "UnityEditor.ShaderGraph.Vector3Node" },
            { "Vector4",         "UnityEditor.ShaderGraph.Vector4Node" },
            { "Sine",            "UnityEditor.ShaderGraph.SineNode" },
            { "Noise",           "UnityEditor.ShaderGraph.NoiseNode" },
            { "TilingAndOffset", "UnityEditor.ShaderGraph.TilingAndOffsetNode" },
            { "Position",        "UnityEditor.ShaderGraph.PositionNode" },
        };

        // ───────────────────────── targets ─────────────────────────

        private static object BlockField(string group, string name)
        {
            var t = SGType("UnityEditor.ShaderGraph.BlockFields+" + group);
            return t.GetField(name, BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
                ?? throw new InvalidOperationException($"BlockFields.{group}.{name} not found");
        }

        private static object CreateTarget(string type, out string[] surfaceBlocks)
        {
            var pipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            bool srp = pipeline != null;
            // The URP package can be installed in a project that uses HDRP.
            bool urp = srp && FindTypeAnywhere("UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset")?.IsInstanceOfType(pipeline) == true;
            string kind = type.ToLowerInvariant();
            if (kind != "lit" && kind != "unlit" && kind != "sprite")
                throw new ArgumentException($"Unknown graph type: {type}. Use Lit, Unlit or Sprite. Nothing was created.");
            if (srp && !urp)
                throw new InvalidOperationException($"create_shader_graph supports URP and the Built-in pipeline, and this project uses {pipeline.GetType().Name}. Create the graph in the editor. Nothing was created.");
            if (kind == "sprite" && !urp)
                throw new ArgumentException("Sprite graphs need URP, and this project uses the Built-in render pipeline. Use Unlit. Nothing was created.");
            Type targetType, subType;

            if (urp)
            {
                targetType = FindTypeAnywhere("UnityEditor.Rendering.Universal.ShaderGraph.UniversalTarget");
                switch (kind)
                {
                    case "unlit":
                        subType = FindTypeAnywhere("UnityEditor.Rendering.Universal.ShaderGraph.UniversalUnlitSubTarget");
                        surfaceBlocks = new[] { "BaseColor" };
                        break;
                    case "sprite":
                        subType = FindTypeAnywhere("UnityEditor.Rendering.Universal.ShaderGraph.UniversalSpriteUnlitSubTarget");
                        surfaceBlocks = new[] { "BaseColor", "Alpha" };
                        break;
                    default:
                        subType = FindTypeAnywhere("UnityEditor.Rendering.Universal.ShaderGraph.UniversalLitSubTarget");
                        surfaceBlocks = new[] { "BaseColor", "NormalTS", "Metallic", "Smoothness", "Emission", "Occlusion" };
                        break;
                }
            }
            else
            {
                targetType = FindTypeAnywhere("UnityEditor.Rendering.BuiltIn.ShaderGraph.BuiltInTarget");
                subType = FindTypeAnywhere(kind == "lit"
                    ? "UnityEditor.Rendering.BuiltIn.ShaderGraph.BuiltInLitSubTarget"
                    : "UnityEditor.Rendering.BuiltIn.ShaderGraph.BuiltInUnlitSubTarget");
                surfaceBlocks = kind == "lit"
                    ? new[] { "BaseColor", "NormalTS", "Metallic", "Smoothness", "Emission", "Occlusion" }
                    : new[] { "BaseColor" };
            }

            if (targetType == null || subType == null)
                throw new InvalidOperationException($"No Shader Graph target for '{type}' in this render pipeline.");

            var target = Activator.CreateInstance(targetType, true);
            Invoke(target, "TrySetActiveSubTarget", subType);
            return target;
        }

        // ───────────────────────── commands ─────────────────────────

        private static object CreateShaderGraph(Dictionary<string, object> p)
        {
            ThrowIfPlaying("create_shader_graph");
            string path = GetStringParam(p, "path");
            string type = GetStringParam(p, "type", "Lit");
            if (string.IsNullOrEmpty(path))
                throw new ArgumentException("path is required");
            if (!path.StartsWith("Assets/") && !path.StartsWith("Packages/"))
                path = "Assets/" + path.TrimStart('/');
            if (!path.EndsWith(".shadergraph"))
                path += ".shadergraph";
            RefuseOverwrite(p, path);
            var target = CreateTarget(type, out var surface);
            Directory.CreateDirectory(Path.GetDirectoryName(FullPath(path)));

            var targets = Array.CreateInstance(SGType("UnityEditor.ShaderGraph.Target"), 1);
            targets.SetValue(target, 0);

            var blockList = new List<object>
            {
                BlockField("VertexDescription", "Position"),
                BlockField("VertexDescription", "Normal"),
                BlockField("VertexDescription", "Tangent"),
            };
            blockList.AddRange(surface.Select(s => BlockField("SurfaceDescription", s)));
            var blocks = Array.CreateInstance(SGType("UnityEditor.ShaderGraph.BlockFieldDescriptor"), blockList.Count);
            for (int i = 0; i < blockList.Count; i++) blocks.SetValue(blockList[i], i);

            // Same steps as Shader Graph's own "Create > Shader Graph" action, minus the
            // interactive rename / open-graph prompt.
            var graph = Activator.CreateInstance(SGType("UnityEditor.ShaderGraph.GraphData"), true);
            Invoke(graph, "AddContexts");
            Invoke(graph, "InitializeOutputs", targets, blocks);
            Invoke(graph, "AddCategory", Invoke(SGType("UnityEditor.ShaderGraph.CategoryData"), "DefaultCategory"));
            Set(graph, "path", "Shader Graphs");
            SaveGraph(path, graph);

            var result = new Dictionary<string, object> { { "success", true }, { "path", path }, { "type", type } };
            foreach (var kv in ImportStatus(path)) result[kv.Key] = kv.Value;
            result["output_blocks"] = blockList.Select(b => (string)Get(b, "name")).ToList();
            return result;
        }

        private static object AddShaderNode(Dictionary<string, object> p)
        {
            ThrowIfPlaying("add_shader_node");
            string graphPath = GetStringParam(p, "graph_path");
            string nodeType = GetStringParam(p, "node_type");
            string nodeId = GetStringParam(p, "node_id");
            var pos = ParsePosition(GetStringParam(p, "position", "-400,0"));

            if (string.IsNullOrEmpty(graphPath)) throw new ArgumentException("graph_path is required");
            if (string.IsNullOrEmpty(nodeType)) throw new ArgumentException("node_type is required");

            string fullTypeName = NodeTypeIds.TryGetValue(nodeType, out var mapped) ? mapped
                : nodeType.Contains(".") ? nodeType : "UnityEditor.ShaderGraph." + nodeType + "Node";
            var nodeClass = SG.GetType(fullTypeName);
            if (nodeClass == null)
                throw new ArgumentException($"Unknown node type: {nodeType}. Supported names: {string.Join(", ", NodeTypeIds.Keys)} (or any Shader Graph node class name, e.g. 'Voronoi').");

            if (!string.IsNullOrEmpty(nodeId) && !Regex.IsMatch(nodeId, "^[A-Za-z0-9_]+$"))
                throw new ArgumentException("node_id may only contain letters, digits and '_'.");

            var graph = LoadGraph(graphPath);
            if (!string.IsNullOrEmpty(nodeId) && Nodes(graph).Any(n => NodeId(n) == nodeId))
                throw new ArgumentException($"A node with id '{nodeId}' already exists.");

            var node = Activator.CreateInstance(nodeClass, true);
            if (!string.IsNullOrEmpty(nodeId))
                Set(node, "m_ObjectId", nodeId); // stable, caller-chosen id for later connect calls
            var drawState = Get(node, "drawState");
            Set(drawState, "position", new Rect(pos.x, pos.y, 0, 0));
            Set(node, "drawState", drawState);
            Invoke(graph, "AddNode", node);
            SaveGraph(graphPath, graph);

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "graph_path", graphPath },
                { "node_id", NodeId(node) },
                { "node_type", nodeClass.Name },
                { "inputs", Slots(node).Where(s => (bool)Get(s, "isInputSlot")).Select(SlotName).ToList() },
                { "outputs", Slots(node).Where(s => (bool)Get(s, "isOutputSlot")).Select(SlotName).ToList() }
            };
            foreach (var kv in ImportStatus(graphPath)) result[kv.Key] = kv.Value;
            return result;
        }

        private static object ConnectShaderNodes(Dictionary<string, object> p)
        {
            ThrowIfPlaying("connect_shader_nodes");
            string graphPath = GetStringParam(p, "graph_path");
            string fromNode = GetStringParam(p, "from_node");
            string fromPort = GetStringParam(p, "from_port");
            string toNode = GetStringParam(p, "to_node");
            string toPort = GetStringParam(p, "to_port");
            if (string.IsNullOrEmpty(graphPath)) throw new ArgumentException("graph_path is required");
            if (string.IsNullOrEmpty(fromNode)) throw new ArgumentException("from_node is required");
            if (string.IsNullOrEmpty(toNode)) throw new ArgumentException("to_node is required");

            var graph = LoadGraph(graphPath);
            var src = FindNode(graph, fromNode);
            var dst = FindNode(graph, toNode);
            var srcSlot = FindSlot(src, fromPort, true);
            var dstSlot = FindSlot(dst, toPort, false);

            var fromRef = Invoke(src, "GetSlotReference", (int)Get(srcSlot, "id"));
            var toRef = Invoke(dst, "GetSlotReference", (int)Get(dstSlot, "id"));
            var edge = Invoke(graph, "Connect", fromRef, toRef);
            if (edge == null)
                throw new InvalidOperationException($"Shader Graph refused the connection {NodeName(src)}.{SlotName(srcSlot)} -> {NodeName(dst)}.{SlotName(dstSlot)} (incompatible types or a cycle).");
            SaveGraph(graphPath, graph);

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "graph_path", graphPath },
                { "from", $"{NodeName(src)}.{SlotName(srcSlot)}" },
                { "to", $"{NodeName(dst)}.{SlotName(dstSlot)}" }
            };
            foreach (var kv in ImportStatus(graphPath)) result[kv.Key] = kv.Value;
            return result;
        }

        private static object SetShaderProperty(Dictionary<string, object> p)
        {
            ThrowIfPlaying("set_shader_property");
            string graphPath = GetStringParam(p, "graph_path");
            string propertyName = GetStringParam(p, "property_name");
            string propertyType = GetStringParam(p, "property_type");
            string defaultValue = GetStringParam(p, "default_value");
            if (string.IsNullOrEmpty(graphPath)) throw new ArgumentException("graph_path is required");
            if (string.IsNullOrEmpty(propertyName)) throw new ArgumentException("property_name is required");
            if (string.IsNullOrEmpty(propertyType)) throw new ArgumentException("property_type is required");

            var typeMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "Color",     "UnityEditor.ShaderGraph.Internal.ColorShaderProperty" },
                { "Float",     "UnityEditor.ShaderGraph.Internal.Vector1ShaderProperty" },
                { "Vector2",   "UnityEditor.ShaderGraph.Internal.Vector2ShaderProperty" },
                { "Vector3",   "UnityEditor.ShaderGraph.Internal.Vector3ShaderProperty" },
                { "Vector4",   "UnityEditor.ShaderGraph.Internal.Vector4ShaderProperty" },
                { "Texture2D", "UnityEditor.ShaderGraph.Internal.Texture2DShaderProperty" },
                { "Boolean",   "UnityEditor.ShaderGraph.Internal.BooleanShaderProperty" },
            };
            if (!typeMap.TryGetValue(propertyType, out string fullType))
                throw new ArgumentException($"Unknown property type: {propertyType}. Supported: {string.Join(", ", typeMap.Keys)}");

            var graph = LoadGraph(graphPath);
            var there = ((IEnumerable)Get(graph, "properties")).Cast<object>().Where(x =>
                (string)Get(x, "displayName") == propertyName || (string)Get(x, "referenceName") == propertyName).ToList();
            if (there.Count > 1)
                throw new ArgumentException($"The graph has {there.Count} properties named '{propertyName}'. Use the reference name: {string.Join(", ", there.Select(x => Get(x, "referenceName")))}. Nothing was changed.");
            bool created = there.Count == 0;
            if (!created && there[0].GetType() != SGType(fullType))
                throw new ArgumentException($"The graph already has '{propertyName}', of the type {there[0].GetType().Name}. Use that type to set its default value, or another name. Nothing was changed.");
            var prop = created ? Activator.CreateInstance(SGType(fullType), true) : there[0];
            if (created) Set(prop, "displayName", propertyName);

            if (!string.IsNullOrEmpty(defaultValue))
            {
                string kind = propertyType.ToLowerInvariant();
                if (kind == "color")
                    Set(prop, "value", TypeParser.ParseColor(defaultValue));
                else if (kind == "texture2d")
                {
                    var plain = prop.GetType().GetNestedType("DefaultType");
                    var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(defaultValue);
                    if (texture != null) Set(Get(prop, "value"), "texture", texture);
                    else if (plain != null && Enum.GetNames(plain).Any(n => n.Equals(defaultValue, StringComparison.OrdinalIgnoreCase)))
                    {
                        Set(prop, "defaultType", Enum.Parse(plain, defaultValue, true));
                        // An image that is set wins over the built-in one.
                        Set(Get(prop, "value"), "texture", null);
                    }
                    else
                        throw new ArgumentException($"Texture not found at: {defaultValue}. For a Texture2D, default_value is the asset path of an image" +
                            (plain != null ? $", or one of {string.Join(", ", Enum.GetNames(plain))}" : "") + ". Nothing was changed.");
                }
                else
                {
                    var nums = defaultValue.Split(',').Select(s => s.Trim())
                        .Select(s => s.Equals("true", StringComparison.OrdinalIgnoreCase) ? 1f
                                   : s.Equals("false", StringComparison.OrdinalIgnoreCase) ? 0f
                                   : float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                    int needed = kind == "vector2" ? 2 : kind == "vector3" ? 3 : kind == "vector4" ? 4 : 1;
                    if (nums.Length < needed)
                        throw new ArgumentException($"{propertyType} needs {needed} numbers in default_value, not '{defaultValue}'. Nothing was changed.");
                    if (kind == "float") Set(prop, "value", nums[0]);
                    else if (kind == "boolean") Set(prop, "value", nums[0] != 0);
                    else Set(prop, "value", new Vector4(nums.ElementAtOrDefault(0), nums.ElementAtOrDefault(1), nums.ElementAtOrDefault(2), nums.ElementAtOrDefault(3)));
                }
            }

            bool connected = Nodes(graph).Any(n => n.GetType().Name == "PropertyNode" && Equals(Get(n, "property"), prop) && ReachesOutput(graph, n));
            if (created) Invoke(graph, "AddGraphInput", prop);
            SaveGraph(graphPath, graph);

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "graph_path", graphPath },
                { "property_name", (string)Get(prop, "displayName") },
                { "property_type", propertyType },
                { "reference_name", (string)Get(prop, "referenceName") },
                { "created", created },
                { "connected", connected }
            };
            if (!connected)
                result["warning"] = "This property is not connected to an output of the graph yet, so it does not change the look. Drag it from the Blackboard into the graph in the Shader Graph window, if it is not there, and connect it.";
            foreach (var kv in ImportStatus(graphPath)) result[kv.Key] = kv.Value;
            return result;
        }

        /// <summary>True when the edges lead from the node to a block of the vertex or fragment context.</summary>
        private static bool ReachesOutput(object graph, object node)
        {
            var edges = ((IEnumerable)Get(graph, "edges")).Cast<object>()
                .Select(e => (from: Get(Get(e, "outputSlot"), "node"), to: Get(Get(e, "inputSlot"), "node"))).ToList();
            var reached = new List<object> { node };
            for (int i = 0; i < reached.Count; i++)
            {
                if (reached[i].GetType().Name == "BlockNode") return true;
                foreach (var edge in edges)
                    if (edge.to != null && ReferenceEquals(edge.from, reached[i]) && !reached.Contains(edge.to)) reached.Add(edge.to);
            }
            return false;
        }

        private static object GetShaderGraphInfo(Dictionary<string, object> p)
        {
            string graphPath = GetStringParam(p, "graph_path");
            if (string.IsNullOrEmpty(graphPath)) throw new ArgumentException("graph_path is required");
            var graph = LoadGraph(graphPath);

            var nodes = new List<object>();
            var blocks = new List<object>();
            foreach (var n in Nodes(graph))
            {
                var entry = new Dictionary<string, object>
                {
                    { "id", NodeId(n) },
                    { "name", NodeName(n) },
                    { "type", n.GetType().Name },
                    { "inputs", Slots(n).Where(s => (bool)Get(s, "isInputSlot")).Select(SlotName).ToList() },
                    { "outputs", Slots(n).Where(s => (bool)Get(s, "isOutputSlot")).Select(SlotName).ToList() }
                };
                (n.GetType().Name == "BlockNode" ? blocks : nodes).Add(entry);
            }

            var edges = new List<object>();
            foreach (var e in ((IEnumerable)Get(graph, "edges")).Cast<object>())
            {
                var o = Get(e, "outputSlot");
                var i = Get(e, "inputSlot");
                edges.Add(new Dictionary<string, object>
                {
                    { "from_node", NodeId(Get(o, "node")) },
                    { "from_slot", Get(o, "slotId") },
                    { "to_node", NodeId(Get(i, "node")) },
                    { "to_slot", Get(i, "slotId") }
                });
            }

            var properties = new List<object>();
            foreach (var prop in ((IEnumerable)Get(graph, "properties")).Cast<object>())
            {
                properties.Add(new Dictionary<string, object>
                {
                    { "display_name", Get(prop, "displayName") },
                    { "reference_name", Get(prop, "referenceName") },
                    { "type", prop.GetType().Name }
                });
            }

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "graph_path", graphPath },
                { "node_count", nodes.Count },
                { "edge_count", edges.Count },
                { "property_count", properties.Count },
                { "nodes", nodes },
                { "output_blocks", blocks },
                { "edges", edges },
                { "properties", properties }
            };
            foreach (var kv in ImportStatus(graphPath)) result[kv.Key] = kv.Value;
            return result;
        }
    }
}
