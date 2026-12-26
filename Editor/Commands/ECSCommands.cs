using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace UnityMcpPro
{
    public class ECSCommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            router.Register("create_ecs_component", CreateECSComponent);
            router.Register("create_ecs_system", CreateECSSystem);
            router.Register("create_ecs_authoring", CreateECSAuthoring);
            router.Register("get_ecs_info", GetECSInfo);
        }

        private static object CreateECSComponent(Dictionary<string, object> p)
        {
            ThrowIfPlaying("create_ecs_component");
            RequirePackageType("Unity.Entities.IComponentData, Unity.Entities", "com.unity.entities", "create_ecs_component");

            string name = GetStringParam(p, "name");
            if (string.IsNullOrEmpty(name))
                throw new ArgumentException("name is required");

            bool tagComponent = GetBoolParam(p, "tag_component", false);
            string scriptPath = GetStringParam(p, "script_path", $"Assets/Scripts/ECS/Components/{name}.cs");

            scriptPath = AssetPathOf(scriptPath, ".cs");

            var fieldsList = p.ContainsKey("fields") ? p["fields"] as List<object> : null;

            // The namespaces that the field types come from. Unity.Mathematics is installed with Entities.
            var types = (fieldsList ?? new List<object>()).OfType<Dictionary<string, object>>().Select(f => GetStringParam(f, "type", "float")).ToList();
            bool needsMathematics = types.Any(IsMathType);

            var sb = new StringBuilder();
            sb.AppendLine("using Unity.Entities;");
            if (needsMathematics)
                sb.AppendLine("using Unity.Mathematics;");
            if (NeedsCollections(fieldsList))
                sb.AppendLine("using Unity.Collections;");
            if (types.Any(t => System.Text.RegularExpressions.Regex.IsMatch(t, @"\b(Vector[234](Int)?|Color(32)?|Quaternion|Matrix4x4|Bounds|Rect|LayerMask)\b")))
                sb.AppendLine("using UnityEngine;");
            sb.AppendLine();
            sb.AppendLine($"public struct {name} : IComponentData");
            sb.AppendLine("{");

            if (!tagComponent && fieldsList != null)
            {
                foreach (var fieldObj in fieldsList)
                {
                    var field = fieldObj as Dictionary<string, object>;
                    if (field == null) continue;
                    string fieldName = field.ContainsKey("name") ? field["name"].ToString() : "";
                    string fieldType = field.ContainsKey("type") ? field["type"].ToString() : "float";
                    if (string.IsNullOrEmpty(fieldName)) continue;

                    sb.AppendLine($"    public {fieldType} {fieldName};");
                }
            }
            else if (!tagComponent)
            {
                sb.AppendLine("    // Add your component fields here");
            }

            sb.AppendLine("}");

            RefuseTakenTypeNames(new[] { name }, scriptPath);
            WriteScriptFile(p, scriptPath, sb.ToString());
            _writtenComponents[name] = (Path.Combine(ProjectRoot, scriptPath), sb.ToString());

            return new Dictionary<string, object>
            {
                { "success", true },
                { "path", scriptPath },
                { "name", name },
                { "is_tag", tagComponent },
                { "field_count", tagComponent ? 0 : (fieldsList?.Count ?? 0) }
            };
        }

        private static object CreateECSSystem(Dictionary<string, object> p)
        {
            ThrowIfPlaying("create_ecs_system");
            RequirePackageType("Unity.Entities.IComponentData, Unity.Entities", "com.unity.entities", "create_ecs_system");

            string name = GetStringParam(p, "name");
            if (string.IsNullOrEmpty(name))
                throw new ArgumentException("name is required");

            string systemType = GetStringParam(p, "system_type", "ISystem");
            string scriptPath = GetStringParam(p, "script_path", $"Assets/Scripts/ECS/Systems/{name}.cs");
            string updateGroup = GetStringParam(p, "update_group");

            scriptPath = AssetPathOf(scriptPath, ".cs");

            var queriesList = p.ContainsKey("queries") ? p["queries"] as List<object> : null;

            string queryLoops = GenerateQueryLoops(queriesList, ResolveComponent);

            // Collect all component types for using statements
            bool needsTransforms = false;
            if (queriesList != null)
            {
                foreach (var queryObj in queriesList)
                {
                    var query = queryObj as Dictionary<string, object>;
                    if (query == null) continue;
                    var components = query.ContainsKey("components") ? query["components"] as List<object> : null;
                    if (components != null)
                    {
                        foreach (var c in components)
                        {
                            string compName = c.ToString();
                            if (compName == "LocalTransform" || compName == "LocalToWorld" || compName == "Translation" || compName == "Rotation")
                                needsTransforms = true;
                        }
                    }
                }
            }

            var sb = new StringBuilder();
            sb.AppendLine("using Unity.Burst;");
            sb.AppendLine("using Unity.Entities;");
            sb.AppendLine("using Unity.Mathematics;");
            if (needsTransforms)
                sb.AppendLine("using Unity.Transforms;");
            sb.AppendLine();

            if (!string.IsNullOrEmpty(updateGroup))
                sb.AppendLine($"[UpdateInGroup(typeof({ResolveGroup(updateGroup, Type.GetType("Unity.Entities.ComponentSystemGroup, Unity.Entities"))}))]");

            if (systemType == "ISystem")
            {
                sb.AppendLine("[BurstCompile]");
                sb.AppendLine($"public partial struct {name} : ISystem");
                sb.AppendLine("{");
                sb.AppendLine("    [BurstCompile]");
                sb.AppendLine("    public void OnCreate(ref SystemState state)");
                sb.AppendLine("    {");
                sb.AppendLine("    }");
                sb.AppendLine();
                sb.AppendLine("    [BurstCompile]");
                sb.AppendLine("    public void OnUpdate(ref SystemState state)");
                sb.AppendLine("    {");
                sb.AppendLine("        float deltaTime = SystemAPI.Time.DeltaTime;");
                sb.AppendLine();

                if (queriesList != null && queriesList.Count > 0)
                {
                    sb.Append(queryLoops);
                }
                else
                {
                    sb.AppendLine("        // TODO: Implement system logic");
                    sb.AppendLine("        // Example: foreach (var (transform, speed) in SystemAPI.Query<RefRW<LocalTransform>, RefRO<MoveSpeed>>())");
                    sb.AppendLine("        // { transform.ValueRW.Position += ... }");
                }

                sb.AppendLine("    }");
                sb.AppendLine();
                sb.AppendLine("    [BurstCompile]");
                sb.AppendLine("    public void OnDestroy(ref SystemState state) { }");
                sb.AppendLine("}");
            }
            else // SystemBase
            {
                sb.AppendLine($"public partial class {name} : SystemBase");
                sb.AppendLine("{");
                sb.AppendLine("    protected override void OnCreate()");
                sb.AppendLine("    {");
                sb.AppendLine("        base.OnCreate();");
                sb.AppendLine("    }");
                sb.AppendLine();
                sb.AppendLine("    protected override void OnUpdate()");
                sb.AppendLine("    {");
                sb.AppendLine("        float deltaTime = SystemAPI.Time.DeltaTime;");
                sb.AppendLine();

                if (queriesList != null && queriesList.Count > 0)
                {
                    sb.Append(queryLoops);
                }
                else
                {
                    sb.AppendLine("        // TODO: Implement system logic");
                }

                sb.AppendLine("    }");
                sb.AppendLine("}");
            }

            RefuseTakenTypeNames(new[] { name }, scriptPath);
            // Entities completes a system with a code generator, which the check does not run, so not every error counts.
            WriteScriptFile(p, scriptPath, sb.ToString(), false);

            return new Dictionary<string, object>
            {
                { "success", true },
                { "path", scriptPath },
                { "name", name },
                { "system_type", systemType },
                { "update_group", updateGroup ?? "(default)" }
            };
        }

        private static object CreateECSAuthoring(Dictionary<string, object> p)
        {
            ThrowIfPlaying("create_ecs_authoring");
            RequirePackageType("Unity.Entities.IComponentData, Unity.Entities", "com.unity.entities", "create_ecs_authoring");

            string name = GetStringParam(p, "name");
            string componentName = GetStringParam(p, "component_name");

            if (string.IsNullOrEmpty(name))
                throw new ArgumentException("name is required");
            if (string.IsNullOrEmpty(componentName))
                throw new ArgumentException("component_name is required");

            string scriptPath = GetStringParam(p, "script_path", $"Assets/Scripts/ECS/Authoring/{name}.cs");
            scriptPath = AssetPathOf(scriptPath, ".cs");

            var fieldsList = p.ContainsKey("fields") ? p["fields"] as List<object> : null;

            var sb = new StringBuilder();
            sb.AppendLine("using Unity.Entities;");
            sb.AppendLine("using Unity.Mathematics;");
            sb.AppendLine("using UnityEngine;");
            if (NeedsCollections(fieldsList))
                sb.AppendLine("using Unity.Collections;");
            sb.AppendLine();
            sb.AppendLine($"public class {name} : MonoBehaviour");
            sb.AppendLine("{");

            if (fieldsList != null)
            {
                foreach (var fieldObj in fieldsList)
                {
                    var field = fieldObj as Dictionary<string, object>;
                    if (field == null) continue;
                    string fieldName = field.ContainsKey("name") ? field["name"].ToString() : "";
                    string fieldType = field.ContainsKey("type") ? field["type"].ToString() : "float";
                    if (string.IsNullOrEmpty(fieldName)) continue;

                    sb.AppendLine($"    public {fieldType} {fieldName};");
                }
            }
            else
            {
                sb.AppendLine("    // Add authoring fields here");
            }

            sb.AppendLine();
            sb.AppendLine($"    public class {name}Baker : Baker<{name}>");
            sb.AppendLine("    {");
            sb.AppendLine($"        public override void Bake({name} authoring)");
            sb.AppendLine("        {");
            sb.AppendLine("            var entity = GetEntity(TransformUsageFlags.Dynamic);");
            sb.AppendLine($"            AddComponent(entity, new {componentName}");
            sb.AppendLine("            {");

            if (fieldsList != null)
            {
                foreach (var fieldObj in fieldsList)
                {
                    var field = fieldObj as Dictionary<string, object>;
                    if (field == null) continue;
                    string fieldName = field.ContainsKey("name") ? field["name"].ToString() : "";
                    string fieldType = field.ContainsKey("type") ? field["type"].ToString() : "float";
                    if (string.IsNullOrEmpty(fieldName)) continue;

                    if (fieldType == "GameObject")
                    {
                        sb.AppendLine($"                {fieldName} = GetEntity(authoring.{fieldName}, TransformUsageFlags.Dynamic),");
                    }
                    else
                    {
                        sb.AppendLine($"                {fieldName} = authoring.{fieldName},");
                    }
                }
            }

            sb.AppendLine("            });");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("}");

            RefuseTakenTypeNames(new[] { name }, scriptPath);
            WriteScriptFile(p, scriptPath, sb.ToString());

            return new Dictionary<string, object>
            {
                { "success", true },
                { "path", scriptPath },
                { "authoring_name", name },
                { "component_name", componentName },
                { "field_count", fieldsList?.Count ?? 0 }
            };
        }

        private static object GetECSInfo(Dictionary<string, object> p)
        {
            var componentTypes = new List<object>();
            var systemTypes = new List<object>();
            bool entitiesPackageFound = false;

            foreach (var assembly in AssemblyCompat.GetAssemblies())
            {
                try
                {
                    if (assembly.FullName.Contains("Unity.Entities"))
                        entitiesPackageFound = true;

                    foreach (var type in assembly.GetTypes())
                    {
                        // Skip Unity/System internal types
                        if (type.Namespace != null && (type.Namespace.StartsWith("Unity.") || type.Namespace.StartsWith("System.")))
                            continue;

                        // Check for IComponentData
                        foreach (var iface in type.GetInterfaces())
                        {
                            if (iface.Name == "IComponentData")
                            {
                                componentTypes.Add(new Dictionary<string, object>
                                {
                                    { "name", type.Name },
                                    { "namespace", type.Namespace ?? "" },
                                    { "assembly", assembly.GetName().Name },
                                    { "is_tag", type.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public).Length == 0 }
                                });
                                break;
                            }
                        }

                        // Check for SystemBase / ISystem
                        if (type.BaseType != null && type.BaseType.Name == "SystemBase" && !type.IsAbstract)
                        {
                            systemTypes.Add(new Dictionary<string, object>
                            {
                                { "name", type.Name },
                                { "namespace", type.Namespace ?? "" },
                                { "assembly", assembly.GetName().Name },
                                { "type", "SystemBase" }
                            });
                        }

                        foreach (var iface in type.GetInterfaces())
                        {
                            if (iface.Name == "ISystem" && !type.IsAbstract)
                            {
                                // Avoid duplicating SystemBase entries
                                if (type.BaseType != null && type.BaseType.Name == "SystemBase") break;
                                systemTypes.Add(new Dictionary<string, object>
                                {
                                    { "name", type.Name },
                                    { "namespace", type.Namespace ?? "" },
                                    { "assembly", assembly.GetName().Name },
                                    { "type", "ISystem" }
                                });
                                break;
                            }
                        }
                    }
                }
                catch { /* Skip assemblies that fail to enumerate */ }
            }

            return new Dictionary<string, object>
            {
                { "success", true },
                { "entities_package_installed", entitiesPackageFound },
                { "component_count", componentTypes.Count },
                { "components", componentTypes },
                { "system_count", systemTypes.Count },
                { "systems", systemTypes }
            };
        }

        /// <summary>Emptied when Unity loads the compiled scripts, which then have them.</summary>
        private static readonly Dictionary<string, (string file, string code)> _writtenComponents = new Dictionary<string, (string, string)>();

        /// <summary>The full name of a component type, so that the script needs no using for it.</summary>
        private static string ResolveComponent(string name)
        {
            // Made by create_ecs_component a moment ago and not compiled yet.
            if (_writtenComponents.TryGetValue(name, out var written))
            {
                if (File.Exists(written.file) && File.ReadAllText(written.file) == written.code) return name;
                throw new InvalidOperationException($"The script of '{name}' was changed after create_ecs_component wrote it; nothing was written. Wait until Unity has compiled it, then try again.");
            }

            var interfaceType = Type.GetType("Unity.Entities.IComponentData, Unity.Entities");
            var named = TypesNamed(name);
            var fitting = PreferVisible(named.Where(t => t.IsValueType && !t.IsGenericTypeDefinition && interfaceType.IsAssignableFrom(t)));
            if (fitting.Count == 1) return "global::" + fitting[0].FullName.Replace('+', '.');
            if (fitting.Count > 1)
                throw new ArgumentException($"'{name}' is the name of {fitting.Count} components. Give the full name: " +
                    string.Join(", ", fitting.Take(5).Select(t => t.FullName.Replace('+', '.'))));
            throw new ArgumentException(named.Count > 0
                ? $"'{named[0].FullName}' is not a struct with IComponentData, so SystemAPI.Query can't read it with RefRW or RefRO; nothing was written"
                : $"Component '{name}' not found in the compiled project; nothing was written. Create it (and wait for compilation) first.");
        }

        /// <summary>Without the internal types of libraries when there is another one. The check of the script finds those it can't use.</summary>
        private static List<Type> PreferVisible(IEnumerable<Type> types)
        {
            var all = types.ToList();
            var visible = all.Where(t => t.IsVisible || t.Assembly.GetName().Name.StartsWith("Assembly-CSharp")).ToList();
            return visible.Count > 0 ? visible : all;
        }

        private static List<Type> TypesNamed(string name)
        {
            var named = new List<Type>();
            foreach (var assembly in AssemblyCompat.GetAssemblies())
            {
                Type[] types;
                try { types = assembly.GetTypes(); }
                catch (System.Reflection.ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }
                named.AddRange(types.Where(t => t.Name == name || t.FullName.Replace('+', '.') == name));
            }
            return named;
        }

        /// <summary>The full name of a system group, so that the script needs no using for it.</summary>
        public static string ResolveGroup(string name, Type groupType)
        {
            name = name.Trim().Replace("global::", "");
            var groups = PreferVisible(TypesNamed(name).Where(t => groupType.IsAssignableFrom(t) && !t.IsGenericTypeDefinition));
            if (groups.Count == 1) return "global::" + groups[0].FullName.Replace('+', '.');
            throw new ArgumentException(groups.Count == 0
                ? $"There is no system group '{name}' in the compiled project; nothing was written. Unity's own are InitializationSystemGroup, SimulationSystemGroup and PresentationSystemGroup."
                : $"'{name}' is the name of {groups.Count} system groups; nothing was written. Give the full name: {string.Join(", ", groups.Take(5).Select(t => t.FullName.Replace('+', '.')))}");
        }

        /// <summary>One foreach for each query, so a query doesn't wait for entities of another one.</summary>
        private static string GenerateQueryLoops(List<object> queries, Func<string, string> resolve)
        {
            var sb = new StringBuilder();
            foreach (var item in queries ?? new List<object>())
            {
                var query = item as Dictionary<string, object>;
                var components = (query != null && query.ContainsKey("components") ? query["components"] as List<object> : null)
                    ?.Select(c => c?.ToString().Trim() ?? "").ToList();
                if (components == null || components.Count == 0)
                    throw new ArgumentException("Each query needs 'components'; nothing was written");
                if (components.Count > 7)
                    throw new ArgumentException("SystemAPI.Query takes at most 7 components; nothing was written");
                string bad = components.FirstOrDefault(c => !c.Split('.').All(IsIdentifier));
                if (bad != null)
                    throw new ArgumentException($"'{bad}' is not a component type name; nothing was written");
                if (components.Distinct().Count() != components.Count)
                    throw new ArgumentException("A query names the same component twice; nothing was written");

                string refType = GetStringParam(query, "access", "ReadWrite") == "ReadOnly" ? "RefRO" : "RefRW";
                var variables = new List<string>();
                foreach (string component in components)
                {
                    string shortName = component.Substring(component.LastIndexOf('.') + 1);
                    string variable = char.ToLowerInvariant(shortName[0]) + shortName.Substring(1);
                    // "state" and "deltaTime" are already names in OnUpdate.
                    if (!IsIdentifier(variable) || variable == "state" || variable == "deltaTime") variable += "Data";
                    string unique = variable;
                    for (int n = 2; variables.Contains(unique); n++) unique = variable + n;
                    variables.Add(unique);
                }

                string names = variables.Count == 1 ? variables[0] : $"({string.Join(", ", variables)})";
                if (sb.Length > 0) sb.AppendLine();
                sb.AppendLine($"        foreach (var {names} in");
                sb.AppendLine($"            SystemAPI.Query<{string.Join(", ", components.Select(c => $"{refType}<{resolve(c)}>"))}>())");
                sb.AppendLine("        {");
                sb.AppendLine("            // TODO: Implement system logic");
                sb.AppendLine("        }");
            }
            return sb.ToString();
        }

        private static bool IsMathType(string type)
        {
            return System.Text.RegularExpressions.Regex.IsMatch(type, @"^((bool|int|uint|half|float|double)[234](x[234])?|half|quaternion|Random|RigidTransform)$");
        }

        private static bool NeedsCollections(List<object> fields)
            => (fields ?? new List<object>()).OfType<Dictionary<string, object>>().Any(f => GetStringParam(f, "type", "").StartsWith("FixedString") || GetStringParam(f, "type", "").StartsWith("FixedList"));

        private static void WriteScriptFile(Dictionary<string, object> p, string scriptPath, string content, bool isComplete = true)
        {
            RefuseOverwrite(p, scriptPath, content);
            RefuseUncompilableAt(scriptPath, isComplete, content);
            string fullPath = Path.Combine(ProjectRoot, scriptPath);
            string dir = Path.GetDirectoryName(fullPath);
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllText(fullPath, content);
            AssetRefresh.Scripts(fullPath);
        }
    }
}
