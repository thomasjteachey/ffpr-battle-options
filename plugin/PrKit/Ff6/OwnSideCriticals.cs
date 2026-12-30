using System;
using HarmonyLib;
using Last.Battle;
using Last.Data;
using Last.Data.User;

namespace PrKit.Ff6
{
    // A strike on one's own side never rolls a critical, as on the SNES, for any FF6 mod. The SNES's 1-in-32 roll asks
    // first whether the target is on the other side (C2/33FC BIT $BA, set at C2/57DE by where the two units stand, so
    // Muddle and Control change nothing). The PR (decompiled PhysicalExecution: critical when rand(99) < the attacker's
    // critical rate) never asks, so a hero who strikes an ally, or a muddled monster another monster, doubles 1 in 32.
    // A rate of 0 for the strike takes the roll away, and its flash with it. A weapon that pays MP for its critical decides
    // before that roll in both games and still doubles on any target. A thrown Mog's 100 (SnesUmaro) comes after this rule.
    public static class OwnSideCriticals
    {
        static Func<bool> enabled;
        static bool applied;
        static string tag = "[kit]";
        [ThreadStatic] static bool striking, ownSide;
        static int testRate = -1;      // harness "critrate": every strike's rate, -1 the game's own
        static bool testEverySide;     // ... and this rule off, for the PR's own answer
        internal static int Stopped;

        public static bool Apply(Harmony h, string logTag, Func<bool> on)
        {
            enabled = on;
            tag = logTag;
            if (applied) return true;
            applied = true;
            bool ok = Hooks.Patch(h, typeof(CalcExecuteFF6), "PhysicalExecution", typeof(OwnSideCriticals),
                prefix: nameof(Strike_Prefix), finalizer: nameof(Strike_Finalizer));
            foreach (var (type, method) in new[]
            {
                (typeof(EnemyCharacterParameter), "ConfirmedCriticalRate"),
                (typeof(PlayerCharacterParameter), "ConfirmedCriticalRate"),
                (typeof(PlayerCharacterParameter), "GetArmConfirmedCriticalRate"),
            })
                ok &= Hooks.Patch(h, AccessTools.Method(type, method), typeof(OwnSideCriticals),
                    postfix: nameof(Rate_Postfix), priority: Priority.First);
            Harness.Register("critrate", TestRate,
                "critrate <0-100> [every-side]|game: every strike's critical rate, for tests; every-side: criticals on one's own side too, as in the PR");
            Kit.Info($"{tag} criticals: none on one's own side, as on the SNES {(ok ? "(on)" : "(hook missing)")}");
            return ok;
        }

        // the two units' characters: null is a monster
        public static void Strike_Prefix(OwnedCharacterData userCharacterData, OwnedCharacterData targetCharacterData)
        {
            striking = true;
            ownSide = (userCharacterData != null) == (targetCharacterData != null);
        }

        // a finalizer: a strike that throws must not leave its sides for the next reader of a rate
        public static void Strike_Finalizer() => striking = ownSide = false;

        public static void Rate_Postfix(ref int __result)
        {
            if (!striking) return;
            if (testRate >= 0) __result = testRate;
            if (!ownSide || __result <= 0 || testEverySide || enabled?.Invoke() != true) return;
            __result = 0;
            Stopped++;
            Hooks.NoteOnce("own-side-criticals", () => $"{tag} criticals: a strike on one's own side rolls none (SNES)");
        }

        static string TestRate(string[] a)
        {
            if (a.Length > 0 && a[0] == "game") { testRate = -1; testEverySide = false; }
            else if (a.Length > 0 && int.TryParse(a[0], out int rate) && rate is >= 0 and <= 100)
            {
                testRate = rate;
                testEverySide = a.Length > 1 && a[1] == "every-side";
            }
            else if (a.Length > 0) return "usage: critrate <0-100> [every-side]|game";
            return $"critrate: {(testRate < 0 ? "the game's own" : testRate + (testEverySide ? ", on one's own side too" : ""))}; " +
                   $"rates taken away on one's own side: {Stopped}";
        }
    }
}
