using System;
using HarmonyLib;
using Last.UI.KeyInput;
using PrKit;
using UnityEngine;
using Ability = Serial.Template.UI.KeyInput.BattleAbilityInfomationControllerBase;
using Command = Last.UI.KeyInput.BattleCommandSelectController;
using Item = Last.UI.KeyInput.BattleItemInfomationController;
using Target = Last.UI.KeyInput.BattleTargetSelectController;
using TimeFunction = Il2CppSystem.Common.TimeFunction;

namespace BattleOptions
{
    // Extra Battle Speed accelerates Unity's deltaTime. The battle menus have two separate
    // repeat clocks: TimeFunction for directions, and inputWait for accepting a held Confirm.
    static class BattleInput
    {
        internal static void Apply(Harmony h)
        {
            Hooks.Patch(h, typeof(TimeFunction), "Function", typeof(BattleInput), prefix: nameof(Repeat));

            // Only states that advance inputWait and read held Confirm. Other states (e.g.
            // equipment and some spell lists) use that field for a different opening delay.
            void Watch(Type type, string prefix, params string[] names)
            {
                foreach (string name in names)
                    if (AccessTools.Method(type, name) is { } method)
                        Hooks.Patch(h, method, typeof(BattleInput), prefix: prefix);
            }
            Watch(typeof(Command), nameof(CommandWait), "ManipulateUpdate",
#if FF1_BUILD || FF2_BUILD || FF3_BUILD
                "NormalUpdate", "ExtraUpdate");
#else
                "UpdateByState");
#endif
            Watch(typeof(Item), nameof(ItemWait), "UseSelectUpdate");
            foreach (string side in new[] { "", "SideAttack", "EnemySideAttack" })
                Watch(typeof(Target), nameof(TargetWait), side + "EnemysUpdate", side + "PlayerUpdate",
                    side + "EnemyAllUpdate", side + "PlayerAllUpdate");
            Watch(typeof(Target), nameof(TargetWait), "RouletteOfDeathUpdate");
#if FF1_BUILD || FF2_BUILD || FF4_BUILD
            string kind = Game.Current == PrGame.FF1 ? "Frequency" : "Quantity";
            Watch(Patching.GameType("Serial.FF{0}.UI.KeyInput.Battle" + kind + "AbilityInfomationController", typeof(Ability)),
                nameof(AbilityWait), "UseSelectUpdate");
#endif
        }

        static bool Accelerated => BattleLifecycle.Current != null && Settings.BattleSpeed.Value > 1f && Time.timeScale > 1f;

        // Use the game's unscaled clock. TimeFunction also drives status icons and messages,
        // so restrict this to battle key handlers (including their compiler-generated closures).
        public static void Repeat(TimeFunction __instance, Il2CppSystem.Action __0, ref bool __4)
        {
            try
            {
                if (!__4 || !Accelerated || !Hooks.IsA<TimeFunction>(__instance)) return;
                if (__0?.Target?.GetIl2CppType().FullName.Contains(".UI.KeyInput.Battle") == true)
                    __4 = false;
            }
            catch (Exception e) { Hooks.WarnOnce("battle cursor repeat", e); }
        }

        static float BeforeTick(float wait) =>
            BattleInputTiming.BeforeTick(wait, Time.deltaTime, Time.unscaledDeltaTime);

        public static void CommandWait(Command __instance)
        {
            if (Accelerated && Hooks.IsA<Command>(__instance)) __instance.inputWait = BeforeTick(__instance.inputWait);
        }

        public static void ItemWait(Item __instance)
        {
            if (Accelerated && Hooks.IsA<Item>(__instance)) __instance.inputWait = BeforeTick(__instance.inputWait);
        }

        public static void TargetWait(Target __instance)
        {
            if (Accelerated && Hooks.IsA<Target>(__instance)) __instance.inputWait = BeforeTick(__instance.inputWait);
        }

        public static void AbilityWait(Ability __instance)
        {
            if (Accelerated && Hooks.IsA<Ability>(__instance)) __instance.inputWait = BeforeTick(__instance.inputWait);
        }
    }
}
