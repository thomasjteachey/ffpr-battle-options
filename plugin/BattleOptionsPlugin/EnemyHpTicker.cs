using System;
using System.Collections.Generic;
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
        static bool acting;         // an action is playing (the test log)
        // The unit whose act the game built last (FunctionProvider.CreateActFunction): its own MP drop is the act's
        // cost, which no popup ever shows, so the number follows it at once instead of waiting up to 12 s for one
        // (the user, 2026-12-04: "mp numbers also aren't counting down correctly (after a monster uses a spell)").
        static IntPtr caster;
        internal static int Made, ShownCount;   // popups seen / shown (test)

        internal static int Apply(Harmony h)
        {
            int n = DamagePopups.Observe(h, OnPopup).Installed;
            Kit.Info($"[enemy hp] {n} of 2 hooks (numbers wait for the damage popups)");
            try
            {
                var provider = Hooks.TypeByName($"Serial.FF{(int)Game.Current}.Calc.FunctionProvider");
                var act = provider == null ? null : AccessTools.Method(provider, "CreateActFunction");
                bool ok = act != null && Hooks.Patch(h, act, typeof(EnemyHpTicker), prefix: nameof(Act_Prefix));
                Kit.Info($"[enemy hp] spell costs {(ok ? "shown at once (act hook)" : "wait like any change (no act hook)")}");
            }
            catch (Exception e) { Kit.Warn($"[enemy hp] act hook: {e.Message}"); }
            return n;
        }

        public static void Act_Prefix(BattleActData battleActData)
        {
            try { caster = battleActData?.AttackUnitData?.Pointer ?? IntPtr.Zero; }
            catch (Exception e) { Hooks.WarnOnce("EnemyHpTicker.Act", e); }
        }

        internal static void Clear()
        {
            caster = IntPtr.Zero;
            units.Clear();
            acting = false;
        }

        // every frame, with the game's "an action is playing" (EnemyAtb.WatchActions)
        internal static void Acting(bool now)
        {
            acting = now;
        }

        static void OnPopup(DamagePopup popup)
        {
            var targetUnitData = popup.Target;
            int damage = popup.Value;
            bool isRecovery = popup.IsRecovery;
            try
            {
                if (popup.IsMiss || damage == 0) return;
                var u = For(targetUnitData.Pointer);
                // the popup shows Abs(damage) and is healing exactly when isRecovery is set: an absorbed hit's
                // value is negative, and BattleBasicFunction.CreateDamageView has already flipped isRecovery for
                // it (ff6-mod tools/decomp/bnw_ui). Flipping it again made a Poison Claw on a Ghost (absorbs
                // poison), a green heal, take HP off the number (the user, 2026-12-04: "healing numbers popped up
                // but his hp on the extra options went down to 0").
                int value = Math.Abs(damage);
                bool mp = popup.Kind != DamagePopupKind.HpOrUnknown;
                u.Waiting.Add(new Popup { View = popup.View, Value = isRecovery ? -value : value, Mp = mp, Made = Time.unscaledTime });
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
            // the caster's MP going down with no MP popup waiting: the act's cost, shown now
            bool mpCost = !mpWaits && unit.Pointer == caster && u.Mp.Time >= 0f && mp < Mathf.RoundToInt(u.Mp.Committed);
            bool hpHold = !dead && Holds(u.Hp, hp, hpWaits, now), mpHold = !mpCost && Holds(u.Mp, mp, mpWaits, now);
            if (TestRun.Running && u.Mp.Actual != int.MinValue && u.Mp.Actual != mp)
                Kit.Info($"[enemy hp] unit {Id(unit)} mp {u.Mp.Actual} -> {mp} at {now:0.00}: {u.Waiting.Count} popups waiting, acting {acting}, " +
                         $"{(mpCost ? "the act's cost, shown now" : mpHold ? "held" : "follows")}");
            u.Mp.Actual = mp;
            if (TestRun.Running && u.Hp.Actual != int.MinValue && u.Hp.Actual != hp)
                Kit.Info($"[enemy hp] unit {Id(unit)} hp {u.Hp.Actual} -> {hp} at {now:0.00}: {u.Waiting.Count} popups waiting, acting {acting}, " +
                         $"{(hpHold ? "held" : Mathf.RoundToInt(u.Hp.Committed) == hp ? "shown by its popup" : "follows")}");
            u.Hp.Actual = hp;
            int shownHp = Tick(u.Hp, dead ? 0 : hp, hpHold, now);
            int shownMp = Tick(u.Mp, mp, mpHold, now);
            if (mpCost) { u.Mp.Unclaimed = 0f; u.Mp.UnclaimedAt = -1f; }   // no popup will claim a cost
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
