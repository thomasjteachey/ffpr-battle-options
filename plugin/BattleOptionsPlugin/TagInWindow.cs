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
    // Tag In's window: who can come in, each as their battle sprite with their HP under it (the user, 12-28: no title, no
    // names), in the look of the battle's own windows. The arrows pick, Action calls them in, Cancel goes back to the
    // commands. Whoever is KO'd or petrified is grey.
    sealed partial class TagIn
    {
        static bool open;
        static readonly FreshKeys keys = new();   // the press that chose Tag In doesn't also choose who comes in
        static readonly List<OwnedCharacterData> choices = new();
        static IntPtr actor;                      // whose turn it is; the window closes when it ends (a KO, a battle's end)
        static int picked, columns = 1;
        static Vector2Int held;                   // the arrow held down: across, down
        static float repeatAt;

        static GameObject panel, panelMenu;
        static RectTransform window, handAnchor;
        static Image backing, back, frame;
        static Last.UI.Cursor hand;
        static readonly List<(RectTransform Cell, Image Art, Text Hp)> cells = new();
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
            held = default;
            keys.Spend();
        }

        static void Close()
        {
            if (panel != null) UnityEngine.Object.Destroy(panel);
            panel = null;
            hand = null;
            cells.Clear();
            foreach (var pointer in ownSized) RetroMenuFonts.OwnSized.Remove(pointer);
            ownSized.Clear();
            if (!open) return;
            open = false;
            keys.Spend();
            MenuKeys.ModalClosed();
        }

        static void Move(int across, int down)
        {
            int count = choices.Count;
            if (count == 0) return;
            if (count <= columns) { across += down; down = 0; }   // one row: up and down go along it too
            if (across != 0) picked = (picked + across + count) % count;
            if (down == 0) return;
            int rows = (count + columns - 1) / columns;
            picked = Math.Min((picked / columns + down + rows) % rows * columns + picked % columns, count - 1);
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
            ReadArrows();
            int clicked = Clicked();
            if (clicked >= 0) picked = clicked;
            Draw();
            if (clicked >= 0 || keys.Pressed(MenuKey.Action)) Choose();
        }

        static void ReadArrows()
        {
            var way = keys.Held(MenuKey.Left) ? new Vector2Int(-1, 0) : keys.Held(MenuKey.Right) ? new Vector2Int(1, 0)
                : keys.Held(MenuKey.Up) ? new Vector2Int(0, -1) : keys.Held(MenuKey.Down) ? new Vector2Int(0, 1) : default;
            if (way == default) { held = default; return; }
            if (way != held) { held = way; repeatAt = Time.unscaledTime + 0.3f; }
            else if (Time.unscaledTime >= repeatAt) repeatAt = Time.unscaledTime + 0.09f;
            else return;
            Move(way.x, way.y);
        }

        // the one the mouse has just clicked, or -1
        static int Clicked()
        {
            var mouse = Mouse.current;
            if (mouse == null || !mouse.leftButton.wasPressedThisFrame) return -1;
            var canvas = panel.GetComponentInParent<Canvas>()?.rootCanvas;
            var camera = canvas == null || canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            var at = mouse.position.ReadValue();
            for (int i = 0; i < cells.Count; i++)
                if (RectTransformUtility.RectangleContainsScreenPoint(cells[i].Cell, at, camera)) return i;
            return -1;
        }

        static void Create(GameObject menu, RectTransform parent)
        {
            if (panel != null) UnityEngine.Object.Destroy(panel);
            cells.Clear();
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
            float size = Mathf.Round((height > 0f ? height : 1080f) * 36f / 1080f), pad = size * 0.8f;
            // one fighter: room for the hand beside a sprite as large as on the field; its picture has empty space over the head
            float wide = size * 6.2f, art = size * 3.6f, spare = size * 0.6f, high = art + size * 1.3f - spare;
            columns = Math.Min(choices.Count, 5);
            int rows = (choices.Count + columns - 1) / columns;
            window = MissablesWindow.Box(root, "Window", new Vector2(0.5f, 0.62f), new Vector2(0.5f, 0.62f));
            window.sizeDelta = new Vector2(wide * columns + pad * 2f, high * rows + pad * 2f);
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
            var battle = BattlePlugManager.Instance();
            for (int i = 0; i < choices.Count; i++)
            {
                var cell = MissablesWindow.Box(window, choices[i].Name, new Vector2(0f, 1f), new Vector2(0f, 1f));
                float left = pad + wide * (i % columns), top = pad + high * (i / columns);
                cell.offsetMin = new Vector2(left, -top - high);
                cell.offsetMax = new Vector2(left + wide, -top);
                var picture = EnemyAtb.Part(cell, "Sprite", Color.white, out var image);
                var sprite = Look(battle, choices[i]);
                image.sprite = sprite;
                image.enabled = sprite != null;
                float tall = sprite != null ? sprite.rect.height : 24f, times = Mathf.Max(1f, Mathf.Floor(art / tall));   // whole pixels
                picture.anchorMin = picture.anchorMax = new Vector2(0.5f, 0f);
                picture.pivot = new Vector2(0.5f, 0f);
                picture.anchoredPosition = new Vector2(0f, size * 1.3f);
                picture.sizeDelta = new Vector2((sprite != null ? sprite.rect.width : 24f) * times, tall * times);
                cells.Add((cell, image, Label(cell, "HP", size * 1.3f, sample, size)));
            }
            handAnchor = MissablesWindow.Box(window, "Hand", Vector2.zero, Vector2.zero);
        }

        // how a fighter stands in battle (the sprite the game would bring them in with)
        static Sprite Look(BattlePlugManager battle, OwnedCharacterData who)
        {
            try
            {
                var sprites = battle.InstantiateManager.LoadPlayerMotions(who.characterStatusId, who.JobId, default);
                return sprites != null && sprites.ContainsKey("Default_00") ? sprites["Default_00"] : null;
            }
            catch (Exception e) { Hooks.WarnOnce("tag in sprite", e); return null; }
        }

        // a label along the bottom of its fighter's place
        static Text Label(RectTransform cell, string name, float height, Text sample, float size)
        {
            var rect = EnemyAtb.NewText(cell, name, TextAnchor.MiddleCenter, out var label);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = new Vector2(1f, 0f);
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = new Vector2(0f, height);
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
            for (int i = 0; i < cells.Count && i < choices.Count; i++)
            {
                var p = choices[i].Parameter;
                Write(cells[i].Hp, $"{p.CurrentHP}/{p.ConfirmedMaxHp()}");
                var color = Down(p) ? Gray : Color.white;
                if (cells[i].Hp.color != color) cells[i].Hp.color = color;
                if (cells[i].Art.color != color) cells[i].Art.color = color;
            }
            if (picked < cells.Count) MissablesWindow.PointAt(ref hand, handAnchor, cells[picked].Art.rectTransform);
        }

        static void Write(Text label, string text) { if (label.text != text) label.text = text; }
    }
}
#endif
