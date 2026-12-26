using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
#if HAS_UGUI
using UnityEngine.UI;
#endif

namespace UnityMcpPro
{
    public class TestingCommands : BaseCommand
    {
        private static readonly List<Dictionary<string, object>> _testResults = new List<Dictionary<string, object>>();

        public static void Register(CommandRouter router)
        {
            router.Register("run_tests", RunTests);
            router.Register("run_test_scenario", RunTestScenario);
            router.Register("assert_node_state", AssertNodeState);
            router.Register("assert_screen_text", AssertScreenText);
            router.Register("run_stress_test", RunStressTest);
            router.Register("get_test_report", GetTestReport);

            // Restart Connection registers again, and the lists are still filled then.
            if (_kept) return;
            _kept = true;
            // Play Mode reloads the scripts, and the asserts made before it are still wanted after it.
            _testResults.AddRange(((JsonHelper.Parse(SessionState.GetString(ResultsKey, "[]")) as List<object>) ?? new List<object>()).OfType<Dictionary<string, object>>());
            AssemblyReloadEvents.beforeAssemblyReload += () =>
                SessionState.SetString(ResultsKey, JsonHelper.Serialize(_testResults.Skip(Math.Max(0, _testResults.Count - 500)).Cast<object>().ToList()));
        }

        private static bool _kept;
        private const string ResultsKey = "UnityMcpPro.TestResults";

        private static object RunTests(Dictionary<string, object> p)
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
                throw new InvalidOperationException("Scripts are compiling / assets are importing, so the tests would run with the old code. " +
                    "Wait until get_play_state reports isCompiling=false, then call run_unity_tests again.");
            if (EditorUtility.scriptCompilationFailed)
                throw new InvalidOperationException("The scripts have compile errors, so the tests would run with the old code. get_compilation_errors lists them.");

            // The test runner asks about unsaved scenes with a dialog
            var autoSaved = SceneCommands.SaveBeforePlay();

            string testMode = GetStringParam(p, "test_mode", "edit");
            string filter = GetStringParam(p, "filter");
            string category = GetStringParam(p, "category");

#if HAS_TEST_FRAMEWORK
            // EditMode: synchronous run, results returned directly. PlayMode: results
            // arrive after the domain reload; read them with get_test_report.
            var summary = UnityTestRunCollector.Run(testMode, filter, category);
            summary["success"] = true;
            if (autoSaved.Count > 0) summary["auto_saved"] = autoSaved;
            if (testMode == "play")
                summary["message"] = "PlayMode tests started; call get_test_report for results when state is 'completed'.";
            return summary;
#else

            try
            {
                // Use reflection to access TestRunnerApi
                var testRunnerApiType = Type.GetType("UnityEditor.TestTools.TestRunner.Api.TestRunnerApi, UnityEditor.TestRunner");
                if (testRunnerApiType == null)
                {
                    return new Dictionary<string, object>
                    {
                        { "success", false },
                        { "message", "Unity Test Runner API not available. Ensure the Test Framework package is installed." }
                    };
                }

                var instance = ScriptableObject.CreateInstance(testRunnerApiType);
                var executeMethod = testRunnerApiType.GetMethod("Execute",
                    BindingFlags.Public | BindingFlags.Instance);

                // Build execution settings
                var executionSettingsType = Type.GetType("UnityEditor.TestTools.TestRunner.Api.ExecutionSettings, UnityEditor.TestRunner");
                if (executionSettingsType == null)
                {
                    return new Dictionary<string, object>
                    {
                        { "success", false },
                        { "message", "Test execution settings type not found" }
                    };
                }

                var filterType = Type.GetType("UnityEditor.TestTools.TestRunner.Api.Filter, UnityEditor.TestRunner");
                var filterInstance = Activator.CreateInstance(filterType);

                // Set test mode
                var testModeType = Type.GetType("UnityEditor.TestTools.TestRunner.Api.TestMode, UnityEditor.TestRunner");
                if (testModeType != null)
                {
                    var modeValue = testMode == "play"
                        ? Enum.Parse(testModeType, "PlayMode")
                        : Enum.Parse(testModeType, "EditMode");
                    filterType.GetField("testMode")?.SetValue(filterInstance, modeValue);
                }

                // Set name filter
                if (!string.IsNullOrEmpty(filter))
                {
                    filterType.GetField("testNames")?.SetValue(filterInstance, new[] { filter });
                }

                if (!string.IsNullOrEmpty(category))
                {
                    filterType.GetField("categoryNames")?.SetValue(filterInstance, new[] { category });
                }

                var settings = Activator.CreateInstance(executionSettingsType,
                    new object[] { filterInstance });

                executeMethod?.Invoke(instance, new[] { settings });

                UnityEngine.Object.DestroyImmediate(instance);

                var result = new Dictionary<string, object>
                {
                    { "success", true },
                    { "message", $"Tests started ({testMode} mode)" },
                    { "mode", testMode }
                };

                if (!string.IsNullOrEmpty(filter)) result["filter"] = filter;
                if (!string.IsNullOrEmpty(category)) result["category"] = category;

                return result;
            }
            catch (Exception ex)
            {
                return new Dictionary<string, object>
                {
                    { "success", false },
                    { "error", ex.Message }
                };
            }
#endif
        }

        private static object RunTestScenario(Dictionary<string, object> p)
        {
            string name = GetStringParam(p, "name", "unnamed");
            var steps = p.ContainsKey("steps") ? p["steps"] as List<object> : null;

            if (steps == null || steps.Count == 0)
                throw new ArgumentException("steps is required and must be non-empty");

            var results = new List<object>();
            bool allPassed = true;

            foreach (var stepObj in steps)
            {
                var step = stepObj as Dictionary<string, object>;
                if (step == null) continue;

                string type = GetStringParam(step, "type");
                var stepResult = new Dictionary<string, object> { { "type", type } };

                try
                {
                    switch (type)
                    {
                        case "action":
                            stepResult["status"] = "executed";
                            stepResult["command"] = GetStringParam(step, "command");
                            break;

                        case "wait":
                            float duration = GetFloatParam(step, "duration", 1f);
                            System.Threading.Thread.Sleep((int)(duration * 1000));
                            stepResult["status"] = "completed";
                            stepResult["duration"] = duration;
                            break;

                        case "assert":
                            string path = GetStringParam(step, "path");
                            string component = GetStringParam(step, "component");
                            string property = GetStringParam(step, "property");
                            string op = GetStringParam(step, "operator", "exists");
                            object expected = step.ContainsKey("expected") ? step["expected"] : null;

                            var assertResult = PerformAssert(path, component, property, op, expected);
                            bool passed = (bool)assertResult["passed"];
                            if (!passed) allPassed = false;

                            foreach (var kvp in assertResult)
                                stepResult[kvp.Key] = kvp.Value;
                            break;

                        default:
                            stepResult["status"] = "unknown_type";
                            break;
                    }
                }
                catch (Exception ex)
                {
                    stepResult["status"] = "error";
                    stepResult["error"] = ex.Message;
                    allPassed = false;
                }

                results.Add(stepResult);
            }

            var scenarioResult = new Dictionary<string, object>
            {
                { "name", name },
                { "passed", allPassed },
                { "totalSteps", steps.Count },
                { "steps", results }
            };

            _testResults.Add(scenarioResult);
            return scenarioResult;
        }

        private static object AssertNodeState(Dictionary<string, object> p)
        {
            string path = GetStringParam(p, "path");
            string component = GetStringParam(p, "component");
            string property = GetStringParam(p, "property");
            string op = GetStringParam(p, "operator", "exists");
            object expected = p.ContainsKey("expected") ? p["expected"] : null;

            var result = PerformAssert(path, component, property, op, expected);
            _testResults.Add(new Dictionary<string, object>
            {
                { "name", $"assert_{path}_{property}" },
                { "passed", result["passed"] },
                { "result", result }
            });

            return result;
        }

        private static Dictionary<string, object> PerformAssert(string path, string component, string property, string op, object expected)
        {
            if (string.IsNullOrEmpty(path))
                throw new ArgumentException("path is required");
            if (string.IsNullOrEmpty(property))
                throw new ArgumentException("property is required");

            var go = FindGameObject(path);
            object actual = null;

            if (string.IsNullOrEmpty(component))
            {
                // Check GameObject-level properties
                switch (property.ToLower())
                {
                    case "active": case "activeself": actual = go.activeSelf; break;
                    case "activeinhierarchy": actual = go.activeInHierarchy; break;
                    case "tag": actual = go.tag; break;
                    case "layer": actual = LayerMask.LayerToName(go.layer); break;
                    case "name": actual = go.name; break;
                    case "position": actual = $"{go.transform.position.x},{go.transform.position.y},{go.transform.position.z}"; break;
                    default:
                        throw new ArgumentException($"Unknown GameObject property: {property}");
                }
            }
            else
            {
                var comp = FindComponent(go, component);
                var propInfo = comp.GetType().GetProperty(property,
                    BindingFlags.Public | BindingFlags.Instance);
                if (propInfo != null)
                {
                    actual = propInfo.GetValue(comp);
                }
                else
                {
                    var fieldInfo = comp.GetType().GetField(property,
                        BindingFlags.Public | BindingFlags.Instance);
                    if (fieldInfo != null)
                        actual = fieldInfo.GetValue(comp);
                    else
                        throw new ArgumentException($"Property '{property}' not found on {component}");
                }
            }

            string actualStr = actual?.ToString() ?? "null";
            string expectedStr = expected?.ToString() ?? "null";
            bool passed = false;

            switch (op.ToLower())
            {
                case "exists":
                    passed = actual != null;
                    break;
                case "eq":
                    passed = actualStr.Equals(expectedStr, StringComparison.OrdinalIgnoreCase);
                    break;
                case "neq":
                    passed = !actualStr.Equals(expectedStr, StringComparison.OrdinalIgnoreCase);
                    break;
                case "gt":
                    if (double.TryParse(actualStr, out double aGt) && double.TryParse(expectedStr, out double eGt))
                        passed = aGt > eGt;
                    break;
                case "lt":
                    if (double.TryParse(actualStr, out double aLt) && double.TryParse(expectedStr, out double eLt))
                        passed = aLt < eLt;
                    break;
                case "gte":
                    if (double.TryParse(actualStr, out double aGte) && double.TryParse(expectedStr, out double eGte))
                        passed = aGte >= eGte;
                    break;
                case "lte":
                    if (double.TryParse(actualStr, out double aLte) && double.TryParse(expectedStr, out double eLte))
                        passed = aLte <= eLte;
                    break;
                case "contains":
                    passed = actualStr.IndexOf(expectedStr, StringComparison.OrdinalIgnoreCase) >= 0;
                    break;
            }

            return new Dictionary<string, object>
            {
                { "passed", passed },
                { "operator", op },
                { "actual", actualStr },
                { "expected", expectedStr },
                { "path", GetGameObjectPath(go) },
                { "property", property }
            };
        }

        private static object AssertScreenText(Dictionary<string, object> p)
        {
            string searchText = GetStringParam(p, "text");
            bool partial = GetBoolParam(p, "partial", true);
            bool shouldExist = GetBoolParam(p, "should_exist", true);

            if (string.IsNullOrEmpty(searchText))
                throw new ArgumentException("text is required");

            var foundTexts = new List<object>();

#if HAS_UGUI
            // Search legacy UI Text
            foreach (var text in FindObjectsByTypeCompat<Text>())
            {
                if (text.text == null) continue;
                bool match = partial
                    ? text.text.IndexOf(searchText, StringComparison.OrdinalIgnoreCase) >= 0
                    : text.text.Equals(searchText, StringComparison.OrdinalIgnoreCase);
                if (match)
                {
                    foundTexts.Add(new Dictionary<string, object>
                    {
                        { "text", text.text },
                        { "path", GetGameObjectPath(text.gameObject) },
                        { "type", "UnityEngine.UI.Text" }
                    });
                }
            }
#endif

            // Search TMP text via reflection
            var tmpTextType = AssemblyCompat.GetAssemblies()
                .SelectMany(a => { try { return a.GetTypes(); } catch { return Type.EmptyTypes; } })
                .FirstOrDefault(t => t.FullName == "TMPro.TMP_Text");

            if (tmpTextType != null)
            {
                foreach (var comp in FindObjectsByTypeCompat(tmpTextType))
                {
                    var textProp = tmpTextType.GetProperty("text");
                    string txt = textProp?.GetValue(comp)?.ToString();
                    if (txt == null) continue;

                    bool match = partial
                        ? txt.IndexOf(searchText, StringComparison.OrdinalIgnoreCase) >= 0
                        : txt.Equals(searchText, StringComparison.OrdinalIgnoreCase);
                    if (match)
                    {
                        var monoBehaviour = comp as MonoBehaviour;
                        foundTexts.Add(new Dictionary<string, object>
                        {
                            { "text", txt },
                            { "path", monoBehaviour != null ? GetGameObjectPath(monoBehaviour.gameObject) : "unknown" },
                            { "type", "TMPro.TMP_Text" }
                        });
                    }
                }
            }

            bool exists = foundTexts.Count > 0;
            bool passed = shouldExist ? exists : !exists;

            var result = new Dictionary<string, object>
            {
                { "passed", passed },
                { "searchText", searchText },
                { "shouldExist", shouldExist },
                { "found", exists },
                { "matchCount", foundTexts.Count },
                { "matches", foundTexts }
            };

            _testResults.Add(new Dictionary<string, object>
            {
                { "name", $"assert_screen_text_{searchText}" },
                { "passed", passed },
                { "result", result }
            });

            return result;
        }

        private static object RunStressTest(Dictionary<string, object> p)
        {
            float duration = GetFloatParam(p, "duration", 5f);
            int eventsPerSecond = GetIntParam(p, "events_per_second", 10);
            bool includeKeys = GetBoolParam(p, "include_keys", true);
            bool includeMouse = GetBoolParam(p, "include_mouse", true);

            if (duration <= 0 || eventsPerSecond <= 0) throw new ArgumentException("duration and events_per_second must be more than 0");
            if (!includeKeys && !includeMouse) throw new ArgumentException("include_keys and include_mouse are both false, so there is nothing to send");
            if (_stressRunning) throw new InvalidOperationException("A stress test is already running");
            GameInput.Require();

            float endTime = (float)EditorApplication.timeSinceStartup + duration;
            float nextEvent = (float)EditorApplication.timeSinceStartup;
            int sent = 0;
            var errors = new List<object>();
            int errorCount = 0;
            var rng = new System.Random();
            var keyNames = new[] { "W", "A", "S", "D", "Space", "E", "Q", "R", "F", "1", "2", "3" };
            _stressRunning = true;
            _stressTest = new Dictionary<string, object> { { "status", "running" }, { "duration", duration } };

            void OnLog(string message, string stack, LogType type)
            {
                if (type != LogType.Error && type != LogType.Exception && type != LogType.Assert) return;
                errorCount++;
                if (errors.Count < 20) errors.Add(message);
            }

            EditorApplication.CallbackFunction step = null;
            void Finish(string status, string message)
            {
                EditorApplication.update -= step;
                Application.logMessageReceived -= OnLog;
                _stressRunning = false;
                _stressTest = new Dictionary<string, object>
                {
                    { "status", status }, { "duration", duration }, { "eventsSent", sent }, { "errorsLogged", errorCount }, { "errors", errors }
                };
                if (message != null) _stressTest["message"] = message;
            }
            step = () =>
            {
                if (!EditorApplication.isPlaying) { Finish("stopped_early", "Play Mode ended before the time was over."); return; }
                float now = (float)EditorApplication.timeSinceStartup;
                if (now >= endTime) { Finish("completed", null); return; }
                if (now < nextEvent) return;
                // One at a time: after a slow frame the missed ones are not sent in a heap.
                nextEvent = Math.Max(nextEvent + 1f / eventsPerSecond, now);
                try
                {
                    if (includeKeys && (!includeMouse || rng.Next(2) == 0))
                        InputCommands.SimulateKey(new Dictionary<string, object>
                            { { "key", keyNames[rng.Next(keyNames.Length)] }, { "action", "tap" }, { "duration", 0.05 } });
                    else
                    {
                        // A game that locks the pointer gets movement, another one clicks anywhere in its picture.
                        bool locked = Cursor.lockState == CursorLockMode.Locked;
                        var size = GameInput.Size;
                        InputCommands.SimulateMouse(locked
                            ? new Dictionary<string, object> { { "action", "move" }, { "relative", true }, { "x", (double)rng.Next(-50, 50) }, { "y", (double)rng.Next(-50, 50) } }
                            : new Dictionary<string, object> { { "action", "click" }, { "x", rng.NextDouble() * (size.x - 1) }, { "y", rng.NextDouble() * (size.y - 1) } });
                    }
                    sent++;
                }
                catch (Exception ex) { Finish("stopped_early", ex.Message); }
            };
            Application.logMessageReceived += OnLog;
            EditorApplication.update += step;

            return new Dictionary<string, object>
            {
                { "status", "running" },
                { "duration", duration },
                { "eventsPerSecond", eventsPerSecond },
                { "includeKeys", includeKeys },
                { "includeMouse", includeMouse },
                { "sends_input", true },
                { "message", $"Stress test running for {duration}s at up to {eventsPerSecond} events/s. Unity has to stay the active window. " +
                    "Read the result under stress_test in get_test_report when the time is over." }
            };
        }

        private static bool _stressRunning;
        private static Dictionary<string, object> _stressTest;

        private static object GetTestReport(Dictionary<string, object> p)
        {
            int totalTests = _testResults.Count;
            int passed = 0;
            int failed = 0;

            foreach (var result in _testResults)
            {
                if (result.ContainsKey("passed") && result["passed"] is bool p2 && p2)
                    passed++;
                else
                    failed++;
            }

            return new Dictionary<string, object>
            {
                { "totalTests", totalTests },
                { "passed", passed },
                { "failed", failed },
                { "passRate", totalTests > 0 ? Math.Round((double)passed / totalTests * 100, 1) : 0 },
                { "results", _testResults },
                { "stress_test", _stressTest },
#if HAS_TEST_FRAMEWORK
                // Unity Test Runner (run_tests) results, separate from scenario assertions above
                { "unity_test_run", UnityTestRunCollector.Instance.Summary() },
#endif
            };
        }
    }
}
