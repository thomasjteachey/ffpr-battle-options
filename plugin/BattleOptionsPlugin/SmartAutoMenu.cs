using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using Last.Data.User;
using Last.Management;

namespace BattleOptions
{
    // Smart Auto-Battle's settings: one line of text a character in the config file ([SmartAuto] Character3 =
    // "revive heal=40"), and what its Config pages show: a row for each party member, and one page of rules that
    // stands for the member whose row opened it (ConfigMenu.cs draws them like its own).
    sealed partial class SmartAuto
    {
        // 7200-7399 are Brave New World's own rows (Encounters 7201, XP Gain 7202, its dialogue 7301): never ours
        internal const int WhoType = 7400, Members = 5;   // the member rows: WhoType + place in the party (FF IV has five)
        internal const int SwitchType = 7409;             // above them: Smart Auto-Battle itself, On or Off
        internal const int RuleType = 7410;               // the rules: RuleType + place in RuleRows

        internal sealed class RuleRow
        {
            public string Key, Name, Help;
            public string[] Choices;
            public Func<SmartSettings, int> Get;
            public Action<SmartSettings, int> Set;
        }

        static readonly string[] OffOn = { null, null };   // the game's own words (Words.Off, Words.On)

        internal static readonly RuleRow[] RuleRows =
        {
            Switch("SmartRevive", Words.SmartReviveName, Words.SmartReviveHelp, s => s.Revive, (s, on) => s.Revive = on),
            Share("SmartHeal", Words.SmartHealName, Words.SmartHealHelp, SmartSettings.HealShares, s => s.HealBelow, (s, v) => s.HealBelow = v),
            Switch("SmartCure", Words.SmartCureName, Words.SmartCureHelp, s => s.Cure, (s, on) => s.Cure = on),
            Switch("SmartWeakness", Words.SmartWeaknessName, Words.SmartWeaknessHelp, s => s.Weakness, (s, on) => s.Weakness = on),
            Share("SmartKeepMp", Words.SmartKeepMpName, PrKit.Game.Current is PrKit.PrGame.FF1 or PrKit.PrGame.FF3 ? Words.SmartKeepMpHelpCharges : Words.SmartKeepMpHelp,
                SmartSettings.MpShares, s => s.KeepMp, (s, v) => s.KeepMp = v),
            Switch("SmartItems", Words.SmartItemsName, Words.SmartItemsHelp, s => s.Items, (s, on) => s.Items = on),
        };

        static RuleRow Switch(string key, string name, string help, Func<SmartSettings, bool> get, Action<SmartSettings, bool> set) => new RuleRow
        {
            Key = key, Name = name, Help = help, Choices = OffOn, Get = s => get(s) ? 1 : 0, Set = (s, i) => set(s, i == 1),
        };

        static RuleRow Share(string key, string name, string help, int[] shares, Func<SmartSettings, int> get, Action<SmartSettings, int> set) => new RuleRow
        {
            Key = key, Name = name, Help = help, Choices = shares.Select(v => v == 0 ? null : v + "%").ToArray(),
            Get = s => Math.Max(0, Array.FindLastIndex(shares, v => v <= get(s))),   // a share typed into the file: the step under it
            Set = (s, i) => set(s, shares[i]),
        };

        internal static bool IsWho(int type) => type >= WhoType && type < WhoType + Members;
        internal static RuleRow Rule(int type) => (uint)(type - RuleType) < RuleRows.Length ? RuleRows[type - RuleType] : null;

        internal static string Choice(RuleRow row, int index) => row.Choices[index] ?? (index == 0 ? Words.Off : Words.On);

        // ---- the settings -------------------------------------------------------------------------------------------

        static readonly Dictionary<int, (ConfigEntry<string> Entry, string Text, SmartSettings Rules)> byCharacter = new();

        // The number a character keeps in every save file (their Id counts who joined when). FF I's four have none of
        // their own, only their class's: there it is the order they were made in. A hero whose story gives them a
        // second record stays the same person.
        static int NumberOf(OwnedCharacterData character)
        {
            if (PrKit.Game.Current == PrKit.PrGame.FF1) return character.Id;
            int number = character.characterStatusId;
            if (PrKit.Game.Current == PrKit.PrGame.FF4 && number == 13) return 1;   // Cecil the Paladin
            if (PrKit.Game.Current == PrKit.PrGame.FF5 && number == 6) return 1;    // Bartz
            return number;
        }

        internal static SmartSettings Rules(OwnedCharacterData character) => Rules(NumberOf(character));

        static SmartSettings Rules(int character)
        {
            if (!byCharacter.TryGetValue(character, out var kept))
                kept.Entry = Settings.File.Bind("SmartAuto", $"Character{character}", "",
                    "Smart Auto-Battle's rules for this character, set in the Config menu. Any of: revive, heal=40 (percent of HP), cure, weakness, mp=25 (percent of MP), items. Empty: the game's own auto-battle.");
            if (kept.Rules == null || kept.Text != kept.Entry.Value)
                byCharacter[character] = kept = (kept.Entry, kept.Entry.Value, SmartSettings.Parse(kept.Entry.Value));
            return kept.Rules;
        }

        internal static void Change(OwnedCharacterData who, Action<SmartSettings> change)
        {
            int character = NumberOf(who);
            var rules = SmartSettings.Parse(Rules(character).ToString());
            change(rules);
            Settings.Set(byCharacter[character].Entry, rules.ToString());
        }

        // ---- the pages ----------------------------------------------------------------------------------------------

        internal static int Who;   // whose rules the page shows: their place in the party

        internal static List<OwnedCharacterData> Party()
        {
            var party = new List<OwnedCharacterData>();
            var user = UserDataManager.Instance();
            var corps = user?.GetCorpsListClone();
            if (corps == null) return party;
            var owned = new Dictionary<int, OwnedCharacterData>();
            var all = user.GetOwnedCharactersClone(false);
            if (all != null) foreach (var one in all) if (one != null) owned[one.Id] = one;
            foreach (var place in corps)
                if (place != null && place.CharacterId > 0 && party.Count < Members && owned.TryGetValue(place.CharacterId, out var member))
                    party.Add(member);
            return party;
        }

        internal static OwnedCharacterData Member(int place)
        {
            var party = Party();
            return place >= 0 && place < party.Count ? party[place] : null;
        }

        internal static string MemberName(int type) => Member(type - WhoType)?.Name ?? "";

        // a member row's help line: what is set for them
        internal static string MemberHelp(int type)
        {
            if (Member(type - WhoType) is not { } member) return "";
            var rules = Rules(member);
            if (!rules.Any) return Words.SmartNobodyHelp;
            var set = RuleRows.Where(r => r.Get(rules) > 0)
                .Select(r => r.Choices == OffOn ? r.Name : $"{r.Name} {Choice(r, r.Get(rules))}");
            return (Settings.SmartAuto.Value ? "" : Words.SmartNotUsed) + string.Join(", ", set) + ".";
        }

        internal static int Chosen(RuleRow row) => Member(Who) is { } member ? row.Get(Rules(member)) : 0;

        internal static void Choose(RuleRow row, int index)
        {
            if (index >= 0 && index < row.Choices.Length && Member(Who) is { } member) Change(member, s => row.Set(s, index));
        }
    }
}
