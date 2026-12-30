using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Last.Battle;
using PrKit;
using UnityEngine;
using UiImage = UnityEngine.UI.Image;

namespace BattleOptions
{
#if PRKIT_PORTS
    // Turn Order: a column of small pictures down the right edge of the battle, the party's and the enemies' own
    // battle sprites, in the order they are expected to act, soonest at the top:
    //  * whoever is acting now (BattleActExection.InStagingBattleActData while GetStatingAct());
    //  * then the actions already waiting to play (BattleActDataStackInterrupt, BattleActDataStack), in the
    //    game's order;
    //  * then the characters whose turn is up and who wait for a command (BattleProgressATB's
    //    battleATBOrderUiStack, or IsActSelectCheck before the menu comes);
    //  * then everyone else by the time left: a chosen action's wait (the Cast Bars' clock) or the ATB gauge
    //    still to fill, at the speed each was seen to run at (so Haste, Slow, a mod's own ATB rates and
    //    Extra Battle Speed all count without knowing any game's formula);
    //  * last, dimmed, those whose gauge stands still while the others' run (Stop, Sleep, Petrify).
    // An estimate: the game decides a turn only when it comes, and a character still filling their gauge
    // is placed by when it fills, since their command (and its wait) isn't chosen yet.
    //
    // Each picture: a frame in the side's colour (blue party, red enemy; yellow for whoever is acting,
    // white for a character waiting for a command or the enemy under the target cursor), the unit's
    // sprite as the battle draws it now, and a thin bar of its gauge (yellow) or its wait (violet).
    // Drawn in EnemyAtb's root, before the battle menus, and started under the enemy info strip while that
    // is shown. The right edge: the top left is the game's auto-battle badge's, the top middle its message
    // window's, and the party stands short of the edge in every formation (laptop shots, 2026-12-24: a row
    // along the top sat under both). Only the ATB games (FF IV, V, VI).
    class TurnOrder : Feature
    {
        internal static bool Offered => GameFeatures.HasAtb;
        internal static bool Wanted => Offered && Settings.TurnOrder?.Value == true;
        internal static int Shown;         // pictures shown this frame (test)
        internal static int Turns, Called; // test: actions seen start, and those whose unit stood first or second

        internal enum Phase { Acting, Queued, Ready, Casting, Filling, Stopped }

        internal struct Entry
        {
            internal BattleUnitData Unit;
            internal IntPtr Key;
            internal bool Enemy;
            internal Phase Phase;
            internal float Eta;        // Casting / Filling: seconds of battle time until the action or the full gauge
            internal float Rank;       // Queued / Ready: its place in the game's own queue
            internal float Progress;   // the bar, 0 to 1
            internal Sprite Sprite;
        }

        sealed class Track
        {
            internal float Gauge = -1f, Speed, Stalled;   // the gauge last frame, its speed a second, time stood still
            internal bool Moved;
            internal float Clock, ClockSpeed;             // a chosen action's wait clock, and its speed
            internal IntPtr ClockAct;
            internal int Place = int.MaxValue;            // last frame's place in the row
        }

        static readonly Dictionary<IntPtr, Track> tracks = new Dictionary<IntPtr, Track>();
        static readonly Dictionary<IntPtr, int> queued = new Dictionary<IntPtr, int>();
        static readonly Dictionary<IntPtr, int> ready = new Dictionary<IntPtr, int>();
        static IntPtr acting, lastActing;
        static int measuredFrame = -1;
        static List<Entry> current = new List<Entry>();

        const float StallSeconds = 0.75f;   // a gauge still this long while others run: stopped
        const float Close = 0.12f;          // two units this close in time keep their places (no flicker)

        public override void Apply(HarmonyLib.Harmony harmony)
        {
            BattleLifecycle.Entered += _ => ResetBattle();
            BattleLifecycle.Exited += _ => ResetBattle();
        }

        static void ResetBattle()
        {
            tracks.Clear();
            queued.Clear();
            ready.Clear();
            acting = lastActing = IntPtr.Zero;
            current = new List<Entry>();
            Turns = Called = 0;
            foreach (var icon in icons.Values) Release(icon);
            icons.Clear();
        }

        public override void Update()
        {
            Shown = 0;
            if (!Wanted || BattleLifecycle.Current == null) { Hide(); return; }
            try
            {
                var order = Order();
                var root = EnemyAtb.Root;
                if (root == null || order.Count == 0 || !Ready(root)) { Hide(); return; }
                if (!strip.activeSelf) strip.SetActive(true);
                Place(order, root);
            }
            catch (Exception e)
            {
                Hooks.WarnOnce("turn order", e);
                Hide();
            }
        }

        // ---- the order ----

        // Everyone still in the fight, soonest to act first. Measured once a frame; asked again in the same
        // frame it answers the same list.
        internal static List<Entry> Order()
        {
            if (Time.frameCount == measuredFrame) return current;
            measuredFrame = Time.frameCount;
            var list = new List<Entry>();
            current = list;
            var bm = BattlePlugManager.Instance();
            if (bm == null || !bm.IsBattle()) return list;
            var atb = bm.BattleProgress?.TryCast<BattleProgressATB>();
            var gauges = atb?.gaugeStatusDictionary;
            var events = bm.EventCommand;
            if (gauges == null || events == null) return list;
            float max = BattleProgressATB.MaxATBGauge > 0f ? BattleProgressATB.MaxATBGauge : 100f;
            float dt = Time.deltaTime;
            ReadQueue(bm, atb);

            var players = bm.GetPlayerUnits();
            if (players != null)
                foreach (var p in players)
                {
                    if (p == null) continue;
                    var parameter = p.BattleUnitDataInfo?.Parameter;
                    if (parameter == null || parameter.CurrentHP <= 0) continue;
                    Sprite sprite = null;
                    try { sprite = events.GetPlayerEntity(p.ownedCharacterData.Id)?.CharacterSR?.Sprite; }
                    catch (Exception e) { Hooks.WarnOnce("turn order party sprite", e); }
                    Add(list, p, false, sprite, gauges, max, dt);
                }
            var enemies = bm.GetEnemyUnits();
            var conditions = bm.BattleConditionController;
            if (enemies != null)
                foreach (var enemy in enemies)
                {
                    if (enemy == null) continue;
                    var parameter = enemy.BattleUnitDataInfo?.Parameter;
                    if (parameter == null || EnemyAtb.Gone(enemy, conditions) ||
                        EnemyAtb.KnockedOut(enemy, parameter.CurrentHP, conditions)) continue;
                    // a formation's hidden copies (the Opera House's Ultros) aren't in the fight
                    var renderer = events.GetEnemyEntity(enemy.UniqueId)?.CharacterSR;
                    var body = renderer?.MeshRenderer;
                    if (body == null || !body.enabled || !body.gameObject.activeInHierarchy || EnemyAtb.Invisible(body)) continue;
                    Add(list, enemy, true, renderer.Sprite, gauges, max, dt);
                }

            // a gauge that stands still while others run is stopped; the rest get their time left
            bool anyMoved = false;
            float known = 0f;
            int knownCount = 0;
            foreach (var e in list)
            {
                var t = tracks[e.Key];
                if (t.Moved) anyMoved = true;
                if (t.Speed > 0f) { known += t.Speed; knownCount++; }
            }
            float usual = knownCount > 0 ? known / knownCount : max / 6f;
            for (int i = 0; i < list.Count; i++)
            {
                var e = list[i];
                if (e.Phase != Phase.Filling) continue;
                var t = tracks[e.Key];
                float left = max - t.Gauge;
                if (!t.Moved && anyMoved && left > 0f) t.Stalled += dt;
                if (t.Stalled > StallSeconds) e.Phase = Phase.Stopped;
                else e.Eta = Mathf.Max(0f, left) / (t.Speed > 0f ? t.Speed : usual);
                list[i] = e;
            }

            Sort(list);
            Watch(list);
            for (int i = 0; i < list.Count; i++) tracks[list[i].Key].Place = i;
            return list;
        }

        static void Add(List<Entry> list, BattleUnitData unit, bool enemy, Sprite sprite,
            Il2CppSystem.Collections.Generic.Dictionary<BattleUnitData, float> gauges, float max, float dt)
        {
            var key = unit.Pointer;
            if (!tracks.TryGetValue(key, out var t)) tracks[key] = t = new Track();
            bool has = gauges.ContainsKey(unit);
            float gauge = has ? gauges[unit] : -1f;
            t.Moved = false;
            if (has && t.Gauge >= 0f && dt > 0f && gauge > t.Gauge)
            {
                float v = (gauge - t.Gauge) / dt;
                t.Speed = t.Speed > 0f ? Mathf.Lerp(t.Speed, v, 0.15f) : v;
                t.Moved = true;
                t.Stalled = 0f;
            }
            t.Gauge = gauge;
            bool waiting = AtbDisplayHooks.TryGetChant(unit, out var act, out var clock);
            if (waiting)
            {
                if (t.ClockAct == act.Pointer && dt > 0f && clock != t.Clock)
                {
                    float v = Mathf.Abs(clock - t.Clock) / dt;
                    t.ClockSpeed = t.ClockSpeed > 0f ? Mathf.Lerp(t.ClockSpeed, v, 0.15f) : v;
                }
                t.ClockAct = act.Pointer;
                t.Clock = clock;
            }
            else t.ClockAct = IntPtr.Zero;

            var e = new Entry { Unit = unit, Key = key, Enemy = enemy, Sprite = sprite, Progress = 1f };
            if (key == acting) e.Phase = Phase.Acting;
            else if (waiting)
            {
                e.Phase = Phase.Casting;
                float left = CastBars.WaitLeft(unit, out float total);   // the share of the wait left
                if (left >= 0f)
                {
                    e.Eta = left * total / (t.ClockSpeed > 0f ? t.ClockSpeed : 1f);
                    e.Progress = 1f - left;
                }
            }
            else if (queued.TryGetValue(key, out int q)) { e.Phase = Phase.Queued; e.Rank = q; }
            else if (ready.TryGetValue(key, out int r)) { e.Phase = Phase.Ready; e.Rank = r; }
            else if (!has) return;   // no gauge and nothing chosen: not taking turns
            else { e.Phase = Phase.Filling; e.Progress = Mathf.Clamp01(gauge / max); }
            list.Add(e);
        }

        // Who acts now, whose actions wait to play, and whose turn is up. The members are read in a method of
        // its own: a game build without one fails as that method compiles, and the row then goes by time alone.
        static bool queueBroken;

        static void ReadQueue(BattlePlugManager bm, BattleProgressATB atb)
        {
            acting = IntPtr.Zero;
            queued.Clear();
            ready.Clear();
            if (queueBroken) return;
            try { ReadQueueNow(bm, atb); }
            catch (Exception e)
            {
                queueBroken = true;
                Kit.Info($"[turn order] the game's action queue can't be read here ({e.GetType().Name}): ordered by time alone");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ReadQueueNow(BattlePlugManager bm, BattleProgressATB atb)
        {
            var ex = bm.BattleActExection;
            if (ex != null)
            {
                if (ex.GetStatingAct())
                {
                    var who = ex.inStagingBattleActData?.AttackUnitData;
                    if (who != null) acting = who.Pointer;
                }
                int n = 0;
                AddActs(ex.battleActDataStackInterrupt, ref n);
                AddActs(ex.battleActDataStack, ref n);
            }
            var stack = atb.battleATBOrderUiStack?.orderUiStack;
            if (stack != null)
                for (int i = 0; i < stack.Count; i++)
                {
                    var p = stack[i];
                    if (p != null && !ready.ContainsKey(p.Pointer)) ready[p.Pointer] = i;
                }
            // ready, its menu not up yet (PauseAtb.ReadyBeforeMenu): after those the game has queued
            var players = bm.GetPlayerUnits();
            if (players != null)
            {
                int i = 100;
                foreach (var p in players)
                {
                    if (p != null && !ready.ContainsKey(p.Pointer) && atb.IsActSelectCheck(p)) ready[p.Pointer] = i;
                    i++;
                }
            }
        }

        static void AddActs(Il2CppSystem.Collections.Generic.List<BattleActData> acts, ref int n)
        {
            if (acts == null) return;
            for (int i = 0; i < acts.Count; i++)
            {
                var who = acts[i]?.AttackUnitData;
                if (who != null && !queued.ContainsKey(who.Pointer)) queued[who.Pointer] = n++;
            }
        }

        static int Group(Phase p) => p switch
        {
            Phase.Acting => 0,
            Phase.Queued => 1,
            Phase.Ready => 2,
            Phase.Stopped => 4,
            _ => 3,
        };

        // a goes before b; two units within Close of each other in time are left as they stood
        static bool Before(in Entry a, in Entry b)
        {
            int ga = Group(a.Phase), gb = Group(b.Phase);
            if (ga != gb) return ga < gb;
            if (ga == 3) return a.Eta < b.Eta - Close;
            return ga != 4 && a.Rank < b.Rank;
        }

        // By last frame's places first, then moved only where the order is clearly wrong. An insertion sort:
        // the "close enough" rule isn't a strict ordering, which List.Sort may refuse.
        static void Sort(List<Entry> list)
        {
            for (int i = 1; i < list.Count; i++)
                for (int j = i; j > 0 && tracks[list[j].Key].Place < tracks[list[j - 1].Key].Place; j--)
                    (list[j], list[j - 1]) = (list[j - 1], list[j]);
            for (int i = 1; i < list.Count; i++)
                for (int j = i; j > 0 && Before(list[j], list[j - 1]); j--)
                    (list[j], list[j - 1]) = (list[j - 1], list[j]);
        }

        // test: when an action starts, where its unit stood in the row the frame before
        static void Watch(List<Entry> list)
        {
            if (acting == lastActing) return;
            lastActing = acting;
            if (acting == IntPtr.Zero || !tracks.TryGetValue(acting, out var t) || t.Place == int.MaxValue) return;
            Turns++;
            if (t.Place <= 1) Called++;
            if (TestRun.Running)
            {
                string who = "?";
                foreach (var e in list) if (e.Key == acting) who = Label(e);
                Kit.Info($"[turn order] {who} acts: stood at place {t.Place + 1} of {list.Count}");
            }
        }

        static string Label(in Entry e)
        {
            try { return e.Enemy ? $"enemy {e.Unit.TryCast<BattleEnemyData>()?.UniqueId}" : e.Unit.GetOwnedCharacterData()?.Name ?? "?"; }
            catch (Exception) { return "?"; }
        }

        // test: bo turnorder
        internal static string Describe()
        {
            if (!Offered) return "turn order: not offered in this game";
            var parts = new List<string>();
            var list = Order();
            for (int i = 0; i < list.Count; i++)
            {
                var e = list[i];
                string when = e.Phase == Phase.Casting || e.Phase == Phase.Filling ? $" {e.Eta:0.0}s" : "";
                parts.Add($"{i + 1} {Label(e)} {e.Phase}{when} {e.Progress:P0}{(e.Sprite != null ? "" : " (no sprite)")}");
            }
            return $"turn order {(Wanted ? "on" : "off")} shown {Shown} of {list.Count}, " +
                   $"acted from the first two places {Called} of {Turns}{(queueBroken ? ", queue unread" : "")}: " +
                   (parts.Count > 0 ? string.Join("; ", parts) : "none") + $" | {Where}";
        }

        // ---- the pictures ----

        static readonly Color Back = new Color(0f, 0f, 0f, 0.6f);
        static readonly Color PartyEdge = new Color(0.52f, 0.76f, 1f, 0.95f);
        static readonly Color EnemyEdge = new Color(1f, 0.48f, 0.48f, 0.95f);
        static readonly Color ActingEdge = new Color(1f, 0.92f, 0.35f, 1f);
        static readonly Color ReadyEdge = new Color(1f, 1f, 1f, 1f);
        static readonly Color StoppedEdge = new Color(0.55f, 0.55f, 0.55f, 0.85f);
        static readonly Color GaugeBar = new Color(0.97f, 0.9f, 0.45f, 1f);
        static readonly Color WaitBar = new Color(0.78f, 0.62f, 1f, 1f);
        const int Most = 13;              // FF IV: five in the party and eight monsters
        const float Room = 0.66f;         // of the screen's height: down to the key hints above the menus

        sealed class Icon
        {
            internal GameObject Go;
            internal RectTransform Rect, Inner, Art, BarBack, Bar;
            internal UiImage EdgeImage, ArtImage, BarImage;
            internal IntPtr Sprite;
            internal bool Fresh;
        }

        static GameObject strip;
        static RectTransform stripRect;
        static readonly Dictionary<IntPtr, Icon> icons = new Dictionary<IntPtr, Icon>();   // by unit
        static readonly List<Icon> spare = new List<Icon>();
        static readonly List<IntPtr> gone = new List<IntPtr>();
        internal static string Where = "not placed";   // test

        static void Hide()
        {
            if (strip != null && strip.activeSelf) strip.SetActive(false);
        }

        static void Release(Icon icon)
        {
            try { if (icon.Go != null && icon.Go.activeSelf) icon.Go.SetActive(false); }
            catch (Exception) { }
            spare.Add(icon);
        }

        // The strip: a full-size child of EnemyAtb's root (made again with each new battle UI).
        static bool Ready(RectTransform root)
        {
            if (strip != null && stripRect.parent != null && stripRect.parent.Pointer == root.Pointer) return true;
            if (strip != null) UnityEngine.Object.Destroy(strip);
            icons.Clear();
            spare.Clear();
            strip = new GameObject("BattleOptions Turn Order");
            strip.layer = root.gameObject.layer;
            stripRect = strip.AddComponent<RectTransform>();
            stripRect.SetParent(root, false);
            stripRect.anchorMin = Vector2.zero;
            stripRect.anchorMax = Vector2.one;
            stripRect.pivot = root.pivot;
            stripRect.offsetMin = stripRect.offsetMax = Vector2.zero;
            return true;
        }

        static Icon NewIcon()
        {
            var go = new GameObject("Turn");
            go.layer = strip.layer;
            var rt = go.AddComponent<RectTransform>();
            rt.SetParent(stripRect, false);
            rt.anchorMin = rt.anchorMax = stripRect.pivot;   // placed in the strip's own space
            rt.pivot = new Vector2(1f, 1f);                  // by its top right
            var icon = new Icon { Go = go, Rect = rt };
            EnemyAtb.Part(rt, "Edge", PartyEdge, out icon.EdgeImage);
            icon.Inner = EnemyAtb.Part(rt, "Back", Back, out _);
            icon.Art = EnemyAtb.Part(rt, "Art", Color.white, out icon.ArtImage);
            icon.ArtImage.preserveAspect = true;
            icon.BarBack = EnemyAtb.Part(rt, "Bar back", new Color(0f, 0f, 0f, 0.75f), out _);
            icon.Bar = EnemyAtb.Part(icon.BarBack, "Bar", GaugeBar, out icon.BarImage);
            return icon;
        }

        static void Place(List<Entry> order, RectTransform root)
        {
            var area = root.rect;
            int most = Math.Min(order.Count, Most);
            // as large as fits: every picture and its gap, the acting one a fifth larger
            float size = Mathf.Min(area.height * 0.064f, area.height * Room / (most * 1.14f + 0.2f));
            float gap = size * 0.14f;
            float edge = Mathf.Max(1f, size * 0.05f);
            float viewWidth = Mathf.Min(area.width, area.height * (16f / 9f));
            float right = area.center.x + viewWidth * 0.5f - size * 0.4f;
            float top = area.yMax - size * 0.3f;
            // under the enemy info strip while it is up (it reaches the same edge, across the top)
            float? info = EnemyInfo.PanelBottom;
            if (info != null) top = Mathf.Min(top, info.Value - gap);
            int targeted = 0;
            try { targeted = EnemyInfo.Targeted()?.UniqueId ?? 0; } catch (Exception) { }
            float slide = 1f - (float)Math.Exp(-14.0 * Time.unscaledDeltaTime);   // System.Math: the game has no Mathf.Exp
            float along = 0f;

            gone.Clear();
            foreach (var key in icons.Keys) gone.Add(key);
            for (int i = 0; i < most; i++)
            {
                var e = order[i];
                gone.Remove(e.Key);
                if (!icons.TryGetValue(e.Key, out var icon))
                {
                    if (spare.Count > 0) { icon = spare[spare.Count - 1]; spare.RemoveAt(spare.Count - 1); }
                    else icon = NewIcon();
                    icon.Fresh = true;
                    icons[e.Key] = icon;
                }
                float mine = e.Phase == Phase.Acting ? size * 1.2f : size;
                var goal = new Vector2(right, top - along);
                along += mine + gap;
                icon.Rect.anchoredPosition = icon.Fresh ? goal : Vector2.Lerp(icon.Rect.anchoredPosition, goal, slide);
                icon.Rect.sizeDelta = new Vector2(mine, mine);
                icon.Fresh = false;

                bool isTarget = e.Enemy && targeted != 0 && e.Unit.TryCast<BattleEnemyData>()?.UniqueId == targeted;
                var colour = e.Phase == Phase.Acting ? ActingEdge
                    : e.Phase == Phase.Stopped ? StoppedEdge
                    : e.Phase == Phase.Ready || isTarget ? ReadyEdge
                    : e.Enemy ? EnemyEdge : PartyEdge;
                if (icon.EdgeImage.color != colour) icon.EdgeImage.color = colour;
                float o = isTarget || e.Phase == Phase.Acting ? edge * 2f : edge;
                icon.Inner.offsetMin = new Vector2(o, o);
                icon.Inner.offsetMax = new Vector2(-o, -o);

                // the bar: along the bottom, inside the frame; the sprite above it
                bool bar = e.Phase == Phase.Filling || e.Phase == Phase.Casting || e.Phase == Phase.Stopped;
                float barH = mine * 0.1f;
                SetActive(icon.BarBack, bar);
                if (bar)
                {
                    icon.BarBack.anchorMin = Vector2.zero;
                    icon.BarBack.anchorMax = new Vector2(1f, 0f);
                    icon.BarBack.offsetMin = new Vector2(o, o);
                    icon.BarBack.offsetMax = new Vector2(-o, o + barH);
                    icon.Bar.anchorMax = new Vector2(Mathf.Clamp01(e.Progress), 1f);
                    var fill = e.Phase == Phase.Casting ? WaitBar : e.Phase == Phase.Stopped ? AtbColors.Stop
                        : AtbColors.For(e.Unit) ?? GaugeBar;
                    if (icon.BarImage.color != fill) icon.BarImage.color = fill;
                }
                float pad = o + mine * 0.04f;
                icon.Art.offsetMin = new Vector2(pad, pad + (bar ? barH : 0f));
                icon.Art.offsetMax = new Vector2(-pad, -pad);
                var sprite = e.Sprite;
                var pointer = sprite != null ? sprite.Pointer : IntPtr.Zero;
                if (icon.Sprite != pointer)
                {
                    icon.Sprite = pointer;
                    icon.ArtImage.sprite = sprite;
                    icon.ArtImage.enabled = sprite != null;
                }
                var tint = e.Phase == Phase.Stopped ? new Color(1f, 1f, 1f, 0.45f) : Color.white;
                if (icon.ArtImage.color != tint) icon.ArtImage.color = tint;
                if (!icon.Go.activeSelf) icon.Go.SetActive(true);
                Shown++;
            }
            foreach (var key in gone)
            {
                Release(icons[key]);
                icons.Remove(key);
            }
            if (TestRun.Running)
                Where = $"column {area.xMax - right:0} from the right, {area.yMax - top:0} down, of {area.width:0}x{area.height:0}, picture {size:0}" +
                        (info != null ? ", under the enemy info strip" : "");
        }

        static void SetActive(Component c, bool on)
        {
            if (c != null && c.gameObject.activeSelf != on) c.gameObject.SetActive(on);
        }
    }
#else
    // FF I, II and III take turns by rounds: no ATB, so no row.
    class TurnOrder : Feature
    {
        internal static bool Offered => false;
        internal static bool Wanted => false;
        public override void Apply(HarmonyLib.Harmony harmony) { }
        internal static string Describe() => "turn order: not offered in this game";
    }
#endif
}
