#if HAS_TEST_FRAMEWORK
using System.Collections.Generic;
using UnityEditor.TestTools.TestRunner.Api;
using UnityEngine;

namespace UnityMcpPro
{
    /// <summary>
    /// Collects Unity Test Runner results so run_tests can report them. Before this,
    /// run_tests only started a run ("Tests started") and the results were never
    /// retrievable through MCP.
    /// </summary>
    [UnityEditor.InitializeOnLoad]
    internal class UnityTestRunCollector : ICallbacks
    {
        // PlayMode runs reload the domain mid-run; re-register after every reload so
        // the remaining TestFinished/RunFinished callbacks are still collected.
        static UnityTestRunCollector() { UnityEditor.EditorApplication.delayCall += () => { var _ = Api; }; }

        public static readonly UnityTestRunCollector Instance = new UnityTestRunCollector();
        private static TestRunnerApi _api;

        public readonly List<Dictionary<string, object>> Results = new List<Dictionary<string, object>>();
        public string State = "idle"; // idle | running | completed
        public string Mode;
        public int Passed, Failed, Skipped;
        public double Duration;

        public static TestRunnerApi Api
        {
            get
            {
                if (_api == null)
                {
                    _api = ScriptableObject.CreateInstance<TestRunnerApi>();
                    _api.hideFlags = HideFlags.HideAndDontSave;
                    _api.RegisterCallbacks(Instance);
                }
                return _api;
            }
        }

        public void RunStarted(ITestAdaptor testsToRun)
        {
            Results.Clear();
            Passed = Failed = Skipped = 0;
            Duration = 0;
            State = "running";
        }

        public void RunFinished(ITestResultAdaptor result)
        {
            Duration = result.Duration;
            State = "completed";
        }

        public void TestStarted(ITestAdaptor test) { }

        public void TestFinished(ITestResultAdaptor result)
        {
            if (result.HasChildren) return; // only leaf tests
            switch (result.TestStatus)
            {
                case TestStatus.Passed: Passed++; break;
                case TestStatus.Failed: Failed++; break;
                default: Skipped++; break;
            }
            Results.Add(new Dictionary<string, object>
            {
                { "name", result.FullName },
                { "status", result.TestStatus.ToString() },
                { "duration", result.Duration },
                { "message", string.IsNullOrEmpty(result.Message) ? null : result.Message },
                { "stackTrace", string.IsNullOrEmpty(result.StackTrace) ? null : result.StackTrace }
            });
        }

        public Dictionary<string, object> Summary()
        {
            return new Dictionary<string, object>
            {
                { "state", State },
                { "mode", Mode },
                { "total", Passed + Failed + Skipped },
                { "passed", Passed },
                { "failed", Failed },
                { "skipped", Skipped },
                { "duration", Duration },
                { "results", new List<Dictionary<string, object>>(Results) }
            };
        }

        /// <summary>Starts a run. EditMode runs synchronously, so results are complete on return.</summary>
        public static Dictionary<string, object> Run(string mode, string filter, string category)
        {
            var f = new Filter { testMode = mode == "play" ? TestMode.PlayMode : TestMode.EditMode };
            if (!string.IsNullOrEmpty(filter)) f.groupNames = new[] { System.Text.RegularExpressions.Regex.Escape(filter) };
            if (!string.IsNullOrEmpty(category)) f.categoryNames = new[] { category };
            var settings = new ExecutionSettings(f) { runSynchronously = mode != "play" };
            Instance.Mode = mode;
            Instance.State = "running";
            Api.Execute(settings);
            return Instance.Summary();
        }
    }
}
#endif
