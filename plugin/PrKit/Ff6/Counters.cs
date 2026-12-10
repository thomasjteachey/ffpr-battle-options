using System;
using System.Collections.Generic;
using HarmonyLib;
using Last.Battle;
using Last.Systems;
using CounterPolicy = System.Func<Last.Battle.BattleUnitData, Last.Battle.BattleActData, int, bool, int, bool?>;
using CounterObserver = System.Action<Last.Battle.BattleUnitData, Last.Battle.BattleActData>;

namespace PrKit.Ff6
{
    // FF6's counter filing (verified on the PR's GameAssembly, 2026-12-02). BattleActExection.InitCounterAI runs
    // CounterModule.InitCounterAI(act, actFunction), which walks the act's function groups and, per group, its targets.
    // For a target in the group's calc results (a monster only while its AI core is alive) that hasn't queued a final
    // attack, it files the final attack (SetFinalAttack), then, when the serial battle utility allows it, the act
    // doesn't disable counters and IsCount is under the per-battle limit, SetRecevieAbility, SetCounter and
    // SetRecoveryCounter. SetCounter is the only caller of IsCounter, which answers no for a Miss and for a unit that
    // can't act (unless the game is over), and otherwise yes while the unit has fewer than two queued counters.
    // SetCounter then skips abilities on the misc asset's exclusion list and adds a CounterCalcInfo to calcResults.
    // ExecuteCounter runs the queue later. CounterModule.Clear and ResetCount share one body: never patch them.
    public readonly record struct CounterCheck(BattleUnitData Unit, BattleActData Act, HitType Hit, bool Native, int Queued);

    public static class Counters
    {
        const string Key = "pr.ff6.counters.v1";
        static readonly HashSet<(string Kind, Delegate Caller)> registered = new HashSet<(string, Delegate)>();

        // Whether the unit may counter the act, asked inside CounterModule.SetCounter after the game's IsCounter.
        // Every policy is asked. Return null to abstain. The highest-priority answer wins, and a refusal wins at equal
        // priority. The game's ability exclusion list still applies after a yes.
        public static bool RegisterEligibility(Harmony h, string name, Func<CounterCheck, bool?> decide, int priority = 0)
        {
            if (decide == null) throw new ArgumentNullException(nameof(decide));
            CounterPolicy shared = (unit, act, hit, native, queued) => decide(new CounterCheck(unit, act, (HitType)hit, native, queued));
            return Subscribe(h, "eligibility:" + (string.IsNullOrEmpty(name) ? decide.Method.Name : name), priority, shared, decide);
        }

        // A counter the unit queued against the act (SetCounter added it to the queue).
        public static bool ObserveFiled(Harmony h, Action<BattleUnitData, BattleActData> observer)
        {
            if (observer == null) throw new ArgumentNullException(nameof(observer));
            CounterObserver shared = (unit, act) => observer(unit, act);
            return Subscribe(h, "filed", 0, shared, observer);
        }

        static bool Subscribe(Harmony h, string kind, int priority, Delegate shared, Delegate caller)
        {
            if (h == null) throw new ArgumentNullException(nameof(h));
            if (!Game.Is(PrGame.FF6)) return false;
            var domain = AppDomain.CurrentDomain;
            lock (domain)
            {
                if (registered.Contains((kind, caller))) return true;
                if (domain.GetData(Key) is not Func<Harmony, string, int, Delegate, bool> subscribe)
                {
                    subscribe = Engine.Subscribe;
                    domain.SetData(Key, subscribe);
                }
                if (!subscribe(h, kind, priority, shared)) return false;
                registered.Add((kind, caller));
                return true;
            }
        }

        // The installed copy's state. Only the copy that first published the subscription delegate uses it.
        static class Engine
        {
            internal static readonly List<(int Priority, string Name, CounterPolicy Decide)> Policies = new List<(int, string, CounterPolicy)>();
            internal static readonly List<CounterObserver> Observers = new List<CounterObserver>();
            static bool? hooks;

            internal static bool Subscribe(Harmony h, string kind, int priority, Delegate d)
            {
                if (hooks == null)
                {
                    var args = new[] { typeof(BattleUnitData), typeof(BattleActData), typeof(FunctionGroupInfo) };
                    var group = new HookGroup(h, typeof(Hooks_), "FF6 counters")
                        .Add(typeof(CounterModule), "SetCounter", prefix: nameof(Hooks_.FilingStart), postfix: nameof(Hooks_.FilingEnd), args: args)
                        .Add(typeof(CounterModule), "IsCounter", postfix: nameof(Hooks_.Decide), args: args, priority: Priority.Last);
                    hooks = group.Apply().Success;
                }
                if (hooks != true) return false;
                if (kind.StartsWith("eligibility:", StringComparison.Ordinal) && d is CounterPolicy policy)
                {
                    int index = Policies.FindIndex(p => p.Priority < priority);
                    Policies.Insert(index < 0 ? Policies.Count : index, (priority, kind.Substring(12), policy));
                    return true;
                }
                if (kind == "filed" && d is CounterObserver observer)
                {
                    Observers.Add(observer);
                    return true;
                }
                return false;
            }
        }

        // the counter queue's length when each open SetCounter began (SetCounter doesn't nest, but stays safe if it did)
        static readonly Stack<int> filing = new Stack<int>();

        static int Queued(CounterModule module, BattleUnitData unit)
        {
            var list = module?.calcResults;
            if (list == null || unit == null) return 0;
            int n = 0;
            for (int i = 0; i < list.Count; i++)
                if (list[i].targetedUnit != null && list[i].targetedUnit.Pointer == unit.Pointer) n++;
            return n;
        }

        public static class Hooks_
        {
            public static void FilingStart(CounterModule __instance) => filing.Push(__instance?.calcResults?.Count ?? -1);

            public static void FilingEnd(CounterModule __instance, BattleUnitData __0, BattleActData __1)
            {
                int before = filing.Count > 0 ? filing.Pop() : -1;
                if (before < 0 || Engine.Observers.Count == 0 || __instance is null) return;   // a Unity object: == null asks whether it's alive
                try
                {
                    int now = __instance.calcResults?.Count ?? -1;
                    var observers = Engine.Observers.ToArray();
                    if (now <= before) return;
                    foreach (var observer in observers)
                    {
                        try { observer(__0, __1); }
                        catch (Exception e) { Hooks.WarnOnce("Counters.Filed." + observer.Method.Name, e); }
                    }
                }
                catch (Exception e) { Hooks.WarnOnce("Counters.FilingEnd", e); }
            }

            public static void Decide(CounterModule __instance, BattleUnitData __0, BattleActData __1, FunctionGroupInfo __2, ref bool __result)
            {
                if (Engine.Policies.Count == 0 || __0 == null) return;
                try
                {
                    int hit = -1;
                    var results = __2?.GetICalcResult();
                    if (results != null && results.ContainsKey(__0)) hit = (int)(results[__0]?.GetHitType() ?? (HitType)(-1));
                    int queued = Queued(__instance, __0);
                    bool native = __result;
                    bool? decided = null;
                    int decidedPriority = int.MinValue;
                    foreach (var (priority, name, decide) in Engine.Policies.ToArray())
                    {
                        bool? answer;
                        try { answer = decide(__0, __1, hit, native, queued); }
                        catch (Exception e) { Hooks.WarnOnce("Counters.Eligibility." + name, e); continue; }
                        if (!answer.HasValue) continue;
                        if (!decided.HasValue) { decided = answer; decidedPriority = priority; }
                        else if (priority == decidedPriority && answer == false) decided = false;
                    }
                    if (decided.HasValue) __result = decided.Value;
                }
                catch (Exception e) { Hooks.WarnOnce("Counters.Decide", e); }
            }
        }
    }
}
