using System;
using System.Collections.Generic;
using System.Linq;

namespace BattleOptions
{
    enum SmartRule { Revive, Heal, Cure, Weakness, KeepMp }

    // One character's rules, as the Config menu sets them and the config file keeps them:
    // "revive heal=40 cure weakness mp=25 items" (nothing: the game's own auto-battle).
    sealed class SmartSettings
    {
        internal static readonly int[] HealShares = { 0, 25, 40, 60, 80 }, MpShares = { 0, 25, 50, 75 };

        internal bool Revive, Cure, Weakness, Items;
        internal int HealBelow, KeepMp;   // percent; 0 off

        // Use Items alone does nothing: it only gives the first three rules more to choose from
        internal bool Any => Revive || Cure || Weakness || HealBelow > 0 || KeepMp > 0;

        internal static SmartSettings Parse(string text)
        {
            var s = new SmartSettings();
            foreach (var word in (text ?? "").Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = word.Split('=');
                int value = parts.Length > 1 && int.TryParse(parts[1], out int number) ? number : 0;
                switch (parts[0].ToLowerInvariant())
                {
                    case "revive": s.Revive = true; break;
                    case "cure": s.Cure = true; break;
                    case "weakness": s.Weakness = true; break;
                    case "items": s.Items = true; break;
                    case "heal": s.HealBelow = Math.Clamp(value, 0, 99); break;
                    case "mp": s.KeepMp = Math.Clamp(value, 0, 99); break;
                }
            }
            return s;
        }

        public override string ToString()
        {
            var words = new List<string>();
            if (Revive) words.Add("revive");
            if (HealBelow > 0) words.Add("heal=" + HealBelow);
            if (Cure) words.Add("cure");
            if (Weakness) words.Add("weakness");
            if (KeepMp > 0) words.Add("mp=" + KeepMp);
            if (Items) words.Add("items");
            return string.Join(" ", words);
        }
    }

    // A party member as the rules see them. The Coming parts are what an ally has already chosen to do for them.
    sealed class SmartAlly
    {
        internal int Hp, MaxHp, ComingHp;
        internal bool Down, ComingRevive;
        internal bool Reachable = true;   // not jumping, hidden or gone
        internal bool Reflects;           // a spell cast on them bounces
        internal bool NoHeal;             // healing hurts or does nothing (a zombie)
        internal bool NoRevive;           // tried often enough
        internal HashSet<int> Statuses = new HashSet<int>();   // what they suffer that no one is about to cure

        internal int Expected => Math.Min(MaxHp, Hp + ComingHp);
    }

    sealed class SmartFoe
    {
        internal int Hp;
        internal bool Reachable = true, Reflects;
        internal HashSet<int> Weak = new HashSet<int>(), Absorbs = new HashSet<int>();
    }

    // A spell or item the character can use right now
    sealed class SmartOption
    {
        internal bool Item;
        internal int Cost;                // cheapest first (MP, spell level, or how good an item it is)
        internal bool One, All;           // what it can be aimed at
        internal bool IgnoresReflect;
        internal bool LowMp;              // what pays for it is under Keep MP's share
        internal bool Revives;
        internal int Heal, HealAll;       // the HP it should restore: to one target, to each of all
        internal HashSet<int> Cures = new HashSet<int>();
        internal int[] Elements = Array.Empty<int>();
        internal int Power;               // an attack spell's
        internal bool ManyShare;          // aimed at all, its strength is shared out
    }

    sealed class SmartChoice
    {
        internal SmartRule Rule;
        internal int Option;
        internal int[] Targets;           // of the allies, or for Weakness of the enemies
        internal bool All;
        internal int Status;              // Cure: the one it is for
        internal int Heal;                // Heal: what it should give each target
    }

    // Smart Auto-Battle's rules, top to bottom: the first that applies wins; null: the game's own auto-battle decides.
    // No game code here (BattleOptions.Tests runs it).
    static class SmartAutoRules
    {
        // Statuses worth a turn, worst first (Last.Defaine.ConditionType, the same numbers in all six games). Berserk is
        // left out: players put it on themselves.
        internal static readonly int[] Ailments =
        {
            11,    // Petrify
            12,    // Confusion
            8,     // Paralysis
            17,    // Stop
            603,   // Freeze
            7,     // Sleep
            34,    // Zombie
            402,   // Toad
            601,   // Imp
            403,   // Pig
            401,   // Mini
            405,   // Gradual Petrification
            6,     // Silence
            205,   // Amnesia
            406,   // Curse
            32,    // Old
            9,     // Blind
            10,    // Poison
            204,   // Venom
            407,   // Sap
            16,    // Slow
        };

        internal static SmartChoice Choose(SmartSettings rules, IList<SmartAlly> allies, IList<SmartFoe> foes, IList<SmartOption> options)
        {
            if (rules == null || !rules.Any) return null;
            // a character's own spells before the party's items
            SmartChoice First(Func<IEnumerable<int>, SmartChoice> pick)
                => pick(Usable(options, items: false)) ?? (rules.Items ? pick(Usable(options, items: true)) : null);

            SmartChoice found = null;
            if (rules.Revive) found = First(from => Revive(allies, options, from));
            if (found == null && rules.HealBelow > 0) found = First(from => Heal(rules.HealBelow, allies, options, from));
            if (found == null && rules.Cure) found = First(from => Cure(allies, options, from));
            if (found == null && rules.Weakness) found = Weakness(foes, options);
            return found;
        }

        static IEnumerable<int> Usable(IList<SmartOption> options, bool items)
            => Enumerable.Range(0, options.Count).Where(i => options[i].Item == items);

        static bool Reaches(SmartOption option, bool reflects) => option.Item || option.IgnoresReflect || !reflects;

        static SmartChoice Revive(IList<SmartAlly> allies, IList<SmartOption> options, IEnumerable<int> from)
        {
            int target = Find(allies, a => a.Down && a.Reachable && !a.ComingRevive && !a.NoRevive);
            if (target < 0) return null;
            int best = Cheapest(options, from.Where(i => options[i].Revives && options[i].One));
            return best < 0 ? null : new SmartChoice { Rule = SmartRule.Revive, Option = best, Targets = new[] { target } };
        }

        // Whoever is under the share, counting the healing already on its way: the most hurt of them, or all at once when
        // that restores as much. The cheapest that brings them well above the share; if nothing does, the strongest.
        static SmartChoice Heal(int share, IList<SmartAlly> allies, IList<SmartOption> options, IEnumerable<int> from)
        {
            var hurt = Enumerable.Range(0, allies.Count).Where(i =>
            {
                var a = allies[i];
                return !a.Down && a.Reachable && !a.NoHeal && a.MaxHp > 0 && a.Expected * 100L < (long)share * a.MaxHp;
            }).OrderBy(i => (double)allies[i].Expected / allies[i].MaxHp).ToList();
            if (hurt.Count == 0) return null;
            int goal = Math.Clamp(share + 10, 80, 100);
            int Missing(int i) => Math.Max(1, (int)((long)goal * allies[i].MaxHp / 100) - allies[i].Expected);
            int Room(int i) => allies[i].MaxHp - allies[i].Expected;
            var heals = from.Where(i => options[i].Heal > 0 || options[i].HealAll > 0).ToList();

            SmartChoice one = null;
            long oneGives = 0;
            foreach (int target in hurt)
            {
                var able = heals.Where(i => options[i].One && options[i].Heal > 0 && Reaches(options[i], allies[target].Reflects)).ToList();
                if (able.Count == 0) continue;   // their Reflect: the next most hurt
                int best = Cheapest(options, able.Where(i => options[i].Heal >= Missing(target)));
                if (best < 0) best = able.OrderByDescending(i => options[i].Heal).ThenBy(i => options[i].Cost).First();
                one = new SmartChoice { Rule = SmartRule.Heal, Option = best, Targets = new[] { target }, Heal = options[best].Heal };
                oneGives = Math.Min(options[best].Heal, Room(target));
                break;
            }

            // everyone at once: also the only aim some have (White Wind, FF I's Heal)
            SmartChoice all = null;
            long allGives = 0;
            var reach = Enumerable.Range(0, allies.Count).Where(i => !allies[i].Down && allies[i].Reachable).ToArray();
            if (!reach.Any(i => allies[i].NoHeal))
            {
                long Gives(int option) => hurt.Where(i => Reaches(options[option], allies[i].Reflects))
                    .Sum(i => (long)Math.Min(options[option].HealAll, Room(i)));
                bool Covers(int option) => hurt.All(i => Reaches(options[option], allies[i].Reflects) && options[option].HealAll >= Missing(i));
                var able = heals.Where(i => options[i].All && options[i].HealAll > 0 && Gives(i) > 0).ToList();
                int best = Cheapest(options, able.Where(Covers));
                if (best < 0 && able.Count > 0) best = able.OrderByDescending(Gives).ThenBy(i => options[i].Cost).First();
                if (best >= 0)
                {
                    all = new SmartChoice { Rule = SmartRule.Heal, Option = best, Targets = reach, All = true, Heal = options[best].HealAll };
                    allGives = Gives(best);
                }
            }
            if (one == null) return all;
            return all != null && hurt.Count > 1 && allGives >= oneGives ? all : one;
        }

        static SmartChoice Cure(IList<SmartAlly> allies, IList<SmartOption> options, IEnumerable<int> from)
        {
            var cures = from.Where(i => options[i].One && options[i].Cures.Count > 0).ToList();
            if (cures.Count == 0) return null;
            foreach (int status in Ailments)
                for (int t = 0; t < allies.Count; t++)
                {
                    var ally = allies[t];
                    if (ally.Down || !ally.Reachable || !ally.Statuses.Contains(status)) continue;
                    int best = Cheapest(options, cures.Where(i => options[i].Cures.Contains(status) && Reaches(options[i], ally.Reflects)));
                    if (best >= 0) return new SmartChoice { Rule = SmartRule.Cure, Option = best, Targets = new[] { t }, Status = status };
                }
            return null;
        }

        // The strongest attack spell an enemy is weak to: at the weak enemy with the most HP left, or at all of them when
        // the spell only works that way or enough of them are weak to it; never at all when it would heal one of them.
        static SmartChoice Weakness(IList<SmartFoe> foes, IList<SmartOption> options)
        {
            SmartChoice best = null;
            double strength = 0;
            int cost = 0;
            var there = Enumerable.Range(0, foes.Count).Where(i => foes[i].Reachable).ToArray();
            foreach (int i in Usable(options, items: false))
            {
                var spell = options[i];
                if (spell.LowMp || spell.Power <= 0 || spell.Elements.Length == 0) continue;
                bool Absorbs(int f) => spell.Elements.Any(foes[f].Absorbs.Contains);
                bool Weak(int f) => spell.Elements.Any(foes[f].Weak.Contains) && !Absorbs(f) && Reaches(spell, foes[f].Reflects);
                var weak = there.Where(Weak).ToArray();
                if (weak.Length == 0) continue;

                void Offer(double value, bool all, int[] targets)
                {
                    if (value < strength || value == strength && (best == null || spell.Cost >= cost)) return;
                    best = new SmartChoice { Rule = SmartRule.Weakness, Option = i, Targets = targets, All = all };
                    strength = value;
                    cost = spell.Cost;
                }
                if (spell.One) Offer(spell.Power, false, new[] { weak.OrderByDescending(f => foes[f].Hp).First() });
                if (spell.All && !there.Any(f => Absorbs(f) || !Reaches(spell, foes[f].Reflects)))
                    Offer(spell.Power * (spell.ManyShare ? weak.Length / 2.0 : 1), true, there);
            }
            return best;
        }

        static int Find(IList<SmartAlly> allies, Func<SmartAlly, bool> wanted)
        {
            for (int i = 0; i < allies.Count; i++) if (wanted(allies[i])) return i;
            return -1;
        }

        static int Cheapest(IList<SmartOption> options, IEnumerable<int> from)
        {
            int best = -1;
            foreach (int i in from) if (best < 0 || options[i].Cost < options[best].Cost) best = i;
            return best;
        }
    }
}
