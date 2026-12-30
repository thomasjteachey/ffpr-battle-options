#if FF4_BUILD || FF5_BUILD || FF6_BUILD
using System;
using System.Collections.Generic;
using System.Linq;
using Last.Battle;

namespace PrKit
{
    // The harness's `atb [seconds]`: how fast every fighter's turn gauge (0-100) really fills, read from the game's own
    // gauges over that much battle time (2 s), while it fills. A gauge that is full, emptied or held is left out of
    // the time, so a turn taken meanwhile doesn't count. It changes nothing. Test runs only.
    public static class HarnessAtb
    {
        sealed class Fighter
        {
            public string Name;
            public BattleUnitData Unit;
            public float Last = -1f;
            public double Gained, Time;
        }

        static readonly List<Fighter> fighters = new List<Fighter>();
        static double elapsed;

        public static void Register() => Harness.Register("atb", Run,
            "atb [seconds]: each fighter's Speed and how much of its turn gauge (0-100) fills a second, measured over that much battle time (2)");

        static string Run(string[] a, int tick)
        {
            double limit = a.Length > 0 && double.TryParse(a[0], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double s) && s > 0 ? s : 2;
            var battle = BattlePlugManager.Instance();
            var progress = battle?.IsBattle() == true ? battle.BattleProgress?.TryCast<BattleProgressATB>() : null;
            if (progress == null) return "error: atb: no battle with turn gauges";
            if (tick == 0)
            {
                fighters.Clear();
                elapsed = 0;
                Add("p", battle.GetPlayerUnits());
                Add("e", battle.GetEnemyUnits());
            }
            float dt = UnityEngine.Time.deltaTime;
            elapsed += dt;
            foreach (var f in fighters)
            {
                float now = progress.GetAtbGaugeByUnitData(f.Unit);
                if (f.Last >= 0 && now > f.Last && now < 100f)
                {
                    f.Gained += now - f.Last;
                    f.Time += dt;
                }
                f.Last = now;
            }
            if (elapsed < limit) return null;
            string text = "atb: " + string.Join(" | ", fighters.Select(f => $"{f.Name} Speed " +
                $"{f.Unit.BattleUnitDataInfo?.Parameter?.ConfirmedAgility()} " +
                (f.Time > 0 ? $"{f.Gained / f.Time:0.00} a second over {f.Time:0.0} s" : "not filling")));
            fighters.Clear();
            return text;
        }

        static void Add<T>(string side, Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<T> units) where T : BattleUnitData
        {
            for (int i = 0; units != null && i < units.Length; i++)
                if (units[i] != null) fighters.Add(new Fighter { Name = side + i, Unit = units[i] });
        }
    }
}
#endif
