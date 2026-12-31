using System;
using System.Collections.Generic;
using HarmonyLib;
using Last.Battle;
using Last.Data;
using Last.Data.User;
using Last.Defaine;
using Last.Defaine.Master;
using Last.Management;
using Last.Systems;
using PrKit;
using Characters = Il2CppSystem.Collections.Generic.IEnumerable<Last.Data.User.OwnedCharacterData>;
using Rewarded = Last.Data.BattleResultData.BattleResultCharacterData;

namespace BattleOptions
{
    // Who gets a battle's EXP and ability points, and what a level-up does to HP and MP.
    // The game's result builder (Genelate) divides the EXP among the characters who end the battle standing, gives each
    // of them all the ability points, levels copies of them through the game's StatusUpProvider and stores the copies.
    // Current HP and MP stay as they were, in all six games. With every option at the game's own, nothing here acts.
    // Otherwise the builder is told a total that makes its share the wanted one, and the characters it leaves out
    // (KO'd or petrified, FF VI's bench) are levelled the same way afterwards.
    sealed class BattleRewards : Feature
    {
        static bool hooked;
        internal static bool Offered => hooked;
        internal static bool HasExp => Game.Current != PrGame.FF2;                                    // FF II grows by use
        internal static bool HasPoints => Game.Current is PrGame.FF5 or PrGame.FF6;
        internal static bool HasBench => Game.Current == PrGame.FF6;

        static bool SplitExp => Settings.SplitExp?.Value != false;
        static bool SplitPoints => Settings.SplitPoints?.Value == true;
        static bool FallenEarn => Settings.FallenEarn?.Value == true;
        static bool BenchEarns => HasBench && Settings.BenchEarns?.Value == true;
        static int Recovery => Settings.LevelUpRecovery?.Value ?? RewardRules.KeepAmount;
        static bool Sharing => !SplitExp || SplitPoints || FallenEarn || BenchEarns;

        sealed class Plan
        {
            internal int Standing, Heads, Points;     // who the game rewards, everyone who earns, the points before they were split
            internal int Total, Told;                 // the battle's EXP, and the total the game was given instead
            internal bool Splits;
            internal readonly List<OwnedCharacterData> Bench = new();
            internal readonly HashSet<int> Fallen = new();
        }
        static Plan plan;

        // for the tests
        internal static string Last = "none";

        public override void Apply(Harmony h)
        {
            var builder = Hooks.TypeByName(Game.Current == PrGame.FF5
                ? "Serial.FF5.Management.BattleResultProvider" : "Last.Systems.BattleResultProvider");
            // after Multipliers has scaled the totals, and its restore of the points last of all
            hooked = Hooks.Patch(h, builder, "Genelate", typeof(BattleRewards), prefix: nameof(Before), priority: Priority.Last) &&
                     Hooks.Patch(h, builder, "Genelate", typeof(BattleRewards), postfix: nameof(After), priority: Priority.Last) &&
                     Hooks.Patch(h, builder, "Genelate", typeof(BattleRewards), finalizer: nameof(Restore), priority: Priority.First);
        }

        static int PointsOf(BattleSkillUpInformation skill) => skill == null ? 0 : Game.Current == PrGame.FF5 ? skill.AP : skill.MagicPoint;
        static void SetPoints(BattleSkillUpInformation skill, int value)
        {
            if (Game.Current == PrGame.FF5) skill.AP = value;
            else skill.MagicPoint = value;
        }

        static bool SplitsPointsPlan(BattleSkillUpInformation skill, int heads)
        {
#if FF6_BUILD
            try { return Multipliers.ChangeMagicPlan(skill, value => RewardRules.PerHead(value, heads, true)); }
            catch (Exception e) { Hooks.WarnOnce("rewards.magic-plan", e); }
#endif
            return false;
        }

        public static void Before(Characters __0, ref int __1, BattleSkillUpInformation __4)
        {
            plan = null;
            try
            {
                if (!Sharing || __0 == null || SoloTraining()) return;
                var p = new Plan();
                var present = new HashSet<int>();
                foreach (var c in new Il2CppSystem.Collections.Generic.List<OwnedCharacterData>(__0))
                {
                    if (c == null) continue;
                    present.Add(c.Id);
                    if (BattleUtility.IsGetExp(c.Parameter)) p.Standing++;
                    else if (FallenEarn) p.Fallen.Add(c.Id);
                }
                if (p.Standing == 0) return;
                if (BenchEarns) FindBench(present, p.Bench);
                p.Heads = p.Standing + p.Fallen.Count + p.Bench.Count;
                int total = __1;
                if (total > 0) __1 = RewardRules.TotalFor(RewardRules.PerHead(total, p.Heads, SplitExp), p.Standing);
                (p.Total, p.Told) = (total, __1);
                if (SplitPoints && HasPoints && __4 != null)
                {
                    if (!SplitsPointsPlan(__4, p.Heads))
                    {
                        p.Splits = true;
                        p.Points = PointsOf(__4);
                        SetPoints(__4, RewardRules.PerHead(p.Points, p.Heads, true));
                    }
                }
                plan = p;
                if (TestRun.Running)
                    Kit.Info($"[rewards] EXP {total} for {p.Heads} ({p.Standing} standing, {p.Fallen.Count} fallen, {p.Bench.Count} benched): " +
                             $"the game divides {__1}; points {(p.Splits ? $"{p.Points}->{PointsOf(__4)}" : PointsOf(__4).ToString())}");
            }
            catch (Exception e) { Hooks.WarnOnce("rewards.before", e); }
        }

        public static void After(BattleResultData __result, BattleSkillUpInformation __4)
        {
            var p = plan;
            plan = null;
            if (__result == null || (p == null && Recovery == RewardRules.KeepAmount)) return;
            try
            {
                int each = 0;
                if (p != null)
                {
                    each = __result.GetExp / p.Standing;      // with the game's own boosts
                    // what the victory window shows
                    __result.GetExp = SplitExp ? RewardRules.Shown(__result.GetExp, p.Total, p.Told) : each;
                    __result.DistributionExpCount = SplitExp ? p.Heads : 1;
                }
                var rows = __result.CharacterList;
                for (int i = 0; rows != null && i < rows.Count; i++)
                {
                    var row = rows[i];
                    if (row?.BeforData == null || row.AfterData == null) continue;
                    if (p != null && p.Fallen.Contains(row.BeforData.Id)) rows[i] = Reward(row.BeforData, each, __result, __4);
                    else if (BattleUtility.IsGetExp(row.BeforData.Parameter)) Recover(row);
                }
                if (p == null || p.Bench.Count == 0) return;
                var alone = Alone(__4);
                foreach (var c in p.Bench) Recover(Reward(c, each, __result, alone));
            }
            catch (Exception e) { Hooks.WarnOnce("rewards.after", e); }
        }

        public static void Restore(BattleSkillUpInformation __4)
        {
            var p = plan;
            plan = null;
            if (p?.Splits == true) SetPoints(__4, p.Points);
        }

        // One more character rewarded, as the game does it for the ones it counts
        static Rewarded Reward(OwnedCharacterData before, int exp, BattleResultData result, BattleSkillUpInformation skill)
        {
            var after = new OwnedCharacterData(before);
#if FF6_BUILD
            exp = PassiveContentManagement.Instance()?.GetCurrentProvider()?.GetExp(after, exp) ?? exp;   // Exp. Egg
            after.MagicLearningValue = Math.Min(after.MagicLearningValue + result.GetMp, new BattleResultProvider().MaxMagicLearningValue);
#elif FF5_BUILD
            if (after.OwnedJob != null) after.OwnedJob.CurrentProficiency += result.GetAbp;
#endif
            after.AdditionalExp += exp;
            after = StatusUpProviderInstanceManager.Instance().GetCurrentProvider().Execution(after, result.RandomSeed, skill);
            new OwnedCharacterClient().SetOwnedCharacter(after);
            var row = new Rewarded(before, after);
            if (TestRun.Running)
                Kit.Info($"[rewards] {before.Name} too: EXP {before.CurrentExp}->{after.CurrentExp}, level {before.Parameter.ConfirmedLevel()}->{after.Parameter.ConfirmedLevel()}");
            return row;
        }

        // for characters who weren't in the battle: its points, and nothing to learn from what happened in it
        static BattleSkillUpInformation Alone(BattleSkillUpInformation skill) => skill == null ? null :
            new BattleSkillUpInformation(new Il2CppSystem.Collections.Generic.List<BattleActLogData>(), skill.MonsterAverageRank, skill.AP, skill.MagicPoint);

        // ---- level-ups -------------------------------------------------------------------------------------------------

        static void Recover(Rewarded row)
        {
            int mode = Recovery;
            var was = row.BeforData.Parameter;
            var now = row.AfterData.Parameter;
            if (mode == RewardRules.KeepAmount || was == null || now == null || now.CurrentHP <= 0) return;
            int oldHp = was.ConfirmedMaxHp(), newHp = now.ConfirmedMaxHp();
            bool grew = now.ConfirmedLevel() > was.ConfirmedLevel();
            string mp = "";
            if (Game.Current == PrGame.FF2) grew = newHp > oldHp || now.ConfirmedMaxMp() > was.ConfirmedMaxMp();   // no levels: its HP and MP grow
            if (!grew) return;
            int hp = now.CurrentHP;
            now.CurrentHP = RewardRules.Recover(mode, hp, oldHp, newHp);
            if (Limits.HasMp)
            {
                int before = now.CurrentMP, most = now.ConfirmedMaxMp();
                now.CurrentMP = RewardRules.Recover(mode, before, was.ConfirmedMaxMp(), most);
                mp = $", MP {before}->{now.CurrentMP}/{most}";
            }
            else mp = Charges(mode, was, now);
            new OwnedCharacterClient().SetOwnedCharacter(row.AfterData);
            if (TestRun.Running)
                Kit.Info($"[rewards] {row.AfterData.Name} grew to level {now.ConfirmedLevel()}: HP {hp}->{now.CurrentHP}/{newHp} (was {oldHp}){mp}");
        }

        // FF I and FF III: spell charges, one count for each level of magic
        static string Charges(int mode, PlayerCharacterParameter was, PlayerCharacterParameter now)
        {
            var left = now.CurrentMpCountList;
            string changes = "";
            for (int level = 1; left != null && level <= 8; level++)
            {
                if (!left.ContainsKey(level)) continue;
                int before = left[level], most = now.ConfirmedMaxMpCount((AbilityLevelType)level);
                left[level] = RewardRules.Recover(mode, before, was.ConfirmedMaxMpCount((AbilityLevelType)level), most);
                changes += $" {left[level]}/{most}";
            }
            return ", charges" + changes;
        }

        // ---- who ---------------------------------------------------------------------------------------------------------

        // FF IV: a story battle whose EXP is for one character only
        static bool SoloTraining() =>
#if FF4_BUILD
            BattlePlugManager.Instance()?.IsMatchBattleFlagTypes(BattleFlagType.OnlyExpGilbart) == true;
#else
            false;
#endif

        static void FindBench(HashSet<int> present, List<OwnedCharacterData> bench)
        {
#if FF6_BUILD
            var all = UserDataManager.Instance()?.GetOwnedCharactersClone(false);
            for (int i = 0; all != null && i < all.Count; i++)
                if (all[i] is { IsEnableCorps: true, Parameter: not null } c && !present.Contains(c.Id)) bench.Add(c);
#endif
        }

        internal static string Describe() =>
            $"rewards: hooked {hooked}, EXP {(SplitExp ? "split" : "full")}, points {(SplitPoints ? "split" : "full")}, fallen {FallenEarn}, bench {BenchEarns}, level-up recovery {Recovery}";
    }
}
