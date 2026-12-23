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

            if (!path.EndsWith(".mat"))
                path += ".mat";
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
            try
            {
                if (props != null)
                    foreach (var kvp in props)
                        applied.AddRange(ApplyMaterialProperty(mat, kvp.Key, kvp.Value));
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
                AssetDatabase.Refresh();
            }

            AssetDatabase.CreateAsset(mat, path);
            AssetDatabase.SaveAssets();

            return new Dictionary<string, object>
            {
                { "success", true },
                { "path", path },
                { "shader", shaderName },
                { "propertiesSet", applied },
                { "shaderSubstituted", !string.IsNullOrEmpty(requested) && requested != shaderName }
            };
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
            EditorUtility.SetDirty(mat);
            AssetDatabase.SaveAssets();

            var result = (Dictionary<string, object>)Success($"Set {string.Join(" and ", applied)} on {mat.name}");
            result["propertiesSet"] = applied;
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

            RecordUndo(renderer, "Assign Material");

            var mats = renderer.sharedMaterials;
            if (slot < 0 || slot >= mats.Length)
            {
                var newMats = new Material[slot + 1];
                Array.Copy(mats, newMats, mats.Length);
                mats = newMats;
            }
            mats[slot] = mat;
            renderer.sharedMaterials = mats;

            return Success($"Assigned {mat.name} to {go.name} slot {slot}");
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

            if (!path.EndsWith(".shader"))
                path += ".shader";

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
                    default:
                        content = GetUnlitShaderTemplate(shaderName);
                        break;
                }
            }
            RefuseOverwrite(p, path, content);

            var dir = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !System.IO.Directory.Exists(dir))
                System.IO.Directory.CreateDirectory(dir);

            System.IO.File.WriteAllText(path, content);
            AssetDatabase.Refresh();

            return new Dictionary<string, object>
            {
                { "success", true },
                { "path", path },
                { "type", type }
            };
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
                throw new ArgumentException($"Shader '{shader.name}' has no property '{property}'; nothing was changed. See get_material_properties for the names.");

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
