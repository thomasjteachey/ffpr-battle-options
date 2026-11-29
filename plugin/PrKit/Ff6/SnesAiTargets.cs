using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Last.Battle;
using Last.Battle.Function;

namespace PrKit.Ff6
{
    // SnesAiHost, part 3: a script's targets are the act's targets. The SNES's F1 (and a counter's
    // "previous attacker", F1 45) sets the targets outright; the spell's targeting byte only says how many it
    // may take. The PR widens an act whose ability has an "all of a side" range (4) to that whole side, even
    // when CreateActData was given one unit: BNW's Bomb countering a Fight (F1 45 / Exploder) blew up the whole
    // party instead of its attacker (batch bnw-bomb-exploder, 2026-11-28). So an act the host planned (its
    // targets came from the plan in CreateActData_Prefix) keeps only the units it was given, right after
    // CreateActData and after the PR's target extraction (TargetFunction.ExtractTarget /
    // CommonExtractTarget), while any of them is still there. Acts with no plan (the PR's own picks, a
    // muddled unit's, the SNES's default when F1 resolves to nobody) are left alone.
    public static partial class SnesAiHost
    {
        [ThreadStatic] static Il2CppReferenceArray<BattleUnitData> plannedTargets;
        static readonly Dictionary<IntPtr, HashSet<IntPtr>> keptTargets = new Dictionary<IntPtr, HashSet<IntPtr>>();
        static int keptSerial = -1;
        public static int TargetsKept;   // self-tests and the log: acts narrowed back to the script's targets

        internal static void PatchTargets(Harmony h)
        {
            var cad = AccessTools.Method(typeof(ActSelectEnemy), "CreateActData") ?? throw new MissingMethodException("ActSelectEnemy.CreateActData");
            h.Patch(cad, postfix: new HarmonyMethod(typeof(SnesAiHost), nameof(CreateActData_Postfix)) { priority = Priority.Last });
            foreach (var name in new[] { "ExtractTarget", "CommonExtractTarget" })
            {
                var m = AccessTools.Method(typeof(TargetFunction), name);
                if (m != null) h.Patch(m, postfix: new HarmonyMethod(typeof(SnesAiHost), nameof(Extract_Postfix)));
                else Log($": TargetFunction.{name} not found (a script's targets may widen there)");
            }
        }

        public static void CreateActData_Postfix(ActSelectEnemy __instance, int __0, BattleActData __result)
        {
            var given = plannedTargets;
            plannedTargets = null;
            try
            {
                if (!Active || given == null || given.Length == 0 || __result == null) return;
                var me = __instance?.BattleUnitData;
                if (me != null && me.IsConfusion(false) && !me.IsDenialConfusionTarget()) return;   // the PR's muddled pick
                if (keptSerial != battleSerial || keptTargets.Count > 64)
                {
                    keptTargets.Clear();
                    keptSerial = battleSerial;
                }
                var keep = new HashSet<IntPtr>();
                foreach (var u in given) if (u != null) keep.Add(u.Pointer);
                if (keep.Count == 0) return;
                keptTargets[__result.Pointer] = keep;
                Narrow(__result, "CreateActData", __0);
            }
            catch (Exception e) { Hooks.WarnOnce("enemy-ai-kept-targets", e); }
        }

        public static void Extract_Postfix(BattleActData __0, BattleActData __result)
        {
            try
            {
                if (keptTargets.Count == 0) return;
                if (__result != null) Narrow(__result, "ExtractTarget", -1);
                if (__0 != null && (__result == null || __0.Pointer != __result.Pointer)) Narrow(__0, "ExtractTarget", -1);
            }
            catch (Exception e) { Hooks.WarnOnce("enemy-ai-kept-extract", e); }
        }

        static void Narrow(BattleActData act, string where, int ability)
        {
            if (!keptTargets.TryGetValue(act.Pointer, out var keep)) return;
            var now = act.TargetUnitDatas;
            if (now == null || now.Length == 0) return;
            var all = now.Where(u => u != null).ToList();
            var kept = all.Where(u => keep.Contains(u.Pointer)).ToList();
            if (kept.Count == 0 || kept.Count == all.Count) return;   // nobody of its own left: the PR's pick stands
            act.ChangeTargetUnits(new Il2CppReferenceArray<BattleUnitData>(kept.ToArray()));
            TargetsKept++;
            if (Verbose) Log($": act{(ability >= 0 ? $" (ability {ability})" : "")} kept to its script's {kept.Count} target(s), not {all.Count} ({where})");
        }
    }
}
