using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Last.Battle;
using Last.Data.Master;
using Last.Defaine;

namespace PrKit.Ff6
{
    // Moves that only ever act on their user: Barrier Change, Flee, and Wrexsoul's possession (FF6's effect $3A,
    // C2/3D0F: the user leaves the field until the victim dies). The PR gives their abilities the range Self. A script
    // still names other targets before them (Flee after a cast on the party; the possession's victim), and the PR put
    // the status on whoever it was handed: a possessed member froze out of sight and the battle never went on.
    public static partial class SnesAiHost
    {
        // the possession's victim by the unit that possesses, when its script named one (else the PR's own pick, a
        // random member of the other side)
        static readonly Dictionary<IntPtr, BattleUnitData> victims = new Dictionary<IntPtr, BattleUnitData>();

        const int OwnRange = 5;   // AbilityRangeType.Self

        static bool ActsOnUser(int ability) => Master.Get<Ability>(ability)?.BattleRengeId == OwnRange;

        // the act's targets: the user itself; the script's own are kept as the victim
        static Il2CppReferenceArray<BattleUnitData> OwnTarget(BattleUnitData me, int named, BattleUnitData[] units)
        {
            if (me == null) return null;
            var victim = named == 0 ? null : TargetsOf(named & ~SnesAi.MaskOf(UnitIndex(me, units)), units);
            if (victim != null && victim.Length == 1) victims[me.Pointer] = victim[0];
            else victims.Remove(me.Pointer);
            return new Il2CppReferenceArray<BattleUnitData>(new[] { me });
        }

        static void PatchPossession(Harmony h) =>
            Hooks.Patch(h, typeof(FuryConditionFunction), "Start", typeof(SnesAiHost), prefix: nameof(PossessionStart_Prefix));

        // BattleConditionFunction.Init has just picked the unit whose death ends the status
        public static void PossessionStart_Prefix(FuryConditionFunction __instance)
        {
            try
            {
                var me = __instance?.BattleUnitData;
                if (me == null || !victims.Remove(me.Pointer, out var victim) || victim == null) return;
                __instance.monitoringUnit = victim;
                if (Verbose) Log(": a possession ends with the unit its script named");
            }
            catch (Exception e) { Hooks.WarnOnce("enemy-ai-possession", e); }
        }
    }
}
