using System;
using System.Collections.Generic;
using System.Linq;
using Last.Data.User;
using Last.Management;
using PrKit;
using UnityEngine;

namespace BattleOptions
{
    // New Game+ in Brave New World (NewGamePlus.cs), which grows a character in ways the plain game doesn't:
    //  * esper points, esper levels, what is left to spend and what was spent on, in a block of the save's keyword list
    //    (BnwPlugin/EsperStore.cs: a marker, then three packed numbers for each character_status id 1-14). FF VI has no
    //    use for that list. The block goes over whole, for characters who haven't joined yet too. BNW's own story flags
    //    in the same list (Schematics and the like) stay with the finished file.
    //  * the maximum HP and MP those levels give are added as they're read, from numbers BNW looks up again every 30
    //    frames, so the first party is healed once more after that.
    //  * on Gau's first join BNW un-learns the Rages the game gives him (BnwPlugin/GauRages.cs), New Game+'s among them.
    //    Whatever a join takes from what a character was just given is taught again a moment later.
    static class NewGamePlusBnw
    {
        const int Marker = 0x424E5731;   // "BNW1"
        const int Block = 1 + 3 * 14;
        const int HealAfter = 45, TeachAfter = 5;   // frames
        const int Known = 100;

        static int healAt;
        static int teachAt;
        static readonly Dictionary<int, List<int>> given = new Dictionary<int, List<int>>();   // who just joined: what they knew
        static string note = "";

        internal static List<int> Read(List<int> words)
        {
            int at = words.IndexOf(Marker);
            if (at >= 0 && at + Block <= words.Count) return words.GetRange(at, Block);
            Kit.Info("[new game+] the finished file has no Brave New World esper levels");
            return new List<int>();
        }

        internal static void Give(List<int> growth)
        {
            var words = UserDataManager.Instance()?.OwnedKeyWaordList;
            if (growth.Count != Block || words == null) return;
            int at = 0;
            while (at + Block <= words.Count && words[at] != Marker) at++;
            if (at + Block > words.Count) foreach (int n in growth) words.Add(n);
            else for (int i = 0; i < Block; i++) words[at + i] = growth[i];
            healAt = Time.frameCount + HealAfter;
            note = $"; esper levels given ({growth.Skip(1).Count(n => n != 0)} numbers)";
            Kit.Info("[new game+] gave Brave New World's esper levels");
        }

        // a character of the finished file was put in the new game
        internal static void Joined(OwnedCharacterData who)
        {
            var knows = new HashSet<int>();
            if (who?.OwnedAbilityList != null)
                foreach (var a in who.OwnedAbilityList)
                    if (a?.Ability != null && a.SkillLevel >= Known) knows.Add(a.Ability.Id);
            given[who.characterStatusId] = knows.ToList();
            teachAt = Time.frameCount + TeachAfter;
        }

        internal static void Update()
        {
            if (healAt == 0 && given.Count == 0) return;
            if (FieldMaps.Active == null || !GameFeatures.BraveNewWorld) return;
            try
            {
                var roster = UserDataManager.Instance()?.OwnedCharacterList;
                if (roster == null) return;
                if (healAt > 0 && Time.frameCount >= healAt)
                {
                    healAt = 0;
                    var ids = new List<int>();
                    foreach (var c in roster) if (c != null) ids.Add(c.Id);
                    foreach (int id in ids) NewGamePlus.Heal(id);
                }
                if (given.Count > 0 && Time.frameCount >= teachAt)
                {
                    var due = given.ToList();
                    given.Clear();
                    foreach (var one in due) TeachAgain(one.Key, one.Value);
                }
            }
            catch (Exception e) { healAt = 0; given.Clear(); Hooks.WarnOnce("new game+ bnw", e); }
        }

        static void TeachAgain(int status, List<int> knew)
        {
#if FF6_BUILD
            var who = PrKit.Ff6.StartSkills.Owned().FirstOrDefault(c => c.characterStatusId == status);
            if (who == null) return;
            var lost = knew.Where(id => !PrKit.Ff6.StartSkills.Knows(who, id)).ToList();
            int back = lost.Count(id => PrKit.Ff6.StartSkills.Teach(who, id));
            if (lost.Count == 0) return;
            note += $"; {who.Name} taught again: {string.Join(" ", lost)}";
            Kit.Info($"[new game+] {who.Name} ({status}): {back} of {lost.Count} abilities lost on joining taught again ({string.Join(" ", lost)})");
#endif
        }

        internal static string Describe() => GameFeatures.BraveNewWorld ? "; Brave New World" + note : "";
    }
}
