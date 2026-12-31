using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace BattleOptions
{
    // The numbers behind Limits and Battle Rewards, apart from the game (offline tests).
    static class LimitRules
    {
        // what a switched-off limit becomes: room for every total the games can reach, and still a fixed number of digits
        internal const int MostHit = 999999, MostHp = 99999, MostMp = 9999;
        internal const int GameHit = 9999;   // written into the damage calculators and the kit's policies

        internal static int Within(int value, int most) => value > most ? most : value < -most ? -most : value;

        internal static int Digits(int value) => Math.Abs((long)value).ToString().Length;

        // Mods whose own battle rules work out the damage, by the tags their saves carry (limits/mods.json): they hold it to
        // a limit of their own.
        static HashSet<string> ownDamage;
        internal static bool OwnDamage(List<string> tags)
        {
            if (tags == null || tags.Count == 0) return false;
            if (ownDamage == null)
            {
                using var stream = typeof(LimitRules).Assembly.GetManifestResourceStream("BattleOptions.Limits.mods.json");
                ownDamage = JsonSerializer.Deserialize<Dictionary<string, HashSet<string>>>(stream)["OwnDamage"];
            }
            return tags.Any(ownDamage.Contains);
        }
    }

    static class RewardRules
    {
        internal const int KeepAmount = 0, Full = 1, KeepShare = 2;   // Level-Up Recovery's choices

        // what one of `heads` earners gets of a battle's total; like the games, never less than 1 of something
        internal static int PerHead(int total, int heads, bool split) =>
            total <= 0 || heads <= 0 ? 0 : split ? Math.Max(1, total / heads) : total;

        // the total that makes the game, which divides by `earners` itself, give each of them that much
        internal static int TotalFor(int perHead, int earners) => (int)Math.Min((long)perHead * earners, int.MaxValue / 8);

        // the battle's total again, from the one the game was told: with the game's own boosts, without rounding by the shares
        internal static int Shown(int now, int total, int told) => told <= 0 ? now : (int)Math.Min((long)now * total / told, int.MaxValue);

        // current HP or MP after the maximum grew; nobody is raised from 0 HP by it
        internal static int Recover(int mode, int current, int oldMax, int newMax) => mode switch
        {
            Full => Math.Max(current, newMax),
            KeepShare when oldMax <= 0 || current >= oldMax => Math.Max(current, newMax),
            KeepShare when current > 0 => (int)Math.Clamp(((long)current * newMax + oldMax / 2) / oldMax, Math.Min(current, newMax), newMax),
            _ => current,
        };
    }
}
