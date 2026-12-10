using System;
using System.Collections.Generic;

namespace PrKit.Ff6
{
    // How the FF6 battle phase policies (BattleTargets, BattleCover, BlackBeltCounters, Counters) pick one answer.
    // Game-free, so the offline tests run it. The lists are in priority order, highest first.
    public static class BattlePhaseRules
    {
        // The first non-null answer wins. A policy that throws abstains (reported through error).
        public static (T Answer, string By) First<T>(IReadOnlyList<(int Priority, string Name, Func<T> Decide)> policies,
            Action<string, Exception> error = null) where T : class
        {
            if (policies == null) return (null, null);
            foreach (var (_, name, decide) in policies)
            {
                T answer;
                try { answer = decide(); }
                catch (Exception e) { error?.Invoke(name, e); continue; }
                if (answer != null) return (answer, name);
            }
            return (null, null);
        }

        // Every policy is asked. The highest-priority answer wins, and a refusal wins at equal priority.
        public static (bool? Answer, string By) Vote(IReadOnlyList<(int Priority, string Name, Func<bool?> Decide)> policies,
            Action<string, Exception> error = null)
        {
            bool? decided = null;
            string by = null;
            int decidedPriority = int.MinValue;
            if (policies == null) return (null, null);
            foreach (var (priority, name, decide) in policies)
            {
                bool? answer;
                try { answer = decide(); }
                catch (Exception e) { error?.Invoke(name, e); continue; }
                if (!answer.HasValue) continue;
                if (!decided.HasValue) { decided = answer; by = name; decidedPriority = priority; }
                else if (priority == decidedPriority && answer == false && decided == true) { decided = false; by = name; }
            }
            return (decided, by);
        }

        // Where a policy of this priority goes: after every policy of the same or higher priority.
        public static int InsertAt<T>(IReadOnlyList<(int Priority, string Name, T Decide)> policies, int priority)
        {
            for (int i = 0; i < policies.Count; i++)
                if (policies[i].Priority < priority) return i;
            return policies.Count;
        }
    }
}
