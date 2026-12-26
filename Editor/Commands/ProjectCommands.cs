using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcpPro
{
    public class ProjectCommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            router.Register("get_project_info", GetProjectInfo);
            router.Register("get_project_settings", GetProjectSettings);
            router.Register("get_asset_tree", GetAssetTree);
            router.Register("search_assets", SearchAssets);
            router.Register("search_in_files", SearchInFiles);
            router.Register("set_project_setting", SetProjectSetting);
            router.Register("get_resource_preview", GetResourcePreview);
        }

        private static object GetProjectInfo(Dictionary<string, object> p)
        {
            return new Dictionary<string, object>
            {
                { "project_name", Application.productName },
                { "company_name", Application.companyName },
                { "unity_version", Application.unityVersion },
                { "platform", EditorUserBuildSettings.activeBuildTarget.ToString() },
                { "scripting_backend", PlayerSettings.GetScriptingBackend(UnityEditor.Build.NamedBuildTarget.FromBuildTargetGroup(EditorUserBuildSettings.selectedBuildTargetGroup)).ToString() },
                { "color_space", PlayerSettings.colorSpace.ToString() },
                { "render_pipeline", UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline != null
                    ? UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline.GetType().Name
                    : "Built-in" },
                { "project_path", ProjectRoot },
                { "is_playing", EditorApplication.isPlaying }
            };
        }

        private static object GetProjectSettings(Dictionary<string, object> p)
        {
            string category = GetStringParam(p, "category", "player");
            string key = GetStringParam(p, "key");

            switch (category.ToLower())
            {
                case "player":
                    var playerSettings = new Dictionary<string, object>
                    {
                        { "companyName", PlayerSettings.companyName },
                        { "productName", PlayerSettings.productName },
                        { "bundleVersion", PlayerSettings.bundleVersion },
                        { "defaultScreenWidth", PlayerSettings.defaultScreenWidth },
                        { "defaultScreenHeight", PlayerSettings.defaultScreenHeight },
                        { "fullscreenMode", PlayerSettings.fullScreenMode.ToString() },
                        { "runInBackground", PlayerSettings.runInBackground },
                        { "colorSpace", PlayerSettings.colorSpace.ToString() },
                        { "apiCompatibilityLevel", PlayerSettings.GetApiCompatibilityLevel(UnityEditor.Build.NamedBuildTarget.FromBuildTargetGroup(EditorUserBuildSettings.selectedBuildTargetGroup)).ToString() }
                    };
                    if (key != null && playerSettings.ContainsKey(key))
                        return new Dictionary<string, object> { { key, playerSettings[key] } };
                    return playerSettings;

#pragma warning disable CS0618 // Obsolete in Unity 7 (Built-in Render Pipeline settings), still functional
                case "quality":
                    return new Dictionary<string, object>
                    {
                        { "currentLevel", QualitySettings.GetQualityLevel() },
                        { "names", QualitySettings.names },
                        { "vSyncCount", QualitySettings.vSyncCount },
                        { "antiAliasing", QualitySettings.antiAliasing },
                        { "shadowDistance", QualitySettings.shadowDistance },
                        { "shadowResolution", QualitySettings.shadowResolution.ToString() }
                    };
#pragma warning restore CS0618

                case "physics":
                    return new Dictionary<string, object>
                    {
                        { "gravity", $"{Physics.gravity.x},{Physics.gravity.y},{Physics.gravity.z}" },
                        { "defaultSolverIterations", Physics.defaultSolverIterations },
                        { "defaultContactOffset", Physics.defaultContactOffset },
                        { "bounceThreshold", Physics.bounceThreshold }
                    };

                case "time":
                    return new Dictionary<string, object>
                    {
                        { "fixedDeltaTime", Time.fixedDeltaTime },
                        { "maximumDeltaTime", Time.maximumDeltaTime },
                        { "timeScale", Time.timeScale },
                        { "maximumParticleDeltaTime", Time.maximumParticleDeltaTime }
                    };

                case "audio":
                    return new Dictionary<string, object>
                    {
                        { "spatializerPlugin", AudioSettings.GetSpatializerPluginName() },
                        { "sampleRate", AudioSettings.outputSampleRate },
                        { "speakerMode", AudioSettings.speakerMode.ToString() }
                    };

                default:
                    throw new System.ArgumentException($"Unknown settings category: {category}. Use: player, quality, physics, time, audio");
            }
        }

        // Accept "", "Assets", "Assets/Foo" and "Foo" (relative to Assets). Before, "Assets"
        // and "Assets/Foo" resolved to Assets/Assets/... and failed with "Directory not found".
        private static string ResolveAssetsDir(string relativePath)
        {
            string rel = (relativePath ?? "").Replace('\\', '/').Trim('/');
            if (rel.Equals("Assets", StringComparison.OrdinalIgnoreCase))
                rel = "";
            else if (rel.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                rel = rel.Substring("Assets/".Length);
            return string.IsNullOrEmpty(rel) ? Application.dataPath : Path.Combine(Application.dataPath, rel);
        }

        private static object GetAssetTree(Dictionary<string, object> p)
        {
            string relativePath = GetStringParam(p, "path", "");
            string filter = GetStringParam(p, "filter");
            int maxDepth = GetIntParam(p, "max_depth", 10);

            string rootPath = ResolveAssetsDir(relativePath);

            if (!Directory.Exists(rootPath))
                throw new System.ArgumentException($"Directory not found: {relativePath}");

            return BuildDirectoryTree(rootPath, filter, maxDepth, 0);
        }

        private static Dictionary<string, object> BuildDirectoryTree(string path, string filter, int maxDepth, int currentDepth)
        {
            var info = new DirectoryInfo(path);
            var result = new Dictionary<string, object>
            {
                { "name", info.Name },
                { "type", "directory" }
            };

            if (currentDepth >= maxDepth)
                return result;

            var children = new List<object>();

            // Add subdirectories
            foreach (var dir in info.GetDirectories())
            {
                if (dir.Name.StartsWith(".")) continue;
                children.Add(BuildDirectoryTree(dir.FullName, filter, maxDepth, currentDepth + 1));
            }

            // Add files
            var files = string.IsNullOrEmpty(filter)
                ? info.GetFiles()
                : info.GetFiles(filter);

            foreach (var file in files)
            {
                if (file.Extension == ".meta") continue;
                children.Add(new Dictionary<string, object>
                {
                    { "name", file.Name },
                    { "type", "file" },
                    { "size", file.Length }
                });
            }

            result["children"] = children;
            return result;
        }

        private static object SearchAssets(Dictionary<string, object> p)
        {
            string query = GetStringParam(p, "query");
            string searchPath = GetStringParam(p, "path", "Assets");
            int maxResults = GetIntParam(p, "max_results", 50);

            if (string.IsNullOrEmpty(query))
                throw new System.ArgumentException("Search query cannot be empty");

            var guids = AssetDatabase.FindAssets(query, new[] { searchPath });
            var results = new List<object>();
            int count = 0;

            foreach (var guid in guids)
            {
                if (count >= maxResults) break;

                string assetPath = AssetDatabase.GUIDToAssetPath(guid);
                var assetType = AssetDatabase.GetMainAssetTypeAtPath(assetPath);

                results.Add(new Dictionary<string, object>
                {
                    { "path", assetPath },
                    { "type", assetType?.Name ?? "Unknown" },
                    { "guid", guid }
                });
                count++;
            }

            return new Dictionary<string, object>
            {
                { "query", query },
                { "count", results.Count },
                { "total", guids.Length },
                { "results", results }
            };
        }
        private static object SearchInFiles(Dictionary<string, object> p)
        {
            string query = GetStringParam(p, "query");
            string relativePath = GetStringParam(p, "path", "");
            bool useRegex = GetBoolParam(p, "regex");
            int maxResults = GetIntParam(p, "max_results", 50);

            if (string.IsNullOrEmpty(query))
                throw new System.ArgumentException("query is required");

            string[] defaultExtensions = { ".cs", ".json", ".xml", ".yaml", ".txt", ".shader" };
            // "cs", ".cs" and "*.cs" are the same
            var extensionsList = (GetStringListParam(p, "extensions") ?? defaultExtensions)
                .Select(e => "." + e.Trim().TrimStart('*').TrimStart('.').ToLowerInvariant()).ToArray();

            string rootPath = ResolveAssetsDir(relativePath);

            if (!Directory.Exists(rootPath))
                throw new System.ArgumentException($"Directory not found: {relativePath}");

            var results = new List<object>();
            System.Text.RegularExpressions.Regex regex = null;
            if (useRegex)
                regex = new System.Text.RegularExpressions.Regex(query, System.Text.RegularExpressions.RegexOptions.IgnoreCase);

            var unread = new List<string>();
            int searched = 0;
            SearchFilesRecursive(rootPath, query, regex, extensionsList, results, maxResults, unread, ref searched);

            var answer = new Dictionary<string, object>
            {
                { "query", query },
                { "count", results.Count },
                { "capped", results.Count >= maxResults },
                { "filesSearched", searched },
                { "results", results }
            };
            if (unread.Count > 0) answer["unreadFiles"] = unread;
            if (searched == 0 && unread.Count > 0) answer["warning"] = $"None of the {unread.Count} files with the extension {string.Join(", ", extensionsList)} could be read, so nothing was searched.";
            else if (searched == 0) answer["warning"] = $"No file with the extension {string.Join(", ", extensionsList)} is in {(string.IsNullOrEmpty(relativePath) ? "Assets" : relativePath)}, so nothing was searched.";
            return answer;
        }

        private static void SearchFilesRecursive(string dir, string query,
            System.Text.RegularExpressions.Regex regex, string[] extensions,
            List<object> results, int maxResults, List<string> unread, ref int searched)
        {
            if (results.Count >= maxResults) return;

            foreach (var file in Directory.GetFiles(dir))
            {
                if (results.Count >= maxResults) break;

                string ext = Path.GetExtension(file).ToLower();
                bool extMatch = false;
                foreach (var e in extensions)
                {
                    if (ext == e)
                    {
                        extMatch = true;
                        break;
                    }
                }
                if (!extMatch) continue;

                try
                {
                    string content = ScriptCommands.ReadText(file, out _);
                    searched++;
                    string[] lines = content.Split('\n');

                    for (int i = 0; i < lines.Length; i++)
                    {
                        if (results.Count >= maxResults) break;

                        bool match;
                        if (regex != null)
                            match = regex.IsMatch(lines[i]);
                        else
                            match = lines[i].IndexOf(query, System.StringComparison.OrdinalIgnoreCase) >= 0;

                        if (match)
                        {
                            string relativFilePath = file.Replace(Application.dataPath, "Assets").Replace('\\', '/');
                            results.Add(new Dictionary<string, object>
                            {
                                { "file", relativFilePath },
                                { "line", i + 1 },
                                { "content", lines[i].Trim() }
                            });
                        }
                    }
                }
                catch (System.Exception ex) when (ex is IOException || ex is System.UnauthorizedAccessException || ex is System.InvalidOperationException)
                {
                    unread.Add(file.Replace('\\', '/').Replace(Application.dataPath, "Assets"));
                }
            }

            foreach (var subDir in Directory.GetDirectories(dir))
            {
                if (results.Count >= maxResults) break;
                if (Path.GetFileName(subDir).StartsWith(".")) continue;
                SearchFilesRecursive(subDir, query, regex, extensions, results, maxResults, unread, ref searched);
            }
        }

        private static object SetProjectSetting(Dictionary<string, object> p)
        {
            ThrowIfPlaying("set_project_setting");
            string category = GetStringParam(p, "category");
            string key = GetStringParam(p, "key");
            object value = p.ContainsKey("value") ? p["value"] : null;

            if (string.IsNullOrEmpty(category))
                throw new System.ArgumentException("category is required");
            if (string.IsNullOrEmpty(key))
                throw new System.ArgumentException("key is required");
            if (value == null)
                throw new System.ArgumentException("value is required; pass an empty text to clear a name");

            string strVal = value.ToString();

            switch (category.ToLower())
            {
                case "player":
                    switch (key.ToLower())
                    {
                        case "companyname": PlayerSettings.companyName = strVal; break;
                        case "productname": PlayerSettings.productName = strVal; break;
                        case "bundleversion": PlayerSettings.bundleVersion = strVal; break;
                        case "defaultscreenwidth": PlayerSettings.defaultScreenWidth = int.Parse(strVal); break;
                        case "defaultscreenheight": PlayerSettings.defaultScreenHeight = int.Parse(strVal); break;
                        case "runinbackground": PlayerSettings.runInBackground = bool.Parse(strVal); break;
                        default: throw new System.ArgumentException($"Unknown player setting: {key}");
                    }
                    break;

                case "quality":
                    switch (key.ToLower())
                    {
                        case "vsynccount": QualitySettings.vSyncCount = int.Parse(strVal); break;
                        case "antialiasing": QualitySettings.antiAliasing = int.Parse(strVal); break;
#pragma warning disable CS0618 // Obsolete in Unity 7 (Built-in Render Pipeline settings), still functional
                        case "shadowdistance": QualitySettings.shadowDistance = float.Parse(strVal); break;
#pragma warning restore CS0618
                        default: throw new System.ArgumentException($"Unknown quality setting: {key}");
                    }
                    break;

                case "physics":
                    switch (key.ToLower())
                    {
                        case "gravity":
                            Physics.gravity = TypeParser.ParseVector3(strVal);
                            break;
                        case "defaultsolveriterations":
                            Physics.defaultSolverIterations = int.Parse(strVal);
                            break;
                        default: throw new System.ArgumentException($"Unknown physics setting: {key}");
                    }
                    break;

                case "time":
                    switch (key.ToLower())
                    {
                        case "fixeddeltatime": Time.fixedDeltaTime = float.Parse(strVal); break;
                        case "timescale": Time.timeScale = float.Parse(strVal); break;
                        case "maximumdeltatime": Time.maximumDeltaTime = float.Parse(strVal); break;
                        default: throw new System.ArgumentException($"Unknown time setting: {key}");
                    }
                    break;

                default:
                    throw new System.ArgumentException($"Unknown category: {category}. Use: player, quality, physics, time");
            }

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "category", category },
                { "key", key },
                { "value", strVal },
                { "message", $"Set {category}.{key} = {strVal}" }
            };
            if (category.ToLower() == "quality")
            {
                string level = QualitySettings.names[QualitySettings.GetQualityLevel()];
                result["quality_level"] = level;
                var notes = new List<string>();
                if (QualitySettings.names.Length > 1)
                    notes.Add($"Only the current quality level '{level}' was changed. Platforms that start with another level don't get this.");
                var pipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
                if (pipeline != null && key.ToLower() != "vsynccount")
                    notes.Add($"The render pipeline does not look at this value but at its own asset ({pipeline.name}); use set_render_pipeline_settings.");
                if (notes.Count > 0) result["warning"] = string.Join(" ", notes);
            }
            return result;
        }

        private static object GetResourcePreview(Dictionary<string, object> p)
        {
            string path = GetStringParam(p, "path");
            int width = GetIntParam(p, "width", 128);
            int height = GetIntParam(p, "height", 128);

            if (string.IsNullOrEmpty(path))
                throw new System.ArgumentException("path is required");

            var asset = AssetDatabase.LoadMainAssetAtPath(path);
            if (asset == null)
                throw new System.ArgumentException($"Asset not found: {path}");

            var preview = AssetPreview.GetAssetPreview(asset);

            // AssetPreview can be null if preview hasn't been generated yet
            int retries = 10;
            while (preview == null && retries > 0)
            {
                AssetPreview.SetPreviewTextureCacheSize(256);
                System.Threading.Thread.Sleep(100);
                preview = AssetPreview.GetAssetPreview(asset);
                retries--;
            }

            bool iconOnly = preview == null;
            if (preview == null)
            {
                // Fallback: try mini thumbnail
                preview = AssetPreview.GetMiniThumbnail(asset);
            }

            if (preview == null)
            {
                return new Dictionary<string, object>
                {
                    { "success", false },
                    { "path", path },
                    { "message", "Preview not available for this asset" }
                };
            }

            // Resize if needed
            var resized = new Texture2D(width, height, TextureFormat.RGBA32, false);
            var rt = RenderTexture.GetTemporary(width, height);
            Graphics.Blit(preview, rt);
            RenderTexture.active = rt;
            resized.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            resized.Apply();
            RenderTexture.active = null;
            RenderTexture.ReleaseTemporary(rt);

            byte[] png = resized.EncodeToPNG();
            string base64 = System.Convert.ToBase64String(png);

            UnityEngine.Object.DestroyImmediate(resized);

            var result = new Dictionary<string, object>
            {
                { "image", base64 },
                { "path", path },
                { "assetType", asset.GetType().Name },
                { "width", width },
                { "height", height }
            };
            if (iconOnly)
                result["warning"] = $"This is only the icon of the type {asset.GetType().Name}, not a picture of the asset. Unity makes previews in the background: " +
                    "call again in a few seconds. Some types never get one.";
            return result;
        }
    }
}
