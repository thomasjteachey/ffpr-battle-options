using System;

namespace BattleOptions
{
    static class MultiplierRules
    {
        internal static readonly int[] Rates = { 25, 50, 75, 90, 100, 110, 125, 150, 175, 200, 250, 300, 400, 500, 1000 };
        internal static readonly int[] Rewards = [0, .. Rates];

        internal static int Scale(int value, int percent)
        {
            if (value <= 0 || percent == 100) return value;
            if (percent == 0) return 0;
            return (int)Math.Clamp(((long)value * percent + 50) / 100, 1, int.MaxValue);
        }

        // Morph's share of a battle's magic points stays as it is
        internal static (int Morph, int Learning, int Display) ChangeMagicPlan(
            (int Morph, int Learning, int Display) plan, Func<int, int> change) =>
            (plan.Morph, change(plan.Learning), change(plan.Display));

        // A smaller pool loses precision. Keep the original count for an unchanged pool,
        // especially at 1 HP, so going to another scale and back can't heal the party by rounding.
        internal readonly struct Pool(int current, int maximum, int percent)
        {
            internal readonly int Max = Scale(maximum, percent), Maximum = maximum, Percent = percent;
            internal int Start => Convert(current, Maximum, Max);
            internal int After(int remaining) => remaining == Start ? current : Convert(remaining, Max, Maximum);

            static int Convert(int value, int from, int to)
            {
                if (value <= 0 || from <= 0 || from == to) return value;
                return (int)Math.Clamp(((long)value * to + from / 2) / from, 1, to);
            }
        }
    }
}
