using System;
using BepInEx.Configuration;
using HarmonyLib;
using Last.Battle;
using Last.Data;
using Last.Systems;
using PrKit;
#if FF2_BUILD
using CalcControllerProvider = Serial.FF2.Calc.CalcControllerProvider;
#endif

namespace BattleOptions
{
    sealed partial class Multipliers : Feature
    {
        internal sealed class Rate(string name, string help, bool reward = false)
        {
            internal readonly string Name = name, Help = help;
            internal readonly int[] Choices = reward ? MultiplierRules.Rewards : MultiplierRules.Rates;
            internal ConfigEntry<int> Entry;
            internal int Percent => Entry?.Value ?? 100;
            internal bool Available;

            internal void Bind(ConfigFile cfg, string key)
            {
                Entry = cfg.Bind("Multipliers", key, 100, new ConfigDescription(Help + " Percentage of normal.",
                    new AcceptableValueList<int>(Choices)));
            }
        }

        static readonly Rate partyHp = new("Party Max HP", "Scale the party's maximum HP in the whole game: battles, menus and the field. Current HP changes with it.");
        static readonly Rate partyMp = new("Party Max MP", "Scale the party's maximum MP in the whole game: battles, menus and the field. Spell costs stay the same.");
        static readonly Rate partyDamage = new("Party Damage", "Scale damage dealt by party members. Healing stays the same.");
        static readonly Rate partySpeed = new("Party ATB Speed", "Change how fast the party's ATB gauges fill.");
        static readonly Rate enemyHp = new("Enemy Max HP", "Scale every enemy's HP.");
        static readonly Rate enemyMp = new("Enemy Max MP", "Scale every enemy's MP. Spell costs stay the same.");
        static readonly Rate enemyDamage = new("Enemy Damage", "Scale damage dealt by enemies. Healing stays the same.");
        static readonly Rate enemySpeed = new("Enemy ATB Speed", "Change how fast enemy ATB gauges fill.");
        static readonly Rate exp = new("EXP Gain", "Scale the EXP earned in battle before it is shared among party members.", true);
        static readonly Rate points = Game.Current == PrGame.FF5
            ? new("ABP Gain", "Scale the ability points earned for jobs in battle.", true)
            : new("Magic AP Gain", "Scale the Magic AP earned in battle for learning spells from magicite.", true);
        static readonly Rate gil = new("Gil Gain", "Scale the gil earned in battle. Treasure and sales stay the same.", true);

        internal static bool RaisesParty => partyHp.Percent > 100 || partyMp.Percent > 100;

        internal const int FirstType = 7140;
        // one array for each submenu of the Multipliers page
        internal static readonly Rate[] Party = [partyHp, partyMp, partyDamage, partySpeed],
            Enemies = [enemyHp, enemyMp, enemyDamage, enemySpeed], BattleRewards = [exp, points, gil];
        internal static readonly Rate[] Rows = [.. Party, .. Enemies, .. BattleRewards];
        internal static Rate Row(int type) => (uint)(type - FirstType) < Rows.Length ? Rows[type - FirstType] : null;

        public override void Bind()
        {
            foreach (var row in Rows)
            {
                if (row == exp && Game.Current == PrGame.FF2) continue;
                if (row == points && Game.Current is not (PrGame.FF5 or PrGame.FF6)) continue;
                if (row == partyMp && Game.Current is PrGame.FF1 or PrGame.FF3) continue; // spell charges by level
                if ((row == partySpeed || row == enemySpeed) && !GameFeatures.HasAtb) continue;
                row.Bind(Host.Config, row.Name.Replace(" ", ""));
            }
        }

        public override void Apply(Harmony h)
        {
            ApplyParty(h);
            ApplyEnemies(h);
            if (GameFeatures.HasAtb)
            {
                var progress = Game.Current == PrGame.FF6 ? typeof(BattleProgressATBFF6) : typeof(BattleProgressATBFF0);
                partySpeed.Available = enemySpeed.Available = Hooks.Patch(h, progress, "ATBCalc", typeof(Multipliers),
                    postfix: nameof(Gauge), priority: Priority.VeryLow);
            }
#if FF6_BUILD
            partyDamage.Available = enemyDamage.Available = PrKit.Ff6.BattleCalcs.RegisterMultiplier(h, "Extra Options", DamageFactor);
#else
            var damage = new HookGroup(h, typeof(Multipliers), "damage multipliers");
            foreach (string site in new[] { "GetFightStatus", "GetMagicStatus", "GetFixedBaseValueMagicStatus", "GetThrowStatus", "GetUniqueStatus" })
                damage.Add(typeof(CalcControllerProvider), site, postfix: nameof(Damage), priority: Priority.Last,
                    optional: site is not ("GetFightStatus" or "GetMagicStatus"));
            partyDamage.Available = enemyDamage.Available = damage.Apply().Success;
#endif
            // The wallet and victory screen each ask for the total. Scale both reads after
            // other mods have calculated the payout. The result builder only displays gil.
            gil.Available = Hooks.Patch(h, typeof(BattleAddExpPlug), "GetGil", typeof(Multipliers),
                postfix: nameof(Gil), priority: Priority.Last);
            var builder = Hooks.TypeByName(Game.Current == PrGame.FF5
                ? "Serial.FF5.Management.BattleResultProvider" : "Last.Systems.BattleResultProvider");
            exp.Available = points.Available = Hooks.Patch(h, builder, "Genelate", typeof(Multipliers),
                prefix: nameof(Rewards), finalizer: nameof(RestorePoints), priority: Priority.Last);
        }

        public static void Gauge(BattleUnitData __0, ref float __result)
        {
            if (__result <= 0 || __0 == null || (partySpeed.Percent == 100 && enemySpeed.Percent == 100)) return;
            var rate = __0.TryCast<BattleEnemyData>() != null ? enemySpeed : partySpeed;
            if (rate.Percent == 100) return;
            float before = __result;
            __result *= rate.Percent / 100f;
            if (TestRun.Running) Report(rate, before, __result);
        }

        static void Report(Rate rate, float before, float after)
        {
            Hooks.NoteOnce("multiplier-" + rate.Name, () => $"[multipliers] {rate.Name} {before}->{after} ({rate.Percent}%)");
        }

        static Rate DamageRate(CharacterParameterBase source, HitType hit)
        {
            if (source == null || hit is not (HitType.Hit or HitType.Critical or HitType.MPHit) ||
                (partyDamage.Percent == 100 && enemyDamage.Percent == 100)) return null;
            if (source.TryCast<EnemyCharacterParameter>() != null) return enemyDamage;
            return source.TryCast<PlayerCharacterParameter>() != null ? partyDamage : null;
        }

#if FF6_BUILD
        static double? DamageFactor(PrKit.Ff6.BattleCalc calc)
        {
            if (calc.Kind == PrKit.Ff6.CalcSite.RecoveryKind || calc.Value <= 0) return null;
            var source = calc.Provider?.attack ?? calc.Act?.AttackUnitData?.BattleUnitDataInfo?.Parameter;
            var rate = DamageRate(source, calc.NativeHitType);
            if (rate == null || !rate.Available || rate.Percent == 100) return null;
            if (TestRun.Running) Report(rate, calc.Value, calc.Value * (rate.Percent / 100f));
            return rate.Percent / 100.0;
        }
#else
        public static void Damage(CalcControllerProvider __instance, ICalcResult __result)
        {
            if (__result == null || !Hooks.IsA<CalcControllerProvider>(__instance)) return;
            try
            {
                var rate = DamageRate(__instance.attack, __result.GetHitType());
                if (rate == null || !rate.Available || rate.Percent == 100) return;
                int value = __result.GetValue(false);
                if (value <= 0) return;
                __result.SetValue(Math.Min(Limits.MostDamage, MultiplierRules.Scale(value, rate.Percent)));
                if (TestRun.Running) Report(rate, value, __result.GetValue(false));
            }
            catch (Exception e) { Hooks.WarnOnce("multipliers.damage", e); }
        }
#endif

        public static void Gil(BattleAddExpPlug __instance, ref int __result)
        {
            if (gil.Percent == 100 || !Hooks.IsA<BattleAddExpPlug>(__instance)) return;
            int original = __result;
            __result = MultiplierRules.Scale(original, gil.Percent);
            if (TestRun.Running) Kit.Info($"[multipliers] gil {original}->{__result}");
        }

#if FF6_BUILD
        // Each mod embeds its own PrKit. A mod like Worlds Collide can already have
        // separated learning and display from Morph before our late prefix runs.
        // Update that battle's existing plan so its learning hook and BNW's result
        // callback see the same points. Never write to the seed's Morph input.
        internal static bool ChangeMagicPlan(BattleSkillUpInformation skill, Func<int, int> change)
        {
            var builder = AccessTools.Method(typeof(BattleResultProvider), "Genelate");
            var patches = Harmony.GetPatchInfo(builder);
            if (patches == null) return false;
            foreach (var patch in patches.Prefixes)
            {
                var hooks = patch.PatchMethod.DeclaringType;
                if (hooks?.FullName != "PrKit.BattleResultHooks") continue;
                var context = AccessTools.Field(hooks, "current")?.GetValue(null);
                if (context == null) continue;
                var type = context.GetType();
                if (AccessTools.PropertyGetter(type, "SkillUp")?.Invoke(context, null) is not BattleSkillUpInformation active ||
                    active.Pointer != skill.Pointer ||
                    AccessTools.PropertyGetter(type, "MagicPointPlan")?.Invoke(context, null) is not ValueTuple<int, int, int> plan)
                    continue;
                var scaled = MultiplierRules.ChangeMagicPlan(plan, change);
                AccessTools.Method(type, "SetMagicPoints").Invoke(context,
                    new object[] { scaled.Morph, scaled.Learning, scaled.Display });
                if (TestRun.Running)
                    Kit.Info($"[multipliers] learning {plan.Item2}->{scaled.Learning}, display {scaled.Display}, morph {scaled.Morph}");
                return true;
            }
            return false;
        }
#endif

        public static void Rewards(ref int __1, int __2, BattleSkillUpInformation __4, out int? __state)
        {
            __state = null;
            int oldExp = __1;
            __1 = MultiplierRules.Scale(__1, exp.Percent);
            if (__4 != null && points.Percent != 100)
            {
                if (Game.Current == PrGame.FF5)
                {
                    __state = __4.AP;
                    __4.AP = MultiplierRules.Scale(__4.AP, points.Percent);
                }
                else
                {
#if FF6_BUILD
                    try
                    {
                        if (ChangeMagicPlan(__4, value => MultiplierRules.Scale(value, points.Percent)))
                        {
                            if (TestRun.Running) Kit.Info($"[multipliers] EXP {oldExp}->{__1}, gil {__2}");
                            return;
                        }
                    }
                    catch (Exception e) { Hooks.WarnOnce("multipliers.magic-plan", e); return; }
#endif
                    __state = __4.MagicPoint;
                    __4.MagicPoint = MultiplierRules.Scale(__4.MagicPoint, points.Percent);
                }
            }
            if (TestRun.Running)
                Kit.Info($"[multipliers] EXP {oldExp}->{__1}, gil {__2}, points {__state}->{(Game.Current == PrGame.FF5 ? __4?.AP : __4?.MagicPoint)}");
        }

        public static void RestorePoints(BattleSkillUpInformation __4, int? __state)
        {
            if (__state is not int original) return;
            if (Game.Current == PrGame.FF5) __4.AP = original;
            else __4.MagicPoint = original;
        }
    }
}
