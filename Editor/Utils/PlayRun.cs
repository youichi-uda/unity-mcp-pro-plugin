using System;
using System.Collections.Generic;
using UnityEditor;

namespace UnityMcpPro
{
    /// <summary>
    /// A run that needs Play Mode. On the way into it Unity normally reloads all scripts, and
    /// everything static is gone, so what was asked for and what came out are kept in SessionState.
    /// </summary>
    public static class PlayRun
    {
        private static readonly Dictionary<string, Action<Dictionary<string, object>>> Starters =
            new Dictionary<string, Action<Dictionary<string, object>>>
            {
                { "playthrough", PlaythroughCommands.Begin },
                { "benchmark", BenchmarkCommands.Begin }
            };

        // Lost with a script reload, unlike the state: "running" without it means the run was cut off.
        private static string _live;

        private static string Key(string kind) => "UnityMcpPro.PlayRun." + kind;

        [InitializeOnLoadMethod]
        private static void Hook() => EditorApplication.playModeStateChanged += change =>
        {
            if (change == PlayModeStateChange.EnteredEditMode) DropUnstarted();
            if (change != PlayModeStateChange.EnteredPlayMode) return;
            foreach (var kind in Starters.Keys)
                if (Read(kind) is Dictionary<string, object> run && (string)run["state"] == "starting")
                    Begin(kind, run["params"] as Dictionary<string, object>);
        };

        /// <summary>Starts now in Play Mode, else as soon as Unity is in it.</summary>
        public static void Start(string kind, Dictionary<string, object> parameters)
        {
            foreach (var other in Starters.Keys)
            {
                string state = State(other, out _);
                if (state == "starting" || state == "running")
                    throw new InvalidOperationException($"A {other} is already {state}; nothing was started. Wait until it has finished.");
            }

            if (EditorApplication.isPlaying) { Begin(kind, parameters); return; }

            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
                throw new InvalidOperationException("Scripts are compiling or assets are importing, so Play Mode can't start yet. Try again in a moment.");
            if (EditorUtility.scriptCompilationFailed)
                throw new InvalidOperationException("Play Mode can't start while scripts have compile errors. See get_compilation_errors.");
            Write(kind, "starting", "params", parameters);
            EditorApplication.isPlaying = true;
            // Is lost with the reload when Unity does enter Play Mode.
            EditorApplication.delayCall += () => { if (!EditorApplication.isPlayingOrWillChangePlaymode) DropUnstarted(); };
        }

        /// <summary>Otherwise the run would start when the user presses Play some time later.</summary>
        private static void DropUnstarted()
        {
            foreach (var kind in Starters.Keys)
                if (Read(kind) is Dictionary<string, object> run && (string)run["state"] == "starting")
                    Write(kind, "not_started", "params", null);
        }

        private static void Begin(string kind, Dictionary<string, object> parameters)
        {
            _live = kind;
            Write(kind, "running", "params", parameters);
            Starters[kind](parameters ?? new Dictionary<string, object>());
        }

        public static void Finish(string kind, Dictionary<string, object> results)
        {
            _live = null;
            Write(kind, "finished", "results", results);
        }

        /// <summary>"none", "starting", "not_started", "running", "cut_off" or "finished" (with its results).</summary>
        public static string State(string kind, out Dictionary<string, object> results)
        {
            results = null;
            var run = Read(kind);
            if (run == null) return "none";
            string state = (string)run["state"];
            if (state == "finished") results = run["results"] as Dictionary<string, object>;
            if (state == "starting" && !EditorApplication.isPlayingOrWillChangePlaymode) return "not_started";
            if (state == "running" && _live != kind) return "cut_off";
            return state;
        }

        /// <summary>What to tell about a run without results.</summary>
        public static string Explain(string kind, string state)
        {
            switch (state)
            {
                case "starting": return $"The {kind} starts as soon as Unity is in Play Mode. Ask again in a moment.";
                case "not_started": return $"The {kind} did not start, because Unity did not enter Play Mode. See the console.";
                case "running": return $"The {kind} is still running. Ask again when its time is over.";
                case "cut_off": return $"The {kind} was cut off, because Unity reloaded the scripts while it ran. Its results are lost; run it again.";
                default: return null;
            }
        }

        private static Dictionary<string, object> Read(string kind)
            => JsonHelper.Parse(SessionState.GetString(Key(kind), "")) as Dictionary<string, object>;

        private static void Write(string kind, string state, string name, Dictionary<string, object> value)
            => SessionState.SetString(Key(kind), JsonHelper.Serialize(new Dictionary<string, object> { { "state", state }, { name, value } }));
    }
}
