using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using HarmonyLib;
using Last.Battle;
using Last.Data.Master;
using Last.UI;
using PrKit;
using UnityEngine;
using Selector = Last.UI.KeyInput.BattleTargetSelectController;
using UiImage = UnityEngine.UI.Image;
using UiText = UnityEngine.UI.Text;

namespace BattleOptions
{
    // Enemy Weaknesses and Enemy Steal/Drop: while the target cursor is on one enemy, a strip across the
    // top of the battle screen lists
    //  * the statuses on it now (Enemy Status, 0.3.2: its parameter's CurrentConditionList),
    //  * its elements by how it takes them (weak, resists = half, absorbs, immune) and the statuses
    //    it can't get (Enemy Weaknesses; each game's element names: the tables below),
    //  * what it can still be stolen and what it drops (Enemy Steal/Drop).
    // All of it is read live from the game, so a mod's own data and rules count: elements and status
    // immunities from the enemy's own parameter (ConfirmedResistanceAttributeList / ...CondtionList,
    // the lists the damage code reads, with what Brave New World's and Beyond Chaos's hooks make of
    // them, and changes in battle such as Tools' "now weak against fire"), steals and drops from its
    // monster row (each mod's own table, a randomizer seed's too).
    //
    // The target: BattleTargetSelectController runs one state update a frame while the player picks
    // a target (EnemysUpdate for one enemy; the side attack forms too). A postfix notes the frame and
    // the controller; GetEnemyTarget() is the enemy under the cursor. Nothing is shown for a cursor on
    // all enemies or on the party.
    //
    // Steals (FF VI, decompiled BattleFunction52FF6): slot 1 is the common item (7 in 8), slot 2 the
    // rare (1 in 8; Worlds Collide's flags change the odds, not the slots). A successful steal is
    // counted in BattleStealItemPlug.stealedTargetsDic under monster id * 100 + the enemy's unique id,
    // and then it has nothing left. Drops: slot 1 the common item, the others rarer (drop_rate 0:
    // none). Drawn before the battle menus (EnemyAtb's root), so every menu window draws over it.
    class EnemyInfo : Feature
    {
        internal static bool ElementsOffered => Game.Current == PrGame.FF4 || Game.Current == PrGame.FF5 || Game.Current == PrGame.FF6;
        internal static bool Wanted => (ElementsOffered && Settings.EnemyElements?.Value == true) ||
            (GameFeatures.HasEnemyItems && Settings.EnemyItems?.Value == true) || Settings.EnemyStatus.Value;

        internal static int Hooked;              // target hooks in place (test)
        internal static string Shown = "";       // the panel's text, if shown (test)

        static int targetFrame = -10;
        static Selector selector;

        public override void Apply(Harmony h)
        {
            var t = typeof(Selector);
            foreach (var name in new[] { "EnemysUpdate", "SideAttackEnemysUpdate", "EnemySideAttackEnemysUpdate" })
                if (Patching.Patch(h, Patching.Find(t, name, 0), typeof(EnemyInfo), postfix: nameof(Targeting_Postfix))) Hooked++;
            Kit.Info($"[enemy info] {Hooked} of 3 target hooks");
        }

        public static void Targeting_Postfix(Selector __instance)
        {
            selector = __instance;
            targetFrame = Time.frameCount;
        }

        // The enemy under the target cursor now, or null.
        internal static BattleEnemyData Targeted()
        {
            if (selector == null || Time.frameCount - targetFrame > 2) return null;
            try
            {
                var list = selector.GetEnemyTarget();
                return list != null && list.Count == 1 ? list[0] : null;
            }
            catch (Exception e)
            {
                Hooks.WarnOnce("enemy info target", e);
                return null;
            }
        }

        static int shownFor = -1;
        static float shownAt;

        internal static Selector ActiveSelector => selector != null && Time.frameCount - targetFrame <= 2 ? selector : null;

        internal static string DescribeTargetCursors()
        {
            var s = ActiveSelector;
            if (s == null) return "selector none";
            var cursors = new List<string>();
            if (s.enemyCursorList != null)
                foreach (var c in s.enemyCursorList)
                    if (c != null) cursors.Add($"{c.name} {c.Rect?.position} active {c.gameObject.activeInHierarchy}");
            return $"selector {s.name} target {Targeted()?.UniqueId} selected {s.selectCursor?.name} " +
                   $"enemy cursors [{string.Join(", ", cursors)}]";
        }

        public override void Update()
        {
            var rootRect = EnemyAtb.Root;
            var enemy = Wanted && rootRect != null ? Targeted() : null;
            if (enemy == null) { HidePanel(); return; }
            try
            {
                if (!Ready(rootRect)) { HidePanel(); return; }
                // the text again on a new target, else four times a second (HP, a steal, Tools)
                if (enemy.UniqueId != shownFor || Time.unscaledTime - shownAt > 0.25f || !panel.activeSelf)
                {
                    // the menu windows are measured again on a new target only
                    bool retarget = enemy.UniqueId != shownFor || !panel.activeSelf;
                    MatchBattleFont();
                    shownFor = enemy.UniqueId;
                    shownAt = Time.unscaledTime;
                    Fill(Lines(enemy, true), rootRect, retarget);
                }
                if (!panel.activeSelf) panel.SetActive(true);
            }
            catch (Exception e)
            {
                Hooks.WarnOnce("enemy info panel", e);
                HidePanel();
            }
        }

        // ---- what's shown ----

        // Each game's elements by id, named by its bestiary's texts (the English name if a game has none).
        // The ids come from each game's monster table (2026-11-28; FF IV and V read from their data files):
        //  FF VI: Bomb absorbs 1 and is weak to 5 and 2, Anguiform absorbs 5 and is weak to 3, the undead
        //    absorb 6 and are weak to 7 and 1, Storm Dragon absorbs 8, Earth Dragon is weak to 5 and 8.
        //  FF V (the same ids as FF VI): Ice Soldier absorbs 2 and is weak to 1, Sahagin absorbs 5 and is
        //    weak to 3, Titan absorbs 4, Skeleton is weak to 1 and 7, Ifrit absorbs 1 and is weak to 2 and 5.
        //  FF IV: Ice Lizard absorbs 2 and is weak to 1, Sahagin and Hydra are weak to 3, the undead are
        //    weak to 1 and 5 and resist 4 (Cecil's Darkness is 4, Holy 5), flyers are weak to 6 (the
        //    bestiary's Projectile: "Vulnerable to projectiles") and immune to 7 (Earthquake, Titan: Earth,
        //    which FF IV's bestiary doesn't name).
        static readonly Dictionary<int, (string Key, string Name)> ElementsFF6 = new Dictionary<int, (string, string)>
        {
            [1] = ("MSG_SYSTEM_380", "Fire"), [2] = ("MSG_SYSTEM_379", "Ice"), [3] = ("MSG_SYSTEM_378", "Lightning"),
            [4] = ("MSG_SYSTEM_374", "Earth"), [5] = ("MSG_SYSTEM_373", "Water"), [6] = ("MSG_SYSTEM_377", "Poison"),
            [7] = ("MSG_SYSTEM_375", "Holy"), [8] = ("MSG_SYSTEM_376", "Wind"),
        };
        static readonly Dictionary<int, (string Key, string Name)> ElementsFF5 = new Dictionary<int, (string, string)>
        {
            [1] = ("MSG_SYSTEM_331", "Fire"), [2] = ("MSG_SYSTEM_332", "Ice"), [3] = ("MSG_SYSTEM_333", "Lightning"),
            [4] = ("MSG_SYSTEM_336", "Earth"), [5] = ("MSG_SYSTEM_338", "Water"), [6] = ("MSG_SYSTEM_334", "Poison"),
            [7] = ("MSG_SYSTEM_335", "Holy"), [8] = ("MSG_SYSTEM_337", "Wind"),
        };
        static readonly Dictionary<int, (string Key, string Name)> ElementsFF4 = new Dictionary<int, (string, string)>
        {
            [1] = ("MSG_SYSTEM_365", "Fire"), [2] = ("MSG_SYSTEM_366", "Ice"), [3] = ("MSG_SYSTEM_367", "Lightning"),
            [4] = ("MSG_SYSTEM_368", "Darkness"), [5] = ("MSG_SYSTEM_369", "Holy"), [6] = ("MSG_SYSTEM_370", "Projectile"),
            [7] = (null, "Earth"),
        };
        static Dictionary<int, (string Key, string Name)> Elements =>
            Game.Current == PrGame.FF4 ? ElementsFF4 : Game.Current == PrGame.FF5 ? ElementsFF5 : ElementsFF6;

        // Status rows whose own name is "None", named by the game's status texts: FF VI's Imp; FF V's
        // Darkness, Poison, Petrify, Mini and Toad (the same condition types FF IV names: 9, 10, 11, 401, 402).
        static readonly Dictionary<int, string> UnnamedFF6 = new Dictionary<int, string> { [13] = "MSG_SYSTEM_110" };
        static readonly Dictionary<int, string> UnnamedFF5 = new Dictionary<int, string>
        {
            [9] = "MSG_SYSTEM_114", [10] = "MSG_SYSTEM_414", [11] = "MSG_SYSTEM_119", [13] = "MSG_SYSTEM_117", [14] = "MSG_SYSTEM_118",
        };
        // FF I's Poison, Stone and Confuse; FF II's lasting ones, half of which have no text of their own in the game
        // (its item texts call them darkness, stone and amnesia).
        static readonly Dictionary<int, string> UnnamedFF1 = new Dictionary<int, string>
        {
            [9] = "MSG_SYSTEM_034", [10] = "MSG_SYSTEM_033", [11] = "MSG_SYSTEM_336",
        };
        static readonly Dictionary<int, string> UnnamedFF2 = new Dictionary<int, string>
        {
            [9] = "Darkness", [11] = "Stone", [13] = "MSG_SYSTEM_273", [14] = "Amnesia", [15] = "MSG_MAGIC_NAME_13", [17] = "MSG_MAGIC_NAME_14",
        };
        static readonly Dictionary<int, string> UnnamedNone = new Dictionary<int, string>();
        static Dictionary<int, string> Unnamed => Game.Current switch
        {
            PrGame.FF1 => UnnamedFF1, PrGame.FF2 => UnnamedFF2, PrGame.FF5 => UnnamedFF5, PrGame.FF6 => UnnamedFF6, _ => UnnamedNone,
        };

        // KO, by its type: its row is 5 in FF II to VI, but 4 in FF I (whose 5 is Silence)
        internal static bool IsKo(Condition row) => row != null && row.ConditionType == (int)Last.Defaine.ConditionType.UnableFight;

        const string Label = "<color=#f2d26b>{0}</color>  {1}";

        internal static List<string> Lines(BattleEnemyData enemy, bool rich)
        {
            var lines = new List<string>();
            string Line(string label, string value) => rich ? string.Format(Label, label, value) : $"{label}: {value}";
            var monster = Monster(enemy);
            var name = monster != null ? Plain(GameText.Get(monster.MesIdName)) : "";
            if (name.Length > 0) lines.Add(rich ? $"<b>{name}</b>" : name);
            if (Settings.EnemyStatus.Value)
            {
                var now = Current(enemy.BattleUnitDataInfo?.Parameter);
                lines.Add(Line("Status", now.Count > 0 ? string.Join(", ", now) : "none"));
            }
            if (ElementsOffered && Settings.EnemyElements.Value)
            {
                var p = enemy.BattleUnitDataInfo?.Parameter;
                var weak = new List<string>(); var half = new List<string>(); var absorb = new List<string>(); var immune = new List<string>();
                var map = p?.ConfirmedResistanceAttributeList();
                if (map != null)
                    foreach (var kv in map)
                    {
                        // ResistanceAttributeType: 1 weak, 2 half, 3 immune, 4 absorb (401/402: as 1/2)
                        var list = kv.Value switch { 1 => weak, 401 => weak, 2 => half, 402 => half, 3 => immune, 4 => absorb, _ => null };
                        var n = ElementName(kv.Key);
                        if (list != null && !list.Contains(n)) list.Add(n);
                    }
                if (weak.Count + half.Count + absorb.Count + immune.Count == 0) lines.Add(Line("Weak", "none"));
                if (weak.Count > 0) lines.Add(Line("Weak", string.Join(", ", weak)));
                if (half.Count > 0) lines.Add(Line("Resists", string.Join(", ", half)));
                if (absorb.Count > 0) lines.Add(Line("Absorbs", string.Join(", ", absorb)));
                if (immune.Count > 0) lines.Add(Line("Immune", string.Join(", ", immune)));
                var statuses = Statuses(p);
                lines.Add(Line("Status immune", statuses.Count > 0 ? string.Join(", ", statuses) : "none"));
            }
            if (GameFeatures.HasEnemyItems && Settings.EnemyItems?.Value == true && monster != null)
            {
                var steals = Items(new[] { monster.StealContentId1, monster.StealContentId2, monster.StealContentId3, monster.StealContentId4 });
                lines.Add(Line("Steal", steals.Count == 0 ? "nothing" : Stolen(enemy, monster) ? "nothing left (stolen)" : string.Join(", ", steals)));
                var drops = monster.DropRate <= 0 ? new List<string>() : Items(new[] {
                    monster.DropContentId1, monster.DropContentId2, monster.DropContentId3, monster.DropContentId4,
                    monster.DropContentId5, monster.DropContentId6, monster.DropContentId7, monster.DropContentId8 });
                lines.Add(Line("Drops", drops.Count == 0 ? "nothing" : string.Join(", ", drops)));
            }
            return lines;
        }

        static Monster Monster(BattleEnemyData enemy)
        {
            try { return enemy.MonsterMaster ?? enemy.GetMonster(); }
            catch (Exception) { return null; }
        }

        static string ElementName(int id) =>
            Elements.TryGetValue(id, out var e) ? (e.Key != null && Plain(GameText.Get(e.Key)) is var t && t.Length > 0 ? t : e.Name) : $"element {id}";

        // The statuses the enemy can't get, by the game's own names (KO as "Death"), once each.
        static List<string> Statuses(Last.Data.CharacterParameterBase p)
        {
            var names = new List<string>();
            var map = p?.ConfirmedResistanceCondtionList();
            if (map == null) return names;
            // FF V's list also marks the statuses the enemy has now (it can't get them again): a
            // silenced enemy read "Status immune: Silence" (2026-11-28). Those are on the Status line;
            // left out by name (the list's keys aren't the status rows' ids there)
            var now = Current(p);
            foreach (var kv in map)
            {
                if (kv.Value != 1) continue;
                string n;
                var row = Row<Condition>(kv.Key);
                n = IsKo(row) ? "Death" : ConditionName(kv.Key, row);
                if (n.Length > 0 && !names.Contains(n) && !now.Contains(n)) names.Add(n);
            }
            return names;
        }

        // Enemy Status: the statuses on the enemy now (its parameter's CurrentConditionList, the game's
        // own list, read again with each refresh), by the same names, once each; KO left out (a KO'd
        // enemy can't be targeted)
        static List<string> Current(Last.Data.CharacterParameterBase p)
        {
            var names = new List<string>();
            var list = p?.CurrentConditionList;
            if (list == null) return names;
            foreach (var c in list)
            {
                if (c == null || IsKo(c)) continue;
                var n = ConditionName(c.Id, c);
                if (n.Length > 0 && !names.Contains(n)) names.Add(n);
            }
            return names;
        }

        // a status's name: the game's text for its row, or for a row named "None" the per-game table above
        internal static string ConditionName(int id, Condition row)
        {
            if (Unnamed.TryGetValue(id, out var text)) return Plain(text.StartsWith("MSG_") ? GameText.Get(text) : text);
            var key = row?.MesIdName;
            return key != null && key != "None" ? Plain(GameText.Get(key)) : "";
        }

        // Content ids to names, in slot order, once each; slots after the first marked rare.
        static List<string> Items(int[] slots)
        {
            var names = new List<string>();
            var seen = new HashSet<int>();
            for (int i = 0; i < slots.Length; i++)
            {
                int c = slots[i];
                if (c <= 0 || !seen.Add(c)) continue;
                var content = Row<Content>(c);
                var n = content != null ? Plain(GameText.Get(content.MesIdName)) : "";
                if (n.Length == 0) n = $"item {c}";
                names.Add(i > 0 ? $"{n} (rare)" : n);
            }
            return names;
        }

        // A master row by id. Not the kit's Master.Get: it asks MasterManager.isInitialized, which FF IV's
        // build doesn't have (MissingMethodException when the method is compiled, 2026-11-28), so every
        // status and item name failed there and the panel never showed.
        internal static T Row<T>(int id) where T : MasterBase
        {
            try { return RowOf<T>(id); }
            catch (Exception) { return null; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static T RowOf<T>(int id) where T : MasterBase => MasterManager.Instance?.GetData<T>(id);

        // FF V and VI count a steal per enemy (stealedTargetsDic); FF IV's plug has no such list, only
        // StealCountMaxByMonster(monster), its own "nothing more to steal" test. Each game's member is
        // reached in its own method: a member a game lacks fails when its method is compiled, so it
        // has to stay out of the methods every game runs.
        static bool Stolen(BattleEnemyData enemy, Monster monster)
        {
            try
            {
                var plug = BattlePlugManager.Instance()?.BattleStealItemPlug;
                if (plug == null) return false;
                return Game.Current == PrGame.FF4 ? StolenFF4(plug, monster) : StolenByEnemy(plug, enemy, monster);
            }
            catch (Exception e)
            {
                Hooks.WarnOnce("enemy info stolen", e);
                return false;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static bool StolenByEnemy(BattleStealItemPlug plug, BattleEnemyData enemy, Monster monster)
        {
#if FF4_BUILD
            return StolenFF4(plug, monster);
#else
            var dic = plug.stealedTargetsDic;
            int key = monster.Id * 100 + enemy.UniqueId;
            return dic != null && dic.ContainsKey(key) && dic[key] >= 1;
#endif
        }

        static System.Reflection.MethodInfo stealMax;

        static bool StolenFF4(BattleStealItemPlug plug, Monster monster)
        {
            stealMax ??= plug.GetType().GetMethod("StealCountMaxByMonster");
            return stealMax != null && stealMax.Invoke(plug, new object[] { monster }) is bool b && b;
        }

        static readonly Regex Tags = new Regex("<[^>]*>");
        static string Plain(string s) => string.IsNullOrEmpty(s) ? "" : Tags.Replace(s, "").Trim();

        // ---- the panel ----

        static GameObject panel;
        static RectTransform panelRect, textRect;
        static UiText text;

        // The selected font pack changes the actual battle command labels. Use one of those
        // live labels as the template instead of choosing the first Text in the UI hierarchy.
        // The box naming an act (the spell or attack a unit is doing) hangs under the same parent, ahead
        // of the command windows, and its label has a bigger font size: while it was open the strip took
        // that size, wrapped to more lines and grew, then shrank back (issue 213). Its labels are left out.
        static void MatchBattleFont()
        {
            var parent = BattleUIManager.Instance?.keyMenuParent;
            if (parent == null || text == null) return;
            foreach (var label in parent.GetComponentsInChildren<UiText>(true))
            {
                if (label == null || !label.gameObject.activeInHierarchy || label.font == null ||
                    label.fontSize < 24 || string.IsNullOrWhiteSpace(label.text) || InActBox(label)) continue;
                bool changed = text.font != label.font || text.fontSize != label.fontSize ||
                               text.fontStyle != label.fontStyle || text.material != label.material;
                if (changed)
                {
                    text.font = label.font;
                    text.fontSize = label.fontSize;
                    text.fontStyle = label.fontStyle;
                    text.material = label.material;
                }
                return;
            }
        }

        static bool InActBox(UiText label) =>
            label.GetComponentInParent<Last.UI.KeyInput.BattleCommandMessageController>() != null ||
            label.GetComponentInParent<Last.UI.Touch.BattleCommandMessageController>() != null;

        // test: bo actbox [message id | off] - the game's own box naming an act, opened with that text (an
        // enemy's name if none is given) or closed, without waiting for a unit to cast something
        internal static string ActBox(string arg)
        {
            var ui = BattleUIManager.Instance;
            var bm = BattlePlugManager.Instance();
            if (ui == null || bm == null || !bm.IsBattle()) return "error: no battle";
            if (arg == "off") { ui.SetActiveCommadnMessage(false); return "act box off"; }
            var id = arg;
            if (id == null)
                foreach (var e in bm.GetEnemyUnits())
                {
                    var enemy = e?.TryCast<BattleEnemyData>();
                    id = enemy != null ? Monster(enemy)?.MesIdName : null;
                    if (id != null) break;
                }
            if (id == null) return "error: no message id";
            ui.SetActiveCommadnMessage(true);
            ui.SetCommadnMessage(id);
            var labels = new List<string>();
            foreach (var label in ui.keyMenuParent.GetComponentsInChildren<UiText>(true))
                if (label != null && label.gameObject.activeInHierarchy && InActBox(label))
                    labels.Add($"{label.name} '{label.text}' font {label.font?.name} size {label.fontSize}");
            return $"act box {id}: {(labels.Count > 0 ? string.Join(", ", labels) : "no label found")}";
        }

        // The shown strip's bottom edge in the root's space, or null (TurnOrder starts its column under it).
        internal static float? PanelBottom => panel != null && panel.activeSelf
            ? panelRect.anchoredPosition.y - panelRect.sizeDelta.y : (float?)null;

        static void HidePanel()
        {
            Shown = "";
            shownFor = -1;
            if (panel != null && panel.activeSelf) panel.SetActive(false);
        }

        // The panel is one strip across the top of the battle (0.4.68; the user's Deck shot: the old
        // top-right box was "too big", covered the party and looked out of place). Where the SNES shows
        // its battle messages, as wide as the battle menu windows below, in their frame: the interface
        // style's window, else the remaster's own window sprites. The items flow side by side, as many
        // to a line as fit; the long status-immune list comes last.
        static UiImage edgeImage, backImage;
        static RectTransform edgeRect, backRect;
        static (Sprite Sprite, UiImage.Type Type, Color Color)? nativeBorder, nativeFill;
        static float spanLeft, spanRight, spanGap;
        static bool spanFound;
        internal static string Placement = "none";   // where the strip sits (test)
        const string Gap = "    ";

        static bool Ready(RectTransform root)
        {
            if (panel != null && panelRect.parent != null && panelRect.parent.Pointer == root.Pointer) return true;
            if (panel != null) UnityEngine.Object.Destroy(panel);
            panel = new GameObject("BattleOptions Enemy Info");
            panel.layer = root.gameObject.layer;
            panelRect = panel.AddComponent<RectTransform>();
            panelRect.SetParent(root, false);
            panelRect.pivot = new Vector2(0f, 1f);   // placed by its top left, in the root's own space
            backRect = EnemyAtb.Part(panelRect, "Back", Color.clear, out backImage);
            edgeRect = EnemyAtb.Part(panelRect, "Edge", Color.clear, out edgeImage);
            textRect = EnemyAtb.NewText(panelRect, "Text", TextAnchor.MiddleLeft, out text);
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.lineSpacing = 1.05f;
            panel.SetActive(false);
            return true;
        }

        // The battle menu windows' left and right edges and their gap to the screen's bottom, in the
        // root's space, and the remaster's window sprites while no interface style replaces them.
        static void MeasureMenus(RectTransform root)
        {
            spanFound = false;
            nativeBorder = nativeFill = null;
            var parent = BattleUIManager.Instance?.keyMenuParent;
            if (parent == null) return;
            float left = float.MaxValue, right = float.MinValue, bottom = float.MaxValue;
            foreach (var image in parent.GetComponentsInChildren<UiImage>(false))
            {
                if (image == null || !image.enabled || image.sprite == null || !image.gameObject.activeInHierarchy) continue;
                var sprite = BattleWindowStyle.NativeSprite(image) ?? image.sprite;   // a Window Color copy's own
                if (sprite.name == "UI_Common_WindowFrame01") nativeBorder ??= (sprite, image.type, image.color);
                else if (sprite.name == "UI_Common_WindowFrame02" || sprite.name == "UI_Common_WindowFrame04")
                    nativeFill ??= (sprite, image.type, image.color);
                if (!BattleWindowStyle.IsBorderSprite(sprite)) continue;
                var rt = image.rectTransform;
                var r = rt.rect;
                if (r.width < 8f || r.height < 8f) continue;
                var a = root.InverseTransformPoint(rt.TransformPoint(new Vector3(r.xMin, r.yMin, 0f)));
                var b = root.InverseTransformPoint(rt.TransformPoint(new Vector3(r.xMax, r.yMax, 0f)));
                // only windows wholly on screen (closed ones may wait beside it)
                var screen = root.rect;
                if (Mathf.Min(a.x, b.x) < screen.xMin - 1f || Mathf.Max(a.x, b.x) > screen.xMax + 1f ||
                    Mathf.Min(a.y, b.y) < screen.yMin - 1f || Mathf.Max(a.y, b.y) > screen.yMax + 1f) continue;
                left = Mathf.Min(left, Mathf.Min(a.x, b.x));
                right = Mathf.Max(right, Mathf.Max(a.x, b.x));
                bottom = Mathf.Min(bottom, Mathf.Min(a.y, b.y));
                spanFound = true;
            }
            if (!spanFound) return;
            spanLeft = left;
            spanRight = right;
            spanGap = bottom - root.rect.yMin;
        }

        static void Dress(UiImage image, RectTransform rt, Sprite sprite, UiImage.Type type, Color color, float inset)
        {
            image.enabled = true;
            image.sprite = sprite;
            image.type = type;
            image.color = color;
            image.fillCenter = true;
            rt.offsetMin = new Vector2(inset, inset);
            rt.offsetMax = new Vector2(-inset, -inset);
        }

        static void Style()
        {
            var themed = BattleWindowStyle.ThemeFrame();
            if (themed != null)
            {
                Dress(edgeImage, edgeRect, themed, UiImage.Type.Sliced, Color.white, 0f);
                backImage.enabled = false;
                Placement = "frame theme";
            }
            else if (nativeBorder != null && nativeFill != null)
            {
                var fill = nativeFill.Value;
                var border = nativeBorder.Value;
                Dress(backImage, backRect, (WindowColor.Custom ? WindowColor.Recolored(fill.Sprite) : null) ?? fill.Sprite, fill.Type, fill.Color, 0f);
                Dress(edgeImage, edgeRect, border.Sprite, border.Type, border.Color, 0f);
                Placement = "frame remaster";
            }
            else
            {
                Dress(backImage, backRect, null, UiImage.Type.Simple, new Color(0.86f, 0.89f, 0.97f, 0.85f), 0f);
                Dress(edgeImage, edgeRect, null, UiImage.Type.Simple, new Color(0.02f, 0.03f, 0.12f, 0.82f), 2f);
                Placement = "frame plain";
            }
        }

        static void Fill(List<string> items, RectTransform root, bool remeasure)
        {
            if (remeasure) MeasureMenus(root);
            Style();
            float line = EnemyAtb.LineHeight(0.03f);
            float pad = line * 0.6f;
            float left, right, gap;
            if (spanFound && spanRight - spanLeft > line * 10f)
            {
                left = Mathf.Max(spanLeft, root.rect.xMin); right = Mathf.Min(spanRight, root.rect.xMax);
                gap = Mathf.Clamp(spanGap, line * 0.3f, line * 2f);
            }
            else
            {
                float viewWidth = Mathf.Min(root.rect.width, root.rect.height * (16f / 9f));
                left = root.rect.center.x - viewWidth * 0.5f + line * 1.5f;
                right = root.rect.center.x + viewWidth * 0.5f - line * 1.5f;
                gap = line * 0.6f;
            }
            float width = right - left;
            textRect.offsetMin = new Vector2(pad * 1.5f, pad);
            textRect.offsetMax = new Vector2(-pad * 1.5f, -pad);

            // the long status-immune list last; the rest side by side, as many to a line as fit
            var order = new List<string>();
            string immune = null;
            foreach (var item in items)
                if (immune == null && item.Contains(">Status immune<")) immune = item; else order.Add(item);
            if (immune != null) order.Add(immune);
            // the remaster's font sets its lines closer than the pixel faces: at least 1.25 font sizes apart
            text.lineSpacing = 1.05f;
            var settings = text.GetGenerationSettings(Vector2.zero);
            var generator = text.cachedTextGeneratorForLayout;
            float advance = generator.GetPreferredHeight("Ag\nAg", settings) - generator.GetPreferredHeight("Ag", settings);
            if (advance > 0f && advance < settings.fontSize * 1.25f)
            {
                text.lineSpacing = 1.05f * settings.fontSize * 1.25f / advance;
                settings = text.GetGenerationSettings(Vector2.zero);
            }
            float room = width - pad * 3f;
            var rows = new List<string>();
            string row = "";
            foreach (var item in order)
            {
                var next = row.Length == 0 ? item : row + Gap + item;
                if (row.Length > 0 && text.cachedTextGeneratorForLayout.GetPreferredWidth(next, settings) / text.pixelsPerUnit > room)
                {
                    rows.Add(row);
                    row = item;
                }
                else row = next;
            }
            if (row.Length > 0) rows.Add(row);
            var value = string.Join("\n", rows);
            if (text.text != value) text.text = value;

            panelRect.anchorMin = panelRect.anchorMax = root.pivot;
            panelRect.sizeDelta = new Vector2(width, 10f);
            float height = Mathf.Max(rows.Count * line * 1.1f, text.preferredHeight) + pad * 2f;
            panelRect.sizeDelta = new Vector2(width, height);
            panelRect.anchoredPosition = new Vector2(left, root.rect.yMax - gap);
            Placement += $" span {(spanFound ? "menus" : "view")} x {left:0}..{right:0} top gap {gap:0} lines {rows.Count}";
            Shown = Tags.Replace(string.Join("\n", items), "").Replace("\n", " | ");
        }

        // test: bo elements (this game's element names and its unnamed statuses' names)
        internal static string DescribeNames()
        {
            var parts = new List<string>();
            foreach (var id in Elements.Keys) parts.Add($"{id} {ElementName(id)}");
            var statuses = new List<string>();
            foreach (var kv in Unnamed) statuses.Add($"{kv.Key} {ConditionName(kv.Key, null)}");
            return $"elements: {string.Join(", ", parts)} | unnamed statuses: {(statuses.Count > 0 ? string.Join(", ", statuses) : "none")}";
        }

        // test: bo addstatus [id] - a status row put on every enemy's CurrentConditionList (the list
        // Enemy Status reads; not the game's own way to inflict one, so only for showing it): the given
        // id, else the first named one after KO
        internal static string AddStatus(int id)
        {
            var bm = BattlePlugManager.Instance();
            if (bm == null || !bm.IsBattle()) return "no battle";
            Condition row = null;
            for (int i = id > 0 ? id : 6; i <= (id > 0 ? id : 40) && row == null; i++)
            {
                var c = Row<Condition>(i);
                if (c != null && ConditionName(i, c).Length > 0) row = c;
            }
            if (row == null) return "no named status";
            int n = 0;
            foreach (var e in bm.GetEnemyUnits())
            {
                var list = e?.BattleUnitDataInfo?.Parameter?.CurrentConditionList;
                if (list != null) { list.Add(row); n++; }
            }
            return $"status {row.Id} '{ConditionName(row.Id, row)}' on {n} enemies";
        }

        // test: bo info
        internal static string Describe()
        {
            var enemy = Targeted();
            var parts = new List<string>
            {
                $"hooks {Hooked} wanted {Wanted} target frame {Time.frameCount - targetFrame} ago, target {(enemy != null ? enemy.UniqueId.ToString() : "none")}",
                $"panel {(panel != null && panel.activeSelf ? $"shown {panelRect.rect.width:0}x{panelRect.rect.height:0} ({Placement}) font {text.font?.name} size {text.fontSize}: {Shown}" : "hidden")}",
            };
            var bm = BattlePlugManager.Instance();
            if (bm != null && bm.IsBattle())
                foreach (var e in bm.GetEnemyUnits())
                {
                    var en = e?.TryCast<BattleEnemyData>();
                    if (en != null) parts.Add($"enemy {en.UniqueId}: {string.Join("; ", Lines(en, false))}");
                }
            return string.Join(" | ", parts);
        }
    }
}
