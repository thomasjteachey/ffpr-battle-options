using System;
using System.Collections.Generic;
using System.Threading;
using HarmonyLib;
using Last.Battle;

namespace PrKit.Ff6
{
    public static class StatusTickHooks
    {
        public const int PoisonInterval = 1, RegenAndSapInterval = 2;

        static readonly Site<(BattleConditionFunction Condition, bool Poison), int> damage = new Site<(BattleConditionFunction, bool), int>("damage");
        static readonly Site<BattleUnitData, int> regen = new Site<BattleUnitData, int>("regen");
        static readonly Site<(BattleUnitData Unit, int Kind), float> interval = new Site<(BattleUnitData, int), float>("interval");

        public static bool RegisterDamage(Harmony h, Func<(BattleConditionFunction Condition, bool Poison), int, int?> choose, int priority = 0) =>
            damage.Register(h, typeof(BattleConditionFunction), "GetRateValue", choose, priority, postfix: nameof(AfterRate),
                args: new[] { typeof(int), typeof(int), typeof(int) });

        public static bool RegisterRegen(Harmony h, Func<BattleUnitData, int, int?> choose, int priority = 0) =>
            regen.Register(h, typeof(RegenerationConditionFunction), "GenerateRegeneHeal", choose, priority, prefix: nameof(BeforeHeal));

        public static bool RegisterInterval(Harmony h, Func<(BattleUnitData Unit, int Kind), float, float?> choose, int priority = 0) =>
            interval.Register(h, typeof(BattleUtility), "CalcATBProgressCycleForVital", choose, priority, postfix: nameof(AfterInterval),
                args: new[] { typeof(BattleUnitData), typeof(int) });

        public static void AfterRate(BattleConditionFunction __instance, int __0, ref int __result)
        {
            try
            {
                if ((__0 == 1 && Hooks.IsA<PoisonConditionFunction>(__instance)) ||
                    (__0 == 4 && Hooks.IsA<SlipConditionFunction>(__instance)))
                    __result = damage.Choose((__instance, __0 == 1), __result, ValidAmount);
            }
            catch (Exception e) { Hooks.WarnOnce("StatusTickHooks.Damage", e); }
        }

        public static void BeforeHeal(RegenerationConditionFunction __instance, bool __runOriginal)
        {
            try
            {
                if (!__runOriginal || !Hooks.IsA<RegenerationConditionFunction>(__instance)) return;
                __instance.healValue = regen.Choose(__instance.BattleUnitData, __instance.healValue, ValidAmount);
            }
            catch (Exception e) { Hooks.WarnOnce("StatusTickHooks.Regen", e); }
        }

        public static void AfterInterval(BattleUnitData __0, int __1, ref float __result)
        {
            try
            {
                if (__0 == null || (__1 != PoisonInterval && __1 != RegenAndSapInterval) ||
                    SnesStatusTicks.OwnsCadence(__0)) return;
                __result = interval.Choose((__0, __1), __result, ValidInterval);
            }
            catch (Exception e) { Hooks.WarnOnce("StatusTickHooks.Interval", e); }
        }

        static readonly Func<int, bool> ValidAmount = amount => amount >= 0;
        static readonly Func<float, bool> ValidInterval = seconds => float.IsFinite(seconds) && seconds > 0f;

        // Delegate signatures use only BCL and game types so source-built copies share each site.
        sealed class Site<TContext, TValue> where TValue : struct
        {
            readonly string name;
            (int Priority, Func<TContext, TValue, TValue?> Choose)[] policies =
                Array.Empty<(int, Func<TContext, TValue, TValue?>)>();

            internal Site(string name) { this.name = name; }

            internal bool Register(Harmony h, Type type, string method, Func<TContext, TValue, TValue?> choose,
                int priority, string prefix = null, string postfix = null, Type[] args = null)
            {
                if (choose == null) throw new ArgumentNullException(nameof(choose));
                if (!Game.Is(PrGame.FF6)) return false;
                var domain = AppDomain.CurrentDomain;
                string key = $"pr.ff6.status-tick-{name}.v1";
                lock (domain)
                {
                    if (domain.GetData(key) is not Action<Func<TContext, TValue, TValue?>, int> subscribe)
                    {
                        var report = new HookGroup(h, typeof(StatusTickHooks), $"FF6 status tick {name}")
                            .Add(type, method, prefix: prefix, postfix: postfix, args: args).Apply();
                        if (!report.Success) return false;
                        subscribe = Add;
                        domain.SetData(key, subscribe);
                    }
                    subscribe(choose, priority);
                    return true;
                }
            }

            void Add(Func<TContext, TValue, TValue?> choose, int priority)
            {
                var updated = new List<(int Priority, Func<TContext, TValue, TValue?> Choose)>(policies);
                if (updated.Exists(p => p.Choose == choose)) return;
                int index = updated.FindIndex(p => p.Priority < priority);
                updated.Insert(index < 0 ? updated.Count : index, (priority, choose));
                Volatile.Write(ref policies, updated.ToArray());
            }

            internal TValue Choose(TContext context, TValue native, Func<TValue, bool> valid)
            {
                foreach (var (_, choose) in Volatile.Read(ref policies))
                {
                    try
                    {
                        if (choose(context, native) is { } result && valid(result)) return result;
                    }
                    catch (Exception e) { Hooks.WarnOnce("StatusTickHooks." + name + "." + choose.Method.Name, e); }
                }
                return native;
            }
        }
    }
}
