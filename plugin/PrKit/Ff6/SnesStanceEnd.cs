using System;
using Last.Battle;

namespace PrKit.Ff6
{
    // Runic and Retort end at the holder's next turn. The SNES clears both stances when a character's turn comes up
    // (C2/032B: $3E4C AND #$FA, bit 2 Runic, bit 0 Retort), so one that nothing triggered is gone by the time the
    // character picks a command again. The PR's Runic (MagicSealSword) ends only on an absorb and outlasts the
    // holder's next act (a mod's Runic report, 2026-11-29: "Ready after her Attack with Runic on"); Retort is its Sky stance
    // (SpSwordSky). Here both come off when the character joins the queue of those waiting for a command
    // (BattleProgressATB.PrePlayerOrder: the PR's counterpart of the SNES's battle-menu slot, taken when a gauge fills).
    // Off unless a mod turns it on (a vanilla rule: any FF6 mod may).
    public static class SnesStanceEnd
    {
        public static Func<bool> On = () => false;
        public static string Tag = "[kit]";
        public static int Ended;
        public static string LastNote = "";
        static readonly global::Last.Defaine.ConditionType[] Stances =
            { global::Last.Defaine.ConditionType.MagicSealSword, global::Last.Defaine.ConditionType.SpSwordSky };

        public static bool Apply(HarmonyLib.Harmony h)
        {
            if (!Game.Require(PrGame.FF6)) return false;
            bool ok = Hooks.Patch(h, typeof(BattleProgressATB), "PrePlayerOrder", typeof(SnesStanceEnd), prefix: nameof(Order_Prefix));
            Harness.Register("stanceend", _ => $"stanceend: on {On()}, ended {Ended}; last: {(LastNote == "" ? "none" : LastNote)}",
                "stanceend: Runic / Retort taken off at the holder's next turn (SnesStanceEnd)");
            return ok;
        }

        public static void Order_Prefix(BattlePlayerData battlePlayerData)
        {
            try
            {
                if (battlePlayerData == null || !On()) return;
                var cc = BattlePlugManager.Instance()?.BattleConditionController;
                if (cc == null) return;
                foreach (var type in Stances)
                {
                    if (!BattleUtility.CheckHaveConditions(battlePlayerData, type)) continue;
                    cc.InterruptRemoveCondition(battlePlayerData, type);
                    Ended++;
                    LastNote = $"{battlePlayerData.ownedCharacterData?.Name}: {type} ends at the next turn (SNES C2/032B)";
                    if (Ended <= 3) Kit.Info($"{Tag} stance end: {LastNote}");
                }
            }
            catch (Exception e) { Hooks.WarnOnce("SnesStanceEnd", e); }
        }
    }
}
