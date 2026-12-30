using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Last.Defaine;
using Last.Management;
using Last.UI.KeyInput;
using PrKit;
using UnityEngine;
using UnityEngine.UI;
using KeyHelpList = Il2CppSystem.Collections.Generic.List<Last.Management.KeyHelpIconManager.KeyHelpIconData>;
using MenuKey = Il2CppSystem.Input.Key;
using UiText = UnityEngine.UI.Text;

namespace BattleOptions
{
    // The Guide window (Missables.cs has the list): over the main menu, opened with Shortcut while the hand is on
    // the menu's own commands. One line per place or event, under a heading for each stage, with the selected line's
    // text below. Confirm reveals details for this row only. Also the field's one-line notice.
    static class MissablesWindow
    {
        const string HelpId = "MSG_EXTRA_OPTIONS_MISSABLES";
        const float TextShare = 34f / 1080f;      // of the canvas height, before the menu's own shrink (CombatLog's rule)
        const float NoticeSeconds = 6f;
        const int DetailLines = 7;

        sealed class Row { public string Heading; public Missables.Line Line; }

        sealed class Drawn { public RectTransform Root; public UiText Left, Right; }

        static MainMenuController menu;
        static bool open, revealed;
        static readonly FreshKeys keys = new FreshKeys();   // the press that opens the window doesn't also close it
        static int openedFrame, selected, top, shown;
        static readonly List<Row> rows = new List<Row>();
        static int detailFrom, detailRest;   // where the shown part of the text below starts, and where the next one does (0: none)
        static (string Text, int From) detailShown;
        static readonly List<Drawn> drawn = new List<Drawn>();
        static readonly List<IntPtr> ownSized = new List<IntPtr>();
        static GameObject layer;
        static RectTransform window, list;
        static Image backing, back, frame;
        static UiText title, totals, detail, more;
        static UiText fontSource;
        static RectTransform fingerAnchor;
        static Last.UI.Cursor finger;
        static int heldDirection;
        static float repeatAt;

        static readonly Color HeadingColor = new Color(0.66f, 0.85f, 1f);
        static readonly Color GoneColor = new Color(0.62f, 0.62f, 0.66f);
        static readonly Color SoonColor = new Color(1f, 0.86f, 0.45f);

        internal static void Apply(Harmony harmony)
        {
            MenuKeys.ApplyModal(harmony, () => open);
            Hooks.Patch(harmony, typeof(MainMenuController), nameof(MainMenuController.UpdateController),
                typeof(MissablesWindow), prefix: nameof(Update_Prefix));
            Hooks.Patch(harmony, typeof(MainMenuController), nameof(MainMenuController.SetKeyHelp),
                typeof(MissablesWindow), prefix: nameof(SetKeyHelp_Prefix), postfix: nameof(SetKeyHelp_Postfix));
        }

        // the main menu with the hand on its commands or the party, no screen of it open
        static bool OnRoster(MainMenuController controller) =>
            controller != null && controller.IsOpne && controller.stateMachine?.Current == MenuCommandId.Non;

        public static void Update_Prefix(MainMenuController __instance)
        {
            if (!Hooks.IsA<MainMenuController>(__instance)) return;
            try
            {
                menu = __instance;
                bool on = OnRoster(__instance);
                if (on && !wasOnRoster) __instance.GetComponentInChildren<StatusWindowController>()?.SetKeyHelp();
                wasOnRoster = on;
                if (!open && Settings.Missables?.Value == true && OnRoster(__instance) && keys.Pressed(MenuKey.Shortcut) && Missables.Wanted)
                    Open();
            }
            catch (Exception e) { Hooks.WarnOnce("missables menu", e); }
        }

        // The menu's own key hints, with ours first. The hint bar holds PageMaxCount hints and turns pages every two
        // seconds past that; there is room for one more, so the bar holds five while it takes this list.
        public static void SetKeyHelp_Prefix(MainMenuController __instance, ref KeyHelpList __0)
        {
            if (__0 == null || !Hooks.IsA<MainMenuController>(__instance)) return;
            try
            {
                if (Settings.Missables?.Value != true || __instance.stateMachine?.Current != MenuCommandId.Non || !Missables.Wanted) return;
                foreach (var row in __0) if (row?.MessageId == HelpId) return;
                var labels = Last.Management.MessageManager.Instance?.messageConclusionDictionary;   // a hint's label comes through here
                if (labels == null || !GameText.Set(HelpId, Words.MissablesName)) return;
                labels[HelpId] = HelpId;
                var with = new KeyHelpList();
                with.Add(KeyHelpIconManager.CreateIconData(HelpId, false, new[] { MenuKey.Shortcut }));
                foreach (var row in __0) with.Add(row);
                __0 = with;
                pageHints = KeyHelpController.PageMaxCount;
                KeyHelpController.PageMaxCount = pageHints + 1;
            }
            catch (Exception e) { Hooks.WarnOnce("missables key help", e); }
        }

        public static void SetKeyHelp_Postfix()
        {
            if (pageHints > 0) KeyHelpController.PageMaxCount = pageHints;
            pageHints = 0;
        }

        static int pageHints;   // the bar's own page size, while ours is in place
        static bool wasOnRoster;

        static void Open()
        {
            rows.Clear();
            revealed = false;
            detailFrom = detailRest = 0;
            detailShown = default;
            Missables.Stage? stage = null;
            foreach (var line in Missables.Build())
            {
                if (stage != line.Stage)
                {
                    stage = line.Stage;
                    rows.Add(new Row { Heading = stage switch
                    {
                        Missables.Stage.ClosingSoon => "Missable - closing soon",
                        Missables.Stage.Guide => "Right now",
                        Missables.Stage.Open => "Missable - still available",
                        Missables.Stage.Side => "Optional paths",
                        Missables.Stage.Explore => "Places visited",
                        _ => "Missed - out of reach",
                    } });
                }
                rows.Add(new Row { Line = line });
            }
            selected = rows.Count > 1 ? 1 : -1;
            top = 0;
            if (!Create()) return;
            open = true;
            openedFrame = Time.frameCount;
            keys.Spend();
            heldDirection = 0;
        }

        static void Close()
        {
            if (!open) return;
            open = false;
            Discard();
            keys.Spend();
            MenuKeys.ModalClosed();
        }

        static void Discard()
        {
            if (layer != null) UnityEngine.Object.Destroy(layer);
            foreach (var pointer in ownSized) RetroMenuFonts.OwnSized.Remove(pointer);
            ownSized.Clear();
            drawn.Clear();
            layer = null;
            finger = null;
            fingerAnchor = null;
            fontSource = null;
        }

        internal static void Tick()
        {
            TickNotice();
            keys.Update();
            if (!open) return;
            try
            {
                MenuKeys.UpdateModalRelease();
                if (!OnRoster(menu) || !menu.gameObject.activeInHierarchy || layer == null) { Close(); return; }
                if (Time.frameCount != openedFrame)
                {
                    if (keys.Pressed(MenuKey.Cancel) || keys.Pressed(MenuKey.Menu) || keys.Pressed(MenuKey.Shortcut)) { Close(); return; }
                    if (keys.Pressed(MenuKey.Action)) ReadOn();
                    Steer();
                }
                Draw();
            }
            catch (Exception e)
            {
                Hooks.WarnOnce("missables window", e);
                Close();
            }
        }

        // --- the hand ------------------------------------------------------------------------------------------------

        static Missables.Line Selected => selected >= 0 && selected < rows.Count ? rows[selected].Line : null;

        // a text longer than its box goes on where it stopped, then starts again
        static void ReadOn()
        {
            if (Selected == null) return;
            if (detailRest > 0) detailFrom = detailRest;
            else
            {
                detailFrom = 0;
                revealed = !revealed && Selected.Reveal != null;
            }
        }

        static void Steer()
        {
            int direction = keys.Held(MenuKey.Up) ? -1 : keys.Held(MenuKey.Down) ? 1 : 0;
            if (direction == 0) heldDirection = 0;
            else if (direction != heldDirection) { heldDirection = direction; repeatAt = Time.unscaledTime + 0.28f; Move(direction); }
            else if (Time.unscaledTime >= repeatAt) { repeatAt = Time.unscaledTime + 0.06f; Move(direction); }
            int page = Math.Max(1, shown - 1);
            if (keys.Pressed(MenuKey.PageUp) || keys.Pressed(MenuKey.Left)) Move(-page);
            else if (keys.Pressed(MenuKey.PageDown) || keys.Pressed(MenuKey.Right)) Move(page);
        }

        // count lines up or down; headings are stepped over, and the ends stop
        static void Move(int count)
        {
            if (selected < 0) return;
            int to = Math.Clamp(selected + count, 0, rows.Count - 1), step = Math.Sign(count);
            while (to >= 0 && to < rows.Count && rows[to].Line == null) to += step;
            if (to < 0 || to >= rows.Count) to = step < 0 ? 1 : selected;
            if (selected != to)
            {
                detailFrom = detailRest = 0;
                revealed = false;
            }
            selected = to;
        }

        // --- drawing -------------------------------------------------------------------------------------------------

        static bool Create()
        {
            Discard();
            var canvas = menu.GetComponentInParent<Canvas>()?.rootCanvas;
            if (canvas == null) return false;
            fontSource = menu.GetComponentsInChildren<UiText>(false)
                .FirstOrDefault(t => t != null && t.font != null && t.fontSize >= 24 && !string.IsNullOrWhiteSpace(t.text));
            if (fontSource == null) return false;

            layer = Layer(canvas.transform, "Extra Options Missables", 30000);
            var root = layer.GetComponent<RectTransform>();
            EnemyAtb.Part(root, "Shade", new Color(0f, 0f, 0f, 0.55f), out var shade);
            shade.raycastTarget = true;
            window = Box(root, "Window", new Vector2(0.07f, 0.06f), new Vector2(0.93f, 0.94f));
            var backingRect = EnemyAtb.Part(window, "Backing", new Color(0.03f, 0.04f, 0.10f), out backing);
            backingRect.offsetMin = new Vector2(4f, 4f);
            backingRect.offsetMax = new Vector2(-4f, -4f);
            EnemyAtb.Part(window, "Fill", Color.clear, out back);
            EnemyAtb.Part(window, "Frame", Color.clear, out frame);
            CombatLog.PanelFrame(menu.gameObject, BattleWindowStyle.ThemeFrame(), backing, back, frame);

            float size = Size(), line = size * 1.4f, pad = size * 1.1f, height = window.rect.height;
            title = Label(window, "Title", TextAnchor.MiddleLeft, 1.15f);
            Strip(title, pad, pad, height - pad * 0.6f - line, line);
            totals = Label(window, "Totals", TextAnchor.MiddleRight, 0.85f);
            Strip(totals, pad, pad, height - pad * 0.6f - line, line);
            float detailHeight = DetailLines * size * 0.92f * 1.25f, foot = pad * 0.55f;
            more = Label(window, "More", TextAnchor.MiddleRight, 0.8f);
            Strip(more, pad, pad, foot, line);
            detail = Label(window, "Detail", TextAnchor.UpperLeft, 0.92f);
            detail.horizontalOverflow = HorizontalWrapMode.Wrap;
            detail.verticalOverflow = VerticalWrapMode.Truncate;
            detail.lineSpacing = 1.05f;
            Strip(detail, pad, pad, foot + line, detailHeight);
            var bar = EnemyAtb.Part(window, "Divider", new Color(1f, 1f, 1f, 0.35f), out _);
            bar.anchorMin = Vector2.zero;
            bar.anchorMax = new Vector2(1f, 0f);
            bar.offsetMin = new Vector2(pad, foot + line + detailHeight + size * 0.35f);
            bar.offsetMax = new Vector2(-pad, bar.offsetMin.y + 2f);
            float low = bar.offsetMax.y + size * 0.35f, high = height - pad * 0.6f - line - size * 0.35f;
            list = Box(window, "List", Vector2.zero, new Vector2(1f, 0f));
            list.offsetMin = new Vector2(pad + size * 1.5f, low);
            list.offsetMax = new Vector2(-pad, high);
            shown = Math.Max(1, Mathf.FloorToInt((high - low) / line));
            for (int i = 0; i < shown; i++)
            {
                var root2 = Box(list, $"Line {i + 1}", new Vector2(0f, 1f), new Vector2(1f, 1f));
                root2.offsetMin = new Vector2(0f, -(i + 1) * line);
                root2.offsetMax = new Vector2(0f, -i * line);
                var d = new Drawn { Root = root2, Left = Label(root2, "Name", TextAnchor.MiddleLeft, 1f), Right = Label(root2, "Left", TextAnchor.MiddleRight, 0.92f) };
                d.Left.horizontalOverflow = HorizontalWrapMode.Wrap;
                d.Left.verticalOverflow = VerticalWrapMode.Truncate;
                d.Left.resizeTextForBestFit = true;
                d.Left.resizeTextMinSize = 12;
                d.Left.resizeTextMaxSize = d.Left.fontSize;
                drawn.Add(d);
            }
            fingerAnchor = Box(window, "Hand", Vector2.zero, Vector2.zero);
            title.text = Words.MissablesTitle;
            totals.text = $"Missables   Found {Missables.Found}   Missed {Missables.Missed}";
            Draw();
            return true;
        }

        static void Draw()
        {
            if (selected >= 0)
            {
                if (selected <= top) top = Math.Max(0, selected - 1);      // the heading above the first line shows too
                else if (selected >= top + shown) top = selected - shown + 1;
            }
            top = Math.Clamp(top, 0, Math.Max(0, rows.Count - shown));
            for (int i = 0; i < drawn.Count; i++)
            {
                var row = top + i < rows.Count ? rows[top + i] : null;
                var d = drawn[i];
                if (d.Root.gameObject.activeSelf != (row != null)) d.Root.gameObject.SetActive(row != null);
                if (row == null) continue;
                var line = row.Line;
                Write(d.Left, line == null ? row.Heading : "  " + line.Title);
                Write(d.Right, line == null ? "" : line.Count);
                d.Left.rectTransform.offsetMax = new Vector2(line == null || line.Count == null ? 0 : -d.Right.preferredWidth - d.Right.fontSize, 0);
                var color = line == null ? HeadingColor : line.Stage == Missables.Stage.Gone ? GoneColor
                    : line.Stage == Missables.Stage.ClosingSoon ? SoonColor : Color.white;
                d.Left.color = d.Right.color = color;
            }
            var now = Selected;
            if (now != null)
            {
                // Keep the warning visible when its section heading has scrolled off the top.
                string warning = now.Stage switch
                {
                    Missables.Stage.ClosingSoon => "Missable - closing soon. ",
                    Missables.Stage.Open => "Missable. ",
                    Missables.Stage.Gone => "Out of reach. ",
                    _ => "",
                };
                WriteDetail(warning + (revealed ? now.Reveal : now.Detail));
                Write(more, detailRest > 0 ? Words.MissableMoreHint
                    : revealed ? "Confirm: hide spoilers    Cancel: close"
                    : now.Reveal != null ? "Confirm: reveal spoilers    Cancel: close"
                    : detailFrom > 0 ? "Confirm: start over    Cancel: close" : Words.MissableBackHint);
            }
            PlaceFinger();
        }

        static void WriteDetail(string all)
        {
            string text = detailFrom < all.Length ? all.Substring(detailFrom).TrimStart() : all;
            if (detailShown == (all, detailFrom)) return;
            detailShown = (all, detailFrom);
            var fit = detail.cachedTextGeneratorForLayout;
            fit.Populate(text, detail.GetGenerationSettings(detail.rectTransform.rect.size));
            int seen = fit.characterCountVisible;
            detailRest = 0;
            if (seen > 0 && seen < text.Length)
            {
                // stop between two names, so none is split over the two halves
                int stop = Math.Max(text.LastIndexOf(", ", seen, StringComparison.Ordinal), text.LastIndexOf("\n", seen, StringComparison.Ordinal));
                stop = stop > seen / 2 ? stop + 1 : seen;
                detailRest = all.Length - text.Length + stop;
                text = text.Substring(0, stop).TrimEnd();
            }
            detail.text = text;
        }

        static void Write(UiText label, string text) { if (label.text != text) label.text = text; }

        // the game's own hand, at the selected line (CombatLog's way of centring it)
        static void PlaceFinger()
        {
            bool show = Selected != null && selected >= top && selected - top < drawn.Count;
            if (fingerAnchor.gameObject.activeSelf != show) fingerAnchor.gameObject.SetActive(show);
            if (show) PointAt(ref finger, fingerAnchor, drawn[selected - top].Root);
        }

        internal static void PointAt(ref Last.UI.Cursor finger, RectTransform fingerAnchor, RectTransform line)
        {
            if (finger == null)
            {
                finger = Last.UI.Cursor.Genelate(fingerAnchor.gameObject, false);
                if (finger == null) return;
                finger.SetParent(fingerAnchor.gameObject, true);
                finger.SetFocus(false);
            }
            var image = finger.image?.rectTransform;
            var wanted = line.TransformPoint(new Vector3(line.rect.xMin, line.rect.center.y, 0f));
            fingerAnchor.position = wanted;
            if (image == null) return;
            var middle = image.TransformPoint(image.rect.center);
            float right = image.TransformVector(new Vector3(image.rect.width * 0.5f, 0f, 0f)).x;
            float drop = image.TransformVector(new Vector3(0f, image.rect.height * 0.2f, 0f)).y;
            fingerAnchor.position += new Vector3(wanted.x - middle.x - right, wanted.y - middle.y - drop, 0f);
        }

        internal static GameObject Layer(Transform parent, string name, int order)
        {
            var go = new GameObject(name) { layer = parent.gameObject.layer };
            var rect = go.AddComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            var canvas = go.AddComponent<Canvas>();
            canvas.overrideSorting = true;
            canvas.sortingOrder = order;
            go.AddComponent<GraphicRaycaster>();
            return go;
        }

        internal static RectTransform Box(RectTransform parent, string name, Vector2 low, Vector2 high)
        {
            var rect = new GameObject(name) { layer = parent.gameObject.layer }.AddComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.anchorMin = low;
            rect.anchorMax = high;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            return rect;
        }

        // a label across the window: its margins and its bottom edge and height from the window's bottom
        static void Strip(UiText label, float left, float right, float bottom, float height)
        {
            var rect = label.rectTransform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = new Vector2(1f, 0f);
            rect.offsetMin = new Vector2(left, bottom);
            rect.offsetMax = new Vector2(-right, bottom + height);
        }

        static float Size()
        {
            float height = layer.GetComponent<RectTransform>().rect.height, shrink = 1f;
            if (fontSource.resizeTextForBestFit && fontSource.fontSize > 0)
            {
                int used = fontSource.cachedTextGenerator?.fontSizeUsedForBestFit ?? 0;
                if (used > 0) shrink = Mathf.Clamp((float)used / fontSource.fontSize, 0.6f, 1f);
            }
            return (height > 0f ? height : 1080f) * TextShare * shrink;
        }

        static UiText Label(RectTransform parent, string name, TextAnchor anchor, float scale)
        {
            var rect = EnemyAtb.NewText(parent, name, anchor, out var label);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            label.supportRichText = false;
            Face(label, fontSource, Mathf.RoundToInt(Size() * scale));
            return label;
        }

        static void Face(UiText label, UiText from, int size)
        {
            label.font = from.font;
            label.fontStyle = from.fontStyle;
            label.material = from.material;
            label.fontSize = Math.Max(12, size);
            label.resizeTextForBestFit = false;
            RetroMenuFonts.OwnSized.Add(label.Pointer);   // sized here: the menu-font feature leaves it alone
            ownSized.Add(label.Pointer);
        }

        // --- the field's notice --------------------------------------------------------------------------------------

        static GameObject notice;
        static float noticeUntil;
        static string noticeText = "";

        internal static void Notify(string text)
        {
            if (notice != null) UnityEngine.Object.Destroy(notice);
            // the font most of the game's own texts use (not Unity's stand-in)
            var font = Resources.FindObjectsOfTypeAll<UiText>()
                .Where(t => t != null && t.font != null && t.fontSize >= 24 && !t.font.name.StartsWith("Arial") && !t.font.name.StartsWith("Legacy"))
                .GroupBy(t => t.font.name).OrderByDescending(g => g.Count()).FirstOrDefault()?.First();
            if (font == null) return;
            noticeText = text;
            notice = new GameObject("Extra Options Missables notice");
            UnityEngine.Object.DontDestroyOnLoad(notice);
            var own = notice.AddComponent<Canvas>();
            own.renderMode = RenderMode.ScreenSpaceOverlay;
            own.sortingOrder = 30000;
            var scaler = notice.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 1f;
            var panel = EnemyAtb.Part(notice.GetComponent<RectTransform>(), "Panel", new Color(0.03f, 0.05f, 0.14f, 0.88f), out _);
            var labelRect = EnemyAtb.NewText(panel, "Text", TextAnchor.MiddleCenter, out var label);
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = labelRect.offsetMax = Vector2.zero;
            label.supportRichText = false;
            label.font = font.font;
            label.fontStyle = font.fontStyle;
            label.fontSize = 32;
            label.color = SoonColor;
            label.text = text;
            // at the bottom: the top middle is where the game names the place just entered
            panel.anchorMin = panel.anchorMax = new Vector2(0.5f, 0f);
            panel.pivot = new Vector2(0.5f, 0f);
            panel.sizeDelta = new Vector2(Mathf.Min(1840f, label.preferredWidth + 72f), 66f);
            panel.anchoredPosition = new Vector2(0f, 28f);
            noticeUntil = Time.unscaledTime + NoticeSeconds;
            Kit.Info($"[missables] {text}");
        }

        static void TickNotice()
        {
            if (notice == null || (Time.unscaledTime < noticeUntil && FieldMaps.Active != null && !(menu != null && menu.IsOpne))) return;
            UnityEngine.Object.Destroy(notice);
            notice = null;
        }

        // --- tests ---------------------------------------------------------------------------------------------------

        internal static string Describe()
        {
            string row = Selected == null ? "none" : $"{selected} '{Selected.Title}'";
            return $"window {(open ? "open" : "closed")}, row {row}, top {top}, shows {shown} of {rows.Count}" +
                (open ? $", detail '{detail.text}'" : "") + $", notice {(notice != null ? "up" : "down")} '{noticeText}'";
        }

        internal static string Test(string action)
        {
            if (action == "notify") Notify(string.Format(Words.MissableNotice, 3));
            else if (action == "down") Move(1);
            else if (action == "up") Move(-1);
            else if (action == "more") ReadOn();
            return Describe();
        }
    }
}
