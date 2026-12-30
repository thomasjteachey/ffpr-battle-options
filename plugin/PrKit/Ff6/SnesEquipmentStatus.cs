using System;
using HarmonyLib;
using Last.Battle;
using Last.Defaine;
using Last.Systems;
using Hooks = PrKit.Hooks;

namespace PrKit.Ff6
{
    public static class SnesEquipmentStatus
    {
        static Func<bool> active;
        public static int Cured;     // tests
        static bool On => active == null || active();

        // on: while it answers false the game's own rules stand (null: always on)
        public static void Apply(Harmony h, Func<bool> on = null)
        {
            active = on;
            Hooks.Patch(h, typeof(EquipUtility), "RecoveryConditionsFromEquipment", typeof(SnesEquipmentStatus),
                prefix: nameof(RecoverOnEquip));
            // the last of BattleController.InitBattleData's steps before the statuses' own functions start: the units and
            // their equipment are there, no status acts yet. BattleConditionController.Init comes next, but the game's
            // compiler copied it into InitBattleData, so a hook on it never ran (hook_sites.py, 2026-12-27).
            Hooks.Patch(h, typeof(BattleController), "InitArBattleRecoveryCondition", typeof(SnesEquipmentStatus),
                postfix: nameof(CureAtBattleStart));
        }

        // C3/91CB skips the field menu's equip cure. The wearer keeps the status until battle.
        public static bool RecoverOnEquip() => !On || BattlePlugManager.Instance()?.IsBattle() == true;

        public static void CureAtBattleStart()
        {
            if (!On) return;
            try
            {
                var players = BattlePlugManager.Instance()?.GetPlayerUnits();
                if (players == null) return;
                foreach (var unit in players)
                {
                    var parameter = unit?.BattleUnitDataInfo?.Parameter;
                    var conditions = parameter?.CurrentConditionList;
                    if (conditions == null || conditions.Count == 0) continue;
                    var resistance = parameter.ConfirmedResistanceCondtionList();
                    if (resistance == null || resistance.Count == 0) continue;
                    for (int i = conditions.Count - 1; i >= 0; i--)
                    {
                        var condition = conditions[i];
                        // KO is never cured by equipment that prevents instant death.
                        if (condition == null || condition.ConditionType == (int)ConditionType.UnableFight) continue;
                        if (!resistance.TryGetValue(condition.Id, out int value) || value != (int)ResistanceConditionType.Resist) continue;
                        conditions.RemoveAt(i);
                        Cured++;
                        Kit.Info($"[equipment] {unit.ownedCharacterData?.Name}: {(ConditionType)condition.ConditionType} gone as the battle begins (worn immunity)");
                    }
                }
            }
            catch (Exception e) { Hooks.WarnOnce("SnesEquipmentStatus.entry", e); }
        }
    }
}
