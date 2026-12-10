using System;
using HarmonyLib;
using Last.Battle;
using Last.Data;
using Last.Data.User;
using Last.Management;
using Last.Systems;
using RewardTargets = Il2CppSystem.Collections.Generic.IEnumerable<Last.Data.User.OwnedCharacterData>;

namespace PrKit.Ff6
{
    public sealed class BattleRewardContext
    {
        internal BattleRewardContext(RewardTargets targets, int experience, int gil, BattleSkillUpInformation skillUp)
        {
            Targets = targets;
            Experience = experience;
            Gil = gil;
            SkillUp = skillUp;
        }

        public RewardTargets Targets { get; }
        public int Experience { get; set; }
        public int Gil { get; }
        public int? MagicPoints => SkillUp?.MagicPoint;

        // The result builder also uses its MP input for Morph. Esper learning and the result display
        // can take separate amounts without permanently modifying the game's skill-up object.
        public void SetMagicPoints(int morph, int learning, int display) =>
            MagicPointPlan = (morph, learning, display);

        internal BattleSkillUpInformation SkillUp { get; }
        internal (int Morph, int Learning, int Display)? MagicPointPlan { get; private set; }
        internal int? OriginalMagicPoints;
        internal BattleRewardContext Previous;
        internal Action<BattleResultData> Completed;
    }

    public sealed class BattleRewardMod
    {
        public Func<int, int> ExperienceTotal { get; set; }
        public Func<int, int> GilTotal { get; set; }

        // Runs before the game distributes rewards. The returned callback sees the actual result.
        public Func<BattleRewardContext, Action<BattleResultData>> Prepare { get; set; }
        public bool SeparateMagicPoints { get; set; }
        public Action<int> ObserveLearning { get; set; }
    }

    public static class SnesBattleRewards
    {
        static BattleRewardMod policy;
        static bool learningHook;
        [ThreadStatic] static BattleRewardContext current;

        public static bool Apply(Harmony harmony, BattleRewardMod mod, int gilPriority = Priority.Normal)
        {
            policy = mod ?? throw new ArgumentNullException(nameof(mod));
            var hooks = new HookGroup(harmony, typeof(SnesBattleRewards), "battle rewards");
            if (mod.Prepare != null)
                hooks.Add(typeof(BattleResultProvider), "Genelate", prefix: nameof(ResultPrefix),
                    postfix: nameof(ResultPostfix), finalizer: nameof(ResultCleanup));
            if (mod.ExperienceTotal != null)
                hooks.Add(typeof(BattleAddExpPlug), "GetExp", postfix: nameof(ExperiencePostfix));
            if (mod.GilTotal != null)
                hooks.Add(typeof(BattleAddExpPlug), "GetGil", postfix: nameof(GilPostfix), priority: gilPriority);
            bool ready = hooks.Apply().Success;
            learningHook = mod.Prepare != null && mod.SeparateMagicPoints &&
                new HookGroup(harmony, typeof(SnesBattleRewards), "reward learning")
                    .Add(typeof(StatusUpProvider), "Execution", prefix: nameof(LearningPrefix),
                        finalizer: nameof(LearningCleanup)).Apply().Success;
            return ready && (!mod.SeparateMagicPoints || learningHook);
        }

        public static void ExperiencePostfix(BattleAddExpPlug __instance, ref int __result)
        {
            if (!Hooks.IsA<BattleAddExpPlug>(__instance)) return;
            try { __result = policy.ExperienceTotal(__result); }
            catch (Exception e) { Hooks.WarnOnce("reward-experience", e); }
        }

        public static void GilPostfix(BattleAddExpPlug __instance, ref int __result)
        {
            if (!Hooks.IsA<BattleAddExpPlug>(__instance)) return;
            try { __result = policy.GilTotal(__result); }
            catch (Exception e) { Hooks.WarnOnce("reward-gil", e); }
        }

        public static void ResultPrefix(BattleResultProvider __instance, RewardTargets targets, ref int expValue,
                                        int gilValue, BattleSkillUpInformation battleSkillUpInformation,
                                        out BattleRewardContext __state)
        {
            __state = null;
            if (!Hooks.IsA<BattleResultProvider>(__instance)) return;
            try
            {
                var reward = new BattleRewardContext(targets, expValue, gilValue, battleSkillUpInformation);
                reward.Completed = policy.Prepare(reward);
                expValue = reward.Experience;
                if (reward.Completed == null && !reward.MagicPointPlan.HasValue) return;
                reward.Previous = current;
                current = __state = reward;
                if (learningHook && battleSkillUpInformation != null && reward.MagicPointPlan is { } plan)
                {
                    int original = battleSkillUpInformation.MagicPoint;
                    if (plan.Morph == original) return;
                    reward.OriginalMagicPoints = original;
                    battleSkillUpInformation.MagicPoint = plan.Morph;
                }
            }
            catch (Exception e) { Hooks.WarnOnce("reward-prepare", e); }
        }

        public static void ResultPostfix(BattleResultData __result, BattleRewardContext __state)
        {
            if (__state == null) return;
            ResultCleanup(__state);
            try
            {
                if (__result != null && learningHook && __state.SkillUp != null &&
                    __state.MagicPointPlan is { } plan && plan.Display != plan.Morph)
                {
                    var cheat = CheatSettingsClient.Instance();
                    __result.GetMp = cheat != null ? cheat.GetResultMagicProficiency(plan.Display) : plan.Display;
                }
            }
            catch (Exception e) { Hooks.WarnOnce("reward-display", e); }
            try { __state.Completed?.Invoke(__result); }
            catch (Exception e) { Hooks.WarnOnce("reward-completed", e); }
        }

        public static void ResultCleanup(BattleRewardContext __state)
        {
            if (__state == null || current != __state) return;
            current = __state.Previous;
            try
            {
                if (__state.OriginalMagicPoints is int original) __state.SkillUp.MagicPoint = original;
            }
            catch (Exception e) { Hooks.WarnOnce("reward-restore", e); }
        }

        public static void LearningPrefix(StatusUpProvider __instance, BattleSkillUpInformation battleSkillUpInformation,
                                          out int? __state)
        {
            __state = null;
            if (!Hooks.IsA<StatusUpProvider>(__instance) || current?.SkillUp == null ||
                battleSkillUpInformation == null || battleSkillUpInformation.Pointer != current.SkillUp.Pointer ||
                !(current.MagicPointPlan is { } plan)) return;
            try
            {
                int original = battleSkillUpInformation.MagicPoint;
                if (original != plan.Learning)
                {
                    __state = original;
                    battleSkillUpInformation.MagicPoint = plan.Learning;
                }
                policy.ObserveLearning?.Invoke(plan.Learning);
            }
            catch (Exception e) { Hooks.WarnOnce("reward-learning", e); }
        }

        public static void LearningCleanup(BattleSkillUpInformation battleSkillUpInformation, int? __state)
        {
            if (!(__state is int original)) return;
            try { battleSkillUpInformation.MagicPoint = original; }
            catch (Exception e) { Hooks.WarnOnce("reward-learning-restore", e); }
        }
    }
}
