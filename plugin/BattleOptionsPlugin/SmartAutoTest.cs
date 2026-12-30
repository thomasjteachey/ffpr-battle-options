using System;
using System.Collections.Generic;
using System.Linq;
using Last.Battle;
using Last.Data;
using Last.Data.Master;
using Last.Data.User;
using Last.Management;
using PrKit;

namespace BattleOptions
{
    // "bo smartauto ..." for test runs, the same in all six games (FF I-III have no `units`, `unithp` or `cond`):
    //   (nothing)                        the party's rules and this battle's choices
    //   set <p0..p4> <rules|off>         a member's rules, as the config file writes them ("set p1 revive heal=40")
    //   log | clear                      this battle's choices
    //   units                            every fighter: HP, MP or charges, statuses, their last command
    //   hp <unit> <hp|n%> [mp]           a fighter's HP and MP now (their most as well, when it is less)
    //   down <unit>                      knocked out
    //   calm                             every enemy's strength to nothing, so the party stays as it was set up
    //   charges <unit> <level> <n>       FF I and III: a spell level's charges left
    //   cond <unit> <+|-ConditionType>   a status put on or taken off
    //   learn <unit> <command> <ability>...   a command and spells
    //   bag <item id> <count>            that many of an item in the bag (0: none)
    //   last <unit> <command> <ability|0> <unit>   what the player chose for them last
    //   sees <unit>                      what the rules would pick from: the spells and items they can use now
    //   weak <enemy> <element> [value]   an enemy's weakness (1; 4: absorbs)
    sealed partial class SmartAuto
    {
        internal static string Test(string[] a)
        {
            string what = a.Length > 1 ? a[1] : "";
            if (what == "log") return Log.Count == 0 ? "smart auto: no choices" : string.Join(" | ", Log.Skip(Math.Max(0, Log.Count - 12)));
            if (what == "clear") { Log.Clear(); return "smart auto: log cleared"; }
            if (what == "units") return DescribeUnits();
            if (what == "calm")
            {
                foreach (var enemy in Units(enemies: true))
                    if (enemy.BattleUnitDataInfo?.Parameter is { } weak)
                        weak.BasePower = weak.BaseAttack = weak.BaseMagic = weak.BaseIntelligence = weak.BaseAccuracyCount = weak.BaseLevel = 1;
                return "smart auto: enemies calmed";
            }
            if (what == "bag" && a.Length > 3) return Hold(int.Parse(a[2]), int.Parse(a[3]));
            if (what == "set" && a.Length > 3 && PlaceOf(a[2]) is { } member)
            {
                string rules = string.Join(" ", a.Skip(3));
                Change(member, s => { });   // (binds it)
                Settings.Set(byCharacter[NumberOf(member)].Entry, rules == "off" ? "" : SmartSettings.Parse(rules).ToString());
                return $"smart auto: {member.Name} (character {NumberOf(member)}): '{Rules(member)}'";
            }
            if (what == "learn" && a.Length > 3 && PlaceOf(a[2]) is { } pupil) return Teach(pupil, a.Skip(3).Select(int.Parse).ToArray());
            if (what == "")
                return $"smart auto: {(Offered ? "offered" : "NOT offered")}; " +
                       string.Join("; ", Party().Select((m, i) => $"p{i} {m.Name} ({NumberOf(m)}) '{Rules(m)}'")) + $"; {Log.Count} choices, {promises.Count} promised";

            var unit = a.Length > 2 ? UnitOf(a[2]) : null;
            var p = unit?.BattleUnitDataInfo?.Parameter;
            if (p == null) return "error: smartauto " + what + ": no such fighter (or not in battle)";
            int Number(int at) => int.Parse(a[at]);
            switch (what)
            {
                case "hp":
                    int hp = a[3].EndsWith("%") ? Math.Max(1, p.ConfirmedMaxHp() * int.Parse(a[3].TrimEnd('%')) / 100) : Number(3);
                    if (hp > p.ConfirmedMaxHp()) p.BaseMaxHp += hp - p.ConfirmedMaxHp();
                    p.CurrentHP = hp;
                    if (a.Length > 4 && int.TryParse(a[4], out int mp)) { if (mp > p.ConfirmedMaxMp()) p.BaseMaxMp += mp - p.ConfirmedMaxMp(); p.CurrentMP = mp; }
                    return DescribeUnit(a[2], unit);
                case "down":
                    p.CurrentHP = 0;
                    BattlePlugManager.Instance().BattleConditionController.InterruptAddCondition(unit, Last.Defaine.ConditionType.UnableFight);
                    return DescribeUnit(a[2], unit);
                case "charges":
                    var own = p.TryCast<PlayerCharacterParameter>();
                    if (own?.CurrentMpCountList == null) return "error: no charges";
                    own.CurrentMpCountList[Number(3)] = Number(4);
                    if (own.BaseMaxMpCountList != null && own.ConfirmedMaxMpCount((Last.Defaine.Master.AbilityLevelType)Number(3)) < Number(4)) own.BaseMaxMpCountList[Number(3)] = Number(4);
                    return DescribeUnit(a[2], unit);
                case "cond":
                    var conditions = BattlePlugManager.Instance().BattleConditionController;
                    int type = Math.Abs(Number(3));
                    if (a[3][0] == '-') conditions.InterruptRemoveCondition(unit, (Last.Defaine.ConditionType)type);
                    else conditions.InterruptAddCondition(unit, (Last.Defaine.ConditionType)type);
                    return DescribeUnit(a[2], unit);
                case "weak":
                    p.BaseResistanceAttributeList[Number(3)] = a.Length > 4 ? Number(4) : 1;
                    return DescribeUnit(a[2], unit);
                case "last":
                    var who = unit.TryCast<BattlePlayerData>();
                    var target = UnitOf(a[5]);
                    if (who == null || target == null) return "error: smartauto last <member> <command> <ability|0> <unit>";
                    var command = EnemyInfo.Row<Command>(Number(3));
                    var ability = EnemyInfo.Row<Ability>(Number(4) > 0 ? Number(4) : command.AbilityId);
                    var act = Make(who, new Way { Command = command, Ability = ability }, new List<BattleUnitData> { target }, false, a[5][0] == 'e');
                    var acts = new Il2CppSystem.Collections.Generic.List<BattleActData>();
                    acts.Add(act);
                    who.ownedCharacterData.CommandHistoryData.ActDataList = acts;
                    return DescribeUnit(a[2], unit);
                case "sees":
                    var caster = unit.TryCast<BattlePlayerData>();
                    if (caster == null) return "error: not a party member";
                    var ways = new List<Way>();
                    var rules = SmartSettings.Parse("items " + Rules(caster.ownedCharacterData));
                    var options = Options(rules, caster, caster.ownedCharacterData, ways);
                    return $"{NameOf(caster)} can use {options.Count}: " + string.Join("; ", options.Select((o, i) => $"{NameOf(ways[i])}{(o.Item ? " (item)" : "")} cost {o.Cost}" +
                        $"{(o.One ? " one" : "")}{(o.All ? " all" : "")}{(o.Revives ? " revives" : "")}{(o.Heal + o.HealAll > 0 ? $" heals {o.Heal}/{o.HealAll}" : "")}" +
                        $"{(o.Cures.Count > 0 ? " cures " + string.Join(",", o.Cures) : "")}{(o.Power > 0 ? $" power {o.Power} element {string.Join(",", o.Elements)}" : "")}{(o.LowMp ? " low" : "")}"));
            }
            return "error: smartauto [set|log|clear|units|hp|down|calm|charges|cond|learn|bag|last|sees|weak]";
        }

        static BattleUnitData UnitOf(string name)
        {
            if (name.Length < 2 || !int.TryParse(name.Substring(1), out int i)) return null;
            var units = Units(name[0] == 'e');
            return i >= 0 && i < units.Count ? units[i] : null;
        }

        static OwnedCharacterData PlaceOf(string name) => name.Length > 1 && int.TryParse(name.Substring(1), out int i) ? Member(i) : null;

        static string Teach(OwnedCharacterData who, int[] ids)
        {
            var client = new OwnedCharacterClient();
            if (!who.CommandList.ToArray().Any(c => c?.Id == ids[0])) client.AddCommand(who.Id, ids[0]);
            foreach (int id in ids.Skip(1))
            {
                if (!who.OwnedAbilityList.ToArray().Any(o => o?.Ability?.Id == id)) client.AddAbility(who.Id, id);
#if FF6_BUILD
                foreach (var owned in who.OwnedAbilityList) if (owned?.Ability?.Id == id) owned.SkillLevel = 100;
#endif
            }
            return $"{who.Name}: commands [{string.Join(" ", who.CommandList.ToArray().Where(c => c != null).Select(c => c.Id))}], spells [{string.Join(" ", who.OwnedAbilityList.ToArray().Where(o => o?.Ability != null).Select(o => o.Ability.Id))}]";
        }

        static string Hold(int item, int count)
        {
            foreach (var content in MasterManager.Instance.GetList<Content>().Values)
            {
                if (content == null || content.TypeId != 1 || content.TypeValue != item) continue;
                int now = UserDataManager.Instance().SearchOwnedItem(content.Id)?.Count ?? 0;
                if (count > now) new OwnedItemClient().AddOwnedItem(content.Id, count - now);
                else if (count < now) new OwnedItemClient().RemoveOwnedItem(content.Id, now - count);
                return $"bag: {UserDataManager.Instance().SearchOwnedItem(content.Id)?.Count ?? 0} of item {item}";
            }
            return $"error: no item {item}";
        }

        static string DescribeUnits()
        {
            var party = Units(enemies: false);
            if (party.Count == 0) return "error: not in battle";
            return string.Join(" | ", party.Select((u, i) => DescribeUnit("p" + i, u)).Concat(Units(enemies: true).Select((u, i) => DescribeUnit("e" + i, u))));
        }

        static string DescribeUnit(string tag, BattleUnitData unit)
        {
            var p = unit.BattleUnitDataInfo.Parameter;
            string text = $"{tag} {NameOf(unit)} HP {p.CurrentHP}/{p.ConfirmedMaxHp()} MP {p.CurrentMP}/{p.ConfirmedMaxMp()} [{string.Join(" ", OwnConditions(unit))}]";
            var who = unit.TryCast<BattlePlayerData>();
            if (who == null)
            {
                var elements = new List<string>();
                var map = p.ConfirmedResistanceAttributeList();
                if (map != null) foreach (var kv in map) elements.Add($"{kv.Key}={kv.Value}");
                return text + " elements " + string.Join(",", elements);
            }
            var acts = who.ownedCharacterData?.CommandHistoryData?.ActDataList;
            var last = new List<string>();
            if (acts != null)
                foreach (var act in acts)
                    last.Add($"{act.Command?.Id ?? 0}/{(act.abilityList != null && act.abilityList.Count > 0 ? act.abilityList[0]?.Id ?? 0 : 0)}");
            return $"{text} last {(last.Count == 0 ? "none" : string.Join("+", last))}";
        }
    }
}
