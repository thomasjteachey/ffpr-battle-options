using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using Last.Data.Master;
using Last.Data.User;
using Last.Management;
using Last.Systems;
using PrKit;

namespace BattleOptions
{
    // Test commands for Limits and Battle Rewards (test runs only):
    //   bo limits                       the limits now and the party's HP and MP
    //   bo limits hp|mp N               every member's own maximum is N (as if gained), and current HP/MP full
    //   bo limits now HP MP             every member's current HP and MP
    //   bo limits stats N               the games' caps on attack and magic power go to N, and the party's attack and strength with them
    //   bo limits power ABILITY N       that ability's own strength is N, so that a calculator can pass its limit
    //   bo limits fields [N]            every number of N (4) digits or more on the screen, and whether it fits its field
    //   bo limits foes [HP]             the enemies' HP, or every enemy has that much
    //   bo limits cast SLOT ABILITY T   in battle, a party member's act with that ability on T (e0.. p0.. alle allp), at once
    //   bo rewards EXP [POINTS]         a won battle's result for this party, through the game's own builder
    //   bo rewards ko SLOT              that member is KO'd
    //   bo set damagecap|healingcap|hpcap|mpcap|splitexp|splitpoints|fallen|bench on|off, bo set levelup none|full|percentage
    static class LimitTests
    {
        internal static string Set(string name, string value)
        {
            if (name == "levelup")
            {
                int pick = Array.FindIndex(Words.LevelUpRecoveryChoices, c => c.Equals(value, StringComparison.OrdinalIgnoreCase));
                if (pick < 0) return "levelup: " + string.Join(", ", Words.LevelUpRecoveryChoices);
                Settings.Set<int>(Settings.LevelUpRecovery, pick);
                return BattleRewards.Describe();
            }
            ConfigEntry<bool> entry;
            switch (name)
            {
                case "damagecap": entry = Settings.DamageCap; break;
                case "healingcap": entry = Settings.HealingCap; break;
                case "hpcap": entry = Settings.MaxHpCap; break;
                case "mpcap": entry = Settings.MaxMpCap; break;
                case "splitexp": entry = Settings.SplitExp; break;
                case "splitpoints": entry = Settings.SplitPoints; break;
                case "fallen": entry = Settings.FallenEarn; break;
                case "bench": entry = Settings.BenchEarns; break;
                default: return null;
            }
            if (entry == null) return $"{name}: this game has no such option";
            Settings.Set(entry, value == "on");
            Limits.Refresh();
            return $"{entry.Definition.Key} {(entry.Value ? "on" : "off")}; {(name.EndsWith("cap") ? Limits.Describe() : BattleRewards.Describe())}";
        }

        internal static string Run(string[] a)
        {
            if (!TestRun.Running) return "error: test runs only";
            if (a[0] == "rewards") return Rewards(a);
            if (a.Length >= 5 && a[1] == "cast" && int.TryParse(a[2], out int caster) && int.TryParse(a[3], out int ability)) return Cast(caster, ability, a[4]);
            if (a.Length >= 2 && a[1] == "fields") return "limits fields: " + WideNumbers.Measure(a.Length > 2 && int.TryParse(a[2], out int least) ? least : 4);
            if (a.Length == 2 && a[1] == "foes") return "limits foes: " + Foes();
            if (a.Length >= 4 && a[1] == "power" && int.TryParse(a[2], out int id) && int.TryParse(a[3], out int power))
            {
                var strong = MasterManager.Instance?.GetData<Ability>(id);
                if (strong == null) return $"error: no ability {id}";
                int was = strong.StandardValue;
                strong.StandardValue = power;
                if (Game.Current == PrGame.FF5) strong.DataB = power;
                return $"limits power: ability {id} {was}->{strong.StandardValue}, type {strong.TypeId}";
            }
            if (a.Length >= 3 && int.TryParse(a[2], out int n))
            {
                switch (a[1])
                {
                    case "hp" or "mp":
                        foreach (var c in Party())
                        {
                            var p = c.Parameter;
                            if (a[1] == "hp") { p.AddtionalMaxHp = n - p.BaseMaxHp; p.CurrentHP = p.ConfirmedMaxHp(); }
                            else { p.AddtionalMaxMp = n - p.BaseMaxMp; p.CurrentMP = p.ConfirmedMaxMp(); }
                            new OwnedCharacterClient().SetOwnedCharacter(c);
                        }
                        break;
                    case "now":
                        foreach (var c in Party())
                        {
                            c.Parameter.CurrentHP = n;
                            if (a.Length > 3 && int.TryParse(a[3], out int mp)) c.Parameter.CurrentMP = mp;
                            new OwnedCharacterClient().SetOwnedCharacter(c);
                        }
                        break;
                    case "foes":
                        var foes = Last.Battle.BattlePlugManager.Instance()?.GetEnemyUnits();
                        if (foes == null) return "error: no battle";
                        foreach (var foe in foes)
                            if (foe?.BattleUnitDataInfo?.Parameter is { CurrentHP: > 0 } e) { e.BaseMaxHp = n; e.CurrentHP = n; }
                        return "limits foes: " + Foes();
                    case "stats":
                        var raised = new List<string>();
                        foreach (var key in new[] { "MAX_ATTACK", "MAX_STRNGTH", "MAX_MAGIC", "MAX_INTELIGENCE", "MAX_SPRIT", "MAX_ACCURACY_TIMES" })
                            if (GameConstantIntUtility.IsConstains(key) && GameConstantIntUtility.GetGameConstantInt(key) is { } row)
                            {
                                raised.Add($"{key} {row.Value1}->{n}");
                                row.Value1 = n;
                            }
                        foreach (var c in Party())
                        {
                            c.Parameter.AddtionalAttack = n;
                            c.Parameter.AddtionalPower = n;
                            new OwnedCharacterClient().SetOwnedCharacter(c);
                        }
                        return "limits stats: " + string.Join(", ", raised) + "; attack " + string.Join(", ", Party().Select(c => c.Parameter.ConfirmedAttack()));
                    default: return "error: limits [hp N | mp N | now HP MP | foes HP | stats N | cast SLOT ABILITY TARGET]";
                }
            }
            return Limits.Describe() + "; party " + string.Join("; ", Party().Select(Line));
        }

        static string Foes()
        {
            var battle = Last.Battle.BattlePlugManager.Instance();
            if (battle?.GetEnemyUnits() is not { } foes || !battle.IsBattle()) return "no battle";
            return string.Join(", ", foes.Select(f => f?.BattleUnitDataInfo?.Parameter is { } e ? $"{e.CurrentHP}/{e.ConfirmedMaxHp()}" : "none")) + "; party in battle " +
                string.Join(", ", InBattle(battle).Select(u => u?.BattleUnitDataInfo?.Parameter is { } e ? $"{e.CurrentHP}/{e.ConfirmedMaxHp()}" : "none"));
        }

        static List<Last.Battle.BattleUnitData> InBattle(Last.Battle.BattlePlugManager battle)
        {
            var list = new List<Last.Battle.BattleUnitData>();
            var players = battle.GetPlayerUnits();
            for (int i = 0; players != null && i < players.Count; i++) list.Add(players[i]);
            return list;
        }

        static string Cast(int slot, int ability, string at)
        {
            var battle = Last.Battle.BattlePlugManager.Instance();
            var players = battle?.GetPlayerUnits();
            var foes = battle?.GetEnemyUnits();
            if (players == null || foes == null || !battle.IsBattle()) return "error: no battle";
            var targets = new List<Last.Battle.BattleUnitData>();
            bool own = at.StartsWith("p") || at == "allp";
            for (int i = 0; own && i < players.Count; i++) if (at == "allp" || at == "p" + i) targets.Add(players[i]);
            for (int i = 0; !own && i < foes.Length; i++) if (at == "alle" || at == "e" + i) targets.Add(foes[i]);
            var spell = MasterManager.Instance?.GetData<Ability>(ability);
            if (slot < 0 || slot >= players.Count || targets.Count == 0 || spell == null) return $"error: no slot {slot}, target {at} or ability {ability}";
            var command = MasterManager.Instance.GetList<Command>();
            Command magic = null;
            foreach (var row in command) if (row.Value != null && row.Value.AbilityId == 0 && row.Value.Id > 2 && (magic == null || row.Value.Id < magic.Id)) magic = row.Value;
            var array = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Last.Battle.BattleUnitData>(targets.Count);
            for (int i = 0; i < targets.Count; i++) array[i] = targets[i];
            var spells = new Il2CppSystem.Collections.Generic.List<Ability>();
            spells.Add(spell);
            var kind = targets.Count > 1 ? (own ? Last.Battle.BattleActData.TargetType.AllMember : Last.Battle.BattleActData.TargetType.AllEnemy)
                : own ? Last.Battle.BattleActData.TargetType.SingleMember : Last.Battle.BattleActData.TargetType.SingleEnemy;
            var act = new Last.Battle.BattleActData(players[slot], array, magic, spells, Last.Battle.BattleActData.ActType.Interrupt, kind);
            Limits.CountNumbersAgain();
            battle.BattleActExection.SetBattleActData(act);
            return $"limits cast: {players[slot].ownedCharacterData?.Name} ability {ability} (command {magic?.Id}) on {at}";
        }

        static string Rewards(string[] a)
        {
            if (a.Length >= 3 && a[1] == "ko" && int.TryParse(a[2], out int slot))
            {
                var party = Party();
                if (slot < 0 || slot >= party.Count) return $"error: no party slot {slot}";
                Last.Interpreter.Instructions.External.Character.AddCondition(party[slot].Id, (int)Last.Defaine.ConditionType.UnableFight);
                return "rewards ko: " + string.Join("; ", Party().Select(Line));
            }
            if (a.Length < 2 || !int.TryParse(a[1], out int exp)) return BattleRewards.Describe();
            int points = a.Length > 2 && int.TryParse(a[2], out int ap) ? ap : 0;
            var before = Owned().ToDictionary(c => c.Id, Line);
            var skill = new Last.Battle.BattleSkillUpInformation(new Il2CppSystem.Collections.Generic.List<Last.Battle.BattleActLogData>(), 1, points, points);
            var targets = new Il2CppSystem.Collections.Generic.List<OwnedCharacterData>();
            foreach (var c in Party()) targets.Add(c);
            var result = BattleResultProviderInstanceManager.Instance().GetCurrentProvider().Genelate(
                targets.Cast<Il2CppSystem.Collections.Generic.IEnumerable<OwnedCharacterData>>(), exp, 0,
                new Il2CppSystem.Collections.Generic.List<Last.Data.DropItemData>(), skill);
            var rows = new List<string>();
            for (int i = 0; i < result.CharacterList.Count; i++)
                rows.Add($"{result.CharacterList[i].AfterData.Name} +{result.CharacterList[i].GetExp}{(result.CharacterList[i].IsLevelUp ? " level up" : "")}");
            return $"rewards {exp}/{points}: shown {result.GetExp} (each {result.DistributionExp}), points {result.GetAbp}/{result.GetMp}, left as {skill.AP}/{skill.MagicPoint}; window [{string.Join(", ", rows)}]; " +
                   "now " + string.Join("; ", Owned().Select(Line).Where((line, i) => !before.ContainsValue(line)));
        }

        static string Line(OwnedCharacterData c)
        {
            var p = c.Parameter;
            string charges = "";
            if (!Limits.HasMp && p.CurrentMpCountList is { } left)
                for (int level = 1; level <= 8; level++)
                    if (left.ContainsKey(level)) charges += $" {left[level]}/{p.ConfirmedMaxMpCount((Last.Defaine.Master.AbilityLevelType)level)}";
            string job = c.OwnedJob is { } j ? $" job {j.Id} pts {j.CurrentProficiency}" : "";
            return $"{c.Name} Lv{p.ConfirmedLevel()} HP {p.CurrentHP}/{p.ConfirmedMaxHp()} MP {p.CurrentMP}/{p.ConfirmedMaxMp()}{charges} exp {c.CurrentExp}{job}";
        }

        static List<OwnedCharacterData> Owned()
        {
            var list = new List<OwnedCharacterData>();
            var all = UserDataManager.Instance()?.GetOwnedCharactersClone(false);
            for (int i = 0; all != null && i < all.Count; i++) if (all[i]?.Parameter != null) list.Add(all[i]);
            return list;
        }

        static List<OwnedCharacterData> Party()
        {
            var ids = new List<int>();
            var corps = UserDataManager.Instance()?.GetCorpsListClone();
            for (int i = 0; corps != null && i < corps.Count; i++) if (corps[i] is { CharacterId: > 0 } c) ids.Add(c.CharacterId);
            return Owned().Where(c => ids.Contains(c.Id)).ToList();
        }
    }
}
