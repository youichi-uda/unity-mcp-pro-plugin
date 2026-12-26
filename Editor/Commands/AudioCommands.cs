using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Audio;

namespace UnityMcpPro
{
    public class AudioCommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            router.Register("add_audio_source", AddAudioSource);
            router.Register("get_audio_clips", GetAudioClips);
            router.Register("get_audio_mixer_info", GetAudioMixerInfo);
            router.Register("set_audio_mixer_param", SetAudioMixerParam);
            router.Register("add_audio_listener", AddAudioListener);
        }

        private static object AddAudioSource(Dictionary<string, object> p)
        {
            string goPath = GetStringParam(p, "game_object_path");
            string clipPath = GetStringParam(p, "clip_path");
            bool playOnAwake = GetBoolParam(p, "play_on_awake");
            bool loop = GetBoolParam(p, "loop");
            float volume = GetFloatParam(p, "volume", 1f);
            float spatialBlend = GetFloatParam(p, "spatial_blend", 0f);

            if (string.IsNullOrEmpty(goPath))
                throw new ArgumentException("game_object_path is required");

            var go = FindGameObject(goPath);
            var source = Undo.AddComponent<AudioSource>(go);

            source.playOnAwake = playOnAwake;
            source.loop = loop;
            source.volume = volume;
            source.spatialBlend = spatialBlend;

            if (!string.IsNullOrEmpty(clipPath))
            {
                var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(clipPath);
                if (clip != null)
                    source.clip = clip;
            }

            return new Dictionary<string, object>
            {
                { "success", true },
                { "gameObject", go.name },
                { "clip", source.clip != null ? source.clip.name : "none" },
                { "volume", source.volume }
            };
        }

        private static object GetAudioClips(Dictionary<string, object> p)
        {
            string searchPath = GetStringParam(p, "path", "Assets");

            var guids = AssetDatabase.FindAssets("t:AudioClip", new[] { searchPath });
            var clips = new List<object>();

            foreach (var guid in guids)
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(path);
                if (clip != null)
                {
                    clips.Add(new Dictionary<string, object>
                    {
                        { "name", clip.name },
                        { "path", path },
                        { "length", clip.length },
                        { "channels", clip.channels },
                        { "frequency", clip.frequency },
                        { "samples", clip.samples }
                    });
                }
            }

            return new Dictionary<string, object>
            {
                { "count", clips.Count },
                { "clips", clips }
            };
        }

        private static object GetAudioMixerInfo(Dictionary<string, object> p)
        {
            string mixerPath = GetStringParam(p, "mixer_path");
            if (string.IsNullOrEmpty(mixerPath))
                throw new ArgumentException("mixer_path is required");

            var mixer = AssetDatabase.LoadAssetAtPath<AudioMixer>(mixerPath);
            if (mixer == null)
                throw new ArgumentException($"AudioMixer not found at: {mixerPath}");

            var groups = mixer.FindMatchingGroups("");
            var groupList = new List<object>();

            foreach (var group in groups)
            {
                groupList.Add(new Dictionary<string, object>
                {
                    { "name", group.name }
                });
            }

            return new Dictionary<string, object>
            {
                { "name", mixer.name },
                { "groups", groupList }
            };
        }

        private static object SetAudioMixerParam(Dictionary<string, object> p)
        {
            string mixerPath = GetStringParam(p, "mixer_path");
            string parameter = GetStringParam(p, "parameter");
            float value = GetFloatParam(p, "value");

            if (string.IsNullOrEmpty(mixerPath))
                throw new ArgumentException("mixer_path is required");
            if (string.IsNullOrEmpty(parameter))
                throw new ArgumentException("parameter is required");

            var mixer = AssetDatabase.LoadAssetAtPath<AudioMixer>(mixerPath);
            if (mixer == null)
                throw new ArgumentException($"AudioMixer not found at: {mixerPath}");

            if (!EditorApplication.isPlaying)
            {
                // SetFloat only works on the running mixer. What the game starts with is in the snapshot.
                SetSnapshotValue(mixer, parameter, value);
                return Success($"Set {parameter} to {value} on {mixer.name}, in its start snapshot '{StartSnapshot(mixer).name}'");
            }

            bool set = mixer.SetFloat(parameter, value);
            if (!set)
                throw new ArgumentException($"Parameter '{parameter}' not found or not exposed on mixer");

            return Success($"Set {parameter} to {value} on {mixer.name} until Play Mode ends. To keep it, call this again after stop_scene.");
        }

        private static AudioMixerSnapshot StartSnapshot(AudioMixer mixer) => Member.Get(mixer, "startSnapshot") as AudioMixerSnapshot;

        private static void SetSnapshotValue(AudioMixer mixer, string parameter, float value)
        {
            var snapshot = StartSnapshot(mixer);
            var exposed = Member.Get(mixer, "exposedParameters") as IEnumerable;
            if (snapshot == null || exposed == null)
                throw new InvalidOperationException("This version of Unity is not supported for saving a mixer value. Set it in Play Mode, or in the Audio Mixer window.");

            var names = new List<string>();
            foreach (var entry in exposed)
            {
                string name = (string)Member.Get(entry, "name");
                names.Add(name);
                if (name != parameter) continue;
                var guid = Member.Get(entry, "guid");
                var setValue = snapshot.GetType().GetMethod("SetValue", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { guid.GetType(), typeof(float) }, null);
                if (setValue == null)
                    throw new InvalidOperationException("This version of Unity is not supported for saving a mixer value. Set it in Play Mode, or in the Audio Mixer window.");
                RecordUndo(snapshot, "Set Audio Mixer Parameter");
                setValue.Invoke(snapshot, new[] { guid, value });
                EditorUtility.SetDirty(snapshot);
                EditorUtility.SetDirty(mixer);
                AssetDatabase.SaveAssets();
                return;
            }
            throw new ArgumentException($"Parameter '{parameter}' not found or not exposed on mixer. " +
                (names.Count > 0 ? $"Exposed: {string.Join(", ", names)}." : "It exposes none: right-click a value in the Audio Mixer window and choose Expose."));
        }

        private static object AddAudioListener(Dictionary<string, object> p)
        {
            string goPath = GetStringParam(p, "game_object_path");
            if (string.IsNullOrEmpty(goPath))
                throw new ArgumentException("game_object_path is required");

            var go = FindGameObject(goPath);

            // Check for existing listeners
            var existing = FindObjectsByTypeCompat<AudioListener>();
            if (existing.Length > 0)
            {
                var warnings = new List<string>();
                foreach (var listener in existing)
                {
                    if (listener.gameObject != go && listener.isActiveAndEnabled)
                        warnings.Add(GetGameObjectPath(listener.gameObject));
                }

                if (warnings.Count > 0)
                {
                    return new Dictionary<string, object>
                    {
                        { "success", go.GetComponent<AudioListener>() != null },
                        { "gameObject", go.name },
                        { "added", false },
                        { "hasListener", go.GetComponent<AudioListener>() != null },
                        { "warning", (go.GetComponent<AudioListener>() != null ? $"{go.name} has an AudioListener, and so has " : "No AudioListener was added, because there is already one on ") +
                            string.Join(", ", warnings) + $". A scene works with exactly one. To hear from {go.name}, remove the other one first." }
                    };
                }
            }

            bool added = go.GetComponent<AudioListener>() == null;
            if (added) Undo.AddComponent<AudioListener>(go);

            return new Dictionary<string, object>
            {
                { "success", true },
                { "added", added },
                { "gameObject", go.name }
            };
        }
    }
}
