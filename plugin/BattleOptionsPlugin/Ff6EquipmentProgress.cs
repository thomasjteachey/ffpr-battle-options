#if FF6_BUILD
using System;
using System.Reflection;
using HarmonyLib;
using Last.Data.User;
using Last.Interpreter;
using PrKit;

namespace BattleOptions
{
    static class Ff6EquipmentProgress
    {
        const int CursedShield = 213, ShieldCounter = 9, NativeGoal = 256;
        static readonly MethodInfo shieldCheck = AccessTools.Method(
            typeof(Last.Interpreter.Instructions.SystemCall.Current), "CursedShield");

        internal static string Describe(OwnedItemData item)
        {
            if (item?.ContentId != CursedShield || !Game.Require(PrGame.FF6)) return null;
            var storage = DataStorage.Instance;
            if (storage == null) return null;

            int goal = ShieldGoal();
            int count = Math.Max(0, storage.Get(DataStorage.Category.kScenarioVariable, ShieldCounter));
            if (count >= goal) return "1 win left to lift the curse";
            return $"{EquipmentProgress.Remaining(goal - count, "win", "wins")} ({count}/{goal})";
        }

        // The ports build PrKit into their own assemblies. Read the goal from the installed
        // rule, including seed changes, so the display and the actual shield check agree.
        static int ShieldGoal()
        {
            var patches = shieldCheck == null ? null : Harmony.GetPatchInfo(shieldCheck);
            if (patches == null) return NativeGoal;
            foreach (var patch in patches.Prefixes)
            {
                var rule = patch.PatchMethod.DeclaringType;
                var goal = rule?.FullName switch
                {
                    "PrKit.CursedShieldProgress" => AccessTools.Field(rule, "goal")?.GetValue(null),
                    "WorldsCollide.PR.WcChallenges" => WorldsCollideGoal(rule.Assembly),
                    "BeyondChaos.PR.BcCursePower" => BeyondChaosGoal(rule),
                    _ => null
                };
                if (goal is int value && value > 0 && value <= NativeGoal) return value;
            }
            return NativeGoal;
        }

        static object WorldsCollideGoal(Assembly assembly)
        {
            if (AccessTools.Field(assembly.GetType("WorldsCollide.PR.Plugin"), "WcMode")?.GetValue(null) is not true)
                return null;
            var seed = AccessTools.PropertyGetter(assembly.GetType("WorldsCollide.PR.WcSeeds"), "Active")?.Invoke(null, null);
            return seed == null ? null : AccessTools.Field(seed.GetType(), "CursedShieldBattles")?.GetValue(seed);
        }

        static object BeyondChaosGoal(Type rule)
        {
            if (AccessTools.Field(rule.Assembly.GetType("BeyondChaos.PR.Plugin"), "BcMode")?.GetValue(null) is not true)
                return null;
            return AccessTools.Method(rule, "Goal")?.Invoke(null, null);
        }
    }
}
#endif
