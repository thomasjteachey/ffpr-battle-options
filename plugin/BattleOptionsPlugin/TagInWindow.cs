#if FF6_BUILD
using System;
using System.Collections.Generic;
using Last.Battle;
using Last.Data.User;
using Last.UI;
using PrKit;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using MenuKey = Il2CppSystem.Input.Key;

namespace BattleOptions
{
    // Tag In's window: who can come in, with their level, HP and MP, in the look of the battle's own windows. Up and Down
    // pick, Action calls them in, Cancel goes back to the commands. Whoever is KO'd or petrified is grey.
    sealed partial class TagIn
    {
        static bool open;
        static readonly FreshKeys keys = new();   // the press that chose Tag In doesn't also choose who comes in
        static readonly List<OwnedCharacterData> choices = new();
        static IntPtr actor;                      // whose turn it is; the window closes when it ends (a KO, a battle's end)
        static int picked, held;
        static float repeatAt;

        static GameObject panel, panelMenu;
        static RectTransform window, handAnchor;
        static Image backing, back, frame;
        static Last.UI.Cursor hand;
        static readonly List<Text[]> lines = new();
        static readonly List<IntPtr> ownSized = new();

        static readonly Color Gray = new(0.55f, 0.55f, 0.6f);

        static void Open()
        {
            var battle = BattlePlugManager.Instance();
            var who = Acting();
            if (open || !Wanted(who)) return;
            choices.Clear();
            choices.AddRange(Bench(battle));
            actor = who.Pointer;
            picked = Math.Max(0, choices.FindIndex(c => !Down(c.Parameter)));
            open = true;
            held = 0;
            keys.Spend();
        }

        static void Close()
        {
            if (panel != null) UnityEngine.Object.Destroy(panel);
            panel = null;
            hand = null;
            lines.Clear();
            foreach (var pointer in ownSized) RetroMenuFonts.OwnSized.Remove(pointer);
            ownSized.Clear();
            if (!open) return;
            open = false;
            keys.Spend();
            MenuKeys.ModalClosed();
        }

        static void Move(int by)
        {
            if (choices.Count > 0) picked = (picked + by + choices.Count) % choices.Count;
        }

        static void Choose()
        {
            if (!open || picked < 0 || picked >= choices.Count || Down(choices[picked].Parameter)) return;
            var who = Acting();
            var next = choices[picked];
            Close();
            if (who != null && who.Pointer == actor) BeginSwap(who, next);
        }

        static void UpdateWindow()
        {
            if (!open) return;
            var battle = BattlePlugManager.Instance();
            var who = Acting();
            var menu = BattleWindowStyle.MenuRoot();
            var parent = menu != null ? menu.transform.parent?.TryCast<RectTransform>() : null;
            if (battle == null || !battle.IsBattle() || !On || who == null || who.Pointer != actor || !CanLeave(battle, who) ||
                parent == null || !menu.activeInHierarchy) { Close(); return; }
            if (panel == null || panelMenu != menu) Create(menu, parent);
            if (keys.Pressed(MenuKey.Cancel)) { Close(); return; }
            ReadUpDown();
            int clicked = Clicked();
            if (clicked >= 0) picked = clicked;
            Draw();
            if (clicked >= 0 || keys.Pressed(MenuKey.Action)) Choose();
        }

        static void ReadUpDown()
        {
            int way = keys.Held(MenuKey.Up) ? -1 : keys.Held(MenuKey.Down) ? 1 : 0;
            if (way == 0) { held = 0; return; }
            if (way != held) { held = way; repeatAt = Time.unscaledTime + 0.3f; Move(way); }
            else if (Time.unscaledTime >= repeatAt) { repeatAt = Time.unscaledTime + 0.09f; Move(way); }
        }

        // the line the mouse has just clicked, or -1
        static int Clicked()
        {
            var mouse = Mouse.current;
            if (mouse == null || !mouse.leftButton.wasPressedThisFrame) return -1;
            var canvas = panel.GetComponentInParent<Canvas>()?.rootCanvas;
            var camera = canvas == null || canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            var at = mouse.position.ReadValue();
            for (int i = 0; i < lines.Count; i++)
                if (RectTransformUtility.RectangleContainsScreenPoint(lines[i][0].rectTransform.parent.Cast<RectTransform>(), at, camera)) return i;
            return -1;
        }

        static void Create(GameObject menu, RectTransform parent)
        {
            if (panel != null) UnityEngine.Object.Destroy(panel);
            lines.Clear();
            hand = null;
            panelMenu = menu;
            panel = new GameObject("BattleOptions Tag In") { layer = parent.gameObject.layer };
            var root = panel.AddComponent<RectTransform>();
            root.SetParent(parent, false);
            root.anchorMin = Vector2.zero;
            root.anchorMax = Vector2.one;
            root.offsetMin = root.offsetMax = Vector2.zero;
            panel.AddComponent<LayoutElement>().ignoreLayout = true;
            EnemyAtb.Part(root, "Modal input", Color.clear, out var shield);
            shield.raycastTarget = true;

            float height = panel.GetComponentInParent<Canvas>()?.rootCanvas?.GetComponent<RectTransform>()?.rect.height ?? 0f;
            float size = Mathf.Round((height > 0f ? height : 1080f) * 36f / 1080f), line = size * 1.45f;
            window = MissablesWindow.Box(root, "Window", new Vector2(0.5f, 0.62f), new Vector2(0.5f, 0.62f));
            window.sizeDelta = new Vector2(size * 28f, line * (choices.Count + 1.2f) + size * 1.6f);
            var backingRect = EnemyAtb.Part(window, "Backing", new Color(0.03f, 0.04f, 0.10f), out backing);
            backingRect.offsetMin = new Vector2(4f, 4f);
            backingRect.offsetMax = new Vector2(-4f, -4f);
            EnemyAtb.Part(window, "Fill", Color.clear, out back);
            EnemyAtb.Part(window, "Frame", Color.clear, out frame);
            CombatLog.PanelFrame(menu, BattleWindowStyle.ThemeFrame(), backing, back, frame);

            Text sample = null;
            foreach (var label in menu.GetComponentsInChildren<Text>(true))
            {
                if (label == null || label.font == null || label.fontSize < 24) continue;
                sample = label;
                if (label.gameObject.activeInHierarchy && !string.IsNullOrWhiteSpace(label.text)) break;
            }
            float top = size * 0.8f;
            var head = Line(window, "Title", top, line, size);
            Label(head, "Text", 0f, 1f, TextAnchor.MiddleLeft, sample, size * 1.1f).text = Words.TagInTitle;
            for (int i = 0; i < choices.Count; i++)
            {
                var row = Line(window, choices[i].Name, top + line * (1.2f + i), line, size * 2.4f);
                lines.Add(new[]
                {
                    Label(row, "Name", 0f, 0.3f, TextAnchor.MiddleLeft, sample, size),
                    Label(row, "Level", 0.3f, 0.46f, TextAnchor.MiddleLeft, sample, size),
                    Label(row, "HP", 0.46f, 0.76f, TextAnchor.MiddleRight, sample, size),
                    Label(row, "MP", 0.76f, 1f, TextAnchor.MiddleRight, sample, size),
                });
            }
            handAnchor = MissablesWindow.Box(window, "Hand", Vector2.zero, Vector2.zero);
        }

        static RectTransform Line(RectTransform parent, string name, float down, float height, float left)
        {
            var row = MissablesWindow.Box(parent, name, new Vector2(0f, 1f), Vector2.one);
            row.offsetMin = new Vector2(left, -down - height);
            row.offsetMax = new Vector2(-height * 0.8f, -down);
            return row;
        }

        static Text Label(RectTransform row, string name, float low, float high, TextAnchor anchor, Text sample, float size)
        {
            var rect = EnemyAtb.NewText(row, name, anchor, out var label);
            rect.anchorMin = new Vector2(low, 0f);
            rect.anchorMax = new Vector2(high, 1f);
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            label.supportRichText = false;
            label.resizeTextForBestFit = false;
            RetroMenuFonts.OwnSized.Add(label.Pointer);   // sized here: the menu-font feature leaves it alone
            ownSized.Add(label.Pointer);
            if (sample != null)
            {
                label.font = sample.font;
                label.fontStyle = sample.fontStyle;
                label.material = sample.material;
            }
            label.fontSize = Mathf.RoundToInt(size);
            return label;
        }

        static void Draw()
        {
            if (panel.transform.GetSiblingIndex() != panel.transform.parent.childCount - 1) panel.transform.SetAsLastSibling();
            for (int i = 0; i < lines.Count && i < choices.Count; i++)
            {
                var p = choices[i].Parameter;
                Write(lines[i][0], choices[i].Name);
                Write(lines[i][1], $"LV {p.ConfirmedLevel()}");
                Write(lines[i][2], $"HP {p.CurrentHP}/{p.ConfirmedMaxHp()}");
                Write(lines[i][3], $"MP {p.CurrentMP}/{p.ConfirmedMaxMp()}");
                var color = Down(p) ? Gray : Color.white;
                foreach (var label in lines[i]) if (label.color != color) label.color = color;
            }
            if (picked < lines.Count) MissablesWindow.PointAt(ref hand, handAnchor, lines[picked][0].rectTransform);
        }

        static void Write(Text label, string text) { if (label.text != text) label.text = text; }
    }
}
#endif
