using System;
using HarmonyLib;
using Last.Battle;
using PlayerInfo = Last.UI.KeyInput.BattlePlayerInfomationController;

namespace PrKit
{
    public static class AtbDisplayHooks
    {
        static readonly Type[] ChantArgs = { typeof(BattleActData) };
        static readonly Type[] GaugeArgs = { typeof(BattlePlayerData), typeof(float) };

        public static bool HasGauge => Game.Current is PrGame.FF4 or PrGame.FF5 or PrGame.FF6;

        // A mod that owns the wait supplies its postfix at normal priority. Display observers
        // use Priority.Last so their totals include that result.
        public static bool PatchChant(Harmony h, Type callbacks, string postfix, int priority = Priority.Normal)
        {
            string progress = Game.Current switch
            {
                PrGame.FF4 => "Last.Battle.BattleProgressATBFF0",
                PrGame.FF6 => "Last.Battle.BattleProgressATBFF6",
                _ => null
            };
            if (progress == null) return false;
            var type = Hooks.TypeByName(progress);
            var method = type == null ? null : AccessTools.DeclaredMethod(type, "GetChantingTime", ChantArgs);
            if (method == null && Game.Current == PrGame.FF4)
                method = AccessTools.DeclaredMethod(typeof(BattleProgressATB), "GetChantingTime", ChantArgs);
            return method != null && new HookGroup(h, callbacks, "ATB chant duration")
                .Add(method, postfix: postfix, priority: priority).Apply().Success;
        }

        // First can observe the native input, normal priority can provide another value, and
        // Last can select the displayed value. The postfix sees the gauge after the game draws it.
        public static bool PatchGauge(Harmony h, Type callbacks, string prefix, string postfix = null,
            int priority = Priority.Normal)
        {
            if (!HasGauge) return false;
            var method = AccessTools.Method(typeof(PlayerInfo), "UpdateATB", GaugeArgs);
            if (method == null) return false;
            if (Hooks.ShortNativeCode(method) is string reason)
            {
                Kit.Warn($"[patch] ATB display gauge: {reason}");
                return false;
            }
            return new HookGroup(h, callbacks, "ATB display gauge")
                .Add(method, prefix: prefix, postfix: postfix, priority: priority).Apply().Success;
        }

        public static bool TryGetChant(BattleUnitData unit, out BattleActData act, out float time)
        {
            act = null;
            time = 0f;
            if (unit == null || !HasGauge) return false;
            var list = BattlePlugManager.Instance()?.BattleProgress?.TryCast<BattleProgressATB>()?.chantingInfo;
            if (list == null) return false;
            var pointer = unit.Pointer;
            for (int i = 0; i < list.Count; i++)
            {
                var chant = list[i];
                var candidate = chant.actData;
                if (candidate?.AttackUnitData?.Pointer != pointer) continue;
                act = candidate;
                time = chant.time;
                return true;
            }
            return false;
        }
    }
}
