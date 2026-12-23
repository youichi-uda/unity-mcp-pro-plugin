using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace UnityMcpPro
{
    public class UndoCommands : BaseCommand
    {
        private static List<string> _undoHistory = new List<string>();
        private static bool _listenerRegistered = false;
        private const int MaxHistorySize = 50;

        // Counts undo and redo callbacks, and keeps the name of the last one where Unity gives it.
        private static int _callbacks;
        private static string _lastName;

        public static void Register(CommandRouter router)
        {
            router.Register("get_undo_history", GetUndoHistory);
            router.Register("perform_undo", PerformUndo);
            router.Register("perform_redo", PerformRedo);

            EnsureListener();
        }

        private static void EnsureListener()
        {
            if (_listenerRegistered) return;
            _listenerRegistered = true;
#if UNITY_2022_2_OR_NEWER
            Undo.undoRedoEvent += OnUndoRedoPerformed;
#else
            Undo.undoRedoPerformed += OnUndoRedoPerformed;
#endif
            Undo.postprocessModifications += OnPostprocessModifications;
        }

        // Undo.undoRedoEvent and UndoRedoInfo only exist from 2022.2. The older callback
        // carries neither the name nor the direction.
#if UNITY_2022_2_OR_NEWER
        private static void OnUndoRedoPerformed(in UndoRedoInfo info)
        {
            _callbacks++;
            _lastName = info.undoName;
            AddHistory(info.isRedo ? "Redo" : "Undo", info.undoName);
        }
#else
        private static void OnUndoRedoPerformed()
        {
            _callbacks++;
            AddHistory("Undo/Redo", Undo.GetCurrentGroupName());
        }
#endif

        private static void AddHistory(string kind, string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            _undoHistory.Add($"[{kind}] {name}");
            if (_undoHistory.Count > MaxHistorySize)
                _undoHistory.RemoveAt(0);
        }

        private static UndoPropertyModification[] OnPostprocessModifications(UndoPropertyModification[] modifications)
        {
            if (modifications.Length > 0)
            {
                string groupName = Undo.GetCurrentGroupName();
                if (!string.IsNullOrEmpty(groupName))
                {
                    string entry = $"[Modify] {groupName}";
                    if (_undoHistory.Count == 0 || _undoHistory[_undoHistory.Count - 1] != entry)
                    {
                        _undoHistory.Add(entry);
                        if (_undoHistory.Count > MaxHistorySize)
                            _undoHistory.RemoveAt(0);
                    }
                }
            }
            return modifications;
        }

        private static object GetUndoHistory(Dictionary<string, object> p)
        {
            string currentGroup = Undo.GetCurrentGroupName();
            int currentGroupId = Undo.GetCurrentGroup();

            return new Dictionary<string, object>
            {
                { "success", true },
                { "current_group_name", currentGroup ?? "" },
                { "current_group_id", currentGroupId },
                { "history_count", _undoHistory.Count },
                { "recent_operations", _undoHistory.ToArray() }
            };
        }

        private static object PerformUndo(Dictionary<string, object> p) => Step(p, false);

        private static object PerformRedo(Dictionary<string, object> p) => Step(p, true);

        private static object Step(Dictionary<string, object> p, bool redo)
        {
            int count = Mathf.Clamp(GetIntParam(p, "count", 1), 1, 100);

            var performed = new List<string>();
            while (performed.Count < count && HasRecords(redo))
            {
                int before = _callbacks;
                _lastName = redo ? null : Undo.GetCurrentGroupName();
                if (redo) Undo.PerformRedo();
                else Undo.PerformUndo();
                if (_callbacks == before) break; // Unity had nothing to do

                string name = _lastName ?? Undo.GetCurrentGroupName();
                performed.Add(string.IsNullOrEmpty(name) ? "(unknown)" : name);
            }

            var result = new Dictionary<string, object>
            {
                { "success", performed.Count > 0 },
                { "operations_performed", performed.Count },
                { redo ? "redone" : "undone", performed.ToArray() },
                { "current_group", Undo.GetCurrentGroupName() ?? "" }
            };
            if (performed.Count < count)
                result["warning"] = $"Only {performed.Count} of {count}: there is nothing left to {(redo ? "redo" : "undo")}.";
            return result;
        }

        /// <summary>
        /// Unity has no public way to ask whether anything can be undone. When the internal
        /// list is not there either, answer yes and let the callback count decide.
        /// </summary>
        private static bool HasRecords(bool redo)
        {
            var getRecords = typeof(Undo).GetMethod("GetRecords", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public,
                null, new[] { typeof(List<string>), typeof(List<string>) }, null);
            if (getRecords == null) return true;
            var undoNames = new List<string>();
            var redoNames = new List<string>();
            getRecords.Invoke(null, new object[] { undoNames, redoNames });
            return (redo ? redoNames : undoNames).Count > 0;
        }
    }
}
