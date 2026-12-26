using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace UnityMcpPro
{
    public class WatchCommands : BaseCommand
    {
        private class PropertyWatch
        {
            public string Label;
            public string TargetPath;
            public string ComponentName;
            public string PropertyName;
            public float Interval;
            public float? ThresholdMin;
            public float? ThresholdMax;
            public float NextCheckTime;
            public List<WatchSample> History = new List<WatchSample>();
            public List<string> Violations = new List<string>();
            public string CurrentValue;
            public double NumericMin = double.MaxValue;
            public double NumericMax = double.MinValue;
            public double NumericSum;
            public int NumericCount;


        }

        private const string WatchesKey = "UnityMcpPro.Watches";

        private struct WatchSample
        {
            public float Time;
            public string Value;
        }

        private static readonly List<PropertyWatch> _watches = new List<PropertyWatch>();
        private static bool _updateRegistered;
        private static bool _kept;

        public static void Register(CommandRouter router)
        {
            router.Register("watch_property", WatchProperty);
            router.Register("unwatch_property", UnwatchProperty);
            router.Register("get_watch_values", GetWatchValues);

            // Restart Connection registers again, and the watches are still there then.
            if (_kept) return;
            _kept = true;
            // Entering Play Mode reloads the scripts. The watches go on after it.
            foreach (var saved in ((JsonHelper.Parse(SessionState.GetString(WatchesKey, "[]")) as List<object>) ?? new List<object>()).OfType<Dictionary<string, object>>())
                _watches.Add(Restore(saved));
            KeepWatching();
            AssemblyReloadEvents.beforeAssemblyReload += () =>
                SessionState.SetString(WatchesKey, JsonHelper.Serialize(_watches.Select(Save).Cast<object>().ToList()));
        }

        private static void KeepWatching()
        {
            if (_updateRegistered || _watches.Count == 0) return;
            EditorApplication.update += WatchUpdate;
            _updateRegistered = true;
        }

        private static Dictionary<string, object> Save(PropertyWatch w)
        {
            var saved = new Dictionary<string, object>
            {
                { "label", w.Label }, { "target", w.TargetPath }, { "component", w.ComponentName }, { "property", w.PropertyName },
                { "interval", w.Interval }, { "value", w.CurrentValue }, { "violations", w.Violations.Cast<object>().ToList() },
                { "times", w.History.Select(s => (object)s.Time).ToList() }, { "values", w.History.Select(s => (object)s.Value).ToList() },
                { "count", w.NumericCount }
            };
            if (w.ThresholdMin.HasValue) saved["threshold_min"] = w.ThresholdMin.Value;
            if (w.ThresholdMax.HasValue) saved["threshold_max"] = w.ThresholdMax.Value;
            if (w.NumericCount > 0)
            {
                saved["min"] = w.NumericMin;
                saved["max"] = w.NumericMax;
                saved["sum"] = w.NumericSum;
            }
            return saved;
        }

        private static PropertyWatch Restore(Dictionary<string, object> saved)
        {
            var w = new PropertyWatch
            {
                Label = GetStringParam(saved, "label"), TargetPath = GetStringParam(saved, "target"),
                ComponentName = GetStringParam(saved, "component"), PropertyName = GetStringParam(saved, "property"),
                Interval = GetFloatParam(saved, "interval", 0.5f), CurrentValue = GetStringParam(saved, "value"),
                NumericCount = GetIntParam(saved, "count")
            };
            if (saved.ContainsKey("threshold_min")) w.ThresholdMin = GetFloatParam(saved, "threshold_min");
            if (saved.ContainsKey("threshold_max")) w.ThresholdMax = GetFloatParam(saved, "threshold_max");
            if (w.NumericCount > 0)
            {
                w.NumericMin = Convert.ToDouble(saved["min"], Invariant);
                w.NumericMax = Convert.ToDouble(saved["max"], Invariant);
                w.NumericSum = Convert.ToDouble(saved["sum"], Invariant);
            }
            w.Violations.AddRange((saved["violations"] as List<object> ?? new List<object>()).Select(v => v?.ToString()));
            var times = saved["times"] as List<object> ?? new List<object>();
            var values = saved["values"] as List<object> ?? new List<object>();
            for (int i = 0; i < Math.Min(times.Count, values.Count); i++)
                w.History.Add(new WatchSample { Time = Convert.ToSingle(times[i], Invariant), Value = values[i]?.ToString() });
            return w;
        }

        private static readonly System.Globalization.CultureInfo Invariant = System.Globalization.CultureInfo.InvariantCulture;

        /// <summary>The same text on every PC: 0.5, not 0,5.</summary>
        private static string TextOf(object value) => value == null ? "null" : Convert.ToString(value, Invariant);

        private static bool IsNumber(object value, out double number)
        {
            number = 0;
            return !(value is Enum) && double.TryParse(TextOf(value), System.Globalization.NumberStyles.Float, Invariant, out number);
        }

        private static object WatchProperty(Dictionary<string, object> p)
        {
            string target = GetStringParam(p, "target");
            string component = GetStringParam(p, "component");
            string property = GetStringParam(p, "property");
            float interval = GetFloatParam(p, "interval", 0.5f);
            string label = GetStringParam(p, "label");

            if (string.IsNullOrEmpty(target))
                throw new ArgumentException("target is required");
            if (string.IsNullOrEmpty(component))
                throw new ArgumentException("component is required");
            if (string.IsNullOrEmpty(property))
                throw new ArgumentException("property is required");

            if (string.IsNullOrEmpty(label))
                label = $"{target}.{component}.{property}";

            // Validate the target exists
            var go = FindGameObject(target);
            var comp = FindComponent(go, component);

            // "position.y" reads a part of a value.
            object now = null;
            try { now = Member.Get(comp, property); }
            catch (MissingMemberException)
            {
                throw new ArgumentException($"Property '{property}' not found on {component} (it has to be public; parts are written as position.y)");
            }
            catch (InvalidOperationException) { } // null for now
            catch (TargetInvocationException) { }
            bool limits = p.ContainsKey("threshold_min") || p.ContainsKey("threshold_max");
            var type = now == null ? DeclaredType(comp.GetType(), property) : now.GetType();
            if (limits && (now == null ? IsNeverNumber(type) : !IsNumber(now, out _)))
                throw new ArgumentException($"'{property}' is a {type.Name}, and a threshold needs a number, so it would never be reported. " +
                    (type == typeof(Vector2) || type == typeof(Vector3) || type == typeof(Quaternion) || type == typeof(Vector4) ? $"Watch {property}.x or {property}.y instead." : "Watch a number, or leave the threshold out."));

            // Remove existing watch with same label
            _watches.RemoveAll(w => w.Label == label);

            var watch = new PropertyWatch
            {
                Label = label,
                TargetPath = target,
                ComponentName = component,
                PropertyName = property,
                Interval = interval,
                NextCheckTime = (float)EditorApplication.timeSinceStartup
            };

            if (p.ContainsKey("threshold_min"))
                watch.ThresholdMin = GetFloatParam(p, "threshold_min");
            if (p.ContainsKey("threshold_max"))
                watch.ThresholdMax = GetFloatParam(p, "threshold_max");

            _watches.Add(watch);

            KeepWatching();

            return new Dictionary<string, object>
            {
                { "success", true },
                { "label", label },
                { "target", target },
                { "component", component },
                { "property", property },
                { "interval", interval },
                { "thresholdMin", watch.ThresholdMin.HasValue ? (object)watch.ThresholdMin.Value : null },
                { "thresholdMax", watch.ThresholdMax.HasValue ? (object)watch.ThresholdMax.Value : null },
                { "totalWatches", _watches.Count },
                { "message", $"Watching '{label}' every {interval}s" }
            };
        }

        /// <summary>What the members are declared as, for a value that is not there yet. Null when that is not known.</summary>
        private static Type DeclaredType(Type type, string path)
        {
            foreach (string name in path.Split('.'))
                type = type?.GetProperty(name, BindingFlags.Public | BindingFlags.Instance)?.PropertyType
                    ?? type?.GetField(name, BindingFlags.Public | BindingFlags.Instance)?.FieldType;
            return type;
        }

        private static bool IsNeverNumber(Type type)
            => type != null && (type.IsEnum || type == typeof(bool) || typeof(UnityEngine.Object).IsAssignableFrom(type) ||
                (type.IsValueType && (type.Namespace ?? "").StartsWith("UnityEngine")));

        private static object UnwatchProperty(Dictionary<string, object> p)
        {
            string label = GetStringParam(p, "label");

            int removed;
            if (string.IsNullOrEmpty(label))
            {
                removed = _watches.Count;
                _watches.Clear();
            }
            else
            {
                removed = _watches.RemoveAll(w => w.Label == label);
            }

            // Unregister update if no watches left
            if (_watches.Count == 0 && _updateRegistered)
            {
                EditorApplication.update -= WatchUpdate;
                _updateRegistered = false;
            }

            return new Dictionary<string, object>
            {
                { "success", true },
                { "removed", removed },
                { "remainingWatches", _watches.Count },
                { "message", string.IsNullOrEmpty(label)
                    ? $"Cleared all watches ({removed} removed)"
                    : $"Removed watch '{label}'" }
            };
        }

        private static object GetWatchValues(Dictionary<string, object> p)
        {
            var watchData = new List<object>();

            foreach (var w in _watches)
            {
                var entry = new Dictionary<string, object>
                {
                    { "label", w.Label },
                    { "target", w.TargetPath },
                    { "component", w.ComponentName },
                    { "property", w.PropertyName },
                    { "currentValue", w.CurrentValue ?? "N/A" },
                    { "sampleCount", w.History.Count }
                };

                if (w.NumericCount > 0)
                {
                    entry["min"] = Math.Round(w.NumericMin, 4);
                    entry["max"] = Math.Round(w.NumericMax, 4);
                    entry["avg"] = Math.Round(w.NumericSum / w.NumericCount, 4);
                }
                else if ((w.ThresholdMin.HasValue || w.ThresholdMax.HasValue) && w.History.Count > 0)
                    entry["warning"] = "No value was a number so far, so the threshold was not checked.";

                if (w.Violations.Count > 0)
                {
                    entry["violationCount"] = w.Violations.Count;
                    entry["recentViolations"] = w.Violations.Skip(Math.Max(0, w.Violations.Count - 10)).ToList();
                }

                // Last 20 samples
                var recentSamples = w.History.Skip(Math.Max(0, w.History.Count - 20))
                    .Select(s => new Dictionary<string, object>
                    {
                        { "time", Math.Round(s.Time, 3) },
                        { "value", s.Value }
                    }).ToList();
                entry["recentHistory"] = recentSamples;

                watchData.Add(entry);
            }

            return new Dictionary<string, object>
            {
                { "success", true },
                { "watchCount", _watches.Count },
                { "watches", watchData }
            };
        }

        private static void WatchUpdate()
        {
            if (_watches.Count == 0) return;

            float now = (float)EditorApplication.timeSinceStartup;

            foreach (var w in _watches)
            {
                if (now < w.NextCheckTime) continue;
                w.NextCheckTime = now + w.Interval;

                try
                {
                    GameObject go = null;
                    try { go = FindGameObject(w.TargetPath); } catch (ArgumentException) { }
                    if (go == null)
                    {
                        w.CurrentValue = "[GameObject not found]";
                        continue;
                    }

                    Component comp = null;
                    try { comp = FindComponent(go, w.ComponentName); } catch (ArgumentException) { }

                    if (comp == null)
                    {
                        w.CurrentValue = "[Component not found]";
                        continue;
                    }

                    object val = Member.Get(comp, w.PropertyName);
                    string valStr = TextOf(val);
                    w.CurrentValue = valStr;

                    w.History.Add(new WatchSample { Time = now, Value = valStr });

                    // Cap history to 1000 samples
                    if (w.History.Count > 1000)
                        w.History.RemoveRange(0, w.History.Count - 1000);

                    // Track numeric stats
                    if (IsNumber(val, out double numVal))
                    {
                        if (numVal < w.NumericMin) w.NumericMin = numVal;
                        if (numVal > w.NumericMax) w.NumericMax = numVal;
                        w.NumericSum += numVal;
                        w.NumericCount++;

                        // Threshold checks
                        if (w.ThresholdMin.HasValue && numVal < w.ThresholdMin.Value)
                        {
                            string violation = FormattableString.Invariant($"[{now:F1}s] {numVal} < min threshold {w.ThresholdMin.Value}");
                            w.Violations.Add(violation);
                            Debug.LogWarning($"[Watch] {w.Label}: {violation}");
                        }
                        if (w.ThresholdMax.HasValue && numVal > w.ThresholdMax.Value)
                        {
                            string violation = FormattableString.Invariant($"[{now:F1}s] {numVal} > max threshold {w.ThresholdMax.Value}");
                            w.Violations.Add(violation);
                            Debug.LogWarning($"[Watch] {w.Label}: {violation}");
                        }

                        // Cap violations list
                        if (w.Violations.Count > 500)
                            w.Violations.RemoveRange(0, w.Violations.Count - 500);
                    }
                }
                catch (Exception ex)
                {
                    w.CurrentValue = $"[Error: {ex.Message}]";
                }
            }
        }
    }
}
