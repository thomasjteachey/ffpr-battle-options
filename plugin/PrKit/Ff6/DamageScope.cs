using System;
using HarmonyLib;
using Last.Battle;
using Last.Data.User;

namespace PrKit.Ff6
{
    // What happens inside the PR's damage executions (CalcExecuteFF6.PhysicalExecution / MagicExecution) that a
    // mod's damage policy can't see from the finished value:
    //   * the variance roll: both roll CommonUtility.GetRandPlus(0x1f) + 224 (decompile: MagicExecution l.2530,
    //     "...224"), x/256. A mod with its own variance (one on characters, its c2.asm Variance at C2/A770,
    //     which replaces the 224-255 roll) multiplied the PR's random roll by its own, so the spread was wider than
    //     the SNES's. With FixedRoll on for a hit, the roll is FixedRollValue and the policy divides by
    //     FixedFactor (LastRollFixed tells it the roll of this hit was fixed).
    //   * the value before the 9999 clamp (Mathf.Clamp(v, -9999, 9999), the executions' last step): the SNES caps
    //     only after every modifier (C2/0C90 CMP #$2710), so a policy's factor below 1 on a capped hit (a mod's
    //     x0.833 Berserk crit, Defend on magic, Imp) must scale the uncapped value. LastUncapped is that value for
    //     the last execution on this thread (0 when it never reached the clamp).
    // Both only while an execution runs, on its own thread; nothing changes until a mod turns FixedRoll on.
    public static class DamageScope
    {
        public const int FixedRollValue = 15;                         // 224 + 15 = 239: the PR's mean roll, rounded
        public static double FixedFactor => (224 + FixedRollValue) / 256.0;
        public static Func<OwnedCharacterData, bool> FixedRoll;      // the target's character (null: a monster)

        [ThreadStatic] public static int LastUncapped;
        [ThreadStatic] public static bool LastRollFixed;
        [ThreadStatic] static int depth;
        [ThreadStatic] static bool fixRoll;
        static bool applied;

        public static void Apply(Harmony h)
        {
            if (applied) return;
            applied = true;
            Hooks.Patch(h, typeof(CalcExecuteFF6), "PhysicalExecution", typeof(DamageScope),
                prefix: nameof(Physical_Prefix), postfix: nameof(Exit_Postfix), finalizer: nameof(Exit_Finalizer));
            Hooks.Patch(h, typeof(CalcExecuteFF6), "MagicExecution", typeof(DamageScope),
                prefix: nameof(Magic_Prefix), postfix: nameof(Exit_Postfix), finalizer: nameof(Exit_Finalizer));
            Hooks.Patch(h, typeof(global::CommonUtility), "GetRandPlus", typeof(DamageScope),
                prefix: nameof(Rand_Prefix), args: new[] { typeof(int) });
            Hooks.Patch(h, typeof(UnityEngine.Mathf), "Clamp", typeof(DamageScope),
                prefix: nameof(Clamp_Prefix), args: new[] { typeof(int), typeof(int), typeof(int) });
            Harness.Register("damagescope", _ => $"damagescope: last uncapped {LastUncapped}, roll fixed {LastRollFixed}, " +
                                                  $"fixed rule {(FixedRoll != null ? "on" : "off")}; the game's clamp to 0..10 of -5, 5, 15: " +
                                                  $"{UnityEngine.Mathf.Clamp(-5, 0, 10)} {UnityEngine.Mathf.Clamp(5, 0, 10)} {UnityEngine.Mathf.Clamp(15, 0, 10)}",
                "damagescope: the last damage execution's value before the 9999 clamp, whether its variance roll was fixed, and the hooked clamp's answers (0 5 10)");
        }

        static void Enter(OwnedCharacterData target)
        {
            depth++;
            LastUncapped = 0;
            LastRollFixed = false;
            try { fixRoll = FixedRoll != null && FixedRoll(target); }
            catch (Exception e) { fixRoll = false; Hooks.WarnOnce("DamageScope.FixedRoll", e); }
        }

        public static void Physical_Prefix(OwnedCharacterData targetCharacterData) => Enter(targetCharacterData);
        public static void Magic_Prefix(OwnedCharacterData targetCharacterData) => Enter(targetCharacterData);

        public static void Exit_Postfix()
        {
            if (depth > 0) depth--;
            if (depth == 0) fixRoll = false;
        }

        public static Exception Exit_Finalizer(Exception __exception)
        {
            if (__exception != null) { depth = 0; fixRoll = false; }
            return __exception;
        }

        public static bool Rand_Prefix(int max, ref int __result)
        {
            if (depth == 0 || !fixRoll || max != 0x1f) return true;
            __result = FixedRollValue;
            LastRollFixed = true;
            return false;
        }

        // It clamps itself and never lets the game's own code run: that is 19 bytes with a short jump (value < min) at
        // byte 2, which the detour sends into the padding, so any clamp below its minimum closed the game (2026-12-28:
        // a New Game's first map load, FieldController.MapInitialize; Hooks.ShortNativeCode).
        public static bool Clamp_Prefix(int value, int min, int max, ref int __result)
        {
            if (depth != 0 && min == -9999 && max == 9999) LastUncapped = value;
            __result = value < min ? min : value > max ? max : value;
            return false;
        }
    }
}
