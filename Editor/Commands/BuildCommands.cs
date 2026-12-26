using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace UnityMcpPro
{
    public class BuildCommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            router.Register("get_build_settings", GetBuildSettings);
            router.Register("set_build_scenes", SetBuildScenes);
            router.Register("build_player", BuildPlayer);
            router.Register("get_scripting_defines", GetScriptingDefines);
            router.Register("set_scripting_defines", SetScriptingDefines);
        }

        private static object GetBuildSettings(Dictionary<string, object> p)
        {
            var scenes = EditorBuildSettings.scenes;
            var sceneList = new List<object>();
            foreach (var scene in scenes)
            {
                sceneList.Add(new Dictionary<string, object>
                {
                    { "path", scene.path },
                    { "enabled", scene.enabled },
                    { "guid", scene.guid.ToString() }
                });
            }

            return new Dictionary<string, object>
            {
                { "scenes", sceneList },
                { "activeBuildTarget", EditorUserBuildSettings.activeBuildTarget.ToString() },
                { "buildTargetGroup", EditorUserBuildSettings.selectedBuildTargetGroup.ToString() },
                { "development", EditorUserBuildSettings.development },
                { "connectProfiler", EditorUserBuildSettings.connectProfiler }
            };
        }

        private static object SetBuildScenes(Dictionary<string, object> p)
        {
            ThrowIfPlaying("set_build_scenes");
            var scenePaths = GetStringListParam(p, "scenes");
            bool append = GetBoolParam(p, "append");

            if (scenePaths == null || scenePaths.Length == 0)
                throw new ArgumentException("scenes is required");

            var paths = scenePaths.Select(ScenePathOf).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var missing = paths.Where(s => AssetDatabase.LoadAssetAtPath<SceneAsset>(s) == null).ToList();
            if (missing.Count > 0)
                throw new ArgumentException($"Scene not found: {string.Join(", ", missing)}. The build settings were not changed.");

            var before = EditorBuildSettings.scenes;
            var scenes = append ? before.ToList() : new List<EditorBuildSettingsScene>();
            foreach (var path in paths)
            {
                // In the list twice, the scene would be built twice.
                var there = scenes.FirstOrDefault(s => s.path.Equals(path, StringComparison.OrdinalIgnoreCase));
                if (there != null) there.enabled = true;
                else scenes.Add(new EditorBuildSettingsScene(path, true));
            }
            EditorBuildSettings.scenes = scenes.ToArray();

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "sceneCount", scenes.Count },
                { "scenes", scenes.Select(s => s.path).ToList() }
            };
            var removed = before.Select(s => s.path).Where(old => !scenes.Any(s => s.path == old)).ToList();
            if (removed.Count > 0) result["removed"] = removed;
            return result;
        }

        private static string ScenePathOf(string path)
        {
            path = path.Trim().Replace('\\', '/');
            if (!path.StartsWith("Assets/") && !path.StartsWith("Packages/")) path = "Assets/" + path.TrimStart('/');
            return path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase) ? path : path + ".unity";
        }

        /// <summary>
        /// One name of the enum. TryParse also takes "7", and makes one other platform of "Standalone, Android".
        /// </summary>
        public static bool TryReadName<T>(string text, out T value) where T : struct
        {
            string name = Enum.GetNames(typeof(T)).FirstOrDefault(n => n.Equals(text.Trim(), StringComparison.OrdinalIgnoreCase));
            value = name == null ? default : (T)Enum.Parse(typeof(T), name);
            return name != null;
        }

        private static BuildTargetGroup ReadTargetGroup(Dictionary<string, object> p)
        {
            string name = GetStringParam(p, "target_group");
            if (string.IsNullOrEmpty(name)) return EditorUserBuildSettings.selectedBuildTargetGroup;
            if (TryReadName<BuildTargetGroup>(name, out var group) && group != BuildTargetGroup.Unknown) return group;
            throw new ArgumentException($"Unknown target_group: {name}. Use one of Standalone, Android, iOS, WebGL, ... (the group, not the build target)");
        }

        private static object BuildPlayer(Dictionary<string, object> p)
        {
            ThrowIfPlaying("build_player");
            string outputPath = GetStringParam(p, "output_path");
            string targetStr = GetStringParam(p, "target");
            bool development = GetBoolParam(p, "development");

            if (string.IsNullOrEmpty(outputPath))
                throw new ArgumentException("output_path is required");

            BuildTarget target = EditorUserBuildSettings.activeBuildTarget;
            if (!string.IsNullOrEmpty(targetStr))
            {
                if (TryReadName<BuildTarget>(targetStr, out var parsed))
                    target = parsed;
                else
                    throw new ArgumentException($"Unknown build target: {targetStr}. Use one name, such as StandaloneWindows64 or Android. Nothing was built.");
            }

            var scenes = EditorBuildSettings.scenes
                .Where(s => s.enabled)
                .Select(s => s.path)
                .ToArray();

            if (scenes.Length == 0)
                throw new Exception("No scenes in build settings. Use set_build_scenes first.");

            // A build takes the scenes from the disk, without what is not saved yet.
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
            {
                var open = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                if (open.isDirty && scenes.Contains(open.path))
                    throw new InvalidOperationException($"{open.path} has changes that are not saved, and the build would not contain them. Nothing was built. Save it with save_scene, then build again.");
            }

            BuildOptions options = BuildOptions.None;
            if (development)
                options |= BuildOptions.Development;

            string optionsStr = GetStringParam(p, "options");
            if (!string.IsNullOrEmpty(optionsStr))
            {
                foreach (var opt in optionsStr.Split(','))
                {
                    if (opt.Trim().Length == 0) continue;
                    if (!Enum.TryParse<BuildOptions>(opt.Trim(), true, out var parsedOpt))
                        throw new ArgumentException($"Unknown build option: {opt.Trim()}. Nothing was built.");
                    options |= parsedOpt;
                }
            }

            var report = BuildPipeline.BuildPlayer(scenes, outputPath, target, options);

            return new Dictionary<string, object>
            {
                { "success", report.summary.result == UnityEditor.Build.Reporting.BuildResult.Succeeded },
                { "result", report.summary.result.ToString() },
                { "outputPath", report.summary.outputPath },
                { "totalSize", report.summary.totalSize.ToString() },
                { "totalTime", report.summary.totalTime.TotalSeconds },
                { "totalErrors", report.summary.totalErrors },
                { "totalWarnings", report.summary.totalWarnings }
            };
        }

        private static object GetScriptingDefines(Dictionary<string, object> p)
        {
            BuildTargetGroup group = ReadTargetGroup(p);

            string defines = PlayerSettings.GetScriptingDefineSymbols(NamedBuildTarget.FromBuildTargetGroup(group));

            return new Dictionary<string, object>
            {
                { "targetGroup", group.ToString() },
                { "defines", defines.Split(';').Where(s => !string.IsNullOrEmpty(s)).ToArray() }
            };
        }

        private static object SetScriptingDefines(Dictionary<string, object> p)
        {
            ThrowIfPlaying("set_scripting_defines");
            var defines = GetStringListParam(p, "defines");
            bool append = GetBoolParam(p, "append");

            if (defines == null)
                throw new ArgumentException("defines is required");

            BuildTargetGroup group = ReadTargetGroup(p);
            string existing = PlayerSettings.GetScriptingDefineSymbols(NamedBuildTarget.FromBuildTargetGroup(group));

            string result;
            if (append)
            {
                var allDefines = existing.Split(';')
                    .Where(s => !string.IsNullOrEmpty(s))
                    .Concat(defines)
                    .Distinct()
                    .ToArray();
                result = string.Join(";", allDefines);
            }
            else
            {
                result = string.Join(";", defines);
            }

            PlayerSettings.SetScriptingDefineSymbols(NamedBuildTarget.FromBuildTargetGroup(group), result);

            return new Dictionary<string, object>
            {
                { "success", true },
                { "targetGroup", group.ToString() },
                { "defines", result },
                { "previous", existing }
            };
        }
    }
}
