using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Last.Battle;
using Last.Data.Master;
using Policy = System.Func<Last.Battle.ActSelectEnemy, int,
    System.Collections.Generic.IReadOnlyList<Last.Battle.BattleUnitData>, Last.Battle.BattleActData.ActType,
    (int AbilityId, bool ReplaceTargets, System.Collections.Generic.IReadOnlyList<Last.Battle.BattleUnitData> Targets)?>;

namespace PrKit.Ff6
{
    public static class EnemyActInputs
    {
        const string ServiceKey = "pr.ff6.enemy-act-inputs.v1";
        static (int Priority, Policy Choose)[] policies = Array.Empty<(int, Policy)>();

        // Receives the enemy constructor's inputs after the SNES AI host's target plan.
        public static bool Register(Harmony harmony, Policy choose, int priority = 0)
        {
            if (choose == null) throw new ArgumentNullException(nameof(choose));
            if (!Game.Is(PrGame.FF6)) return false;
            var domain = AppDomain.CurrentDomain;
            lock (domain)
            {
                if (domain.GetData(ServiceKey) is not Action<Policy, int> subscribe)
                {
                    var method = AccessTools.DeclaredMethod(typeof(ActSelectEnemy), "CreateActData",
                        new[] { typeof(int), typeof(Il2CppReferenceArray<BattleUnitData>), typeof(BattleActData.ActType) });
                    if (method != null && (Hooks.ShortNativeCode(method) ?? Hooks.SharedWith(method, out _)) is string reason)
                    {
                        Kit.Warn($"[patch] enemy act inputs: {reason}");
                        return false;
                    }
                    var report = new HookGroup(harmony, typeof(EnemyActInputs), "enemy act inputs")
                        .Add(method, prefix: nameof(BeforeSelect), priority: Priority.Normal).Apply();
                    if (!report.Success) return false;
                    subscribe = AddPolicy;
                    domain.SetData(ServiceKey, subscribe);
                }
                subscribe(choose, priority);
                return true;
            }
        }

        static void AddPolicy(Policy choose, int priority)
        {
            var updated = new List<(int Priority, Policy Choose)>(policies);
            if (updated.Exists(p => p.Choose == choose)) return;
            int index = updated.FindIndex(p => p.Priority < priority);
            updated.Insert(index < 0 ? updated.Count : index, (priority, choose));
            Volatile.Write(ref policies, updated.ToArray());
        }

        public static void BeforeSelect(ActSelectEnemy __instance, ref int __0,
            ref Il2CppReferenceArray<BattleUnitData> __1, BattleActData.ActType __2, bool __runOriginal)
        {
            if (!__runOriginal) return;
            try
            {
                var targets = __1 == null ? null : Array.AsReadOnly(__1.ToArray());
                foreach (var (_, choose) in Volatile.Read(ref policies))
                {
                    try
                    {
                        if (choose(__instance, __0, targets, __2) is not { } selected) continue;
                        if (selected.AbilityId != __0 && MasterManager.Instance?.GetData<Ability>(selected.AbilityId) == null) continue;
                        var replacement = __1;
                        if (selected.ReplaceTargets)
                        {
                            var units = selected.Targets?.ToArray();
                            if (units != null && Array.Exists(units, unit => unit == null)) continue;
                            replacement = units == null ? null : new Il2CppReferenceArray<BattleUnitData>(units);
                        }
                        __0 = selected.AbilityId;
                        __1 = replacement;
                        return;
                    }
                    catch (Exception e) { Hooks.WarnOnce("EnemyActInputs." + choose.Method.Name, e); }
                }
            }
            catch (Exception e) { Hooks.WarnOnce("EnemyActInputs.BeforeSelect", e); }
        }
    }
}
