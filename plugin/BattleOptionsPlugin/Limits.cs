using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Last.Battle;
using Last.Data.Master;
using Last.Defaine;
using Last.Management;
using Last.Systems;
using PrKit;

namespace BattleOptions
{
    // Limits: Damage Cap, Healing Cap, Max HP Cap and Max MP Cap, each On (the game's own) or Off, for everyone in a battle.
    // The games keep them in the master table game_constant_int (MAX_HIT_VALUE, MAX_HP, MAX_MP), and 9999 is also written
    // into some of the damage calculators. While every row is On nothing is written anywhere: a mod's own limits stay.
    //  * Max HP / Max MP: what a character has gained is saved uncut, and the limit is applied each time it is read
    //    (ConfirmedMaxHp...). So Off shows what was already earned, and On cuts it again with nothing lost.
    //  * Damage / Healing: CalcResult.SetStatus holds every result of the calculators to MAX_HIT_VALUE. With one of the two
    //    Off the game's limit goes up, and the other kind is held to its own here (Result_Prefix).
    sealed partial class Limits : Feature
    {
        sealed class Constant(string key, int most)
        {
            internal readonly string Key = key;
            internal readonly int Most = most;
            internal int Own;          // the game's or the installed mod's, read while it stands there
            internal bool Raised;
            GameConstantInt row;

            internal GameConstantInt Row => row ??= GameConstantIntUtility.GetGameConstantInt(Key);

            internal int Now => Row?.Value1 ?? 0;

            // true when the value changed
            internal bool Hold(bool raise)
            {
                if (Row == null) return false;
                if (!raise)
                {
                    if (Raised && row.Value1 == Most) row.Value1 = Own;
                    bool was = Raised;
                    Raised = false;
                    return was;
                }
                if (row.Value1 == Most) return false;
                Own = row.Value1;
                if (Own >= Most) return false;   // already further than ours
                row.Value1 = Most;
                bool first = !Raised;
                Raised = true;
                return first;
            }
        }

        static readonly Constant hit = new("MAX_HIT_VALUE", LimitRules.MostHit), hp = new("MAX_HP", LimitRules.MostHp), mp = new("MAX_MP", LimitRules.MostMp);
        static bool resultHook, literals;
        static float readySince = -1;

        internal static bool HasMp => Game.Current is not (PrGame.FF1 or PrGame.FF3);   // spell charges by level there

        internal static bool HitsOffered => resultHook && literals && !LimitRules.OwnDamage(GameFeatures.SaveTags);

        internal static bool DamageOff => Settings.DamageCap?.Value == false && HitsOffered;
        internal static bool HealingOff => Settings.HealingCap?.Value == false && HitsOffered;
        internal static bool HpOff => Settings.MaxHpCap?.Value == false;
        internal static bool MpOff => HasMp && Settings.MaxMpCap?.Value == false;

        // the most a scaled hit may do (Multipliers)
        internal static int MostDamage => DamageOff ? LimitRules.MostHit : LimitRules.GameHit;

        static Harmony harmony;

        public override void Apply(Harmony h)
        {
            var results = new HookGroup(h, typeof(Limits), "damage and healing limits")
                .Add(typeof(CalcResult), "SetStatus", prefix: nameof(Result_Prefix))
                .Add(typeof(CalcResult), "SetSubStatus", prefix: nameof(Result_Prefix));
            resultHook = results.Apply().Success;
            string why = FindLiterals();
            literals = why == null;
            if (why != null) Kit.Warn($"[limits] damage and healing caps not offered: {why}");
            harmony = h;
            WideNumbers.Damage(h);   // the fifth and sixth digit (the kit's, one plugin per game)
#if FF6_BUILD
            if (literals) PrKit.Ff6.BattleCalcs.RegisterClamp(h, "Extra Options limits", Policy, priority: 1000);
#endif
        }

        public override void Update()
        {
            if (UnityEngine.Time.frameCount % 15 != 0 || !Master.Ready) return;
            // mods set limits of their own once the data has loaded: read those first
            if (readySince < 0) readySince = UnityEngine.Time.realtimeSinceStartup;
            if (UnityEngine.Time.realtimeSinceStartup - readySince < 2f) return;
            Refresh();
        }

        internal static void Refresh()
        {
            try
            {
                bool hits = DamageOff || HealingOff;
                if (hit.Hold(hits))
                {
                    string why = SetLiterals(hits);
                    Kit.Info($"[limits] one hit: {hit.Now} (damage {(DamageOff ? "without a cap" : "capped")}, healing {(HealingOff ? "without a cap" : "capped")}){(why == null ? "" : "; " + why)}");
                }
                bool cut = hp.Hold(HpOff) && !HpOff;
                if (HasMp) cut |= mp.Hold(MpOff) && !MpOff;
                if (cut) CutParty();
                // an HP field holds four digits and an MP field three (200% of 9999 HP has five digits too)
                WideNumbers.Fields(harmony, HpOff || MpOff || Multipliers.RaisesParty ? 4 : 0);
            }
            catch (Exception e) { Hooks.WarnOnce("limits.refresh", e); }
        }

        // A cap switched on again: nobody keeps more than their maximum
        static void CutParty()
        {
            var all = UserDataManager.Instance()?.GetOwnedCharactersClone(false);
            for (int i = 0; all != null && i < all.Count; i++)
            {
                var p = all[i]?.Parameter;
                if (p == null) continue;
                int maxHp = p.ConfirmedMaxHp(), maxMp = HasMp ? p.ConfirmedMaxMp() : 0;
                bool over = p.CurrentHP > maxHp || (HasMp && p.CurrentMP > maxMp);
                if (!over) continue;
                Kit.Info($"[limits] {all[i].Name}: HP {p.CurrentHP}/{maxHp}{(HasMp ? $", MP {p.CurrentMP}/{maxMp}" : "")} cut to the maximum");
                if (p.CurrentHP > maxHp) p.CurrentHP = maxHp;
                if (HasMp && p.CurrentMP > maxMp) p.CurrentMP = maxMp;
                new OwnedCharacterClient().SetOwnedCharacter(all[i]);
            }
        }

        static bool Heals(HitType type) => type is HitType.Recovery or HitType.MPRecovery;

        // the game's own limit for the kind that still has one, while the other's is off
        static int MostFor(bool heals) => (heals ? HealingOff : DamageOff) ? LimitRules.MostHit : hit.Own;

        public static void Result_Prefix(ref int __0, HitType __1)
        {
            int asked = __0;
            if (hit.Raised) __0 = LimitRules.Within(__0, MostFor(Heals(__1) || __0 < 0));
            if (TestRun.Running && Math.Abs(asked) >= 1000)
                Kit.Info($"[limits] result {__1} {asked} -> {LimitRules.Within(__0, hit.Now)}");
        }

#if FF6_BUILD
        // The kit's damage engine holds a number a mod's rule changed to 9999: past it, ours decides
        static (int Min, int Max)? Policy(PrKit.Ff6.BattleCalc calc)
        {
            if (!hit.Raised || Math.Abs(calc.Value) <= LimitRules.GameHit) return null;
            return (0, MostFor(calc.Kind == PrKit.Ff6.CalcSite.RecoveryKind || Heals(calc.NativeHitType) || calc.Value < 0));
        }

        const int SixteenBits = 0xFFFF, SpellClamps = 4;
        static MethodInfo Spells => AccessTools.Method(typeof(CalcExecuteFF6), "MagicExecution");

        // finds and remembers the places while the game's own numbers stand there
        static string FindLiterals()
        {
            NativeLiterals.Find(Spells, SixteenBits, SpellClamps, out string why);
            return why ?? PrKit.Ff6.HitLimit.Set(LimitRules.GameHit);
        }

        static string SetLiterals(bool raise)
        {
            int most = raise ? LimitRules.MostHit : LimitRules.GameHit;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())   // every kit mod's copy of the damage engine
            {
                if (asm.IsDynamic || asm == typeof(Limits).Assembly || asm.GetType("PrKit.Ff6.BattleCalcRules") is not { } rules) continue;
                // (a constant in older kits: such a mod's rules keep their 9999)
                if (rules.GetField("MaxValue") is { IsLiteral: false } max) max.SetValue(null, most);
            }
            return PrKit.Ff6.HitLimit.Set(most) ?? NativeLiterals.Set(Spells, SixteenBits, raise ? 0xFFFFFF : SixteenBits, SpellClamps);
        }
#else
        // (method, the number, how often it stands there): every 9999 and 65535 of the calculators, 2026-12-30.
        // FF II and FF V ask the table every time.
        static (MethodInfo Method, int Number, int Count)[] Sites() => Game.Current switch
        {
#if FF1_BUILD
            PrGame.FF1 => new[] { (AccessTools.Method(typeof(BattleCalculationProvider), "PhysicalExecution"), 9999, 1) },
#elif FF3_BUILD
            PrGame.FF3 => new[]
            {
                (AccessTools.Method(typeof(BattleCalculationProvider), "PhysicalExecution"), 9999, 1),
                (AccessTools.Method(typeof(Last.Battle.Function.AddConditionFunctionFF3), "Calc"), 9999, 1),
                (AccessTools.Method(typeof(Last.Battle.Function.KillFunction), "Calc"), 9999, 1),
            },
#elif FF4_BUILD
            PrGame.FF4 => new[]
            {
                (AccessTools.Method(typeof(ClacExecuteFF4), "PhysicalExecution"), 9999, 1),
                (AccessTools.Method(typeof(ClacExecuteFF4), "MagicExecution"), 9999, 2),
                (AccessTools.Method(typeof(ClacExecuteFF4), "ThrowExecution"), 9999, 1),
                (AccessTools.Method(typeof(ClacExecuteFF4), "MagicExecution"), 0xFFFF, 3),
            },
#endif
            _ => Array.Empty<(MethodInfo, int, int)>(),
        };

        static string FindLiterals()
        {
            foreach (var (method, number, count) in Sites())
                if (NativeLiterals.Find(method, number, count, out string why) == null) return why;
            return null;
        }

        static string SetLiterals(bool raise)
        {
            string failed = null;
            foreach (var (method, number, count) in Sites())
                failed = NativeLiterals.Set(method, number, !raise ? number : number == 9999 ? LimitRules.MostHit : 0xFFFFFF, count) ?? failed;
            return failed;
        }
#endif

        public override string Check() =>
            $"damage and healing {(HitsOffered ? "offered" : "not offered")}, one hit {hit.Now}, max HP {hp.Now}{(HasMp ? $", max MP {mp.Now}" : "")}";

        internal static string Describe() =>
            $"limits: hit {hit.Now}{Own(hit)}, HP {hp.Now}{Own(hp)}{(HasMp ? $", MP {mp.Now}{Own(mp)}" : "")}; damage {(DamageOff ? "off" : "on")}, " +
            $"healing {(HealingOff ? "off" : "on")}, offered {HitsOffered}; {Numbers()}";

        static int grownBefore;   // (tests: before the next number)
        internal static void CountNumbersAgain() => grownBefore = WideNumbers.Done.Grown;

        static string Numbers()
        {
            var (grown, _, shrunk, last) = WideNumbers.Done;
            return $"numbers: {grown - grownBefore} grown, {shrunk} written smaller, last {last}";
        }

        static string Own(Constant c) => c.Raised ? $" (own {c.Own})" : "";
    }
}
