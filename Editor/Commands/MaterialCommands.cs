using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace UnityMcpPro
{
    public class MaterialCommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            router.Register("create_material", CreateMaterial);
            router.Register("get_material_properties", GetMaterialProperties);
            router.Register("set_material_property", SetMaterialProperty);
            router.Register("assign_material", AssignMaterial);
            router.Register("list_shaders", ListShaders);
            router.Register("create_shader", CreateShader);
        }

        private static object CreateMaterial(Dictionary<string, object> p)
        {
            ThrowIfPlaying("create_material");
            string path = GetStringParam(p, "path");
            string shaderName = GetStringParam(p, "shader");

            if (string.IsNullOrEmpty(path))
                throw new ArgumentException("path is required");

            path = AssetPathOf(path, ".mat");
            RefuseOverwrite(p, path);

            // Default to the active render pipeline's lit shader. "Standard" is the Built-in
            // shader and renders magenta under URP/HDRP, so map it to the pipeline default too.
            string requested = shaderName;
            var pipeline = GraphicsSettings.currentRenderPipeline;
            Shader shader = null;
            if (string.IsNullOrEmpty(shaderName) || (pipeline != null && shaderName == "Standard"))
                shader = pipeline != null && pipeline.defaultShader != null ? pipeline.defaultShader : Shader.Find("Standard");
            else
                shader = Shader.Find(shaderName);
            if (shader == null)
                throw new ArgumentException($"Shader not found: {shaderName}");
            shaderName = shader.name;

            var mat = new Material(shader);
            var props = GetDictParam(p, "properties");
            var applied = new List<object>();
            string warning;
            try
            {
                if (props != null)
                    foreach (var kvp in props)
                        applied.AddRange(ApplyMaterialProperty(mat, kvp.Key, kvp.Value));
                warning = ApplyShaderRules(mat, applied);
            }
            catch
            {
                UnityEngine.Object.DestroyImmediate(mat);
                throw;
            }

            var dir = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !AssetDatabase.IsValidFolder(dir))
            {
                System.IO.Directory.CreateDirectory(dir);
                AssetRefresh.Asset(dir);
            }

            AssetDatabase.CreateAsset(mat, path);
            AssetDatabase.SaveAssets();

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "path", path },
                { "shader", shaderName },
                { "propertiesSet", applied },
                { "shaderSubstituted", !string.IsNullOrEmpty(requested) && requested != shaderName }
            };
            if (warning != null) result["warning"] = warning;
            return result;
        }

        private static object GetMaterialProperties(Dictionary<string, object> p)
        {
            string path = GetStringParam(p, "path");
            if (string.IsNullOrEmpty(path))
                throw new ArgumentException("path is required");

            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
                throw new ArgumentException($"Material not found at: {path}");

            var shader = mat.shader;
            int count = shader.GetPropertyCount();
            var properties = new List<object>();

            for (int i = 0; i < count; i++)
            {
                var propName = shader.GetPropertyName(i);
                var propType = shader.GetPropertyType(i);
                var propDesc = shader.GetPropertyDescription(i);

                var propData = new Dictionary<string, object>
                {
                    { "name", propName },
                    { "type", propType.ToString() },
                    { "description", propDesc }
                };

                switch (propType)
                {
                    case ShaderPropertyType.Color:
                        var c = mat.GetColor(propName);
                        propData["value"] = $"Color({c.r},{c.g},{c.b},{c.a})";
                        break;
                    case ShaderPropertyType.Float:
                    case ShaderPropertyType.Range:
                        propData["value"] = mat.GetFloat(propName);
                        break;
                    case ShaderPropertyType.Vector:
                        var v = mat.GetVector(propName);
                        propData["value"] = $"Vector4({v.x},{v.y},{v.z},{v.w})";
                        break;
                    case ShaderPropertyType.Texture:
                        var tex = mat.GetTexture(propName);
                        propData["value"] = tex != null ? AssetDatabase.GetAssetPath(tex) : null;
                        break;
                }

                properties.Add(propData);
            }

            return new Dictionary<string, object>
            {
                { "material", mat.name },
                { "shader", shader.name },
                { "properties", properties }
            };
        }

        private static object SetMaterialProperty(Dictionary<string, object> p)
        {
            ThrowIfPlaying("set_material_property");
            string path = GetStringParam(p, "path");
            string property = GetStringParam(p, "property");
            string type = GetStringParam(p, "type");

            if (string.IsNullOrEmpty(path))
                throw new ArgumentException("path is required");
            if (string.IsNullOrEmpty(property))
                throw new ArgumentException("property is required");
            if (!p.ContainsKey("value"))
                throw new ArgumentException("value is required");

            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
                throw new ArgumentException($"Material not found at: {path}");

            Undo.RecordObject(mat, "MCP: Set Material Property");
            var applied = ApplyMaterialProperty(mat, property, p["value"], type);
            string warning = ApplyShaderRules(mat, applied);
            EditorUtility.SetDirty(mat);
            AssetDatabase.SaveAssets();

            var result = (Dictionary<string, object>)Success($"Set {string.Join(" and ", applied)} on {mat.name}");
            result["propertiesSet"] = applied;
            if (warning != null) result["warning"] = warning;
            return result;
        }

        private static object AssignMaterial(Dictionary<string, object> p)
        {
            string goPath = GetStringParam(p, "game_object_path");
            string matPath = GetStringParam(p, "material_path");
            int slot = GetIntParam(p, "slot", 0);

            if (string.IsNullOrEmpty(goPath))
                throw new ArgumentException("game_object_path is required");
            if (string.IsNullOrEmpty(matPath))
                throw new ArgumentException("material_path is required");

            var go = FindGameObject(goPath);
            var renderer = go.GetComponent<Renderer>();
            if (renderer == null)
                throw new ArgumentException($"No Renderer on {go.name}");

            var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            if (mat == null)
                throw new ArgumentException($"Material not found at: {matPath}");

            // Slots of the mesh that no material fills yet are fine, and so is one more: Unity draws
            // it over the last part. Further ones would leave empty slots, which are drawn pink.
            var mats = renderer.sharedMaterials;
            int parts = PartCount(renderer);
            int limit = Math.Max(mats.Length, parts);
            if (slot < 0 || slot > limit)
                throw new ArgumentException($"{go.name} has {limit} material slot(s), so slot {slot} does not exist; the first is 0. Nothing was changed.");

            RecordUndo(renderer, "Assign Material");
            int before = mats.Length;
            if (slot >= before) Array.Resize(ref mats, slot + 1);
            mats[slot] = mat;
            renderer.sharedMaterials = mats;

            var result = (Dictionary<string, object>)Success($"Assigned {mat.name} to {go.name} slot {slot}");
            var warnings = new List<string>();
            if (parts > 0 && slot >= parts && slot >= before)
                warnings.Add($"The mesh of {go.name} has {parts} part(s), so this is an extra material: it is drawn over the last part, on top of the material that is there. To replace that one, use slot {parts - 1}.");
            if (slot > before)
                warnings.Add(slot == before + 1 ? $"Slot {before} has no material yet and is drawn pink. Assign one to it."
                    : $"Slots {before} to {slot - 1} have no material yet and are drawn pink. Assign one to each.");
            if (warnings.Count > 0) result["warning"] = string.Join(" ", warnings);
            return result;
        }

        /// <summary>The number of parts that each take a material; 0 when it is not known.</summary>
        private static int PartCount(Renderer renderer)
        {
            if (renderer is ParticleSystemRenderer) return 2; // particles and trails
            var mesh = renderer is SkinnedMeshRenderer skinned ? skinned.sharedMesh
                : renderer.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
            return mesh != null ? mesh.subMeshCount : 0;
        }

        private static object ListShaders(Dictionary<string, object> p)
        {
            string filter = GetStringParam(p, "filter");

            var shaderInfos = ShaderUtil.GetAllShaderInfo();
            var result = new List<object>();

            foreach (var info in shaderInfos)
            {
                if (info.name.StartsWith("Hidden/")) continue;
                if (!string.IsNullOrEmpty(filter) &&
                    info.name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                result.Add(new Dictionary<string, object>
                {
                    { "name", info.name },
                    { "supported", info.supported }
                });
            }

            return new Dictionary<string, object>
            {
                { "count", result.Count },
                { "shaders", result }
            };
        }

        private static object CreateShader(Dictionary<string, object> p)
        {
            ThrowIfPlaying("create_shader");
            string path = GetStringParam(p, "path");
            string type = GetStringParam(p, "type", "Unlit");
            string template = GetStringParam(p, "template");

            if (string.IsNullOrEmpty(path))
                throw new ArgumentException("path is required");

            path = AssetPathOf(path, ".shader");

            string shaderName = System.IO.Path.GetFileNameWithoutExtension(path);
            string content;

            if (!string.IsNullOrEmpty(template))
            {
                content = template;
            }
            else
            {
                switch (type.ToLower())
                {
                    case "surface":
                        content = GetSurfaceShaderTemplate(shaderName);
                        break;
                    case "unlit":
                        content = GetUnlitShaderTemplate(shaderName);
                        break;
                    default:
                        throw new ArgumentException($"Unknown shader type: {type}. Use Unlit or Surface, or pass the code in template. Nothing was created." +
                            (GraphicsSettings.currentRenderPipeline != null ? " For a lit shader in this render pipeline, use create_shader_graph." : ""));
                }
            }
            RefuseOverwrite(p, path, content);

            var dir = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !System.IO.Directory.Exists(dir))
                System.IO.Directory.CreateDirectory(dir);

            System.IO.File.WriteAllText(path, content);
            AssetRefresh.Asset(path);

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "path", path },
                { "type", type }
            };
            var warnings = new List<string>();
            if (string.IsNullOrEmpty(template) && type.ToLower() == "surface" && GraphicsSettings.currentRenderPipeline != null)
                warnings.Add("Surface shaders work only in the Built-in render pipeline. This project uses " +
                    $"{GraphicsSettings.currentRenderPipeline.GetType().Name}, where objects with this shader are drawn pink. Use create_shader_graph for a lit shader.");
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
            if (shader == null)
                warnings.Add("The file was written, but Unity did not load it as a shader, so no material can use it.");
            else if (ShaderUtil.ShaderHasError(shader))
            {
                result["errors"] = ShaderUtil.GetShaderMessages(shader)
                    .Where(m => m.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error)
                    .Select(m => (object)$"line {m.line}: {m.message}").Distinct().Take(10).ToList();
                warnings.Add("The shader has errors, so objects with it are drawn pink.");
            }
            if (warnings.Count > 0) result["warning"] = string.Join(" ", warnings);
            return result;
        }

        // The same thing under the name of the Built-in shaders and of URP / HDRP.
        private static readonly string[,] OtherNames =
        {
            { "_Color", "_BaseColor" }, { "_MainTex", "_BaseMap" }, { "_MainTex", "_BaseColorMap" }, { "_Glossiness", "_Smoothness" }
        };

        /// <summary>The shaders of URP and HDRP keep the old names hidden, and draw nothing with them.</summary>
        private static bool IsUnusedOldName(Shader shader, string property)
            => (shader.name.StartsWith("Universal Render Pipeline/") || shader.name.StartsWith("HDRP/")) &&
                (shader.GetPropertyFlags(shader.FindPropertyIndex(property)) & ShaderPropertyFlags.HideInInspector) != 0;

        /// <summary>The names an answer can offer instead of a wrong one: the same word written
        /// differently, or all that show in the Inspector.</summary>
        private static string PropertyNames(Shader shader, string wrong)
        {
            var all = Enumerable.Range(0, shader.GetPropertyCount()).ToList();
            string bare = wrong.Replace("_", "").Replace(" ", "");
            string meant = all.Select(shader.GetPropertyName).FirstOrDefault(n => string.Equals(n.Replace("_", ""), bare, StringComparison.OrdinalIgnoreCase));
            if (meant != null) return $"Did you mean '{meant}'?";
            var names = all.Where(i => (shader.GetPropertyFlags(i) & UnityEngine.Rendering.ShaderPropertyFlags.HideInInspector) == 0)
                .Select(shader.GetPropertyName).ToList();
            return names.Count == 0 ? "It has none to set." :
                $"It has {string.Join(", ", names.Take(40))}{(names.Count > 40 ? $" and {names.Count - 40} more" : "")}.";
        }

        /// <summary>Sets one property and gives the names that were set. Throws when nothing would change.</summary>
        private static List<object> ApplyMaterialProperty(Material mat, string property, object value, string typeHint = null)
        {
            var names = new List<object>();
            if (mat.HasProperty(property)) names.Add(property);
            for (int i = 0; i < OtherNames.GetLength(0); i++)
            {
                // Another shader that has both uses them for two things.
                if (OtherNames[i, 0] == property && mat.HasProperty(OtherNames[i, 1]) && (names.Count == 0 || names[0] as string != property || IsUnusedOldName(mat.shader, property)))
                    names.Add(OtherNames[i, 1]);
                else if (OtherNames[i, 1] == property && names.Count == 0 && mat.HasProperty(OtherNames[i, 0])) names.Add(OtherNames[i, 0]);
            }
            var shader = mat.shader;
            if (names.Count == 0)
                throw new ArgumentException($"Shader '{shader.name}' has no property '{property}'; nothing was changed. {PropertyNames(shader, property)}");

            string strVal = Convert.ToString(value is List<object> list
                ? string.Join(",", list.Select(v => Convert.ToString(v, CultureInfo.InvariantCulture))) : value, CultureInfo.InvariantCulture) ?? "";
            string hint = (typeHint ?? "").ToLowerInvariant();
            foreach (string name in names)
            {
                int index = shader.FindPropertyIndex(name);
                var type = shader.GetPropertyType(index);
                bool number = type == ShaderPropertyType.Float || type == ShaderPropertyType.Range || type == ShaderPropertyType.Int;
                bool texture = type == ShaderPropertyType.Texture;
                if (hint.Length > 0 && (hint == "texture") != texture || (hint == "float" || hint == "int") && !number || (hint == "color" || hint == "vector") && number)
                    throw new ArgumentException($"{name} is of type {type}, not {typeHint}; nothing was changed.");

                if (texture)
                {
                    if (strVal.Length == 0 || strVal == "none" || strVal == "null") { mat.SetTexture(name, null); continue; }
                    var tex = AssetDatabase.LoadAssetAtPath<Texture>(strVal);
                    if (tex == null)
                        throw new ArgumentException($"Texture not found at: {strVal}. {name} was not changed.");
                    var wanted = shader.GetPropertyTextureDimension(index);
                    if (wanted != TextureDimension.Any && tex.dimension != wanted)
                        throw new ArgumentException($"{name} needs a texture of type {wanted}, but {strVal} is {tex.dimension}. It was not changed.");
                    mat.SetTexture(name, tex);
                }
                else if (number)
                {
                    if (type == ShaderPropertyType.Int)
                    {
                        // Not through a float, which can't hold every whole number.
                        int whole;
                        if (value is bool flag) whole = flag ? 1 : 0;
                        else if (!int.TryParse(strVal, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out whole))
                            throw new ArgumentException($"{name} needs a whole number, not '{strVal}'; it was not changed.");
                        mat.SetInteger(name, whole);
                        continue;
                    }
                    float f;
                    if (value is bool on) f = on ? 1 : 0;
                    else if (!float.TryParse(strVal, NumberStyles.Float, CultureInfo.InvariantCulture, out f))
                        throw new ArgumentException($"{name} needs a number, not '{strVal}'; it was not changed.");
                    mat.SetFloat(name, f);
                }
                else if (type == ShaderPropertyType.Color) mat.SetColor(name, TypeParser.ParseColor(strVal));
                else mat.SetVector(name, TypeParser.ParseVector4(strVal));
            }
            return names;
        }

        /// <summary>
        /// What the Inspector does after a change: a shader has more than its values, and for example
        /// ignores the emission color until a keyword is on. Gives a warning when a value did not stay.
        /// </summary>
        private static string ApplyShaderRules(Material mat, List<object> changed)
        {
            if (changed.Count == 0) return null;
            if (changed.Contains("_EmissionColor") && mat.GetColor("_EmissionColor").maxColorComponent > 0 &&
                mat.shader.keywordSpace.FindKeyword("_EMISSION").isValid)
            {
                // The check box "Emission" of the Inspector.
                if ((mat.globalIlluminationFlags & MaterialGlobalIlluminationFlags.EmissiveIsBlack) != 0)
                    mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive;
                mat.EnableKeyword("_EMISSION");
            }

            var numbers = changed.Cast<string>().Distinct().Where(name =>
            {
                var type = mat.shader.GetPropertyType(mat.shader.FindPropertyIndex(name));
                return type == ShaderPropertyType.Float || type == ShaderPropertyType.Range;
            }).ToDictionary(name => name, name => mat.GetFloat(name));

            MaterialEditor.ApplyMaterialPropertyDrawers(mat); // [Toggle] and the like
            var editor = Editor.CreateEditor(mat, typeof(MaterialEditor)) as MaterialEditor;
            try { editor?.customShaderGUI?.ValidateMaterial(mat); }
            catch (Exception ex) { Debug.LogWarning($"[MCP] {mat.shader.name} could not update its keywords: {ex.Message}"); }
            finally { UnityEngine.Object.DestroyImmediate(editor); }

            var reset = numbers.Where(n => mat.GetFloat(n.Key) != n.Value).Select(n => $"{n.Key} is {mat.GetFloat(n.Key).ToString(CultureInfo.InvariantCulture)}").ToList();
            return reset.Count == 0 ? null : $"The shader works this out from its other settings, so the given value did not stay: {string.Join(", ", reset)}. " +
                "Change the setting it follows (such as _Surface and _Blend in URP, or _Mode in Standard).";
        }

        private static string GetUnlitShaderTemplate(string name)
        {
            return "Shader \"Custom/" + name + "\"\n{\n    Properties\n    {\n        _MainTex (\"Texture\", 2D) = \"white\" {}\n        _Color (\"Color\", Color) = (1,1,1,1)\n    }\n    SubShader\n    {\n        Tags { \"RenderType\"=\"Opaque\" }\n        LOD 100\n\n        Pass\n        {\n            CGPROGRAM\n            #pragma vertex vert\n            #pragma fragment frag\n            #include \"UnityCG.cginc\"\n\n            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; };\n            struct v2f { float2 uv : TEXCOORD0; float4 vertex : SV_POSITION; };\n\n            sampler2D _MainTex;\n            float4 _MainTex_ST;\n            fixed4 _Color;\n\n            v2f vert (appdata v)\n            {\n                v2f o;\n                o.vertex = UnityObjectToClipPos(v.vertex);\n                o.uv = TRANSFORM_TEX(v.uv, _MainTex);\n                return o;\n            }\n\n            fixed4 frag (v2f i) : SV_Target\n            {\n                return tex2D(_MainTex, i.uv) * _Color;\n            }\n            ENDCG\n        }\n    }\n}";
        }

        private static string GetSurfaceShaderTemplate(string name)
        {
            return "Shader \"Custom/" + name + "\"\n{\n    Properties\n    {\n        _Color (\"Color\", Color) = (1,1,1,1)\n        _MainTex (\"Albedo (RGB)\", 2D) = \"white\" {}\n        _Glossiness (\"Smoothness\", Range(0,1)) = 0.5\n        _Metallic (\"Metallic\", Range(0,1)) = 0.0\n    }\n    SubShader\n    {\n        Tags { \"RenderType\"=\"Opaque\" }\n        LOD 200\n\n        CGPROGRAM\n        #pragma surface surf Standard fullforwardshadows\n        #pragma target 3.0\n\n        sampler2D _MainTex;\n        half _Glossiness;\n        half _Metallic;\n        fixed4 _Color;\n\n        struct Input { float2 uv_MainTex; };\n\n        void surf (Input IN, inout SurfaceOutputStandard o)\n        {\n            fixed4 c = tex2D(_MainTex, IN.uv_MainTex) * _Color;\n            o.Albedo = c.rgb;\n            o.Metallic = _Metallic;\n            o.Smoothness = _Glossiness;\n            o.Alpha = c.a;\n        }\n        ENDCG\n    }\n    FallBack \"Diffuse\"\n}";
        }
    }
}
