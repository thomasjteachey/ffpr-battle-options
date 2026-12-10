using System;
using HarmonyLib;
using Last.Battle;
using Last.UI;
using UnityEngine;

namespace PrKit
{
    // Auto-battle speed: the Pixel Remasters run a battle faster while auto-battle is on. Every frame
    // BattleController.UpdateBattle (decompiled 2026-12-09) sets Time.timeScale to the battle's game speed
    // (BattlePlugManager.Instance().BattleOption.GetGameSpeed(), normally 1) times 1.5 while
    // BattleUIManager.IsAuto(), and to 0 while the battle is paused. A postfix on it puts the mod's
    // multiplier in place of the 1.5 in the same frame, so everything in the battle (ATB gauges, cast
    // times, status timers, effects, sound) runs at that rate together, as it does at the game's own 1.5.
    // Mods choose the multiplier; GameMultiplier leaves the game alone.
    public static class AutoBattleSpeed
    {
        public const float GameMultiplier = 1.5f;

        // what the mod sets: the time-scale multiplier while auto-battle is on
        public static Func<float> Current = () => GameMultiplier;

        // what happened (tests, logs)
        public static int Frames;
        public static float LastScale;

        static bool applied, hooked;
        public static bool Hooked => hooked;

        public static bool Apply(Harmony h, string logTag = "[kit]")
        {
            if (applied) return hooked;
            applied = true;
            hooked = Hooks.Patch(h, typeof(BattleController), "UpdateBattle", typeof(AutoBattleSpeed), postfix: nameof(UpdateBattle_Postfix));
            Kit.Info($"{logTag} auto-battle speed hook {(hooked ? "on" : "missing")}");
            return hooked;
        }

        public static void UpdateBattle_Postfix()
        {
            try
            {
                float multiplier = Current?.Invoke() ?? GameMultiplier;
                if (multiplier <= 0f || Math.Abs(multiplier - GameMultiplier) < 0.001f) return;
                float scale = Time.timeScale;
                if (scale == 0f) return;                                  // the battle is paused
                var ui = BattleUIManager.Instance;
                if (ui == null || !ui.IsAuto()) return;
                var option = BattlePlugManager.Instance()?.BattleOption;
                float game = option != null ? option.GetGameSpeed() : scale / GameMultiplier;
                if (game <= 0f) return;
                Time.timeScale = LastScale = game * multiplier;
                Frames++;
            }
            catch (Exception e) { Hooks.WarnOnce("auto-battle speed", e); }
        }
    }
}
