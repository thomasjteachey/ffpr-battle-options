using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Last.Battle;
using PrKit;
using UnityEngine;

namespace BattleOptions
{
    // The enemy HP / MP numbers' values: they change when the damage popup shows, then tick to the new
    // value like a gauge (the user, 2026-11-29: "hp is updating as soon as my turns start instead of when
    // the combat numbers appear", "kind of lerp down to their intended value instead of instantly").
    //
    // The game works an action's result out (CurrentHP / CurrentMP) 0.7-1.4 s before its popup, and makes the
    // popup (BattleUtility.CreateDamageView(unit, value, isRecovery, isMiss), a ViewDamageEntity) as it shows it
    // (some, a Blitz's, are made early and shown later). So the shown number holds when the game's value moves,
    // up to HoldSeconds, and each popup made for the unit comes off it (damage) or goes on (healing) as it
    // shows, clamped to 0..max; once nothing is waiting and the hold has passed, the number follows the game's
    // value again (a change with no popup shows HoldSeconds late). Which popups are MP: the hit type that
    // BattleBasicFunction.CreateDamageView passes (5 MP damage, 6 MP healing, 9 MP drain; a recovery
    // function 1 with value 2 = 3 restores MP), as in the kit's SnesMpNumbers.
    // A KO'd enemy's number ticks down to 0 with the killing popup and shows 0 while it dies (the user,
    // 2026-11-29: "it shouldn't just show their old hp value it should either count down to 0 or show 0").
    static class EnemyHpTicker
    {
        const float TickSeconds = 0.5f;   // a change ticks over this long, whatever its size
        const float MaxWait = 30f;        // a popup never shown (collected, or stuck) stops holding after this
        const float HoldSeconds = 4f;     // a change waits this long for its popup
        const float ActingHoldSeconds = 12f;   // ... or this long while an action plays (Fire Dance: popups 3+ s late)
        const float ClaimSeconds = 10f;   // a late popup this soon after the number followed the game is already shown

        sealed class Popup { public MonoBehaviour View; public int Value; public bool Mp; public float Made; }

        sealed class Shown
        {
            public float Committed, Value, Speed;   // where the number is going, where it is, per second
            public float Target = float.NaN;        // the stop it's ticking to now
            public readonly List<float> Steps = new List<float>();   // each shown popup's result, in order
            public float Time = -1f;                // last tick
            public float Since = -1f;               // holding since (a change with no popup yet, or the last popup)
            public int Actual = int.MinValue;       // the game's value last seen (test log)
            public float Unclaimed;                 // a change shown by following the game, no popup yet (signed)
            public float UnclaimedAt = -1f;
        }

        sealed class Unit
        {
            public readonly List<Popup> Waiting = new List<Popup>();
            public readonly Shown Hp = new Shown(), Mp = new Shown();
        }

        static readonly Dictionary<IntPtr, Unit> units = new Dictionary<IntPtr, Unit>();
        static int hitType = -1;
        static bool acting;         // an action is playing (the test log)
        internal static int Made, ShownCount;   // popups seen / shown (test)

        internal static int Apply(Harmony h)
        {
            int n = 0;
            try
            {
                if (Hooks.Patch(h, typeof(Last.Battle.Function.BattleBasicFunction), "CreateDamageView", typeof(EnemyHpTicker),
                                prefix: nameof(Basic_Prefix), postfix: nameof(Basic_Postfix))) n++;
            }
            catch (Exception e) { Kit.Warn($"[enemy hp] hit types: {e.Message}"); }
            try
            {
                var view = AccessTools.Method(typeof(BattleUtility), "CreateDamageView",
                    new[] { typeof(BattleUnitData), typeof(int), typeof(bool), typeof(bool) });
                if (view != null && Hooks.Patch(h, view, typeof(EnemyHpTicker), postfix: nameof(View_Postfix))) n++;
            }
            catch (Exception e) { Kit.Warn($"[enemy hp] popups: {e.Message}"); }
            Kit.Info($"[enemy hp] {n} of 2 hooks (numbers wait for the damage popups)");
            return n;
        }

        internal static void Clear()
        {
            units.Clear();
            hitType = -1;
            acting = false;
        }

        // every frame, with the game's "an action is playing" (EnemyAtb.WatchActions)
        internal static void Acting(bool now)
        {
            acting = now;
        }

        public static void Basic_Prefix(Last.Battle.Function.BattleBasicFunction __instance, Last.Systems.HitType hitType, bool isRecovery)
        {
            int t = (int)hitType;
            try { t = MpHitType(__instance, t, isRecovery); }
            catch (Exception e) { Hooks.WarnOnce("EnemyHpTicker.Basic", e); }
            EnemyHpTicker.hitType = t;
        }

        public static void Basic_Postfix() => hitType = -1;

        [MethodImpl(MethodImplOptions.NoInlining)]
        static int MpHitType(Last.Battle.Function.BattleBasicFunction f, int t, bool isRecovery)
        {
            if (t == 9) return isRecovery ? 6 : 5;
            if (t == 4 && f != null && f.TryCast<Last.Battle.Function.BattleFunction1>() != null && f.Value2 == 3) return 6;
            return t;
        }

        public static void View_Postfix(BattleUnitData targetUnitData, int damage, bool isRecovery, bool isMiss, MonoBehaviour __result)
        {
            try
            {
                if (targetUnitData == null || __result == null || isMiss || damage == 0) return;
                var u = For(targetUnitData.Pointer);
                int value = Math.Abs(damage);
                if (damage < 0) isRecovery = !isRecovery;
                bool mp = hitType == 5 || hitType == 6;
                u.Waiting.Add(new Popup { View = __result, Value = isRecovery ? -value : value, Mp = mp, Made = Time.unscaledTime });
                Made++;
                if (TestRun.Running)
                    Kit.Info($"[enemy hp] popup {(mp ? "MP" : "HP")} {(isRecovery ? "+" : "-")}{value} made for unit {Id(targetUnitData)} at {Time.unscaledTime:0.00} " +
                             $"(hp now {targetUnitData.BattleUnitDataInfo?.Parameter?.CurrentHP}, acting {acting})");
            }
            catch (Exception e) { Hooks.WarnOnce("EnemyHpTicker.View", e); }
        }

        // a unit's name in the test log: an enemy's UniqueId, else "party"
        static string Id(BattleUnitData u)
        {
            try { var e = u?.TryCast<BattleEnemyData>(); return e != null ? e.UniqueId.ToString() : "party"; }
            catch (Exception) { return "?"; }
        }

        static Unit For(IntPtr p)
        {
            if (!units.TryGetValue(p, out var u)) units[p] = u = new Unit();
            return u;
        }

        // The numbers to show for this unit now (call every frame it's listed; twice in a frame is harmless).
        // dead: KO'd and dying on screen: the HP goes to 0 whatever is still waiting.
        internal static (int Hp, int Mp) Values(BattleUnitData unit, int hp, int maxHp, int mp, int maxMp, bool dead)
        {
            var u = For(unit.Pointer);
            float now = Time.unscaledTime;
            // popups that have shown (or never will) take effect, oldest first
            for (int i = 0; i < u.Waiting.Count; i++)
            {
                var w = u.Waiting[i];
                bool gone;
                try { gone = w.View == null || w.View.WasCollected || w.View.gameObject.activeInHierarchy; }
                catch (Exception) { gone = true; }
                if (!gone && now - w.Made < MaxWait && !dead) continue;
                var s = w.Mp ? u.Mp : u.Hp;
                int max = w.Mp ? maxMp : maxHp;
                float change = -w.Value;
                // the number already followed the game to this change (its popup came after the hold): not twice
                // (the user, 2026-11-29: "when i firedance, the numbers tick down TWICE ... once before the combat
                // number and once after")
                if (s.UnclaimedAt >= 0f && now - s.UnclaimedAt < ClaimSeconds && s.Unclaimed != 0f && Mathf.Sign(s.Unclaimed) == Mathf.Sign(change))
                {
                    float claimed = Mathf.Sign(change) * Mathf.Min(Mathf.Abs(s.Unclaimed), Mathf.Abs(change));
                    s.Unclaimed -= claimed;
                    change -= claimed;
                    if (TestRun.Running)
                        Kit.Info($"[enemy hp] popup {w.Value} for unit {Id(unit)}: {Mathf.Abs(claimed):0} of it already shown (the number followed the game first)");
                }
                if (s.Time >= 0f)
                    s.Committed = Mathf.Clamp(s.Committed + change, 0f, max > 0 ? max : float.MaxValue);
                s.Since = now;   // a multi-hit's next popup may follow
                if (s.Time >= 0f) s.Steps.Add(s.Committed);
                u.Waiting.RemoveAt(i--);
                ShownCount++;
                if (TestRun.Running)
                    Kit.Info($"[enemy hp] popup {w.Value} for unit {Id(unit)} shown at {now:0.00} ({now - w.Made:0.00} s after made){(dead ? " (dying)" : "")}");
            }
            bool hpWaits = false, mpWaits = false;
            foreach (var w in u.Waiting) { if (w.Mp) mpWaits = true; else hpWaits = true; }
            bool hpHold = !dead && Holds(u.Hp, hp, hpWaits, now), mpHold = Holds(u.Mp, mp, mpWaits, now);
            if (TestRun.Running && u.Hp.Actual != int.MinValue && u.Hp.Actual != hp)
                Kit.Info($"[enemy hp] unit {Id(unit)} hp {u.Hp.Actual} -> {hp} at {now:0.00}: {u.Waiting.Count} popups waiting, acting {acting}, " +
                         $"{(hpHold ? "held" : Mathf.RoundToInt(u.Hp.Committed) == hp ? "shown by its popup" : "follows")}");
            u.Hp.Actual = hp;
            int shownHp = Tick(u.Hp, dead ? 0 : hp, hpHold, now);
            int shownMp = Tick(u.Mp, mp, mpHold, now);
            return (shownHp, shownMp);
        }

        // The number keeps its value while a popup is waiting, and for up to HoldSeconds after the game's value
        // moved away from it (the game works the result out 0.7-1.4 s before it makes the popup, which it makes
        // as it shows it: PC, Ifrit + Shiva, 2026-11-29) or after the last popup shown (a multi-hit's next), and
        // for up to ActingHoldSeconds while an action is still playing (Fire Dance's popups come 1.4-3.1 s after
        // the change on the PC, later on the Deck). A change no popup ever comes for (a script's) shows once that
        // has passed.
        static bool Holds(Shown s, int actual, bool waiting, float now)
        {
            if (waiting) return true;
            if (s.Time < 0f || actual == Mathf.RoundToInt(s.Committed)) { s.Since = -1f; return false; }
            if (s.Since < 0f) s.Since = now;
            return now - s.Since < (acting ? ActingHoldSeconds : HoldSeconds);
        }

        // Ticks to each shown popup's result in turn, then to the game's value: dual wield's two hits tick
        // to the first one's result, then the second's, not straight to their total (the user, 2026-11-29:
        // "it lerps towards the combined damage instead of lerping towards one damage number and then going
        // to the next one"). Each stop takes TickSeconds, shared out when several are queued.
        static int Tick(Shown s, int actual, bool hold, float now)
        {
            if (s.Time < 0f)
            {
                s.Committed = s.Value = s.Target = actual;
                s.Steps.Clear();
                s.Time = now;
                return actual;
            }
            if (!hold && Mathf.RoundToInt(s.Committed) != actual)
            {
                // shown without its popup: a popup that still comes for it is already on the number
                if (s.UnclaimedAt < 0f || now - s.UnclaimedAt >= ClaimSeconds) s.Unclaimed = 0f;
                s.Unclaimed += actual - s.Committed;
                s.UnclaimedAt = now;
                s.Committed = actual;
            }
            float dt = Mathf.Max(0f, now - s.Time);
            s.Time = now;
            float target = s.Steps.Count > 0 ? s.Steps[0] : s.Committed;
            float diff = target - s.Value;
            if (target != s.Target)
            {
                s.Target = target;
                s.Speed = Mathf.Max(Mathf.Abs(diff) / (TickSeconds / Mathf.Max(1, s.Steps.Count)), 10f);
            }
            float step = s.Speed * dt;
            if (Mathf.Abs(diff) < 0.5f || step >= Mathf.Abs(diff))
            {
                s.Value = target;
                if (s.Steps.Count > 0) s.Steps.RemoveAt(0);   // on to the next stop
                return Mathf.RoundToInt(target);
            }
            s.Value += Mathf.Sign(diff) * step;
            // rounded away from where it's headed, so it shows the stop's value only on arrival
            return diff < 0f ? Mathf.CeilToInt(s.Value - 0.001f) : Mathf.FloorToInt(s.Value + 0.001f);
        }

        internal static string Describe() =>
            $"popups made {Made}, shown {ShownCount}, waiting {Waiting()}, acting {acting}";

        static int Waiting()
        {
            int n = 0;
            foreach (var u in units.Values) n += u.Waiting.Count;
            return n;
        }
    }
}
