using System;
using System.Collections.Generic;
using System.Linq;
using PrKit;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using MenuKey = Il2CppSystem.Input.Key;

namespace BattleOptions
{
    sealed partial class CombatLog : Feature
    {
        const float StickDeadZone = 0.35f;
        static bool open, followLatest;
        static int revision, drawnRevision = -1, firstEntry, measuredFirst;
        static int menuDirection;
        static float repeatAt;
        static float scroll, viewHeight, measuredWidth, shownThumb;
        static readonly List<float> rowOffsets = new() { 0 };
        static readonly List<Text> rows = new();
        static GameObject panel, source;
        static RectTransform rect, viewport;
        static Image backing, back, frame;
        static Text title, position, footer;
        static Scrollbar scrollbar;
        static Text fontSource;
        static Font measuredFont;
        static int measuredSize;
        static FontStyle measuredStyle;
        static bool styleDirty;
        static Sprite themedFrame;
        static int colorKey = -1;
        public override void Update()
        {
            try
            {
                MenuKeys.UpdateModalRelease();
                if (!CaptureEnabled) { Close(); return; }
                if (Time.frameCount % 6 == 0) CaptureConditions();
                var keyboard = Keyboard.current;
                var pad = Gamepad.current;
                if (OpenShortcut()) Toggle();
                if (!open) return;
                if (MenuKeys.Pressed(MenuKey.Cancel)) { Close(); return; }

                var menu = BattleWindowStyle.MenuRoot();
                if (menu == null || !menu.activeInHierarchy) { Close(); return; }
                var parent = menu.transform.parent?.TryCast<RectTransform>();
                if (parent == null) { Close(); return; }
                if (panel == null || source != menu || panel.transform.parent != parent) Create(menu, parent);
                PrepareLayout();

                if (scrollbar.value != shownThumb) Seek((1 - scrollbar.value) * ScrollLimit);
                float wheel = Mouse.current?.scroll.ReadValue().y ?? 0f;
                if (wheel != 0) StepRows(-(int)Mathf.Sign(wheel) * 3);
                float stick = pad?.rightStick.ReadValue().y ?? 0f;
                if (Mathf.Abs(stick) > StickDeadZone)
                {
                    menuDirection = 0;
                    float strength = Mathf.InverseLerp(StickDeadZone, 1, Mathf.Abs(stick));
                    Seek(scroll - Mathf.Sign(stick) * strength * 14 * LineHeight * Time.unscaledDeltaTime);
                }
                else ScrollWithMenuKeys();
                if (keyboard?.homeKey.wasPressedThisFrame == true) Seek(0);
                else if (keyboard?.endKey.wasPressedThisFrame == true) Seek(ScrollLimit);
                else if (keyboard?.pageUpKey.wasPressedThisFrame == true || MenuKeys.Pressed(MenuKey.PageUp))
                    Seek(scroll - viewHeight + LineHeight);
                else if (keyboard?.pageDownKey.wasPressedThisFrame == true || MenuKeys.Pressed(MenuKey.PageDown))
                    Seek(scroll + viewHeight - LineHeight);
                DrawRows();
            }
            catch (Exception e)
            {
                Close();
                Hooks.WarnOnce("combat log window", e);
            }
        }

        static void Toggle()
        {
            if (open) { Close(); return; }
            if (!CanOpen()) return;
            open = true;
            followLatest = true;
            drawnRevision = -1;
        }

        static bool CanOpen() => CaptureEnabled && BattleWindowStyle.MenuRoot()?.activeInHierarchy == true;
        static bool OpenShortcut() => Keyboard.current?.lKey.wasPressedThisFrame == true ||
            Gamepad.current?.rightStickButton.wasPressedThisFrame == true;

        static void Close()
        {
            if (!open) return;
            open = false;
            menuDirection = 0;
            if (panel != null && panel.activeSelf) panel.SetActive(false);
            MenuKeys.ModalClosed();
        }

        static float ScrollLimit => Math.Max(0, rowOffsets[^1] - viewHeight);
        static float LineHeight => rows[0].fontSize * 1.2f;

        static void Seek(float offset)
        {
            scroll = Mathf.Clamp(offset, 0, ScrollLimit);
            followLatest = scroll >= ScrollLimit;
        }

        // The row drawn at the top: the one the offset falls in, or at the bottom the first row that lets every later
        // row fit. Rows are drawn from its start, so the top row is never cut through its letters.
        static int ShownRow()
        {
            if (scroll < ScrollLimit) return RowAt(scroll);
            int row = RowAt(ScrollLimit);
            return rowOffsets[row] < ScrollLimit && row + 1 < rowOffsets.Count - 1 ? row + 1 : row;
        }

        // a step of whole rows (a wrapped entry is a taller row)
        static void StepRows(int count) =>
            Seek(rowOffsets[Math.Clamp(ShownRow() + count, 0, Math.Max(0, rowOffsets.Count - 2))]);

        static void ScrollWithMenuKeys()
        {
            int direction = MenuKeys.Held(MenuKey.Up) ? -1 : MenuKeys.Held(MenuKey.Down) ? 1 : 0;
            if (direction == 0) { menuDirection = 0; return; }
            if (direction != menuDirection)
            {
                menuDirection = direction;
                repeatAt = Time.unscaledTime + 0.28f;
                StepRows(direction);
            }
            else if (Time.unscaledTime >= repeatAt)
                Seek(scroll + direction * 11 * LineHeight * Time.unscaledDeltaTime);
        }

        static void Create(GameObject menu, RectTransform parent)
        {
            if (panel != null) UnityEngine.Object.Destroy(panel);
            source = menu;
            panel = new GameObject("BattleOptions Combat Log") { layer = parent.gameObject.layer };
            var root = panel.AddComponent<RectTransform>();
            root.SetParent(parent, false);
            root.anchorMin = Vector2.zero;
            root.anchorMax = Vector2.one;
            root.offsetMin = root.offsetMax = Vector2.zero;
            panel.AddComponent<LayoutElement>().ignoreLayout = true;
            EnemyAtb.Part(root, "Modal input", Color.clear, out var shield);
            shield.raycastTarget = true;
            rect = new GameObject("Window") { layer = panel.layer }.AddComponent<RectTransform>();
            rect.SetParent(root, false);
            rect.anchorMin = new Vector2(0.10f, 0.35f);
            rect.anchorMax = new Vector2(0.90f, 0.94f);
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            var backingRect = EnemyAtb.Part(rect, "Backing", new Color(0.03f, 0.04f, 0.10f), out backing);
            backingRect.offsetMin = new Vector2(4f, 4f);
            backingRect.offsetMax = new Vector2(-4f, -4f);
            EnemyAtb.Part(rect, "Fill", Color.clear, out back);
            EnemyAtb.Part(rect, "Frame", Color.clear, out frame);
            title = Label("Title", 0.81f, 0.95f, TextAnchor.MiddleLeft);
            title.text = "Combat Log";
            position = Label("Scroll position", 0.81f, 0.95f, TextAnchor.MiddleRight);
            footer = Label("Controls", 0.04f, 0.16f, TextAnchor.MiddleLeft);
            footer.text = "D-pad / right stick / wheel to scroll    ·    Cancel to close";

            viewport = new GameObject("Entries") { layer = panel.layer }.AddComponent<RectTransform>();
            viewport.SetParent(rect, false);
            viewport.anchorMin = new Vector2(0.045f, 0.19f);
            viewport.anchorMax = new Vector2(0.925f, 0.78f);
            viewport.offsetMin = viewport.offsetMax = Vector2.zero;
            viewport.gameObject.AddComponent<RectMask2D>();
            rows.Clear();
            rows.Add(NewRow());
            rowOffsets.Clear();
            rowOffsets.Add(0);
            measuredFirst = firstEntry;

            var track = EnemyAtb.Part(rect, "Scroll track", new Color(0f, 0f, 0f, 0.52f), out var trackImage);
            track.anchorMin = new Vector2(0.955f, 0.19f);
            track.anchorMax = new Vector2(0.955f, 0.78f);
            track.offsetMin = new Vector2(-8, 0);
            track.offsetMax = new Vector2(8, 0);
            trackImage.raycastTarget = true;
            EnemyAtb.Part(track, "Sliding area", Color.clear, out var slidingArea);
            slidingArea.rectTransform.offsetMin = new Vector2(2, 2);
            slidingArea.rectTransform.offsetMax = new Vector2(-2, -2);
            var handle = EnemyAtb.Part(slidingArea.rectTransform, "Thumb", new Color(0.86f, 0.92f, 1f), out var thumb);
            scrollbar = track.gameObject.AddComponent<Scrollbar>();
            scrollbar.direction = Scrollbar.Direction.BottomToTop;
            scrollbar.targetGraphic = thumb;
            scrollbar.handleRect = handle;
            scrollbar.navigation = new Navigation { mode = Navigation.Mode.None };
            scrollbar.SetValueWithoutNotify(shownThumb = 0);
            fontSource = null;
            measuredFont = null;
            styleDirty = true;
            drawnRevision = -1;
        }

        static Text NewRow()
        {
            var row = EnemyAtb.NewText(viewport, "Entry", TextAnchor.UpperLeft, out var label);
            row.anchorMin = new Vector2(0, 1);
            row.anchorMax = Vector2.one;
            row.pivot = new Vector2(0, 1);
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.lineSpacing = 1.12f;
            return label;
        }

        static Text Label(string name, float low, float high, TextAnchor anchor)
        {
            var labelRect = EnemyAtb.NewText(rect, name, anchor, out var label);
            labelRect.anchorMin = new Vector2(0.045f, low);
            labelRect.anchorMax = new Vector2(0.955f, high);
            labelRect.offsetMin = labelRect.offsetMax = Vector2.zero;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            label.supportRichText = false;
            return label;
        }

        static void PrepareLayout()
        {
            if (!panel.activeSelf) panel.SetActive(true);
            var root = panel.transform;
            if (root.GetSiblingIndex() != root.parent.childCount - 1) root.SetAsLastSibling();
            var sprite = BattleWindowStyle.ThemeFrame();
            if (styleDirty || themedFrame != sprite || colorKey != WindowColor.Key)
            {
                themedFrame = sprite;
                colorKey = WindowColor.Key;
                PanelFrame();
                styleDirty = false;
            }

            // Only the face comes from the game's own labels (the first sizeable one), never the size.
            if (fontSource == null || fontSource.font == null)
            {
                foreach (var label in source.GetComponentsInChildren<Text>(true))
                {
                    if (label == null || label.font == null || label.fontSize < 24) continue;
                    fontSource = label;
                    if (label.gameObject.activeInHierarchy && !string.IsNullOrWhiteSpace(label.text)) break;
                }
            }
            SetFont(title, 1.28f);
            SetFont(position, 0.93f);
            SetFont(footer, 0.93f);

            var measure = rows[0];
            SetFont(measure, 1.13f);
            float width = viewport.rect.width;
            bool resized = viewHeight != viewport.rect.height;
            viewHeight = viewport.rect.height;
            bool reflow = measuredWidth != width || measuredFont != measure.font ||
                measuredSize != measure.fontSize || measuredStyle != measure.fontStyle;
            if (!reflow && !resized && drawnRevision == revision) return;
            int anchor = RowAt(scroll) + measuredFirst;
            float inset = scroll - rowOffsets[anchor - measuredFirst];
            if (reflow || measuredFirst != firstEntry)
            {
                rowOffsets.Clear();
                rowOffsets.Add(0);
                measuredFirst = firstEntry;
                measuredWidth = width;
                measuredFont = measure.font;
                measuredSize = measure.fontSize;
                measuredStyle = measure.fontStyle;
            }
            var settings = measure.GetGenerationSettings(new Vector2(width, 0));
            for (int i = rowOffsets.Count - 1; i < entries.Count; i++)
            {
                float height = measure.cachedTextGeneratorForLayout.GetPreferredHeight(entries[i].Styled, settings)
                    / measure.pixelsPerUnit;
                rowOffsets.Add(rowOffsets[^1] + Math.Max(LineHeight, height + 2f));
            }
            int index = Math.Clamp(anchor - firstEntry, 0, rowOffsets.Count - 1);
            scroll = followLatest ? ScrollLimit : Mathf.Clamp(rowOffsets[index] + inset, 0, ScrollLimit);
            drawnRevision = revision;
        }

        static int RowAt(float offset)
        {
            int index = rowOffsets.BinarySearch(offset);
            return Math.Clamp(index >= 0 ? index : ~index - 1, 0, Math.Max(0, rowOffsets.Count - 2));
        }

        static void DrawRows()
        {
            int first = ShownRow(), next = first;
            float top = rowOffsets[first];
            // only rows that fit whole (the first always shows, even when taller than the window)
            for (; next < entries.Count && (next == first || rowOffsets[next + 1] <= top + viewHeight + 0.5f); next++)
            {
                int slot = next - first;
                if (slot == rows.Count) rows.Add(NewRow());
                var row = rows[slot];
                if (!row.gameObject.activeSelf) row.gameObject.SetActive(true);
                SetFont(row, 1.13f);
                var rt = row.rectTransform;
                rt.anchoredPosition = new Vector2(0, top - rowOffsets[next]);
                rt.sizeDelta = new Vector2(0, rowOffsets[next + 1] - rowOffsets[next]);
                if (row.text != entries[next].Styled) row.text = entries[next].Styled;
            }
            for (int slot = next - first; slot < rows.Count; slot++)
                if (rows[slot].gameObject.activeSelf) rows[slot].gameObject.SetActive(false);
            string range = entries.Count > 0
                ? $"{first + 1}\u2013{next} of {entries.Count}" : "No entries";
            if (position.text != range) position.text = range;
            scrollbar.size = rowOffsets[^1] > 0 ? Mathf.Clamp(viewHeight / rowOffsets[^1], 0.08f, 1) : 1;
            scrollbar.SetValueWithoutNotify(shownThumb = ScrollLimit > 0 ? 1 - scroll / ScrollLimit : 0);
        }

        // Text sizes are fixed shares of the canvas the log is drawn on, never read from the game's labels: those
        // differ by game and by which battle window is up. 32 units on a 1080-unit canvas is the base.
        const float BaseShare = 32f / 1080f;

        static int BaseSize()
        {
            float height = CanvasHeight();
            return Mathf.RoundToInt((height > 0 ? height : 1080f) * BaseShare);
        }

        static float CanvasHeight()
        {
            var canvas = panel != null ? panel.GetComponentInParent<Canvas>()?.rootCanvas : null;
            return canvas != null ? canvas.GetComponent<RectTransform>()?.rect.height ?? 0f : 0f;
        }

        static void SetFont(Text label, float size)
        {
            if (fontSource == null) return;
            int pixels = Math.Max(12, Mathf.RoundToInt(BaseSize() * size));
            if (label.font != fontSource.font) label.font = fontSource.font;
            if (label.fontStyle != fontSource.fontStyle) label.fontStyle = fontSource.fontStyle;
            if (label.material != fontSource.material) label.material = fontSource.material;
            if (label.fontSize == pixels) return;
            label.fontSize = pixels;
        }

        static void PanelFrame()
        {
            backing.enabled = themedFrame == null;
            if (themedFrame != null)
            {
                Skin(frame, themedFrame, Image.Type.Sliced, Color.white);
                back.enabled = false;
                return;
            }

            Image nativeBorder = null, nativeFill = null;
            foreach (var image in source.GetComponentsInChildren<Image>(true))
            {
                if (image == null || image.sprite == null) continue;
                var native = BattleWindowStyle.NativeSprite(image) ?? image.sprite;
                if (native.name == "UI_Common_WindowFrame01") nativeBorder ??= image;
                if (native.name == "UI_Common_WindowFrame02" || native.name == "UI_Common_WindowFrame04") nativeFill ??= image;
                if (nativeBorder != null && nativeFill != null) break;
            }
            if (nativeBorder != null && nativeFill != null)
            {
                var fill = BattleWindowStyle.NativeSprite(nativeFill) ?? nativeFill.sprite;
                var tint = WindowColor.Custom ? WindowColor.Recolored(fill) : null;
                Skin(back, tint ?? fill, nativeFill.type, nativeFill.color);
                Skin(frame, nativeBorder.sprite, nativeBorder.type, nativeBorder.color);
                return;
            }

            Skin(back, null, Image.Type.Simple, WindowColor.Custom ? WindowColor.Chosen : new Color(0.04f, 0.06f, 0.18f, 0.98f));
            frame.enabled = false;
        }

        static void Skin(Image image, Sprite sprite, Image.Type type, Color color)
        {
            image.enabled = true;
            image.sprite = sprite;
            image.type = type;
            image.color = color;
            image.fillCenter = true;
        }

        internal static string Test(string action)
        {
            if (action == "toggle") Toggle();
            if (rows.Count > 0 && action == "older") StepRows(-3);
            if (rows.Count > 0 && action == "newer") StepRows(3);
            if (action == "oldest") Seek(0);
            if (action == "newest") Seek(ScrollLimit);
            return $"combat log: entries {entries.Count}; open {open}; drawn {panel != null && panel.activeInHierarchy}; " +
                $"visible {position?.text}; offset {scroll:F1}/{ScrollLimit:F1}; thumb {shownThumb:F2}; style {Settings.InterfaceStyle.Value}; font {fontSource?.font?.name} " +
                $"{(rows.Count > 0 ? rows[0].fontSize : 0)}/{title?.fontSize ?? 0}/{footer?.fontSize ?? 0} on canvas {CanvasHeight():0}; " +
                $"frame {(themedFrame != null ? "themed" : "default")}; latest {string.Join(" | ", entries.GetRange(Math.Max(0, entries.Count - 10), Math.Min(entries.Count, 10)).Select(e => e.Plain))}";
        }
    }
}
