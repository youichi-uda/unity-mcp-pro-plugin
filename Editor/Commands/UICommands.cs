#if HAS_UGUI
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

namespace UnityMcpPro
{
    public class UICommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            router.Register("create_canvas", CreateCanvas);
            router.Register("add_ui_element", AddUIElement);
            router.Register("set_rect_transform", SetRectTransform);
            router.Register("set_ui_text", SetUIText);
            router.Register("set_ui_image", SetUIImage);
            router.Register("add_ui_layout", AddUILayout);
        }

        private static object CreateCanvas(Dictionary<string, object> p)
        {
            string renderModeStr = GetStringParam(p, "render_mode", "ScreenSpaceOverlay");
            string name = GetStringParam(p, "name", "Canvas");
            string parentPath = GetStringParam(p, "parent");

            var go = new GameObject(name);
            Undo.RegisterCreatedObjectUndo(go, "MCP: Create Canvas");

            var canvas = go.AddComponent<Canvas>();
            switch (renderModeStr.ToLower())
            {
                case "screenspacecamera":
                case "camera":
                    canvas.renderMode = RenderMode.ScreenSpaceCamera;
                    break;
                case "worldspace":
                case "world":
                    canvas.renderMode = RenderMode.WorldSpace;
                    break;
                case "screenspaceoverlay":
                case "overlay":
                default:
                    canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                    break;
            }

            go.AddComponent<CanvasScaler>();
            go.AddComponent<GraphicRaycaster>();

            if (!string.IsNullOrEmpty(parentPath))
            {
                var parent = FindGameObject(parentPath);
                go.transform.SetParent(parent.transform, false);
            }

            string inputModule = EnsureEventSystem();

            return new Dictionary<string, object>
            {
                { "success", true },
                { "name", go.name },
                { "renderMode", canvas.renderMode.ToString() },
                { "path", GetGameObjectPath(go) },
                { "eventSystemInputModule", inputModule }
            };
        }

        // UI input module matching Player Settings > Active Input Handling.
        // ENABLE_INPUT_SYSTEM / ENABLE_LEGACY_INPUT_MANAGER are set by Unity from that
        // setting; HAS_INPUT_SYSTEM only says the package is installed. With the new
        // Input System as the only backend, StandaloneInputModule throws every frame,
        // so use InputSystemUIInputModule (resolved by reflection: no hard dependency).
        private static Type GetInputSystemUIModuleType()
        {
#if HAS_INPUT_SYSTEM && ENABLE_INPUT_SYSTEM
            return Type.GetType("UnityEngine.InputSystem.UI.InputSystemUIInputModule, Unity.InputSystem");
#else
            return null;
#endif
        }

        private static bool LegacyInputEnabled()
        {
#if ENABLE_LEGACY_INPUT_MANAGER
            return true;
#else
            return false;
#endif
        }

        /// <summary>
        /// Make sure the scene has an EventSystem with an input module that works with the
        /// project's active input handling. Returns the input module type name in use.
        /// </summary>
        internal static string EnsureEventSystem()
        {
            var newModuleType = GetInputSystemUIModuleType();
            var es = FindFirstObjectByTypeCompat<EventSystem>();
            if (es == null)
            {
                var esGo = new GameObject("EventSystem");
                Undo.RegisterCreatedObjectUndo(esGo, "MCP: Create EventSystem");
                es = esGo.AddComponent<EventSystem>();
            }

            var existing = es.GetComponent<BaseInputModule>();
            if (newModuleType != null)
            {
                if (existing != null && existing.GetType() == newModuleType)
                    return newModuleType.Name;
                // Swap a legacy module out when the old Input Manager is disabled
                // (it would throw InvalidOperationException every frame).
                if (existing is StandaloneInputModule && !LegacyInputEnabled())
                {
                    Undo.DestroyObjectImmediate(existing);
                    existing = null;
                }
                if (existing == null)
                {
                    Undo.AddComponent(es.gameObject, newModuleType);
                    return newModuleType.Name;
                }
                return existing.GetType().Name;
            }

            if (existing == null)
                existing = Undo.AddComponent<StandaloneInputModule>(es.gameObject);
            return existing.GetType().Name;
        }

        private static object AddUIElement(Dictionary<string, object> p)
        {
            string type = GetStringParam(p, "type", "Text");
            string parentPath = GetStringParam(p, "parent");
            string name = GetStringParam(p, "name");
            string text = GetStringParam(p, "text");
            string sizeStr = GetStringParam(p, "size");
            string posStr = GetStringParam(p, "position");

            if (string.IsNullOrEmpty(parentPath))
                throw new ArgumentException("parent is required (usually a Canvas path)");

            var parent = FindGameObject(parentPath);
            GameObject go;

            // The pictures that Unity's own menu uses. Without them the check mark of a Toggle is a
            // white square on a white square.
            Sprite Skin(string file) => AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/" + file + ".psd");
            var resources = new DefaultControls.Resources
            {
                standard = Skin("UISprite"),
                background = Skin("Background"),
                inputField = Skin("InputFieldBackground"),
                knob = Skin("Knob"),
                checkmark = Skin("Checkmark"),
                dropdown = Skin("DropdownArrow"),
                mask = Skin("UIMask")
            };

            switch (type.ToLower())
            {
                case "text":
                    go = DefaultControls.CreateText(resources);
                    if (!string.IsNullOrEmpty(text))
                        go.GetComponent<Text>().text = text;
                    break;
                case "image":
                    go = DefaultControls.CreateImage(resources);
                    break;
                case "button":
                    go = DefaultControls.CreateButton(resources);
                    if (!string.IsNullOrEmpty(text))
                    {
                        var btnText = go.GetComponentInChildren<Text>();
                        if (btnText != null) btnText.text = text;
                    }
                    break;
                case "toggle":
                    go = DefaultControls.CreateToggle(resources);
                    break;
                case "slider":
                    go = DefaultControls.CreateSlider(resources);
                    break;
                case "inputfield":
                case "input":
                    go = DefaultControls.CreateInputField(resources);
                    break;
                case "dropdown":
                    go = DefaultControls.CreateDropdown(resources);
                    break;
                case "scrollview":
                case "scroll":
                    go = DefaultControls.CreateScrollView(resources);
                    break;
                case "rawimage":
                    go = DefaultControls.CreateRawImage(resources);
                    break;
                case "panel":
                    go = DefaultControls.CreatePanel(resources);
                    break;
                case "scrollbar":
                    go = DefaultControls.CreateScrollbar(resources);
                    break;
                case "empty":
                    go = new GameObject("Empty", typeof(RectTransform));
                    break;
                default:
                    throw new ArgumentException($"Unknown UI element type: {type}. Use Text, Image, Button, Toggle, Slider, Scrollbar, InputField, Dropdown, ScrollView, RawImage, Panel " +
                        "or Empty (a RectTransform to group others). For TextMeshPro, add an Empty and then the TextMeshProUGUI component with add_component. Nothing was created.");
            }

            go.transform.SetParent(parent.transform, false);
            Undo.RegisterCreatedObjectUndo(go, $"MCP: Add UI {type}");

            if (!string.IsNullOrEmpty(name))
                go.name = name;

            var rt = go.GetComponent<RectTransform>();
            if (rt != null)
            {
                if (!string.IsNullOrEmpty(sizeStr))
                    rt.sizeDelta = TypeParser.ParseVector2(sizeStr);
                if (!string.IsNullOrEmpty(posStr))
                    rt.anchoredPosition = TypeParser.ParseVector2(posStr);
            }

            var result = new Dictionary<string, object>
            {
                { "success", true },
                { "name", go.name },
                { "type", type },
                { "path", GetGameObjectPath(go) }
            };
            if (go.GetComponentInParent<Canvas>(true) == null)
                result["warning"] = $"{parent.name} is not inside a Canvas, so this element is not drawn. Make one with create_canvas and use it as the parent.";
            return result;
        }

        private static object SetRectTransform(Dictionary<string, object> p)
        {
            string goPath = GetStringParam(p, "game_object_path");
            if (string.IsNullOrEmpty(goPath))
                throw new ArgumentException("game_object_path is required");

            var go = FindGameObject(goPath);
            var rt = go.GetComponent<RectTransform>();
            if (rt == null)
                throw new ArgumentException($"No RectTransform on {go.name}");

            RecordUndo(rt, "Set RectTransform");

            string anchoredPosStr = GetStringParam(p, "anchored_position");
            string sizeDeltaStr = GetStringParam(p, "size_delta");
            string anchorsMinStr = GetStringParam(p, "anchors_min");
            string anchorsMaxStr = GetStringParam(p, "anchors_max");
            string pivotStr = GetStringParam(p, "pivot");

            if (!string.IsNullOrEmpty(anchoredPosStr))
                rt.anchoredPosition = TypeParser.ParseVector2(anchoredPosStr);
            if (!string.IsNullOrEmpty(sizeDeltaStr))
                rt.sizeDelta = TypeParser.ParseVector2(sizeDeltaStr);
            if (!string.IsNullOrEmpty(anchorsMinStr))
                rt.anchorMin = TypeParser.ParseVector2(anchorsMinStr);
            if (!string.IsNullOrEmpty(anchorsMaxStr))
                rt.anchorMax = TypeParser.ParseVector2(anchorsMaxStr);
            if (!string.IsNullOrEmpty(pivotStr))
                rt.pivot = TypeParser.ParseVector2(pivotStr);

            EditorUtility.SetDirty(go);

            return new Dictionary<string, object>
            {
                { "success", true },
                { "gameObject", go.name },
                { "anchoredPosition", $"{rt.anchoredPosition.x},{rt.anchoredPosition.y}" },
                { "sizeDelta", $"{rt.sizeDelta.x},{rt.sizeDelta.y}" }
            };
        }

        private static TextAnchor ParseAnchor(string key, string value)
        {
            if (Enum.TryParse<TextAnchor>(value, true, out var anchor) && Enum.IsDefined(typeof(TextAnchor), anchor)) return anchor;
            throw new ArgumentException($"Unknown {key}: {value}. Use {string.Join(", ", Enum.GetNames(typeof(TextAnchor)))}. Nothing was changed.");
        }

        private static object SetUIText(Dictionary<string, object> p)
        {
            string goPath = GetStringParam(p, "game_object_path");
            string text = GetStringParam(p, "text");
            string colorStr = GetStringParam(p, "color");
            string alignStr = GetStringParam(p, "alignment");

            if (string.IsNullOrEmpty(goPath))
                throw new ArgumentException("game_object_path is required");

            var go = FindGameObject(goPath);
            var textComp = go.GetComponent<Text>();
            if (textComp == null)
                throw new ArgumentException($"No Text component on {go.name}");

            var alignment = string.IsNullOrEmpty(alignStr) ? textComp.alignment : ParseAnchor("alignment", alignStr);
            RecordUndo(textComp, "Set UI Text");

            if (text != null) textComp.text = text;
            if (p.ContainsKey("font_size"))
                textComp.fontSize = GetIntParam(p, "font_size", 14);
            if (!string.IsNullOrEmpty(colorStr))
                textComp.color = TypeParser.ParseColor(colorStr);
            textComp.alignment = alignment;

            EditorUtility.SetDirty(textComp);

            return Success($"Updated text on {go.name}");
        }

        private static object SetUIImage(Dictionary<string, object> p)
        {
            string goPath = GetStringParam(p, "game_object_path");
            string spritePath = GetStringParam(p, "sprite_path");
            string colorStr = GetStringParam(p, "color");
            string typeStr = GetStringParam(p, "type");

            if (string.IsNullOrEmpty(goPath))
                throw new ArgumentException("game_object_path is required");

            var go = FindGameObject(goPath);
            var image = go.GetComponent<Image>();
            if (image == null)
                throw new ArgumentException($"No Image component on {go.name}");

            Sprite sprite = null;
            if (!string.IsNullOrEmpty(spritePath))
            {
                sprite = AssetDatabase.LoadAssetAtPath<Sprite>(spritePath);
                if (sprite == null)
                    throw new ArgumentException(AssetDatabase.LoadAssetAtPath<Texture2D>(spritePath) != null
                        ? $"{spritePath} is a texture, not a sprite; nothing was changed. Set its texture type to Sprite first (set_texture_import)."
                        : $"No sprite at '{spritePath}'; nothing was changed.");
            }
            var type = image.type;
            if (!string.IsNullOrEmpty(typeStr) &&
                (!Enum.TryParse(typeStr, true, out type) || !Enum.IsDefined(typeof(Image.Type), type)))
                throw new ArgumentException($"Unknown image type: {typeStr}. Use: {string.Join(", ", Enum.GetNames(typeof(Image.Type)))}");
            var color = string.IsNullOrEmpty(colorStr) ? image.color : TypeParser.ParseColor(colorStr);

            RecordUndo(image, "Set UI Image");
            if (sprite != null) image.sprite = sprite;
            image.color = color;
            image.type = type;

            if (p.ContainsKey("raycast_target"))
                image.raycastTarget = GetBoolParam(p, "raycast_target", true);

            EditorUtility.SetDirty(image);

            return Success($"Updated image on {go.name}");
        }

        private static object AddUILayout(Dictionary<string, object> p)
        {
            string goPath = GetStringParam(p, "game_object_path");
            string type = GetStringParam(p, "type", "Vertical");

            if (string.IsNullOrEmpty(goPath))
                throw new ArgumentException("game_object_path is required");

            var go = FindGameObject(goPath);
            Type layoutType;
            switch (type.ToLower())
            {
                case "horizontal": layoutType = typeof(HorizontalLayoutGroup); break;
                case "vertical": layoutType = typeof(VerticalLayoutGroup); break;
                case "grid": layoutType = typeof(GridLayoutGroup); break;
                default: throw new ArgumentException($"Unknown layout type: {type}. Use Vertical, Horizontal or Grid. Nothing was changed.");
            }

            // Everything is read before anything is changed.
            string spacingStr = GetStringParam(p, "spacing");
            bool pair = layoutType == typeof(GridLayoutGroup) && spacingStr != null && spacingStr.Contains(",");
            var spacing = pair ? TypeParser.ParseVector2(spacingStr) : Vector2.one * GetFloatParam(p, "spacing");
            var padding = ParsePadding(GetStringParam(p, "padding"));
            string alignStr = GetStringParam(p, "child_alignment");
            var alignment = string.IsNullOrEmpty(alignStr) ? (TextAnchor?)null : ParseAnchor("child_alignment", alignStr);

            // Unity takes one layout group on an object.
            var layout = go.GetComponent<LayoutGroup>();
            if (layout != null && layout.GetType() != layoutType)
                throw new InvalidOperationException($"{go.name} already has a {layout.GetType().Name}, and an object can have only one layout group. Remove it first (execute_editor_script with UnityEngine.Object.DestroyImmediate), or put the new one on a child. Nothing was changed.");
            bool added = layout == null;
            if (added) layout = (LayoutGroup)Undo.AddComponent(go, layoutType);
            else RecordUndo(layout, "Set UI Layout");

            if (spacingStr != null)
            {
                if (layout is GridLayoutGroup grid) grid.spacing = spacing;
                else ((HorizontalOrVerticalLayoutGroup)layout).spacing = spacing.x;
            }
            if (padding != null) layout.padding = padding;
            if (alignment.HasValue) layout.childAlignment = alignment.Value;
            EditorUtility.SetDirty(layout);

            return new Dictionary<string, object>
            {
                { "success", true },
                { "gameObject", go.name },
                { "layoutType", layout.GetType().Name },
                { "added", added },
                { "padding", $"{layout.padding.left},{layout.padding.right},{layout.padding.top},{layout.padding.bottom}" }
            };
        }

        /// <summary>One number for all sides, or left,right,top,bottom. Null when there is none.</summary>
        private static RectOffset ParsePadding(string value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            var parts = value.Split(',');
            var sides = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++)
                if (!int.TryParse(parts[i].Trim(), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out sides[i])) { sides = new int[0]; break; }
            if (sides.Length == 1) return new RectOffset(sides[0], sides[0], sides[0], sides[0]);
            if (sides.Length == 4) return new RectOffset(sides[0], sides[1], sides[2], sides[3]);
            throw new ArgumentException($"padding must be one whole number for all sides or four as 'left,right,top,bottom', not '{value}'. Nothing was changed.");
        }
    }
}
#else
using System.Collections.Generic;

namespace UnityMcpPro
{
    public class UICommands : BaseCommand
    {
        public static void Register(CommandRouter router)
        {
            router.Register("create_canvas", NotAvailable);
            router.Register("add_ui_element", NotAvailable);
            router.Register("set_rect_transform", NotAvailable);
            router.Register("set_ui_text", NotAvailable);
            router.Register("set_ui_image", NotAvailable);
            router.Register("add_ui_layout", NotAvailable);
        }

        internal static object NotAvailable(Dictionary<string, object> p)
        {
            throw new System.InvalidOperationException(
                "This project does not have the Unity UI package (com.unity.ugui), which the UI tools need; nothing was changed. " +
                "Install it in Window > Package Manager and try again when Unity has compiled.");
        }
    }
}
#endif
