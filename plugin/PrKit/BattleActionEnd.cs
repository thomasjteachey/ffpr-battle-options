using System;
using System.Collections.Generic;
using HarmonyLib;
using Last.Battle;

namespace PrKit
{
    // The ATB engine has finished its action-end handler, including the gauge reset.
    public static class BattleActionEnd
    {
        static readonly List<Action<BattleProgressATB, BattleUnitData, bool>> observers =
            new List<Action<BattleProgressATB, BattleUnitData, bool>>();
        static HookReport? report;

        public static bool Observe(Harmony h, Action<BattleProgressATB, BattleUnitData, bool> observer)
        {
            if (observer == null) throw new ArgumentNullException(nameof(observer));
            if (!Game.Is(PrGame.FF6)) return false;
            report ??= new HookGroup(h, typeof(BattleActionEnd), "ATB action end")
                .Add(typeof(BattleProgressATB), "ActExectionEndDelegate", postfix: nameof(AfterAction),
                    args: new[] { typeof(BattleUnitData), typeof(bool) })
                .Apply();
            if (!report.Value.Success) return false;
            if (!observers.Contains(observer)) observers.Add(observer);
            return true;
        }

        public static void AfterAction(BattleProgressATB __instance, BattleUnitData __0, bool __1)
        {
            if (!Hooks.IsA<BattleProgressATB>(__instance)) return;
            foreach (var observer in observers)
            {
                try { observer(__instance, __0, __1); }
                catch (Exception e) { Hooks.WarnOnce("BattleActionEnd." + observer.Method.Name, e); }
            }
        }
    }
}
