using System;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
#if UNITY_EDITOR_WIN
using System.Runtime.InteropServices;
#endif

namespace UnityMcpPro
{
    /// <summary>
    /// Makes sure that simulated input reaches the game. On Windows it is sent like real input,
    /// so without these checks it lands in whatever window is in front.
    /// </summary>
    public static class GameInput
    {
        private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        /// <summary>Throws when the game can't get input now. Puts the keyboard focus on the Game view.</summary>
        public static void Require()
        {
            if (!EditorApplication.isPlaying)
                throw new InvalidOperationException("The game is not running, so no input was sent. Call play_scene first.");
            var view = FindView();
            if (view == null)
                throw new InvalidOperationException("No Game view is open, so no input was sent. Open one with Window > General > Game.");
#if UNITY_EDITOR_WIN
            if (!OwnsWindow(GetForegroundWindow()))
                throw new InvalidOperationException("Unity is not the active window, so the input would go to another program; none was sent. " +
                    "Ask the user to click the Game view and leave it in front, then try again.");
#endif
            if (EditorWindow.focusedWindow != view) view.Focus();
        }

        /// <summary>Other systems: input is queued for the game, which can ignore it in the background.</summary>
        public static string BackgroundWarning()
            => UnityEditorInternal.InternalEditorUtility.isApplicationActive ? null
                : "Unity is not the active application. By default the game ignores input while it is in the background; check the result with get_input_state or a screenshot.";

        public static Vector2 Size => Handles.GetMainGameViewSize();

        /// <summary>x and y are pixels of the game, from the bottom left.</summary>
        public static void RequireInside(float x, float y)
        {
            var size = Size;
            if (x < 0 || y < 0 || x > size.x || y > size.y)
                throw new ArgumentException($"({x}, {y}) is outside the game, which is {size.x} x {size.y}. (0, 0) is the bottom left; nothing was sent.");
        }

        private static EditorWindow FindView()
        {
            // The base of the Game view and the device simulator.
            var type = typeof(EditorWindow).Assembly.GetType("UnityEditor.PlayModeView");
            if (type == null) return null;
            var main = type.GetMethod("GetMainPlayModeView", Any, null, Type.EmptyTypes, null)?.Invoke(null, null) as EditorWindow;
            return main != null ? main : Resources.FindObjectsOfTypeAll(type).OfType<EditorWindow>().FirstOrDefault();
        }

#if UNITY_EDITOR_WIN
        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int x, y; }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT point);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
        private const uint GA_ROOT = 2;

        /// <summary>The window of the Game view, which has the focus, and not one that floats over it.</summary>
        private static bool IsInFrontWindow(POINT point)
        {
            var window = WindowFromPoint(point);
            return OwnsWindow(window) && GetAncestor(window, GA_ROOT) == GetAncestor(GetForegroundWindow(), GA_ROOT);
        }

        private static bool OwnsWindow(IntPtr window)
        {
            if (window == IntPtr.Zero) return false;
            GetWindowThreadProcessId(window, out uint process);
            return process == (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        }

        /// <summary>
        /// Where the game's picture is on the screen, in pixels from the top left. It can be larger than the
        /// part of the view that shows it (visible). False when this Unity version doesn't tell.
        /// </summary>
        private static bool OnScreen(out Rect picture, out Rect visible)
        {
            picture = visible = default;
            var view = FindView();
            if (view == null) return false;
            var parent = typeof(EditorWindow).GetField("m_Parent", Any)?.GetValue(view);
            var origin = parent?.GetType().GetProperty("screenPosition", Any)?.GetValue(parent);
            var target = view.GetType().GetProperty("targetInParent", Any)?.GetValue(view);
            var area = view.GetType().GetProperty("viewInParent", Any)?.GetValue(view);
            if (!(origin is Rect o) || !(target is Rect t) || !(area is Rect a) || t.width <= 0 || t.height <= 0) return false;
            float scale = EditorGUIUtility.pixelsPerPoint;
            picture = new Rect((o.position + t.position) * scale, t.size * scale);
            visible = new Rect((o.position + a.position) * scale, a.size * scale);
            return true;
        }

        public static void MoveCursor(float x, float y)
        {
            RequireInside(x, y);
            if (Cursor.lockState == CursorLockMode.Locked)
                throw new InvalidOperationException("The game has locked the mouse pointer, so it has no position. Use action 'move' with relative: true.");
            if (!OnScreen(out var picture, out var visible)) throw new InvalidOperationException(
                "The place of the Game view on the screen could not be found, so the mouse was not moved. Dock the Game view (not the simulator), or use relative: true.");
            var size = Size;
            var target = new POINT
            {
                x = Mathf.FloorToInt(picture.x + Mathf.Min(x, size.x - 1) / size.x * picture.width),
                y = Mathf.FloorToInt(picture.y + (1f - Mathf.Max(y, 1) / size.y) * picture.height)
            };
            if (!visible.Contains(new Vector2(target.x, target.y)))
                throw new InvalidOperationException($"({x}, {y}) of the game is outside the visible part of the Game view; nothing was sent. Set its Scale slider back to the smallest value.");
            if (!IsInFrontWindow(target))
                throw new InvalidOperationException($"({x}, {y}) of the game is covered by another window or outside the screen; nothing was sent.");
            if (!SetCursorPos(target.x, target.y))
                throw new InvalidOperationException("Windows refused to move the mouse pointer; nothing was sent.");
        }

        /// <summary>A button press goes to what is under the pointer.</summary>
        public static void RequireCursorOverGame()
        {
            if (Cursor.lockState == CursorLockMode.Locked) return;
            if (!GetCursorPos(out var at) || !IsInFrontWindow(at) || !OnScreen(out var picture, out var visible) ||
                !picture.Contains(new Vector2(at.x, at.y)) || !visible.Contains(new Vector2(at.x, at.y)))
                throw new InvalidOperationException("The mouse pointer is not over the game, so nothing was sent. Pass x and y (pixels of the game, from the bottom left).");
        }
#endif
    }
}
