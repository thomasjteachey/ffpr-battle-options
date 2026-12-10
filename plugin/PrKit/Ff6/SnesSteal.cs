using System;
using HarmonyLib;
using Last.Battle;
using Last.Systems;

namespace PrKit.Ff6
{
    public readonly struct StealAttempt
    {
        internal StealAttempt(CalcControllerProvider calculator, ICalcResult result, int originalSlot)
        {
            Calculator = calculator;
            Original = result;
            OriginalSlot = originalSlot;
        }

        public CalcControllerProvider Calculator { get; }
        public ICalcResult Original { get; }
        public int OriginalSlot { get; }
        public bool HasItemTarget => Calculator.userCharaData != null && Calculator.attack != null &&
                                     (Common != 0 || Rare != 0);
        public int Common => Calculator.calcInfo?.targetMonster?.StealContentId1 ?? 0;
        public int Rare => Calculator.calcInfo?.targetMonster?.StealContentId2 ?? 0;
    }

    public readonly struct StealOutcome
    {
        public StealOutcome(HitType hit, int slot = 0, Action onApplied = null)
        {
            Hit = hit;
            Slot = slot;
            OnApplied = onApplied;
        }

        public HitType Hit { get; }
        public int Slot { get; }
        internal Action OnApplied { get; }
    }

    public static class SnesSteal
    {
        static Func<StealAttempt, StealOutcome?> choose;
        static Action<StealAttempt, bool> observe;

        // Null leaves the engine result alone. Observe sees the final outcome, including an unmodified steal.
        public static bool Apply(Harmony harmony, Func<StealAttempt, StealOutcome?> chooseOutcome,
                                 Action<StealAttempt, bool> observeOutcome = null)
        {
            choose = chooseOutcome;
            observe = observeOutcome;
            return new HookGroup(harmony, typeof(SnesSteal), "steal")
                .Add(typeof(CalcControllerProvider), "GetStealStatus", postfix: nameof(Postfix)).Apply().Success;
        }

        public static void Postfix(CalcControllerProvider __instance, ICalcResult __result)
        {
            if (__result == null || !Hooks.IsA<CalcControllerProvider>(__instance)) return;
            try
            {
                var result = __result.TryCast<CalcResult>();
                var attempt = new StealAttempt(__instance, __result, result?.GetStealContentId() ?? 0);
                try
                {
                    if (choose?.Invoke(attempt) is StealOutcome outcome && result != null)
                    {
                        __result.SetStatus(__result.GetValue(false), outcome.Hit, __result.GetHitCount(),
                                           __result.GetConditions(), false);
                        result.SetStealContentId(outcome.Slot);
                        outcome.OnApplied?.Invoke();
                    }
                }
                catch (Exception e) { Hooks.WarnOnce("steal-policy", e); }
                observe?.Invoke(attempt, __result.GetHitType() == HitType.Hit && (result?.GetStealContentId() ?? 0) > 0);
            }
            catch (Exception e) { Hooks.WarnOnce("steal-result", e); }
        }
    }
}
