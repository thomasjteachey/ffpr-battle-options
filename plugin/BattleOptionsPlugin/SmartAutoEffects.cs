using System;
using System.Collections.Generic;
using System.Linq;
using Last.Battle;
using Last.Data;
using Last.Data.Master;
using Last.Data.User;
using Last.Defaine.Master;
using Last.Management;
using PrKit;
using ConditionType = Last.Defaine.ConditionType;

namespace BattleOptions
{
    // What a spell or item does, read from the game's own tables (so a mod's changed spells count as they are), and how
    // much a heal should give.
    sealed partial class SmartAuto
    {
        sealed class Effect
        {
            public bool Heals, Fixed, HealsAsMuchAsCaster, RestoresMp, Strikes;
            public int Share, ShareAll;       // percent of the target's HP, for the spells that give that
            public int Power;                 // the row's strength
            public bool One, All;
            public readonly HashSet<int> Cures = new HashSet<int>();   // condition types
            public int[] Elements = Array.Empty<int>();

            public bool Revives => Cures.Contains((int)ConditionType.UnableFight);
            // an item that also gives MP (Elixir) is the player's to spend
            public bool Useful => One && Revives || !RestoresMp && (Heals || Cures.Count > 0) || Strikes && Elements.Length > 0;
        }

        // function.type_id: what one step of an act does (the same numbers in all six games)
        const int Recovery = 1, MagicDamage = 3, RemoveCondition = 11, RemoveConditions = 12, OwnCode = 23, HealShare = 34, ByRange = 49;
        const int HpValue = 2, MpValue = 3, ChargesValue = 20;

        static Dictionary<int, List<int>> conditionGroups;

        static Effect EffectOf(Ability ability)
        {
            if (effects.TryGetValue((ability.Id, false), out var known)) return known;
            var e = new Effect { Power = ability.StandardValue };
            Aims(e, ability.BattleRengeId);
            bool attack = ability.SystemId == (int)AbilitySystemType.Attack;
            Read(e, ability.BattleFunctionGroupId, false);
            if (attack)
            {
                e.Heals = false;
                e.Cures.Clear();
                e.Elements = ElementsOf(ability.AttributeId, ability.AttributeGroupId);
#if FF5_BUILD
                e.Strikes = ability.StandardValue > 0;   // FF V's spells run code of their own, not the table's steps
#endif
            }
            else e.Strikes = false;
#if FF5_BUILD
            switch (ability.Id)
            {
                case 108: case 114: case 120: e.Heals = true; break;         // Cure, Cura, Curaga
                case 411: e.Heals = e.HealsAsMuchAsCaster = true; break;     // White Wind
                case 115: case 123: e.Cures.Add((int)ConditionType.UnableFight); break;   // Raise, Arise
            }
#elif FF2_BUILD
            // Esuna from its eighth level on: its own code, everything but KO
            if (ability.SystemId == (int)AbilitySystemType.Recovery && e.Cures.Count == 0 && !e.Heals && RunsOwnCode(ability.BattleFunctionGroupId))
                e.Cures.UnionWith(SmartAutoRules.Ailments);
#endif
            return effects[(ability.Id, false)] = e;
        }

        static Effect EffectOf(Item item)
        {
            if (effects.TryGetValue((item.Id, true), out var known)) return known;
            var e = new Effect { Power = item.StandardValue };
            Aims(e, item.BattleRengeId);
            if (item.SystemId == (int)AbilitySystemType.Recovery) Read(e, item.BattleFunctionGroupId, false);
            e.Strikes = false;
#if FF5_BUILD
            switch (item.Id)
            {
                case 1: e.Heals = e.Fixed = true; e.Power = 50; break;     // Potion
                case 2: e.Heals = e.Fixed = true; e.Power = 500; break;    // Hi-Potion
                case 3: e.Cures.Add((int)ConditionType.UnableFight); break;
            }
#endif
            return effects[(item.Id, true)] = e;
        }

        static void Aims(Effect e, int range)
        {
            // AbilityRangeType: one ally, all allies, one enemy, all enemies, the user, one side (one or all of it),
            // one of a side, a whole side. The rest hit friend and foe or pick for themselves: not for auto-battle.
            e.One = range is 1 or 3 or 6 or 7;
            e.All = range is 2 or 4 or 6 or 8;
        }

        static void Read(Effect e, int groupId, bool all)
        {
            var group = EnemyInfo.Row<FunctionGroup>(groupId);
            if (group == null) return;
            Step(e, all, group.Function1Id, group.Function1Value1, group.Function1Value2, group.Function1Value3);
            Step(e, all, group.Function2Id, group.Function2Value1, group.Function2Value2, group.Function2Value3);
            Step(e, all, group.Function3Id, group.Function3Value1, group.Function3Value2, group.Function3Value3);
        }

        static void Step(Effect e, bool all, int functionId, int a, int b, int c)
        {
            if (functionId <= 0) return;
            switch (EnemyInfo.Row<Function>(functionId)?.TypeId)
            {
                case Recovery:                                       // a: 1 the row's number itself, 2 by the healing formula
                    if (b == HpValue) { e.Heals = true; if (!all) e.Fixed = a == 1; }
                    else if (b is MpValue or ChargesValue) e.RestoresMp = true;
                    break;
                case HealShare:                                      // of what (4: max HP), percent
                    if (b != 4) break;
                    e.Heals = true;
                    if (all) e.ShareAll = c; else e.Share = c;
                    break;
                case RemoveCondition when !all:
                    if (EnemyInfo.Row<Condition>(a) is { } condition) e.Cures.Add(condition.ConditionType);
                    break;
                case RemoveConditions when !all:
                    foreach (int id in ConditionsOf(a))
                        if (EnemyInfo.Row<Condition>(id) is { } one) e.Cures.Add(one.ConditionType);
                    break;
                case MagicDamage:
                    if (a != 2) e.Strikes = true;                    // 2: their MP
                    break;
                case ByRange:                                        // one target: a's steps, all: b's
                    Read(e, a, false);
                    Read(e, b, true);
                    break;
            }
        }

#if FF2_BUILD
        static bool RunsOwnCode(int groupId)
        {
            var group = EnemyInfo.Row<FunctionGroup>(groupId);
            return group != null && EnemyInfo.Row<Function>(group.Function1Id)?.TypeId == OwnCode;
        }
#endif

        static List<int> ConditionsOf(int groupId)
        {
            if (conditionGroups == null)
            {
                conditionGroups = new Dictionary<int, List<int>>();
                var rows = MasterManager.Instance?.GetList<ConditionGroup>();
                if (rows != null)
                    foreach (var row in rows.Values)
                    {
                        if (!conditionGroups.TryGetValue(row.GroupId, out var ids)) conditionGroups[row.GroupId] = ids = new List<int>();
                        ids.Add(row.ConditionId);
                    }
            }
            return conditionGroups.TryGetValue(groupId, out var found) ? found : new List<int>();
        }

        static int[] ElementsOf(int attribute, int group)
        {
            if (attribute > 0) return new[] { attribute };
            if (group <= 0) return Array.Empty<int>();
            var elements = new List<int>();
            var rows = MasterManager.Instance?.GetList<AttributeGroup>();
            if (rows != null)
                foreach (var row in rows.Values)
                    if (row.GroupId == group && row.AttributeId > 0) elements.Add(row.AttributeId);
            return elements.ToArray();
        }

        // ---- a spell or item as the rules see it --------------------------------------------------------------------

        static SmartOption Describe(SmartSettings rules, BattlePlayerData who, OwnedCharacterData character, Way way)
        {
            var e = way.Effect;
            var parameter = who.BattleUnitDataInfo.Parameter;
            var option = new SmartOption
            {
                Item = way.Item != null,
                One = e.One,
                All = e.All,
                ManyShare = e.One && e.All,
                Revives = e.Revives,
                Cures = e.Cures,
                Elements = e.Strikes ? e.Elements : Array.Empty<int>(),
                Power = e.Strikes ? e.Power : 0,
            };
            if (e.Heals && !e.Revives && !e.RestoresMp) (option.Heal, option.HealAll) = Gives(who, e);
            if (way.Item != null)
            {
                // the weaker potion first; of two cures the one that does less
                option.Cost = e.Heals ? e.Fixed ? e.Power : 9999 : e.Cures.Count;
                return option;
            }
            var ability = way.Ability;
            option.IgnoresReflect = ability.InvalidReflection != 0;
            option.Cost = ability.UseValue * 10 + ability.AbilityLv;   // where every spell takes one charge, its level
            option.LowMp = Low(rules, character, parameter, way.Command, ability);
#if FF2_BUILD
            option.Power *= Math.Max(1, ability.UseValue);             // a spell's levels all have the same strength row
#endif
            return option;
        }

        // ---- how much a heal gives ----------------------------------------------------------------------------------

        // HP per point of a spell's strength, by caster, as last seen in this battle or before (one target, all)
        static readonly Dictionary<(int Character, bool All), double> seen = new Dictionary<(int, bool), double>();

        static (int One, int All) Gives(BattlePlayerData who, Effect e)
        {
            const int Full = 9999;
            int one, all;
            if (e.HealsAsMuchAsCaster) one = all = who.BattleUnitDataInfo.Parameter.CurrentHP;
            else if (e.Fixed || e.Share > 0) { one = e.Share > 0 ? Full : e.Power; all = one; }
            else
            {
                one = (int)(e.Power * Rate(who, false));
                all = (int)(e.Power * Rate(who, true) * (e.One ? 1 : 2));   // the rate for all is measured halved
            }
            if (e.ShareAll > 0) all = Full;
            else if (e.Share > 0 && e.All) all = (int)(e.Power * Rate(who, true));
            return (e.One ? Math.Max(1, one) : 0, e.All ? Math.Max(1, all) : 0);
        }

        static double Rate(BattlePlayerData who, bool all)
        {
            int id = who.ownedCharacterData?.Id ?? 0;
            if (seen.TryGetValue((id, all), out double rate)) return rate;
            if (seen.TryGetValue((id, !all), out rate)) return all ? rate / 2 : rate * 2;
            rate = Guess(who.BattleUnitDataInfo.Parameter);
            return all ? rate / 2 : rate;
        }

        // before the first heal has been seen: near enough to pick between Cure and Curaga
        static double Guess(CharacterParameterBase p) => Game.Current switch
        {
            PrGame.FF1 => 1.5,
            PrGame.FF2 => 2,
            PrGame.FF3 => 2 + p.ConfirmedLevel() * p.ConfirmedSpirit() / 100.0,
            PrGame.FF4 => (p.ConfirmedLevel() + p.ConfirmedSpirit()) / 2.0,
            PrGame.FF5 => 4 + p.ConfirmedLevel() * p.ConfirmedMagic() / 256.0,
            _ => 4 + p.ConfirmedLevel() * p.ConfirmedMagic() / 32.0,
        };

        // A heal landed: what it gave corrects the guess; one that hurt is not repeated on them
        static void Popup(DamagePopup popup)
        {
            if (popup.IsMiss || popup.Value <= 0 || popup.Kind != DamagePopupKind.HpOrUnknown) return;
            var act = BattleActionEvents.SourceOf(popup);
            var who = act?.AttackUnitData?.TryCast<BattlePlayerData>();
            var target = popup.Target;
            if (who?.ownedCharacterData == null || target?.TryCast<BattlePlayerData>() == null) return;
            var abilities = act.abilityList;
            if (abilities == null || abilities.Count != 1 || abilities[0] == null) return;
            var e = EffectOf(abilities[0]);
            if (!e.Heals || e.Revives) return;
            if (!popup.IsRecovery) { hurtByHealing.Add(target.Pointer); return; }
            if (e.Fixed || e.Share > 0 || e.HealsAsMuchAsCaster || e.Power <= 0) return;
            bool all = act.TargetUnitDatas != null && act.TargetUnitDatas.Count() > 1;
            double rate = popup.Value / (double)e.Power / (all && !e.One ? 2 : 1);
            var key = (who.ownedCharacterData.Id, all);
            seen[key] = seen.TryGetValue(key, out double before) ? (before + rate) / 2 : rate;
        }
    }
}
