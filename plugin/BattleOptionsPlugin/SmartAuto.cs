using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Last.Battle;
using Last.Data;
using Last.Data.Master;
using Last.Data.User;
using Last.Defaine.Master;
using Last.Management;
using Last.Systems;
using PrKit;
using ConditionType = Last.Defaine.ConditionType;

namespace BattleOptions
{
    // Smart Auto-Battle (Config > Extra Options > Battle; nothing set at first): simple rules for each character while the
    // game's auto-battle runs. The rules are in SmartAutoRules.cs, the menu pages in SmartAutoMenu.cs; here is what
    // reads the battle for them and turns their choice into the character's act.
    //
    // The game (the same code in all six; docs of the find-out: ActSelectAuto decompiled for FF IV and VI, its calls read in
    // the others): on a character's turn in auto-battle ActSelectAuto.CreateActDataAuto() repeats the acts in the
    // character's CommandHistoryData ("the last command"), or strikes at a random enemy when there are none or they
    // can't be used. The prefix here answers first: a rule that applies hands its own act on (ActSelect.SetActData, what the
    // game does with its own), and none applying leaves everything to the game.
    //  * Every act a party member gets is written down as their last command (BattleProgress.SetHistoryActData), which
    //    auto-battle repeats: a rule's act is kept out, so it goes on with what the player last chose.
    //  * Keep MP has the game choose its own Fight: for that one call the history is empty.
    //  * What a chosen act will do for an ally counts until it has run (Promise), so two healers don't pick the same one.
    sealed partial class SmartAuto : Feature
    {
        internal static bool Offered => hooked;
        static bool hooked;

        public override void Apply(Harmony harmony)
        {
            var choose = AccessTools.DeclaredMethod(typeof(ActSelectAuto), "CreateActDataAuto", Type.EmptyTypes);
            var remember = AccessTools.DeclaredMethod(typeof(BattleProgress), "SetHistoryActData", new[] { typeof(BattleActData) });
            // the history first: without it a rule's act would become the player's last command
            hooked = Hooks.Patch(harmony, remember, typeof(SmartAuto), prefix: nameof(Remember_Prefix)) &&
                     Hooks.Patch(harmony, choose, typeof(SmartAuto), prefix: nameof(Choose_Prefix), postfix: nameof(Choose_Postfix));
            if (!hooked) { Kit.Warn("[smart auto] not offered: the game's auto-battle could not be hooked"); return; }
            BattleActionEvents.Observe(harmony, ActStarted, null);
            DamagePopups.Observe(harmony, Popup);
            BattleLifecycle.Entered += _ => BattleChanged();
            BattleLifecycle.Exited += _ => BattleChanged();
        }

        // ---- what has been chosen but not done yet -------------------------------------------------------------------

        sealed class Promise
        {
            public BattleUnitData Caster;
            public IntPtr[] Targets;
            public bool Revive, Started;
            public int Heal, Item;                 // HP for each target; the item it takes
            public HashSet<int> Cures = new HashSet<int>();
        }

        static readonly List<Promise> promises = new List<Promise>();
        // by unit: the act a rule gave them that the game has not written down yet (null: the Fight Keep MP asked for)
        static readonly Dictionary<IntPtr, BattleActData> ours = new Dictionary<IntPtr, BattleActData>();
        static readonly Dictionary<(IntPtr Unit, int What), int> tries = new Dictionary<(IntPtr, int), int>();
        static readonly HashSet<IntPtr> hurtByHealing = new HashSet<IntPtr>();
        static readonly Dictionary<(int Id, bool Item), Effect> effects = new Dictionary<(int, bool), Effect>();
        const int MostTries = 3, ReviveTry = -1;

        internal static readonly List<string> Log = new List<string>();   // this battle's choices (test)

        static void BattleChanged()
        {
            promises.Clear();
            ours.Clear();
            tries.Clear();
            hurtByHealing.Clear();
            effects.Clear();      // the tables may be another mod's or seed's after a reload
            Log.Clear();
        }

        // An act begins: what the one before it promised has arrived by now
        static void ActStarted(BattleActData act)
        {
            promises.RemoveAll(p => p.Started);
            var who = act?.AttackUnitData;
            if (who == null) return;
            foreach (var p in promises) if (p.Caster.Pointer == who.Pointer) p.Started = true;
        }

        // ---- the hooks ----------------------------------------------------------------------------------------------

        public struct Swapped
        {
            public CommandHistoryData History;
            public Il2CppSystem.Collections.Generic.List<BattleActData> Acts;
#if FF5_BUILD
            public Il2CppSystem.Collections.Generic.List<BattleActData> Second;   // X-Magic's
#endif
        }

        public static bool Choose_Prefix(ActSelectAuto __instance, out Swapped __state)
        {
            __state = default;
            try
            {
                var who = __instance?.BattleUnitData?.TryCast<BattlePlayerData>();
                var character = who?.ownedCharacterData;
                if (character == null) return true;
                ours.Remove(who.Pointer);
                promises.RemoveAll(p => p.Caster.Pointer == who.Pointer);
                if (!Settings.SmartAuto.Value) return true;   // switched off: the game's own for everyone
                var rules = Rules(character);
                if (!rules.Any) return true;
                if (Decide(rules, who, character) is { } act)
                {
                    ours[who.Pointer] = act;
                    __instance.SetActData(act);
                    return false;
                }
                if (rules.KeepMp > 0 && RepeatsAttackMagic(rules, who, character)) __state = ForgetForNow(who, character);
            }
            catch (Exception e) { Hooks.WarnOnce("smart auto-battle", e); }
            return true;
        }

        public static void Choose_Postfix(Swapped __state)
        {
            if (__state.History == null) return;
            __state.History.ActDataList = __state.Acts;
#if FF5_BUILD
            __state.History.dualcastActDataList = __state.Second;
#endif
        }

        static Swapped ForgetForNow(BattlePlayerData who, OwnedCharacterData character)
        {
            var history = character.CommandHistoryData;
            var kept = new Swapped { History = history, Acts = history.ActDataList };
#if FF5_BUILD
            kept.Second = history.dualcastActDataList;
            history.dualcastActDataList = new Il2CppSystem.Collections.Generic.List<BattleActData>();
#endif
            history.ActDataList = new Il2CppSystem.Collections.Generic.List<BattleActData>();
            ours[who.Pointer] = null;
            Note(who, SmartRule.KeepMp, "Fight");
            return kept;
        }

        public static bool Remember_Prefix(BattleActData __0)
        {
            try
            {
                var who = __0?.AttackUnitData;
                if (who == null || !ours.TryGetValue(who.Pointer, out var act)) return true;
                ours.Remove(who.Pointer);
                return act == null ? CostsMagic(__0) : act.Pointer != __0.Pointer;   // another act: the player's own
            }
            catch (Exception e) { Hooks.WarnOnce("smart auto-battle history", e); return true; }
        }

        // ---- reading the battle -------------------------------------------------------------------------------------

        static HashSet<int> Conditions(BattleUnitData unit)
        {
            var all = OwnConditions(unit);
#if FF6_BUILD
            var confirmed = unit?.BattleUnitDataInfo?.GetConfirmedConditionType();   // the gear's too
            if (confirmed != null) foreach (var c in confirmed) all.Add((int)c);
#endif
            return all;
        }

        // without what the gear gives: that no spell cures
        static HashSet<int> OwnConditions(BattleUnitData unit)
        {
            var own = new HashSet<int>();
            var list = unit?.BattleUnitDataInfo?.Parameter?.CurrentConditionList;
            if (list != null) foreach (var c in list) if (c != null) own.Add(c.ConditionType);
            return own;
        }

        static bool Has(HashSet<int> conditions, ConditionType type) => conditions.Contains((int)type);

        static List<SmartAlly> Allies(List<BattleUnitData> units)
        {
            var allies = new List<SmartAlly>();
            foreach (var unit in units)
            {
                var p = unit.BattleUnitDataInfo?.Parameter;
                var ally = new SmartAlly { Reachable = false };
                allies.Add(ally);
                if (p == null) continue;
                var own = OwnConditions(unit);
                var all = Conditions(unit);
                ally.Hp = p.CurrentHP;
                ally.MaxHp = p.ConfirmedMaxHp();
                ally.Down = Has(all, ConditionType.UnableFight) || ally.Hp <= 0;
                ally.Reachable = !Away.Any(all.Contains);
                ally.Reflects = Has(all, ConditionType.Reflex);
                ally.NoHeal = Has(all, ConditionType.Zombie) || Has(all, ConditionType.Mineralization) || hurtByHealing.Contains(unit.Pointer);
                if (!ally.Down) tries.Remove((unit.Pointer, ReviveTry));
                ally.NoRevive = Tried(unit, ReviveTry) >= MostTries;
                foreach (int status in SmartAutoRules.Ailments)
                    if (!own.Contains(status)) tries.Remove((unit.Pointer, status));
                    else if (Tried(unit, status) < MostTries) ally.Statuses.Add(status);
                foreach (var promise in promises)
                {
                    if (!promise.Targets.Contains(unit.Pointer) || Stopped(promise.Caster)) continue;
                    ally.ComingHp += promise.Heal;
                    ally.ComingRevive |= promise.Revive;
                    ally.Statuses.ExceptWith(promise.Cures);
                }
            }
            return allies;
        }

        // jumping, hidden, out of the fight: nothing can be aimed at them
        static readonly int[] Away =
        {
            (int)ConditionType.Jump, (int)ConditionType.Hide, (int)ConditionType.HideDying, (int)ConditionType.Escape,
            (int)ConditionType.NoSelect, 667 /* NotTargeting: not in every game's list */,
        };

        static int Tried(BattleUnitData unit, int what) => tries.TryGetValue((unit.Pointer, what), out int n) ? n : 0;

        // a promise from someone who can't keep it any more
        static bool Stopped(BattleUnitData caster)
        {
            var c = Conditions(caster);
            return Has(c, ConditionType.UnableFight) || Has(c, ConditionType.Mineralization) || Has(c, ConditionType.Sleep) ||
                   Has(c, ConditionType.Paralysis) || Has(c, ConditionType.Confusion) || Has(c, ConditionType.Stop);
        }

        static List<SmartFoe> Foes(List<BattleUnitData> units)
        {
            var foes = new List<SmartFoe>();
            foreach (var unit in units)
            {
                var p = unit.BattleUnitDataInfo?.Parameter;
                var foe = new SmartFoe { Reachable = false };
                foes.Add(foe);
                if (p == null || p.CurrentHP <= 0) continue;
                var all = Conditions(unit);
                foe.Hp = p.CurrentHP;
                foe.Reachable = !Has(all, ConditionType.UnableFight) && !Has(all, ConditionType.Mineralization) && !Away.Any(all.Contains);
                foe.Reflects = Has(all, ConditionType.Reflex);
                var map = p.ConfirmedResistanceAttributeList();
                if (map == null) continue;
                foreach (var kv in map)
                    if (kv.Value is 1 or 401) foe.Weak.Add(kv.Key);
                    else if (kv.Value == 4) foe.Absorbs.Add(kv.Key);
            }
            return foes;
        }

        static List<BattleUnitData> Units(bool enemies)
        {
            var list = new List<BattleUnitData>();
            var battle = BattlePlugManager.Instance();
            if (battle == null) return list;
            if (enemies) { foreach (var u in battle.GetEnemyUnits()) if (u != null) list.Add(u); }
            else foreach (var u in battle.GetPlayerUnits()) if (u != null) list.Add(u);
            return list;
        }

        // ---- the choice ---------------------------------------------------------------------------------------------

        sealed class Way   // how an option is used: beside the rules' SmartOption of the same index
        {
            public Command Command;
            public Ability Ability;
            public OwnedItemData Item;
            public Effect Effect;
        }

        static BattleActData Decide(SmartSettings rules, BattlePlayerData who, OwnedCharacterData character)
        {
#if FF6_BUILD
            if (Has(Conditions(who), ConditionType.Madou)) return null;   // in Magitek armor there are no spells and items
#endif
            List<BattleUnitData> party = Units(enemies: false), enemies = Units(enemies: true);
            var allies = Allies(party);
            var foes = rules.Weakness ? Foes(enemies) : new List<SmartFoe>();
            if (!Wanted(rules, allies, foes)) return null;
            var ways = new List<Way>();
            var options = Options(rules, who, character, ways);
            var choice = SmartAutoRules.Choose(rules, allies, foes, options);
            if (choice == null) return null;

            var way = ways[choice.Option];
            var from = choice.Rule == SmartRule.Weakness ? enemies : party;
            var targets = choice.Targets.Select(i => from[i]).ToList();
            var act = Make(who, way, targets, choice.All, choice.Rule == SmartRule.Weakness);
            if (choice.Rule != SmartRule.Weakness)
            {
                promises.Add(new Promise
                {
                    Caster = who,
                    Targets = targets.Select(t => t.Pointer).ToArray(),
                    Revive = choice.Rule == SmartRule.Revive,
                    Heal = choice.Rule == SmartRule.Heal ? choice.Heal : 0,
                    Cures = choice.All ? new HashSet<int>() : options[choice.Option].Cures,
                    Item = way.Item?.ContentId ?? 0,
                });
                int what = choice.Rule == SmartRule.Revive ? ReviveTry : choice.Status;
                if (choice.Rule != SmartRule.Heal) tries[(targets[0].Pointer, what)] = Tried(targets[0], what) + 1;
            }
            if (TestRun.Running)
                Note(who, choice.Rule, $"{NameOf(way)} on {string.Join(", ", targets.Select(NameOf))}" +
                                       (choice.Rule == SmartRule.Heal ? $" (about {choice.Heal} HP)" : ""));
            return act;
        }

        // Is there anything to do at all? Asked before the spells and the bag are read.
        static bool Wanted(SmartSettings rules, List<SmartAlly> allies, List<SmartFoe> foes)
            => rules.Revive && allies.Any(a => a.Down && a.Reachable) ||
               rules.HealBelow > 0 && allies.Any(a => !a.Down && a.Expected * 100L < (long)rules.HealBelow * a.MaxHp) ||
               rules.Cure && allies.Any(a => a.Statuses.Count > 0) ||
               foes.Any(f => f.Reachable && f.Weak.Count > 0);

        static List<SmartOption> Options(SmartSettings rules, BattlePlayerData who, OwnedCharacterData character, List<Way> ways)
        {
            var options = new List<SmartOption>();
            var commands = character.CommandList;
            if (commands == null) return options;
            var seen = new HashSet<int>();
            foreach (var command in commands)
            {
                if (command == null) continue;
                if (command.ListType == (int)CommandListType.Magic && !Skipped(command))
                {
                    foreach (var ability in SpellsOf(character, command))
                    {
                        var effect = EffectOf(ability);
                        if (!effect.Useful || seen.Contains(ability.Id)) continue;
                        var way = new Way { Command = command, Ability = ability, Effect = effect };
                        if (!CanUse(who, way)) continue;
                        seen.Add(ability.Id);
                        ways.Add(way);
                        options.Add(Describe(rules, who, character, way));
                    }
                }
                else if (rules.Items && command.ListType == (int)CommandListType.Item && command.AbilityId == 0)
                {
                    foreach (var item in Bag())
                    {
                        var effect = EffectOf(item.Item);
                        if (!effect.Useful || seen.Contains(-item.ContentId)) continue;
                        if (item.Count <= promises.Count(p => p.Item == item.ContentId)) continue;
                        var way = new Way { Command = command, Item = item, Effect = effect };
                        if (!CanUse(who, way)) continue;
                        seen.Add(-item.ContentId);
                        ways.Add(way);
                        options.Add(Describe(rules, who, character, way));
                    }
                }
            }
            return options;
        }

        // Spellblade's spells go on the sword, and Dualcast needs two
        static bool Skipped(Command command) =>
#if FF5_BUILD
            command.AbilityGroupId == 4 || command.Id == 77;
#elif FF6_BUILD
            command.Id == 31;
#else
            false;
#endif

        // the list the battle menu shows: this command's spells up to its level, learned ones only
        static IEnumerable<Ability> SpellsOf(OwnedCharacterData character, Command command)
        {
#if FF1_BUILD
            // FF I's menu reads the slots of each spell level (its CreateDataList); the list below is empty there
            var levels = character.OwnedAbilitySlotDataList;
            if (levels == null) yield break;
            foreach (var level in levels)
            {
                if (level?.SlotInfo == null) continue;
                foreach (var slot in level.SlotInfo)
                    if (slot.Value?.Ability != null) yield return slot.Value.Ability;
            }
#else
            var list = AbilityFilter.GetAbilityList(MasterManager.Instance, command, character.OwnedAbilityList, true);
            if (list == null) yield break;
            foreach (var owned in list)
            {
                if (owned?.Ability == null) continue;
#if FF6_BUILD
                if (owned.SkillLevel < 100) continue;   // still being learned
#endif
                yield return owned.Ability;
            }
#endif
        }

        static IEnumerable<OwnedItemData> Bag()
        {
            var owned = UserDataManager.Instance()?.GetOwnedItemsClone();
            if (owned == null) yield break;
            foreach (var item in owned)
                if (item != null && item.Count > 0 && item.Item != null) yield return item;
        }

        // what the game itself asks before a chosen act runs: MP or charges, the statuses that stop it, the item in the bag
        static bool CanUse(BattlePlayerData who, Way way)
        {
            if (way.Ability != null && !BattleUtility.IsSelectableCommand(who.BattleUnitDataInfo.Parameter, way.Ability, way.Command)) return false;
            return BattleUtility.IsPlayAct(Make(who, way, new List<BattleUnitData> { who }, false, false), true);
        }

        static BattleActData Make(BattlePlayerData who, Way way, List<BattleUnitData> targets, bool all, bool foes)
        {
            var units = new Il2CppReferenceArray<BattleUnitData>(targets.Count);
            for (int i = 0; i < targets.Count; i++) units[i] = targets[i];
            var type = foes ? all ? BattleActData.TargetType.AllEnemy : BattleActData.TargetType.SingleEnemy
                            : all ? BattleActData.TargetType.AllMember : BattleActData.TargetType.SingleMember;
            if (way.Item == null)
            {
                var abilities = new Il2CppSystem.Collections.Generic.List<Ability>();
                abilities.Add(way.Ability);
#if FF6_BUILD
                return new BattleActData(who, units, way.Command, abilities, BattleActData.ActType.Normal, type, BattleActData.ArmType.Right, (BattleActData.ActAbilityType)0, 1, false);
#else
                return new BattleActData(who, units, way.Command, abilities, BattleActData.ActType.Normal, type, BattleActData.ArmType.Right);
#endif
            }
            var items = new Il2CppSystem.Collections.Generic.List<OwnedItemData>();
            items.Add(way.Item);
#if FF4_BUILD || FF6_BUILD
            return new BattleActData(who, units, way.Command, null, items, BattleActData.ActType.Normal, type, BattleActData.UseType.Item);
#else
            var act = new BattleActData(who, units, way.Command, items, BattleActData.ActType.Normal, type);
#if FF5_BUILD
            // this constructor adds the Item command's own ability, which does nothing, and the game looks at an act's
            // item only when it has no ability
            act.abilityList?.Clear();
            act.ChangeUseType(BattleActData.UseType.Item);
#endif
            return act;
#endif
        }

        // ---- Keep MP ------------------------------------------------------------------------------------------------

        // the share of MP left, or in FF I and III of the charges of the spell's level
        static bool Low(SmartSettings rules, OwnedCharacterData character, CharacterParameterBase parameter, Command command, Ability ability)
        {
            if (rules.KeepMp <= 0) return false;
            int now = parameter.CurrentMP, most = parameter.ConfirmedMaxMp();
            if (command?.ConsumeType == Charges)
            {
                var charges = parameter.TryCast<PlayerCharacterParameter>() ?? character.Parameter?.TryCast<PlayerCharacterParameter>();
                var left = charges?.CurrentMpCountList;
                if (left == null || !left.TryGetValue(ability.AbilityLv, out now)) return false;
                most = charges.ConfirmedMaxMpCount((AbilityLevelType)ability.AbilityLv);
            }
            return now * 100L < (long)rules.KeepMp * most;
        }

        const int Charges = 2;   // Command.ConsumeType; 1: MP

        static bool CostsMagic(BattleActData act)
        {
            var abilities = act?.abilityList;
            if (abilities == null) return false;
            foreach (var a in abilities)
                if (a != null && a.UseValue > 0 && a.SystemId == (int)AbilitySystemType.Attack && act.Command != null && act.Command.ConsumeType > 0) return true;
            return false;
        }

        static bool RepeatsAttackMagic(SmartSettings rules, BattlePlayerData who, OwnedCharacterData character)
        {
            var acts = character.CommandHistoryData?.ActDataList;
            if (acts == null) return false;
            foreach (var act in acts)
            {
                if (!CostsMagic(act)) continue;
                foreach (var ability in act.abilityList)
                    if (ability != null && ability.UseValue > 0 && Low(rules, character, who.BattleUnitDataInfo.Parameter, act.Command, ability)) return true;
            }
            return false;
        }

        // ---- test ---------------------------------------------------------------------------------------------------

        static string NameOf(Way way)
        {
            var content = way.Item != null ? way.Item.ContentId : 0;
            if (way.Item != null) return way.Item.Name ?? "item " + content;
            foreach (var kv in Master.All<Content>() ?? new Il2CppSystem.Collections.Generic.Dictionary<int, Content>())
                if (kv.Value.TypeId == 4 /* an ability */ && kv.Value.TypeValue == way.Ability.Id)
                    return GameText.Get(kv.Value.MesIdName) ?? "ability " + way.Ability.Id;
            return "ability " + way.Ability.Id;
        }

        static string NameOf(BattleUnitData unit) => unit?.TryCast<BattlePlayerData>()?.ownedCharacterData?.Name
            ?? "enemy " + Units(enemies: true).FindIndex(u => u.Pointer == unit?.Pointer);

        static void Note(BattleUnitData who, SmartRule rule, string what)
        {
            if (!TestRun.Running) return;
            string line = $"{NameOf(who)}: {rule}: {what}";
            Log.Add(line);
            Kit.Info("[smart auto] " + line);
        }
    }
}
