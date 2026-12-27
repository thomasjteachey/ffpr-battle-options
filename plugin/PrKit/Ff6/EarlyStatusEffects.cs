using System;
using HarmonyLib;
using Last.Battle;
using Last.Battle.Effect;
using Serial.FF6.Management;

namespace PrKit.Ff6
{
    // A status that is there before the battle's first act: given at the start by a mod's equipment or rule, or by an SOS
    // relic on a wearer who walks in Near Fatal. Each frame its effect asks SerialBattleUtility.IsForcedExitEffect whether
    // the running act is one that cuts effects short, and that function reads the act's ability and results from
    // EffectEntityController without checking that any act has played yet (decompile tools/decomp/dance_bg). Before the
    // first act there is none, so it throws every frame, which ends BattleController.UpdateBattle early: no gauge moves,
    // nobody acts, and the battle stands still for good. Only a status whose effect colors or shakes its bearer does it.
    //
    //   EarlyStatusEffects.Apply(harmony);
    //
    // With no act there is nothing to cut short, so the answer is no.
    public static class EarlyStatusEffects
    {
        static bool applied, said;
        static string tag;

        public static bool Apply(Harmony h, string logTag = "[kit]")
        {
            if (applied) return true;
            if (!Game.Require(PrGame.FF6)) return false;
            tag = logTag;
            return applied = Hooks.Patch(h, typeof(SerialBattleUtility), nameof(SerialBattleUtility.IsForcedExitEffect),
                typeof(EarlyStatusEffects), prefix: nameof(IsForcedExitEffect_Prefix), args: new[] { typeof(EffectReactionInspector) });
        }

        public static bool IsForcedExitEffect_Prefix(ref bool __result)
        {
            try
            {
                var act = BattlePlugManager.Instance()?.EffectEntityController;
                if (act != null && act.effectAssetLoader != null && act.ICalcResult != null) return true;
                __result = false;
                if (!said) { said = true; Kit.Info($"{tag} a status effect plays before the battle's first act"); }
                return false;
            }
            catch (Exception ex) { Hooks.WarnOnce("early status effects", ex); return true; }
        }
    }
}
