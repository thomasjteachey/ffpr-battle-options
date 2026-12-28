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
        static string testHp;                     // tests: the HP everybody shows (the widest there is)

        static GameObject panel, panelMenu;
        static RectTransform window, handAnchor;
        static Image backing, back, frame;
        static Last.UI.Cursor hand;
        static readonly List<(RectTransform Cell, RectTransform Body, Image Art, Text Hp)> cells = new();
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

            window = MissablesWindow.Box(root, "Window", new Vector2(0.5f, 0.62f), new Vector2(0.5f, 0.62f));
            var backingRect = EnemyAtb.Part(window, "Backing", new Color(0.03f, 0.04f, 0.10f), out backing);
            backingRect.offsetMin = new Vector2(4f, 4f);
            backingRect.offsetMax = new Vector2(-4f, -4f);
            EnemyAtb.Part(window, "Fill", Color.clear, out back);
            EnemyAtb.Part(window, "Frame", Color.clear, out frame);
            CombatLog.PanelFrame(menu, BattleWindowStyle.ThemeFrame(), backing, back, frame);

            // HP in the face and the size of the party window's own numbers, whatever the menu font (the Steam Deck, 12-28: a
            // size of ours was half as big again as the battle's in the wide SNES face, and the numbers ran into each other)
            var sample = PartyNumbers(menu, root, out float size);
            var canvas = panel.GetComponentInParent<Canvas>()?.rootCanvas?.GetComponent<RectTransform>();
            float height = canvas != null && canvas.rect.height > 0f ? canvas.rect.height : 1080f;
            if (size <= 0f) size = Mathf.Round(height * 24f / 1080f);
            // a pixel of the sprites as large as on the field, in whole pixels of the screen
            float pixel = Mathf.Max(1f, Mathf.Round(Screen.height / 216f)) * height / Mathf.Max(1, Screen.height);
            foreach (var choice in choices)
            {
                var cell = MissablesWindow.Box(window, choice.Name, new Vector2(0f, 1f), new Vector2(0f, 1f));
                var picture = EnemyAtb.Part(cell, "Sprite", Color.white, out var image);
                image.sprite = Look(BattlePlugManager.Instance(), choice);
                image.enabled = image.sprite != null;
                cells.Add((cell, MissablesWindow.Box(cell, "Body", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f)), image, Label(cell, "HP", size * 1.4f, sample, size)));
            }
            handAnchor = MissablesWindow.Box(window, "Hand", Vector2.zero, Vector2.zero);
            Fill();
            // a place is as wide as the widest HP and a gap, and never too narrow for the hand between two fighters
            float text = 0f, bodyHigh = Figure.y * pixel;
            foreach (var cell in cells) text = Mathf.Max(text, cell.Hp.preferredWidth);
            float wide = Mathf.Ceil(Mathf.Max(text + size * 1.2f, (Figure.x + HandWide) * pixel)), high = Mathf.Ceil(bodyHigh + size * 2.2f);
            // the hand stays inside the frame at the first fighter too
            float pad = Mathf.Ceil(Mathf.Max(size, (Figure.x * 0.5f + HandWide + 3f) * pixel - wide * 0.5f)), above = size;
            float room = (canvas != null && canvas.rect.width > 0f ? canvas.rect.width : height * 16f / 9f) * 0.94f - pad * 2f;
            columns = Mathf.Clamp(Mathf.FloorToInt(room / wide), 1, Math.Min(choices.Count, 5));
            int rows = (choices.Count + columns - 1) / columns;
            window.sizeDelta = new Vector2(wide * columns + pad * 2f, high * rows + above * 2f);
            for (int i = 0; i < cells.Count; i++)
            {
                var cell = cells[i].Cell;
                float left = pad + wide * (i % columns), top = above + high * (i / columns);
                cell.offsetMin = new Vector2(left, -top - high);
                cell.offsetMax = new Vector2(left + wide, -top);
                var picture = cells[i].Art.rectTransform;
                var drawn = cells[i].Art.sprite != null ? cells[i].Art.sprite.rect.size : Figure;
                picture.anchorMin = picture.anchorMax = new Vector2(0.5f, 0f);
                picture.pivot = new Vector2(0.5f, 0f);
                picture.anchoredPosition = new Vector2(0f, size * 1.7f);
                picture.sizeDelta = drawn * pixel;
                var body = cells[i].Body;   // what the hand points at
                body.pivot = new Vector2(0.5f, 0f);
                body.anchoredPosition = picture.anchoredPosition;
                body.sizeDelta = Figure * pixel;
            }
        }

        // A fighter in their sprite's pixels (the sprite has empty space around them), and the hand beside them
        static readonly Vector2 Figure = new(20f, 24f);
        const float HandWide = 13f;

        // The numbers of the battle's own party window: the face and size most of them have, as they are drawn now
        static Text PartyNumbers(GameObject menu, RectTransform root, out float size)
        {
            var counts = new Dictionary<(IntPtr, int), int>();
            Text best = null;
            int most = 0;
            size = 0f;
            foreach (var label in menu.GetComponentsInChildren<Text>(false))
            {
                if (label == null || !label.enabled || label.font == null || !BattleSummary.IsNumber(label.text)) continue;
                int drawn = Mathf.RoundToInt(BattleSummary.Drawn(label, root));
                if (drawn < 8) continue;
                var kind = (label.font.Pointer, drawn);
                counts.TryGetValue(kind, out int count);
                counts[kind] = ++count;
                if (count > most) { most = count; best = label; size = drawn; }
            }
            return best;
        }

        // The battle's own stance, as the fighters on the field have it; facing the camera when a sheet lacks it
        static readonly string[] Stances = { "WalkL_02", "WalkL_00", "Default_00" };

        static Sprite Look(BattlePlugManager battle, OwnedCharacterData who)
        {
            try
            {
                var sprites = battle.InstantiateManager.LoadPlayerMotions(who.characterStatusId, who.JobId, default);
                foreach (var name in Stances)
                    if (sprites != null && sprites.ContainsKey(name) && sprites[name] != null) return sprites[name];
                return null;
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
            Fill();
            if (picked < cells.Count) MissablesWindow.PointAt(ref hand, handAnchor, cells[picked].Body);
        }

        static void Fill()
        {
            for (int i = 0; i < cells.Count && i < choices.Count; i++)
            {
                var p = choices[i].Parameter;
                Write(cells[i].Hp, testHp ?? $"{p.CurrentHP}/{p.ConfirmedMaxHp()}");
                var color = Down(p) ? Gray : Color.white;
                if (cells[i].Hp.color != color) cells[i].Hp.color = color;
                if (cells[i].Art.color != color) cells[i].Art.color = color;
            }
        }

        // tests: what doesn't fit, measured from what is drawn ("" when all does)
        static string Misfits()
        {
            var bad = new List<string>();
            if (panel == null || window == null) return "";
            float room = window.rect.width;
            var ends = new Dictionary<int, float>();
            for (int i = 0; i < cells.Count; i++)
            {
                float middle = cells[i].Cell.offsetMin.x + cells[i].Cell.rect.width * 0.5f, wide = cells[i].Hp.preferredWidth * 0.5f;
                int row = i / columns;
                if (middle - wide < 8f || middle + wide > room - 8f) bad.Add($"{cells[i].Hp.text} leaves the window");
                if (ends.TryGetValue(row, out float end) && middle - wide < end + 4f) bad.Add($"{cells[i].Hp.text} touches the one before");
                ends[row] = middle + wide;
            }
            if (hand?.image?.rectTransform is { } finger)
            {
                float left = window.InverseTransformPoint(finger.TransformPoint(new Vector3(finger.rect.xMin, 0f, 0f))).x;
                if (left < window.rect.xMin + 4f) bad.Add($"the hand is {window.rect.xMin + 4f - left:F0} over the frame");
            }
            return string.Join(", ", bad);
        }

        static void Write(Text label, string text) { if (label.text != text) label.text = text; }
    }
}
#endif
