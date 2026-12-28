using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using Last.Battle;
using Last.Data.Master;
using Last.Systems;
using PrKit;
using UnityEngine;
using UnityEngine.UI;
using UiImage = UnityEngine.UI.Image;
using UiText = UnityEngine.UI.Text;

namespace BattleOptions
{
    // Battle Summary: with the victory screen, a small window with one line per party member: the damage they
    // dealt to enemies, the HP they healed on the party, the damage they took and their biggest single hit.
    //
    // The numbers are the ones the battle showed. They come from the kit's shared damage-number event
    // (DamagePopups, which the Combat Log and the battle ledger also listen to: no hook of its own), and each number's
    // attacker from the function that made it (BattleActionEvents.SourceOf), else from the action playing out when
    // the unit is one of its targets. A number nobody caused (a poison tick, Regen) counts only as damage taken.
    // Recording does not depend on the Combat Log row: this keeps its own four totals per character.
    //
    // The window is drawn beside the result menu (Last.UI.KeyInput.ResultMenuController, found through
    // BattleWindowStyle.ResultRoot), in its frame and in the faces and sizes of the words and numbers inside its windows, and placed
    // around those windows as they are now: at the bottom left under them, else to their right, so EXP, gil and
    // items are never covered. EnemyAtb.Root can't hold it: that root is hidden once the battle is decided.
    sealed class BattleSummary : Feature
    {
        internal static bool Offered { get; private set; }
        internal static bool Wanted => Offered && Settings.BattleSummary?.Value == true;

        sealed class Tally
        {
            public string Name = "";
            public int Who;   // the character's id: one who leaves and comes back (Tag In) keeps their line
            public long Dealt, Healed, Taken;
            public int Top;
        }

        static readonly List<Tally> party = new List<Tally>();
        static readonly Dictionary<IntPtr, Tally> byUnit = new Dictionary<IntPtr, Tally>();
        static BattleActData act;
        static readonly HashSet<IntPtr> actTargets = new HashSet<IntPtr>();
        static int revision;

        public override void Apply(Harmony harmony)
        {
            bool hits = false;
            try { hits = DamagePopups.Observe(harmony, OnDamage).Success; }
            catch (Exception e) { Kit.Warn($"[summary] damage numbers: {e.Message}"); }
            try { BattleActionEvents.Observe(harmony, OnAct, (_, __) => { }); }
            catch (Exception e) { Kit.Warn($"[summary] action events: {e.Message}"); }
            Offered = hits;
            BattleLifecycle.Entered += _ => Reset();
            BattleLifecycle.FormationReady += Formation;
            Kit.Info($"[summary] battle summary: damage numbers {(hits ? "seen" : "NOT hooked: not offered")}");
        }

        // --- the totals ----------------------------------------------------------------------------------------------

        static void Reset()
        {
            party.Clear();
            byUnit.Clear();
            act = null;
            actTargets.Clear();
            revision++;
        }

        static void Formation(BattlePlugManager battle)
        {
            try
            {
                var players = battle?.GetPlayerUnits();
                if (players == null) return;
                foreach (var unit in players) TallyOf(unit);
            }
            catch (Exception e) { Hooks.WarnOnce("BattleSummary.Formation", e); }
        }

        // a party member's line (made when first seen, so a guest who joins mid-battle gets one); null for an enemy
        static Tally TallyOf(BattleUnitData unit)
        {
            if (unit == null) return null;
            if (byUnit.TryGetValue(unit.Pointer, out var tally)) return tally;
            if (unit.TryCast<BattleEnemyData>() == null)
            {
                int who = unit.TryCast<BattlePlayerData>()?.ownedCharacterData?.Id ?? 0;
                tally = who > 0 ? party.Find(t => t.Who == who) : null;
                if (tally == null)
                {
                    tally = new Tally { Name = CombatLog.UnitBaseName(unit), Who = who };
                    if (tally.Name.Length == 0) tally.Name = "?";
                    party.Add(tally);
                    revision++;
                }
            }
            byUnit[unit.Pointer] = tally;
            return tally;
        }

        static void OnAct(BattleActData started)
        {
            try
            {
                act = started;
                actTargets.Clear();
                var targets = started?.TargetUnitDatas;
                if (targets == null) return;
                foreach (var target in targets)
                    if (target != null) actTargets.Add(target.Pointer);
            }
            catch (Exception e) { Hooks.WarnOnce("BattleSummary.Act", e); }
        }

        static void OnDamage(DamagePopup popup)
        {
            try
            {
                var target = popup.Target;
                var battle = BattleLifecycle.Current;
                if (target == null || battle == null) return;
                if (popup.IsMiss || popup.Value <= 0 || popup.Kind != DamagePopupKind.HpOrUnknown ||
                    popup.SourceHit == HitType.Zero) return;

                BattleActData source = null;
                try { source = BattleActionEvents.SourceOf(popup); }
                catch (Exception) { }
                if (source == null && act != null && actTargets.Contains(target.Pointer) &&
                    battle.BattleActExection?.GetStatingAct() == true) source = act;
                var by = TallyOf(source?.AttackUnitData);
                var hurt = TallyOf(target);   // null: an enemy

                if (popup.IsRecovery)
                {
                    if (by != null && hurt != null) by.Healed += popup.Value;
                }
                else if (hurt != null) hurt.Taken += popup.Value;
                else if (by != null)
                {
                    by.Dealt += popup.Value;
                    if (popup.Value > by.Top) by.Top = popup.Value;
                }
                revision++;
            }
            catch (Exception e) { Hooks.WarnOnce("BattleSummary.Hit", e); }
        }

        // --- the window ----------------------------------------------------------------------------------------------

        const int Columns = 5;   // name, dealt, healed, taken, top hit
        static GameObject panel, source;
        static RectTransform rect;
        static UiImage backing, back, frame;
        static readonly List<UiText[]> rows = new List<UiText[]>();   // the headers, then a row for each party member
        static readonly List<IntPtr> ownSized = new List<IntPtr>();
        static UiText fontSource, numberSource;   // a line of words and a number inside the result menu's windows
        static Font face, numberFace;
        static Sprite themedFrame;
        static int colorKey = -1, drawnRevision = -1, lookedFrame = -1000;
        static bool styleDirty, anyWindows, clear;
        static float size, numberSize;
        static Vector2 corner, extent;
        static Rect windows, screen;
        static string where = "hidden", census = "";

        static readonly Color HeaderColor = new Color(0.66f, 0.85f, 1f);
        static readonly string[] Headers = { "", Words.BattleSummaryDealt, Words.BattleSummaryHealed, Words.BattleSummaryTaken, Words.BattleSummaryTop };

        public override void Update()
        {
            try
            {
                var result = Wanted && party.Count != 0 ? BattleWindowStyle.ResultRoot() : null;
                if (result == null) { Hide(); return; }
                var parent = result.transform.parent?.TryCast<RectTransform>();
                if (parent == null) { Hide(); return; }
                if (panel == null || source != result || panel.transform.parent != parent) Create(result, parent);
                bool appeared = !panel.activeSelf;
                if (appeared) panel.SetActive(true);
                if (panel.transform.GetSiblingIndex() != parent.childCount - 1) panel.transform.SetAsLastSibling();
                Dress();
                // the result menu's pages change its windows and their text: look again a few times a second
                bool look = appeared || Time.frameCount - lookedFrame >= 12;
                if (look)
                {
                    lookedFrame = Time.frameCount;
                    FindWindows(parent);
                    FindFont(parent);
                }
                if (fontSource == null || fontSource.font == null) { panel.SetActive(false); return; }
                if (numberSource == null || numberSource.font == null) numberSource = fontSource;
                float wanted = Mathf.Clamp(Drawn(fontSource, parent), 14f, 64f);
                float wantedNumber = Mathf.Clamp(Drawn(numberSource, parent), 14f, 64f);
                bool redraw = drawnRevision != revision || face != fontSource.font || numberFace != numberSource.font ||
                    Math.Abs(wanted - size) >= 0.5f || Math.Abs(wantedNumber - numberSize) >= 0.5f;
                if (redraw)
                {
                    size = wanted;
                    numberSize = wantedNumber;
                    face = fontSource.font;
                    numberFace = numberSource.font;
                    Write();
                }
                if (redraw || look) Place(parent, appeared);
            }
            catch (Exception e) { Hooks.WarnOnce("BattleSummary.Update", e); }
        }

        static void Hide()
        {
            if (panel != null && panel.activeSelf) panel.SetActive(false);
            where = "hidden";
        }

        static void Create(GameObject result, RectTransform parent)
        {
            if (panel != null) UnityEngine.Object.Destroy(panel);
            foreach (var pointer in ownSized) RetroMenuFonts.OwnSized.Remove(pointer);
            ownSized.Clear();
            rows.Clear();
            source = result;
            panel = new GameObject("BattleOptions Battle Summary") { layer = parent.gameObject.layer };
            rect = panel.AddComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0f, 1f);
            panel.AddComponent<LayoutElement>().ignoreLayout = true;
            var backingRect = EnemyAtb.Part(rect, "Backing", new Color(0.03f, 0.04f, 0.10f), out backing);
            backingRect.offsetMin = new Vector2(4f, 4f);
            backingRect.offsetMax = new Vector2(-4f, -4f);
            EnemyAtb.Part(rect, "Fill", Color.clear, out back);
            EnemyAtb.Part(rect, "Frame", Color.clear, out frame);
            fontSource = numberSource = null;
            face = numberFace = null;
            styleDirty = true;
            drawnRevision = -1;
            size = numberSize = 0f;
        }

        static UiText[] NewRow(int index)
        {
            var row = new UiText[Columns];
            for (int i = 0; i < Columns; i++)
            {
                var cell = EnemyAtb.NewText(rect, $"Row {index} {(i == 0 ? "name" : Headers[i])}",
                    i == 0 ? TextAnchor.MiddleLeft : TextAnchor.MiddleRight, out var label);
                cell.anchorMin = cell.anchorMax = new Vector2(0f, 1f);
                cell.pivot = new Vector2(0f, 1f);
                label.supportRichText = false;
                // sized here from the result menu's drawn text: the menu-font feature leaves these alone
                label.resizeTextForBestFit = false;
                RetroMenuFonts.OwnSized.Add(label.Pointer);
                ownSized.Add(label.Pointer);
                if (index == 0) label.color = HeaderColor;
                row[i] = label;
            }
            return row;
        }

        // the result menu's own frame, or the interface style's
        static void Dress()
        {
            var sprite = BattleWindowStyle.ThemeFrame();
            if (!styleDirty && themedFrame == sprite && colorKey == WindowColor.Key) return;
            themedFrame = sprite;
            colorKey = WindowColor.Key;
            CombatLog.PanelFrame(source, themedFrame, backing, back, frame);
            styleDirty = false;
        }

        static Vector2 Local(RectTransform parent, RectTransform of, float x, float y)
        {
            var p = parent.InverseTransformPoint(of.TransformPoint(new Vector3(x, y, 0f)));
            return new Vector2(p.x, p.y);
        }

        static Rect LocalRect(RectTransform parent, RectTransform of)
        {
            var r = of.rect;
            var a = Local(parent, of, r.xMin, r.yMin);
            var b = Local(parent, of, r.xMax, r.yMax);
            return Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
        }

        // the screen and the result menu's windows as they are drawn now, in the parent's units
        static void FindWindows(RectTransform parent)
        {
            var canvas = panel.GetComponentInParent<Canvas>()?.rootCanvas?.GetComponent<RectTransform>();
            screen = canvas != null ? LocalRect(parent, canvas) : parent.rect;
            anyWindows = false;
            float left = 0, right = 0, bottom = 0, top = 0;
            foreach (var image in source.GetComponentsInChildren<UiImage>(false))
            {
                if (image == null || !image.enabled || image.color.a < 0.05f) continue;
                if (!BattleWindowStyle.IsWindowSprite(image.sprite) && !BattleWindowStyle.IsWindowSprite(BattleWindowStyle.NativeSprite(image))) continue;
                var r = LocalRect(parent, image.rectTransform);
                if (r.width < 24f || r.height < 24f) continue;
                if (!anyWindows) { left = r.xMin; right = r.xMax; bottom = r.yMin; top = r.yMax; anyWindows = true; }
                else { left = Mathf.Min(left, r.xMin); right = Mathf.Max(right, r.xMax); bottom = Mathf.Min(bottom, r.yMin); top = Mathf.Max(top, r.yMax); }
            }
            windows = anyWindows ? Rect.MinMaxRect(left, bottom, right, top) : new Rect(screen.xMin, screen.yMax, 0f, 0f);
        }

        // A label's size as it is drawn now, in the parent's units. Best fit reports the size it settled on in
        // pixels (Text scales its font sizes by the canvas's scale factor before it generates).
        internal static float Drawn(UiText label, RectTransform parent)
        {
            float units = label.fontSize;
            if (label.resizeTextForBestFit)
            {
                int used = label.cachedTextGenerator?.fontSizeUsedForBestFit ?? 0;
                float perUnit = label.pixelsPerUnit;
                units = used > 0 && perUnit > 0f ? used / perUnit : Mathf.Min(label.fontSize, label.resizeTextMaxSize);
            }
            float scale = parent.lossyScale.y == 0f ? 1f : label.transform.lossyScale.y / parent.lossyScale.y;
            return units * scale;
        }

        static readonly List<(UiText Label, int Size, bool Number)> seen = new List<(UiText, int, bool)>();
        static readonly Dictionary<IntPtr, int> faceCounts = new Dictionary<IntPtr, int>();
        static readonly Dictionary<int, int> sizeCounts = new Dictionary<int, int>();

        // The text inside the result menu's windows, which the window copies: the games write words in one face (the
        // names, "EXP") and numbers in another, so each is looked up on its own. Of the lines of a kind, the face most
        // have, and of those the size most have (the bigger on a tie). The key hint under the windows and anything
        // faded out don't count.
        static void FindFont(RectTransform parent)
        {
            seen.Clear();
            StringBuilder note = TestRun.Running ? new StringBuilder() : null;
            foreach (var label in source.GetComponentsInChildren<UiText>(false))
            {
                if (label == null || !label.enabled || label.font == null || string.IsNullOrWhiteSpace(label.text)) continue;
                int drawn = Mathf.RoundToInt(Drawn(label, parent));
                bool inside = !anyWindows || windows.Contains(LocalRect(parent, label.rectTransform).center);
                bool faded = label.color.a < 0.05f || label.canvasRenderer.GetInheritedAlpha() < 0.05f;
                note?.Append($" [{label.font.name} {drawn}{(label.resizeTextForBestFit ? $" fit of {label.fontSize}" : "")}{(inside ? "" : " outside")}{(faded ? " faded" : "")} '{(label.text.Length > 10 ? label.text.Substring(0, 10) : label.text)}']");
                if (inside && !faded && drawn >= 8) seen.Add((label, drawn, IsNumber(label.text)));
            }
            fontSource = Common(false) ?? fontSource;       // a page with no such line for a moment: as it was
            numberSource = Common(true) ?? numberSource;
            if (note != null) census = note.ToString();
        }

        internal static bool IsNumber(string text)
        {
            bool digit = false;
            foreach (char c in text)
            {
                if (c >= '0' && c <= '9') digit = true;
                else if (c != ' ' && c != '-' && c != '/' && c != ',' && c != '.' && c != '%') return false;
            }
            return digit;
        }

        static UiText Common(bool number)
        {
            faceCounts.Clear();
            sizeCounts.Clear();
            IntPtr common = IntPtr.Zero;
            int commonCount = 0;
            foreach (var (label, _, isNumber) in seen)
            {
                if (isNumber != number) continue;
                faceCounts.TryGetValue(label.font.Pointer, out int count);
                faceCounts[label.font.Pointer] = ++count;
                if (count > commonCount) { common = label.font.Pointer; commonCount = count; }
            }
            UiText best = null;
            int bestSize = 0, bestCount = 0;
            foreach (var (label, drawn, isNumber) in seen)
            {
                if (isNumber != number || label.font.Pointer != common) continue;
                sizeCounts.TryGetValue(drawn, out int count);
                sizeCounts[drawn] = ++count;
                if (count > bestCount || (count == bestCount && drawn > bestSize)) { best = label; bestSize = drawn; bestCount = count; }
            }
            return best;
        }

        // the cells' text, then the columns' widths and the window's size from what they need
        static void Write()
        {
            int count = party.Count + 1;
            while (rows.Count < count) rows.Add(NewRow(rows.Count));
            float pitch = Mathf.Round(Mathf.Max(size, numberSize) * 1.36f), padX = size * 0.9f, padY = size * 0.55f, gap = size;
            for (int r = 0; r < rows.Count; r++)
            {
                bool used = r < count;
                var tally = r >= 1 && used ? party[r - 1] : null;
                for (int i = 0; i < Columns; i++)
                {
                    var label = rows[r][i];
                    if (label.gameObject.activeSelf != used) label.gameObject.SetActive(used);
                    if (!used) continue;
                    bool number = tally != null && i > 0;
                    var from = number ? numberSource : fontSource;
                    int pixels = Mathf.RoundToInt(number ? numberSize : size);
                    if (label.font != from.font) label.font = from.font;
                    if (label.fontStyle != from.fontStyle) label.fontStyle = from.fontStyle;
                    if (label.material != from.material) label.material = from.material;
                    if (label.fontSize != pixels) label.fontSize = pixels;
                    label.text = tally == null ? Headers[i]
                        : i == 0 ? tally.Name
                        : (i == 1 ? tally.Dealt : i == 2 ? tally.Healed : i == 3 ? tally.Taken : tally.Top).ToString();
                }
            }
            float x = padX;
            for (int i = 0; i < Columns; i++)
            {
                float width = i == 0 ? size * 4f : numberSize * 2.5f;
                for (int r = 0; r < count; r++) width = Mathf.Max(width, rows[r][i].preferredWidth);
                width = Mathf.Ceil(width);
                for (int r = 0; r < count; r++)
                {
                    var cell = rows[r][i].rectTransform;
                    cell.anchoredPosition = new Vector2(x, -(padY + r * pitch));
                    cell.sizeDelta = new Vector2(width, pitch);
                }
                x += width + gap;
            }
            extent = new Vector2(x - gap + padX, count * pitch + padY * 2f);
            rect.sizeDelta = extent;
            drawnRevision = revision;
        }

        // Around the result menu's windows as they are now: at the bottom left, lined up with them, when they leave
        // that much room under them (and room for the game's "Next" hint); else to their right; else over them.
        static void Place(RectTransform parent, bool appeared)
        {
            float edge = Mathf.Clamp(anyWindows ? screen.yMax - windows.yMax : screen.height * 0.08f, size, screen.height * 0.12f);
            float side = anyWindows
                ? Mathf.Clamp(windows.xMin, screen.xMin + size * 0.5f, Mathf.Max(screen.xMin + size * 0.5f, screen.xMax - extent.x - size * 0.5f))
                : screen.xMin + screen.width * 0.05f;
            Vector2 at;
            string placed;
            if (!anyWindows || screen.yMin + edge + extent.y <= windows.yMin - size * 2.5f)
            {
                at = new Vector2(side, screen.yMin + edge + extent.y);
                placed = "bottom left, under the result windows";
            }
            else if (windows.xMax + size * 0.5f + extent.x <= screen.xMax - size * 0.5f)
            {
                at = new Vector2(windows.xMax + size * 0.5f, Mathf.Min(windows.yMax, screen.yMax - size * 0.5f));
                placed = "right of the result windows";
            }
            else
            {
                at = new Vector2(side, screen.yMin + edge + extent.y);
                placed = "bottom left, over the result windows (no room beside them)";
            }
            var mine = new Rect(at.x, at.y - extent.y, extent.x, extent.y);
            clear = !anyWindows || !mine.Overlaps(windows);
            bool moved = (at - corner).sqrMagnitude > 0.25f || placed != where;
            corner = at;
            rect.anchoredPosition = at - parent.rect.center;
            if (moved || appeared)
                Kit.Info($"[summary] shown {placed}: {extent.x:0}x{extent.y:0} at {at.x:0},{at.y:0}; result windows {windows.xMin:0},{windows.yMin:0} to {windows.xMax:0},{windows.yMax:0}; " +
                         $"screen {screen.xMin:0},{screen.yMin:0} to {screen.xMax:0},{screen.yMax:0}; text {size:0.#} {face?.name}, numbers {numberSize:0.#} {numberFace?.name}");
            where = placed;
        }

        // --- test ("bo summary", "bo summary labels") ----------------------------------------------------------------

        internal static string Describe(bool labels = false)
        {
            if (labels) return $"result menu labels (face, size drawn):{census}";
            var sb = new StringBuilder();
            sb.Append($"battle summary {(Settings.BattleSummary?.Value == true ? "on" : "off")}{(Offered ? "" : " (not offered: damage numbers not hooked)")}, combat log {(Settings.CombatLog?.Value == true ? "on" : "off")}; ");
            bool shown = panel != null && panel.activeInHierarchy;
            sb.Append(shown
                ? $"window shown {where}, {(clear ? "clear of" : "OVER")} the result windows, {extent.x:0}x{extent.y:0} at {corner.x:0},{corner.y:0}, text {size:0.#} {face?.name}, numbers {numberSize:0.#} {numberFace?.name}; "
                : $"window hidden (victory screen {(BattleWindowStyle.ResultRoot() == null ? "closed" : "open")}); ");
            sb.Append($"party {party.Count}");
            foreach (var tally in party)
                sb.Append($"; {tally.Name}: dealt {tally.Dealt} healed {tally.Healed} taken {tally.Taken} top {tally.Top}");
            return sb.ToString();
        }
    }
}
