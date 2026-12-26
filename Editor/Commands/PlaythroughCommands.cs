using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityMcpPro
{
    public class PlaythroughCommands : BaseCommand
    {
        // Static storage for last playthrough results
        private static List<object> _actionResults;
        private static List<Dictionary<string, object>> _capturedLogs;
        private static List<float> _frameTimes;
        private static List<string> _screenshotPaths;
        private static bool _isRunning;
        private static float _startTime;
        private static float _endTime;
        private static List<object> _scheduledActions;
        private static int _nextActionIndex;
        private static bool _captureLogs;
        private static bool _captureFps;

        // Continuous capture state
        private static bool _isContinuousCapture;
        private static float _captureInterval;
        private static bool _trackMemory;
        private static float _nextCaptureTime;
        private static List<Dictionary<string, object>> _captureSnapshots;
        private static List<Dictionary<string, object>> _captureLogs2;
        private static List<float> _captureFrameTimes;

        public static void Register(CommandRouter router)
        {
            router.Register("run_playthrough", RunPlaythrough);
            router.Register("create_playthrough_scenario", CreatePlaythroughScenario);
            router.Register("get_playthrough_results", GetPlaythroughResults);
            router.Register("capture_play_session", CapturePlaySession);
        }

        private static object RunPlaythrough(Dictionary<string, object> p)
        {
            float duration = GetFloatParam(p, "duration", 10f);
            if (duration <= 0) throw new ArgumentException("duration must be more than 0");
            var actions = new List<object>();
            if (p.TryGetValue("actions", out var given) && given is List<object> list)
                foreach (var item in list)
                {
                    // Everything is checked before the game starts, not in the middle of the run.
                    if (!(item is Dictionary<string, object> action)) throw new ArgumentException("Each action needs time and type");
                    string type = GetStringParam(action, "type");
                    string value = GetStringParam(action, "value", "");
                    float time = GetFloatParam(action, "time");
                    if (time > duration)
                        throw new ArgumentException($"The {type} action at {time}s is after the end of the run ({duration}s); nothing was started");
                    if (type == "key") InputCommands.CheckKey(value);
                    else if (type == "mouse_click") ClickPlace(value);
                    else if (type != "screenshot" && type != "wait")
                        throw new ArgumentException($"Unknown action type: {type}. Use: key, mouse_click, screenshot, wait");
                    actions.Add(action);
                }
            actions = actions.OrderBy(a => GetFloatParam((Dictionary<string, object>)a, "time")).ToList();

            bool logs = GetBoolParam(p, "capture_logs", true), fps = GetBoolParam(p, "capture_fps", true);
            PlayRun.Start("playthrough", new Dictionary<string, object>
                { { "duration", duration }, { "capture_logs", logs }, { "capture_fps", fps }, { "actions", actions } });

            return new Dictionary<string, object>
            {
                { "status", "started" },
                { "duration", duration },
                { "actionCount", actions.Count },
                { "captureLogs", logs },
                { "captureFps", fps },
                { "survives_reload", true },
                { "sends_input", true },
                { "message", $"Playthrough started for {duration}s with {actions.Count} scheduled actions. Read it with get_playthrough_results when the time is over." +
                    (actions.Any(a => GetStringParam((Dictionary<string, object>)a, "type") is string t && (t == "key" || t == "mouse_click"))
                        ? " The keys and clicks only reach the game while Unity is the active window; actionResults says which ones did." : "") }
            };
        }

        /// <summary>"x,y" in pixels of the game from the bottom left. Without them the click goes to where the pointer is.</summary>
        private static Dictionary<string, object> ClickPlace(string value)
        {
            var click = new Dictionary<string, object> { { "action", "click" } };
            if (string.IsNullOrWhiteSpace(value)) return click;
            var at = TypeParser.ParseVector2(value);
            click["x"] = at.x;
            click["y"] = at.y;
            return click;
        }

        /// <summary>Called by PlayRun in Play Mode.</summary>
        internal static void Begin(Dictionary<string, object> p)
        {
            float duration = GetFloatParam(p, "duration", 10f);
            _captureLogs = GetBoolParam(p, "capture_logs", true);
            _captureFps = GetBoolParam(p, "capture_fps", true);

            // Parse actions
            _scheduledActions = new List<object>();
            if (p.ContainsKey("actions") && p["actions"] is List<object> actionList)
            {
                _scheduledActions = actionList;
            }
            _nextActionIndex = 0;

            // Initialize collection
            _capturedLogs = new List<Dictionary<string, object>>();
            _frameTimes = new List<float>();
            _screenshotPaths = new List<string>();
            _actionResults = new List<object>();
            _isRunning = true;

            // Register log callback
            Application.logMessageReceived -= OnLogMessage;
            if (_captureLogs)
            {
                Application.logMessageReceived += OnLogMessage;
            }

            _startTime = (float)EditorApplication.timeSinceStartup;
            _endTime = _startTime + duration;

            // Register update callback
            EditorApplication.update -= PlaythroughUpdate;
            EditorApplication.update += PlaythroughUpdate;
        }

        private static void PlaythroughUpdate()
        {
            if (!_isRunning) return;

            float now = (float)EditorApplication.timeSinceStartup;
            float elapsed = now - _startTime;

            // Track frame time
            if (_captureFps && EditorApplication.isPlaying)
            {
                _frameTimes.Add(Time.unscaledDeltaTime);
            }

            // Execute scheduled actions
            while (EditorApplication.isPlaying && _nextActionIndex < _scheduledActions.Count)
            {
                var actionObj = _scheduledActions[_nextActionIndex] as Dictionary<string, object>;
                if (actionObj == null) { _nextActionIndex++; continue; }

                if (elapsed < GetFloatParam(actionObj, "time")) break;

                string actionType = GetStringParam(actionObj, "type", "");
                string actionValue = GetStringParam(actionObj, "value", "");
                var outcome = new Dictionary<string, object>
                    { { "time", Math.Round(elapsed, 2) }, { "type", actionType }, { "value", actionValue }, { "success", true } };
                _actionResults.Add(outcome);

                try
                {
                    switch (actionType)
                    {
                        case "key":
                            CopyWarning(InputCommands.SimulateKey(new Dictionary<string, object> { { "key", actionValue }, { "action", "tap" } }), outcome);
                            break;
                        case "screenshot":
                            string path = TakePlaythroughScreenshot(actionValue, elapsed);
                            _screenshotPaths.Add(path);
                            break;
                        case "mouse_click":
                            CopyWarning(InputCommands.SimulateMouse(ClickPlace(actionValue)), outcome);
                            break;
                        case "wait":
                            // No-op; time-based scheduling handles this
                            break;
                    }
                }
                catch (Exception ex)
                {
                    outcome["success"] = false;
                    outcome["error"] = ex.Message;
                }

                _nextActionIndex++;
            }

            // Check if playthrough is done
            if (now >= _endTime || !EditorApplication.isPlaying)
            {
                FinishPlaythrough(now < _endTime);
            }
        }

        private static void CopyWarning(object answer, Dictionary<string, object> outcome)
        {
            if (answer is Dictionary<string, object> a && a.TryGetValue("warning", out var warning)) outcome["warning"] = warning;
        }

        private static void FinishPlaythrough(bool early)
        {
            _isRunning = false;
            EditorApplication.update -= PlaythroughUpdate;

            if (_captureLogs)
            {
                Application.logMessageReceived -= OnLogMessage;
            }

            // Calculate FPS stats
            var fpsStats = new Dictionary<string, object>();
            if (_captureFps && _frameTimes.Count > 0)
            {
                var validTimes = _frameTimes.Where(t => t > 0).ToList();
                if (validTimes.Count > 0)
                {
                    var fpsValues = validTimes.Select(t => 1f / t).ToList();
                    fpsValues.Sort();

                    fpsStats["avgFps"] = Math.Round(fpsValues.Average(), 1);
                    fpsStats["minFps"] = Math.Round(fpsValues.Min(), 1);
                    fpsStats["maxFps"] = Math.Round(fpsValues.Max(), 1);
                    fpsStats["frameCount"] = validTimes.Count;

                    // 1% low
                    int onePercentIndex = Math.Max(0, (int)(validTimes.Count * 0.01f));
                    fpsStats["onePercentLowFps"] = Math.Round(fpsValues[onePercentIndex], 1);

                    // Average frame time
                    fpsStats["avgFrameTimeMs"] = Math.Round(validTimes.Average() * 1000, 2);

                    // 99th percentile frame time
                    validTimes.Sort();
                    int p99Index = Math.Min(validTimes.Count - 1, (int)(validTimes.Count * 0.99f));
                    fpsStats["p99FrameTimeMs"] = Math.Round(validTimes[p99Index] * 1000, 2);
                }
            }

            int done = _actionResults.Count(a => (bool)((Dictionary<string, object>)a)["success"]);
            var results = new Dictionary<string, object>
            {
                { "status", early ? "stopped_early" : "completed" },
                { "totalDuration", Math.Round(EditorApplication.timeSinceStartup - _startTime, 2) },
                { "fps", fpsStats },
                { "logCount", _capturedLogs.Count },
                { "logs", _capturedLogs.Take(200).ToList() },
                { "screenshots", _screenshotPaths },
                { "actionsExecuted", done },
                { "actionsFailed", _actionResults.Count - done },
                { "actionsNotReached", _scheduledActions.Count - _nextActionIndex },
                { "actionResults", _actionResults }
            };
            if (early) results["message"] = "Play Mode ended before the time was over.";
            PlayRun.Finish("playthrough", results);

            // Exit play mode
            if (EditorApplication.isPlaying)
            {
                EditorApplication.isPlaying = false;
            }
        }

        private static void OnLogMessage(string condition, string stackTrace, LogType type)
        {
            if (!_isRunning) return;

            _capturedLogs.Add(new Dictionary<string, object>
            {
                { "time", Math.Round(EditorApplication.timeSinceStartup - _startTime, 3) },
                { "type", type.ToString() },
                { "message", condition },
                { "stackTrace", type == LogType.Error || type == LogType.Exception ? stackTrace : "" }
            });
        }

        private static string TakePlaythroughScreenshot(string name, float elapsed)
        {
            string filename = string.IsNullOrEmpty(name) ? $"playthrough_{elapsed:F1}s" : name;
            string dir = Path.Combine(Application.dataPath, "..", "PlaythroughCaptures");
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

            string path = Path.Combine(dir, $"{filename}_{DateTime.Now:yyyyMMdd_HHmmss}.png");
            ScreenCapture.CaptureScreenshot(path);
            return path;
        }

        private static object CreatePlaythroughScenario(Dictionary<string, object> p)
        {
            string name = GetStringParam(p, "name");
            if (string.IsNullOrEmpty(name))
                throw new ArgumentException("name is required");

            var steps = p.ContainsKey("steps") ? p["steps"] as List<object> : null;
            if (steps == null || steps.Count == 0)
                throw new ArgumentException("steps is required and must be non-empty");

            string scriptPath = GetStringParam(p, "script_path");
            if (string.IsNullOrEmpty(scriptPath))
                scriptPath = $"Assets/Tests/Scenarios/{name}Scenario.cs";
            if (!scriptPath.StartsWith("Assets/")) scriptPath = "Assets/" + scriptPath;
            if (!scriptPath.EndsWith(".cs")) scriptPath += ".cs";

            string className = ClassNameOf(scriptPath);
            string code = GenerateScenario(className, name, steps, ScenarioKey, out bool usesInput);
            if (usesInput) RequireInputReference(scriptPath);

            RefuseTakenTypeNames(new[] { className }, scriptPath);
            RefuseOverwrite(p, scriptPath, code);
            RefuseUncompilableAt(scriptPath, code);
            string fullPath = Path.Combine(ProjectRoot, scriptPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath));
            File.WriteAllText(fullPath, code);
            AssetRefresh.Scripts(fullPath);

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "scriptPath", scriptPath },
                { "stepCount", steps.Count },
                { "sends_input", true },
                { "message", $"Scenario '{name}' created at {scriptPath}. It is not in the scene yet." },
                { "next_steps", new List<string>
                    {
                        "Wait until the script has compiled, then attach it to an object with attach_script.",
                        "It runs when Play Mode starts (play_scene). Read the lines with [Scenario] with get_console_logs."
                    } }
            };
            if (usesInput)
                result["warning"] = "The keys and clicks reach only code that uses the Input System package (not UnityEngine.Input), and only while the Game view has the focus.";
            return result;
        }

        /// <summary>The name in UnityEngine.InputSystem.Key.</summary>
        private static string ScenarioKey(string name)
        {
#if HAS_INPUT_SYSTEM && ENABLE_INPUT_SYSTEM
            return name == null ? null : InputCommands.MapKeyNameToInputSystemKey(name).ToString();
#else
            throw new InvalidOperationException("press_key and mouse_click in a scenario script need the Input System package (com.unity.inputsystem), " +
                "turned on in Project Settings > Player > Active Input Handling; nothing was written. run_playthrough can send input without it on Windows.");
#endif
        }

        private static string GenerateScenario(string className, string name, List<object> steps, Func<string, string> keyName, out bool usesInput)
        {
            // A class can't have a member with its own name.
            if (Array.IndexOf(new[] { "Start", "Check", "Fail", "PressKey", "Click", "_assertsPassed", "_assertsFailed" }, className) >= 0)
                throw new ArgumentException($"A scenario script can't be named '{className}'; nothing was written. Use another file name.");
            string run = className == "RunScenario" ? "RunSteps" : "RunScenario";

            // Safe inside a C# string.
            string Text(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "\\n");
            string Number(float value) => value.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "f";
            string Need(Dictionary<string, object> step, string key)
            {
                string value = GetStringParam(step, key);
                if (string.IsNullOrEmpty(value)) throw new ArgumentException($"A {GetStringParam(step, "action")} step needs '{key}'; nothing was written");
                return value;
            }

            var body = new StringBuilder();
            bool keys = false, clicks = false;
            foreach (var item in steps)
            {
                if (!(item is Dictionary<string, object> step)) throw new ArgumentException("Each step needs 'action'; nothing was written");
                string action = GetStringParam(step, "action");
                switch (action)
                {
                    case "wait":
                        body.AppendLine($"        yield return new WaitForSeconds({Number(GetFloatParam(step, "duration", 1f))});");
                        break;

                    case "press_key":
                        string key = GetStringParam(step, "key", "Space");
                        body.AppendLine($"        yield return PressKey(global::UnityEngine.InputSystem.Key.{keyName(key)});");
                        keys = true;
                        break;

                    case "mouse_click":
                        Need(step, "x");
                        Need(step, "y");
                        keyName(null);
                        body.AppendLine($"        yield return Click(new Vector2({Number(GetFloatParam(step, "x"))}, {Number(GetFloatParam(step, "y"))}));");
                        clicks = true;
                        break;

                    case "assert_exists":
                    case "assert_not_exists":
                        body.AppendLine($"        Check(\"{Text(Need(step, "object"))}\", {(action == "assert_exists" ? "true" : "false")});");
                        break;

                    case "screenshot":
                        string file = GetStringParam(step, "name", "screenshot");
                        body.AppendLine("        System.IO.Directory.CreateDirectory(\"PlaythroughCaptures\");");
                        body.AppendLine($"        ScreenCapture.CaptureScreenshot(\"PlaythroughCaptures/{Text(file)}.png\");");
                        body.AppendLine($"        Debug.Log(\"[Scenario] Screenshot: {Text(file)}\");");
                        body.AppendLine("        yield return null;");
                        break;

                    case "log":
                        body.AppendLine($"        Debug.Log(\"[Scenario] {Text(GetStringParam(step, "message", ""))}\");");
                        break;

                    default:
                        throw new ArgumentException($"Unknown step action: {action}. Use: wait, press_key, mouse_click, assert_exists, assert_not_exists, screenshot, log. Nothing was written.");
                }
            }
            usesInput = keys || clicks;

            // Full names: the project may have a class called Key or MouseState.
            var sb = new StringBuilder();
            sb.AppendLine("using System.Collections;");
            sb.AppendLine("using UnityEngine;");
            sb.AppendLine();
            sb.AppendLine($"public class {className} : MonoBehaviour");
            sb.AppendLine("{");
            sb.AppendLine("    private int _assertsPassed;");
            sb.AppendLine("    private int _assertsFailed;");
            sb.AppendLine();
            sb.AppendLine($"    private IEnumerator Start() => {run}();");
            sb.AppendLine();
            sb.AppendLine($"    public IEnumerator {run}()");
            sb.AppendLine("    {");
            sb.AppendLine($"        Debug.Log(\"[Scenario] Starting: {Text(name)}\");");
            sb.Append(body);
            sb.AppendLine($"        Debug.Log(\"[Scenario] Completed: {Text(name)} - Passed: \" + _assertsPassed + \", Failed: \" + _assertsFailed);");
            sb.AppendLine("        yield break;");
            sb.AppendLine("    }");
            sb.AppendLine();
            sb.AppendLine("    private void Check(string path, bool shouldExist)");
            sb.AppendLine("    {");
            sb.AppendLine("        bool exists = GameObject.Find(path) != null;");
            sb.AppendLine("        string text = \"'\" + path + \"' \" + (exists ? \"exists\" : \"does not exist\");");
            sb.AppendLine("        if (exists == shouldExist)");
            sb.AppendLine("        {");
            sb.AppendLine("            _assertsPassed++;");
            sb.AppendLine("            Debug.Log(\"[Scenario] PASS: \" + text);");
            sb.AppendLine("        }");
            sb.AppendLine("        else Fail(text);");
            sb.AppendLine("    }");
            sb.AppendLine();
            sb.AppendLine("    private void Fail(string text)");
            sb.AppendLine("    {");
            sb.AppendLine("        _assertsFailed++;");
            sb.AppendLine("        Debug.LogError(\"[Scenario] FAIL: \" + text);");
            sb.AppendLine("    }");
            if (keys)
            {
                sb.AppendLine();
                sb.AppendLine("    private IEnumerator PressKey(global::UnityEngine.InputSystem.Key key)");
                sb.AppendLine("    {");
                sb.AppendLine("        if (global::UnityEngine.InputSystem.Keyboard.current == null) { Fail(\"no keyboard, \" + key + \" was not pressed\"); yield break; }");
                sb.AppendLine("        global::UnityEngine.InputSystem.InputSystem.QueueStateEvent(global::UnityEngine.InputSystem.Keyboard.current, new global::UnityEngine.InputSystem.LowLevel.KeyboardState(key));");
                sb.AppendLine("        yield return new WaitForSecondsRealtime(0.1f);");
                sb.AppendLine("        global::UnityEngine.InputSystem.InputSystem.QueueStateEvent(global::UnityEngine.InputSystem.Keyboard.current, new global::UnityEngine.InputSystem.LowLevel.KeyboardState());");
                sb.AppendLine("        yield return null;");
                sb.AppendLine("    }");
            }
            if (clicks)
            {
                sb.AppendLine();
                sb.AppendLine("    // Pixels of the game, from the bottom left.");
                sb.AppendLine("    private IEnumerator Click(Vector2 at)");
                sb.AppendLine("    {");
                sb.AppendLine("        if (global::UnityEngine.InputSystem.Mouse.current == null) { Fail(\"no mouse, \" + at + \" was not clicked\"); yield break; }");
                sb.AppendLine("        global::UnityEngine.InputSystem.InputSystem.QueueStateEvent(global::UnityEngine.InputSystem.Mouse.current, new global::UnityEngine.InputSystem.LowLevel.MouseState { position = at });");
                sb.AppendLine("        yield return null;");
                sb.AppendLine("        global::UnityEngine.InputSystem.InputSystem.QueueStateEvent(global::UnityEngine.InputSystem.Mouse.current, new global::UnityEngine.InputSystem.LowLevel.MouseState { position = at }.WithButton(global::UnityEngine.InputSystem.LowLevel.MouseButton.Left));");
                sb.AppendLine("        yield return null;");
                sb.AppendLine("        global::UnityEngine.InputSystem.InputSystem.QueueStateEvent(global::UnityEngine.InputSystem.Mouse.current, new global::UnityEngine.InputSystem.LowLevel.MouseState { position = at });");
                sb.AppendLine("        yield return null;");
                sb.AppendLine("    }");
            }
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static object GetPlaythroughResults(Dictionary<string, object> p)
        {
            string state = PlayRun.State("playthrough", out var results);
            if (results == null)
            {
                return new Dictionary<string, object>
                {
                    { "success", false },
                    { "status", state },
                    { "message", PlayRun.Explain("playthrough", state) ?? "No playthrough results available. Run 'run_playthrough' first." }
                };
            }

            return new Dictionary<string, object>
            {
                { "success", true },
                { "data", results }
            };
        }

        private static object CapturePlaySession(Dictionary<string, object> p)
        {
            string action = GetStringParam(p, "action");
            if (string.IsNullOrEmpty(action))
                throw new ArgumentException("action is required ('start' or 'stop')");

            if (action == "start")
            {
                if (_isContinuousCapture)
                {
                    return new Dictionary<string, object>
                    {
                        { "success", false },
                        { "message", "Capture already in progress. Use 'stop' first." }
                    };
                }

                _captureInterval = GetFloatParam(p, "interval", 5f);
                _trackMemory = GetBoolParam(p, "track_memory", true);
                _captureSnapshots = new List<Dictionary<string, object>>();
                _captureLogs2 = new List<Dictionary<string, object>>();
                _captureFrameTimes = new List<float>();
                _isContinuousCapture = true;
                _startTime = (float)EditorApplication.timeSinceStartup;
                _nextCaptureTime = _startTime + _captureInterval;

                Application.logMessageReceived += OnCaptureLogMessage;
                EditorApplication.update += ContinuousCaptureUpdate;

                return new Dictionary<string, object>
                {
                    { "success", true },
                    { "status", "capturing" },
                    { "interval", _captureInterval },
                    { "trackMemory", _trackMemory },
                    { "message", $"Continuous capture started (screenshot every {_captureInterval}s)" }
                };
            }
            else if (action == "stop")
            {
                if (!_isContinuousCapture)
                {
                    return new Dictionary<string, object>
                    {
                        { "success", false },
                        { "message", "No capture in progress." }
                    };
                }

                _isContinuousCapture = false;
                EditorApplication.update -= ContinuousCaptureUpdate;
                Application.logMessageReceived -= OnCaptureLogMessage;

                float totalTime = (float)(EditorApplication.timeSinceStartup - _startTime);

                // Calculate FPS stats
                var fpsStats = new Dictionary<string, object>();
                if (_captureFrameTimes.Count > 0)
                {
                    var valid = _captureFrameTimes.Where(t => t > 0).ToList();
                    if (valid.Count > 0)
                    {
                        var fps = valid.Select(t => 1f / t).ToList();
                        fpsStats["avgFps"] = Math.Round(fps.Average(), 1);
                        fpsStats["minFps"] = Math.Round(fps.Min(), 1);
                        fpsStats["maxFps"] = Math.Round(fps.Max(), 1);
                    }
                }

                return new Dictionary<string, object>
                {
                    { "success", true },
                    { "status", "stopped" },
                    { "totalDuration", Math.Round(totalTime, 2) },
                    { "fps", fpsStats },
                    { "snapshots", _captureSnapshots },
                    { "logCount", _captureLogs2.Count },
                    { "logs", _captureLogs2.Take(200).ToList() },
                    { "frameCount", _captureFrameTimes.Count }
                };
            }

            throw new ArgumentException("action must be 'start' or 'stop'");
        }

        private static void ContinuousCaptureUpdate()
        {
            if (!_isContinuousCapture) return;

            float now = (float)EditorApplication.timeSinceStartup;

            // Track frame times
            if (EditorApplication.isPlaying)
            {
                _captureFrameTimes.Add(Time.unscaledDeltaTime);
            }

            // Periodic snapshot
            if (now >= _nextCaptureTime)
            {
                float elapsed = now - _startTime;
                var snapshot = new Dictionary<string, object>
                {
                    { "time", Math.Round(elapsed, 2) }
                };

                if (_trackMemory)
                {
                    snapshot["totalMemoryMB"] = Math.Round(UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong() / (1024.0 * 1024.0), 2);
                    snapshot["usedHeapMB"] = Math.Round(UnityEngine.Profiling.Profiler.GetTotalReservedMemoryLong() / (1024.0 * 1024.0), 2);
                    snapshot["gcMemoryMB"] = Math.Round(GC.GetTotalMemory(false) / (1024.0 * 1024.0), 2);
                }

                if (_captureFrameTimes.Count > 0)
                {
                    var recent = _captureFrameTimes.Skip(Math.Max(0, _captureFrameTimes.Count - 60)).ToList();
                    var validRecent = recent.Where(t => t > 0).ToList();
                    if (validRecent.Count > 0)
                    {
                        snapshot["currentFps"] = Math.Round(validRecent.Select(t => 1f / t).Average(), 1);
                    }
                }

                // Take screenshot
                string dir = Path.Combine(Application.dataPath, "..", "PlaythroughCaptures");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string ssPath = Path.Combine(dir, $"capture_{elapsed:F0}s_{DateTime.Now:HHmmss}.png");
                ScreenCapture.CaptureScreenshot(ssPath);
                snapshot["screenshot"] = ssPath;

                _captureSnapshots.Add(snapshot);
                _nextCaptureTime = now + _captureInterval;
            }
        }

        private static void OnCaptureLogMessage(string condition, string stackTrace, LogType type)
        {
            if (!_isContinuousCapture) return;

            _captureLogs2.Add(new Dictionary<string, object>
            {
                { "time", Math.Round(EditorApplication.timeSinceStartup - _startTime, 3) },
                { "type", type.ToString() },
                { "message", condition }
            });
        }
    }
}
