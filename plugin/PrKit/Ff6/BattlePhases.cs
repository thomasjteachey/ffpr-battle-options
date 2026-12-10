using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Last.Battle;
using Last.Battle.Function;
using Last.Defaine;
using TargetPolicy = System.Func<Last.Battle.BattleActData, Last.Battle.BattleUnitData[], Last.Battle.BattleUnitData[]>;
using CoverPolicy = System.Func<Last.Battle.BattleActData, Last.Battle.BattleUnitData, Last.Battle.BattleUnitData, Last.Battle.BattleUnitData[]>;
using CoverObserver = System.Action<Last.Battle.BattleActData, Last.Battle.BattleUnitData, Last.Battle.BattleUnitData, Last.Battle.BattleUnitData, string>;
using HitObserver = System.Action<Last.Battle.BattleActData, Last.Battle.BattleUnitData, Last.Battle.BattleUnitData, bool>;
using ReflectObserver = System.Action<Last.Battle.BattleActData, Last.Battle.BattleUnitData, Last.Battle.BattleUnitData[]>;
using BlackBeltPolicy = System.Func<Last.Battle.BattleUnitData, Last.Battle.BattleUnitData, bool?>;

namespace PrKit.Ff6
{
    // FF6's target phases (verified on the PR's GameAssembly, 2026-12-02). Every battle function that picks targets
    // calls TargetFunction.CommonExtractTarget (BattleFunction2.FixedTarget through ProtectExtractTarget, the recovery
    // functions 11/12, Scan, jumps, the unique provider, BattleFunctionIndirect.HitCalc, BattleFunction41). It calls the
    // FF6 SerialBattleUtility.CommonExtractTarget through the vtable, which ends in TargetFunction.ExtractTarget: the
    // default targets, confusion, dead-target redirection (SingleTargetRedoSelect, TargetAttackChangeByUnableFight),
    // the unique provider's targets for an ability with a process program, then ChangeForciblyTarget,
    // CheckAndOverrideToReflectAct, Runic (ChangeTargetUnitsMagicSealSword) and CheckRandamAct.
    // CheckAndOverrideToReflectAct calls OverrideToReflectAct once per target that has Reflect (unless the ability or
    // item ignores it): the act bounces to a random living unit of the caster's other side, or back to the caster,
    // and the bounced units go to ReflectedTargetUnitDatas.
    // Cover: ProtectExtractTarget (only BattleFunction2.FixedTarget calls it) runs CommonExtractTarget first and, for
    // an act left with one target, picks a guard (ProtectTarget for jobs with innate cover, else a Near Fatal ally's
    // knight) through BattleActData.SetProtectData. BattleFunction2.HitCalc then computes the act's hits.
    // Black Belt: ActSelectPlayerController.ActSelectReceivedDamage, for a physical hit (GetForAiType 1), tries
    // Interceptor's counter, then GetSpSwordSkyCounterAct, then ActUtility.GetBlackBeltCounterAct(attacker, target):
    // a unit of the other side with condition BlackBelt (613) counters on random(100) < 75 (a literal, not
    // BattlePassiveConstants.BlackBeltCounterPercentage) with CreateFightActData(target, attacker, Interrupt) and isCounter.
    public readonly record struct TargetCheck(BattleActData Act, IReadOnlyList<BattleUnitData> Native);
    public readonly record struct CoverCheck(BattleActData Act, BattleUnitData Target, BattleUnitData NativeGuard);
    public readonly record struct CoverChoice(BattleUnitData Guard)
    {
        public static CoverChoice None => default;
    }
    public readonly record struct CoverResult(BattleActData Act, BattleUnitData Guard, BattleUnitData Covered,
        BattleUnitData NativeGuard, string DecidedBy);
    public readonly record struct CoveredHit(BattleActData Act, BattleUnitData Guard, BattleUnitData Covered);
    public readonly record struct Reflection(BattleActData Act, BattleUnitData Reflector, IReadOnlyList<BattleUnitData> BouncedTo);
    public readonly record struct BlackBeltCheck(BattleUnitData Attacker, BattleUnitData Target);

    public static class BattleTargets
    {
        // The act's targets, asked after the game's whole extraction (Reflect and Runic included) in a
        // TargetFunction.CommonExtractTarget postfix at Priority.Last. Return null (or no unit) to keep the game's
        // targets. The highest-priority answer wins and replaces the targets through BattleActData.ChangeTargetUnits.
        public static bool Register(Harmony h, string name, Func<TargetCheck, IReadOnlyList<BattleUnitData>> decide, int priority = 0)
        {
            if (decide == null) throw new ArgumentNullException(nameof(decide));
            TargetPolicy shared = (act, native) =>
            {
                var answer = decide(new TargetCheck(act, native));
                if (answer == null) return null;
                var list = new List<BattleUnitData>();
                foreach (var u in answer) if (u != null) list.Add(u);
                return list.Count == 0 ? null : list.ToArray();
            };
            return BattlePhases.Subscribe(h, "targets:" + BattlePhases.NameOf(name, decide), priority, shared, decide);
        }
    }

    public static class BattleCover
    {
        // Who covers a lone target, asked after ProtectExtractTarget (Priority.Last) for every act it leaves with one
        // target. NativeGuard is the game's guard, or null. Return null to keep the game's choice, CoverChoice.None for
        // no cover, or a guard. The highest-priority answer wins; the kit writes it with SetProtectData and makes the
        // guard the act's only target (or puts the target back).
        public static bool RegisterGuard(Harmony h, string name, Func<CoverCheck, CoverChoice?> decide, int priority = 0)
        {
            if (decide == null) throw new ArgumentNullException(nameof(decide));
            CoverPolicy shared = (act, target, native) =>
            {
                var c = decide(new CoverCheck(act, target, native));
                if (!c.HasValue) return null;
                return c.Value.Guard == null ? Array.Empty<BattleUnitData>() : new[] { c.Value.Guard };
            };
            return BattlePhases.Subscribe(h, "cover:" + BattlePhases.NameOf(name, decide), priority, shared, decide);
        }

        // A covered act after the guard policies: its guard, the covered unit, the game's guard, and the deciding
        // policy ("native" when none decided).
        public static bool ObserveCovered(Harmony h, Action<CoverResult> observer)
        {
            if (observer == null) throw new ArgumentNullException(nameof(observer));
            CoverObserver shared = (act, guard, covered, native, by) => observer(new CoverResult(act, guard, covered, native, by));
            return BattlePhases.Subscribe(h, "covered", 0, shared, observer);
        }

        // A covered act's hit calculation (BattleFunction2.HitCalc): begin before the game computes it, end after,
        // also when it throws. Inside, the act's one target is the guard.
        public static bool ObserveHits(Harmony h, Action<CoveredHit> begin, Action<CoveredHit> end)
        {
            if (begin == null && end == null) throw new ArgumentNullException(nameof(begin));
            HitObserver shared = (act, guard, covered, starting) =>
            {
                var hit = new CoveredHit(act, guard, covered);
                if (starting) begin?.Invoke(hit); else end?.Invoke(hit);
            };
            return BattlePhases.Subscribe(h, "hit", 0, shared, (Delegate)begin ?? end);
        }
    }

    public static class BattleReflect
    {
        // Each reflection, after OverrideToReflectAct moved the act off the reflecting unit: the units it bounced to.
        public static bool ObserveReflected(Harmony h, Action<Reflection> observer)
        {
            if (observer == null) throw new ArgumentNullException(nameof(observer));
            ReflectObserver shared = (act, reflector, to) => observer(new Reflection(act, reflector, to));
            return BattlePhases.Subscribe(h, "reflected", 0, shared, observer);
        }
    }

    public static class BlackBeltCounters
    {
        // Whether a Black Belt wearer counters a physical hit, asked in place of the game's 75% roll (a
        // GetBlackBeltCounterAct prefix) only when the game would roll: the target is on the attacker's other side
        // and has condition BlackBelt. Return null to keep the roll. Every policy is asked; the highest-priority answer
        // wins, and a refusal wins at equal priority. A yes builds the game's counter act.
        public static bool RegisterChance(Harmony h, string name, Func<BlackBeltCheck, bool?> decide, int priority = 0)
        {
            if (decide == null) throw new ArgumentNullException(nameof(decide));
            BlackBeltPolicy shared = (attacker, target) => decide(new BlackBeltCheck(attacker, target));
            return BattlePhases.Subscribe(h, "blackbelt:" + BattlePhases.NameOf(name, decide), priority, shared, decide);
        }

        // The deciding policy of the last check that reached the roll, or "native". A check the game wouldn't roll
        // (no Black Belt, the same side) leaves it as it was.
        public static string LastDecidedBy => AppDomain.CurrentDomain.GetData(BattlePhases.Key + ".blackbelt-by") as string ?? "native";
    }

    static class BattlePhases
    {
        internal const string Key = "pr.ff6.battle-phases.v1";
        static readonly HashSet<(string Kind, Delegate Caller)> registered = new HashSet<(string, Delegate)>();

        internal static string NameOf(string name, Delegate d) => string.IsNullOrEmpty(name) ? d.Method.Name : name;

        internal static bool Subscribe(Harmony h, string kind, int priority, Delegate shared, Delegate caller)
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
            internal static readonly List<(int Priority, string Name, TargetPolicy Decide)> Targets = new List<(int, string, TargetPolicy)>();
            internal static readonly List<(int Priority, string Name, CoverPolicy Decide)> Guards = new List<(int, string, CoverPolicy)>();
            internal static readonly List<CoverObserver> Covered = new List<CoverObserver>();
            internal static readonly List<HitObserver> Hits = new List<HitObserver>();
            internal static readonly List<ReflectObserver> Reflected = new List<ReflectObserver>();
            internal static readonly List<(int Priority, string Name, BlackBeltPolicy Decide)> BlackBelt = new List<(int, string, BlackBeltPolicy)>();
            static bool? targetHooks, coverHooks, hitHooks, reflectHooks, blackBeltHooks;

            internal static bool Subscribe(Harmony h, string kind, int priority, Delegate d)
            {
                int colon = kind.IndexOf(':');
                string name = colon < 0 ? kind : kind.Substring(colon + 1);
                switch (d)
                {
                    case TargetPolicy p when kind.StartsWith("targets:", StringComparison.Ordinal):
                        if (!Install(ref targetHooks, h, "FF6 battle targets", g =>
                            g.Add(typeof(TargetFunction), "CommonExtractTarget", postfix: nameof(Hooks_.AfterTargets), priority: Priority.Last))) return false;
                        Insert(Targets, priority, name, p);
                        return true;
                    case CoverPolicy p when kind.StartsWith("cover:", StringComparison.Ordinal):
                        if (!InstallCover(h)) return false;
                        Insert(Guards, priority, name, p);
                        return true;
                    case CoverObserver o when kind == "covered":
                        if (!InstallCover(h)) return false;
                        Covered.Add(o);
                        return true;
                    case HitObserver o when kind == "hit":
                        if (!Install(ref hitHooks, h, "FF6 covered hits", g =>
                            g.Add(typeof(BattleFunction2), "HitCalc", prefix: nameof(Hooks_.HitStart), finalizer: nameof(Hooks_.HitEnd), priority: Priority.First))) return false;
                        Hits.Add(o);
                        return true;
                    case ReflectObserver o when kind == "reflected":
                        if (!Install(ref reflectHooks, h, "FF6 reflect", g =>
                            g.Add(typeof(TargetFunction), "OverrideToReflectAct", postfix: nameof(Hooks_.AfterReflect), priority: Priority.Last))) return false;
                        Reflected.Add(o);
                        return true;
                    case BlackBeltPolicy p when kind.StartsWith("blackbelt:", StringComparison.Ordinal):
                        if (!Install(ref blackBeltHooks, h, "FF6 Black Belt counter", g =>
                            g.Add(typeof(ActUtility), "GetBlackBeltCounterAct", prefix: nameof(Hooks_.BlackBeltRoll), priority: Priority.First))) return false;
                        Insert(BlackBelt, priority, name, p);
                        return true;
                }
                return false;
            }

            static bool InstallCover(Harmony h) => Install(ref coverHooks, h, "FF6 cover", g =>
                g.Add(typeof(TargetFunction), "ProtectExtractTarget", postfix: nameof(Hooks_.AfterCover), priority: Priority.Last));

            static void Insert<T>(List<(int Priority, string Name, T Decide)> list, int priority, string name, T d) =>
                list.Insert(BattlePhaseRules.InsertAt(list, priority), (priority, name, d));

            static bool Install(ref bool? done, Harmony h, string name, Action<HookGroup> add)
            {
                if (done.HasValue) return done.Value;
                var group = new HookGroup(h, typeof(Hooks_), name);
                add(group);
                done = group.Apply().Success;
                return done.Value;
            }
        }

        static BattleUnitData[] Units(Il2CppReferenceArray<BattleUnitData> array)
        {
            var list = new List<BattleUnitData>();
            if (array != null)
                foreach (var u in array)
                    if (u != null) list.Add(u);
            return list.ToArray();
        }

        static bool Same(BattleUnitData a, BattleUnitData b) => a is null ? b is null : !(b is null) && a.Pointer == b.Pointer;

        static List<(int, string, Func<T>)> Bind<P, T>(List<(int Priority, string Name, P Decide)> list, Func<P, Func<T>> bind)
        {
            var bound = new List<(int, string, Func<T>)>();
            foreach (var (priority, name, d) in list.ToArray()) bound.Add((priority, name, bind(d)));
            return bound;
        }

        static void Warn(string where, string name, Exception e) => Hooks.WarnOnce(where + "." + name, e);

        // a covered act's hit calculations open now (HitCalc doesn't nest, but stays safe if it did)
        static readonly Stack<(BattleActData Act, BattleUnitData Guard, BattleUnitData Covered)?> hits =
            new Stack<(BattleActData, BattleUnitData, BattleUnitData)?>();

        public static class Hooks_
        {
            public static void AfterTargets(BattleActData __0, BattleActData __result)
            {
                var act = __result ?? __0;
                if (Engine.Targets.Count == 0 || act == null) return;
                try
                {
                    var native = Units(act.TargetUnitDatas);
                    var (answer, _) = BattlePhaseRules.First(Bind(Engine.Targets, d => (Func<BattleUnitData[]>)(() => d(act, native))),
                        (n, e) => Warn("BattleTargets.Policy", n, e));
                    if (answer == null) return;
                    if (answer.Length == native.Length)
                    {
                        bool same = true;
                        for (int i = 0; i < answer.Length && same; i++) same = Same(answer[i], native[i]);
                        if (same) return;
                    }
                    act.ChangeTargetUnits(new Il2CppReferenceArray<BattleUnitData>(answer));
                }
                catch (Exception e) { Hooks.WarnOnce("BattleTargets.AfterTargets", e); }
            }

            public static void AfterCover(BattleActData __result)
            {
                var act = __result;
                if ((Engine.Guards.Count == 0 && Engine.Covered.Count == 0) || act == null) return;
                try
                {
                    var targets = act.TargetUnitDatas;
                    if (targets == null || targets.Length != 1 || targets[0] == null) return;
                    BattleUnitData covered = act.ProtectedTarget;
                    BattleUnitData nativeGuard = covered != null && !Same(targets[0], covered) ? targets[0] : null;
                    if (nativeGuard == null) covered = null;
                    BattleUnitData target = covered ?? targets[0];
                    BattleUnitData guard = nativeGuard;
                    string by = "native";
                    if (Engine.Guards.Count > 0)
                    {
                        var (answer, name) = BattlePhaseRules.First(Bind(Engine.Guards, d => (Func<BattleUnitData[]>)(() => d(act, target, nativeGuard))),
                            (n, e) => Warn("BattleCover.Policy", n, e));
                        if (answer != null)
                        {
                            by = name;
                            guard = answer.Length > 0 && !Same(answer[0], target) ? answer[0] : null;
                            if (!Same(guard, nativeGuard))
                            {
                                var t = new Il2CppReferenceArray<BattleUnitData>(1);
                                if (guard == null)
                                {
                                    act.ProtectedTarget = null;
                                    act.ProtectUnitOthers = null;
                                    t[0] = target;
                                }
                                else
                                {
                                    act.SetProtectData(guard, target, null);
                                    t[0] = guard;
                                }
                                act.TargetUnitDatas = t;
                            }
                        }
                    }
                    if (guard == null || Engine.Covered.Count == 0) return;
                    foreach (var o in Engine.Covered.ToArray())
                    {
                        try { o(act, guard, target, nativeGuard, by); }
                        catch (Exception e) { Warn("BattleCover.Covered", o.Method.Name, e); }
                    }
                }
                catch (Exception e) { Hooks.WarnOnce("BattleCover.AfterCover", e); }
            }

            public static void HitStart(BattleFunction2 __instance)
            {
                (BattleActData, BattleUnitData, BattleUnitData)? hit = null;
                try
                {
                    var act = __instance?.battleActData;
                    var covered = act?.ProtectedTarget;
                    var targets = act?.TargetUnitDatas;
                    if (covered != null && targets != null && targets.Length == 1 && targets[0] != null && !Same(targets[0], covered))
                        hit = (act, targets[0], covered);
                }
                catch (Exception e) { Hooks.WarnOnce("BattleCover.HitStart", e); }
                hits.Push(hit);
                if (hit.HasValue) Notify(hit.Value, true);
            }

            public static void HitEnd()
            {
                var hit = hits.Count > 0 ? hits.Pop() : null;
                if (hit.HasValue) Notify(hit.Value, false);
            }

            static void Notify((BattleActData Act, BattleUnitData Guard, BattleUnitData Covered) hit, bool starting)
            {
                foreach (var o in Engine.Hits.ToArray())
                {
                    try { o(hit.Act, hit.Guard, hit.Covered, starting); }
                    catch (Exception e) { Warn("BattleCover.Hit", o.Method.Name, e); }
                }
            }

            public static void AfterReflect(BattleActData __0, BattleUnitData __1)
            {
                if (Engine.Reflected.Count == 0 || __0 == null || __1 == null) return;
                try
                {
                    var to = Units(__0.ReflectedTargetUnitDatas);
                    foreach (var o in Engine.Reflected.ToArray())
                    {
                        try { o(__0, __1, to); }
                        catch (Exception e) { Warn("BattleReflect.Reflected", o.Method.Name, e); }
                    }
                }
                catch (Exception e) { Hooks.WarnOnce("BattleReflect.AfterReflect", e); }
            }

            // the game's own gate before its roll: the target is on the attacker's other side and wears Black Belt
            static bool Rolls(BattleUnitData attacker, BattleUnitData target)
            {
                if (attacker == null || target == null) return false;
                if ((int)BattleUtility.GetUnitType(attacker) == (int)BattleUtility.GetUnitType(target)) return false;
                var conditions = target.BattleUnitDataInfo?.GetConfirmedConditionType();
                return conditions != null && conditions.Contains(ConditionType.BlackBelt);
            }

            public static bool BlackBeltRoll(BattleUnitData __0, BattleUnitData __1, ref BattleActData __result)
            {
                if (Engine.BlackBelt.Count == 0) return true;
                try
                {
                    if (!Rolls(__0, __1)) return true;
                    var (answer, by) = BattlePhaseRules.Vote(Bind(Engine.BlackBelt, d => (Func<bool?>)(() => d(__0, __1))),
                        (n, e) => Warn("BlackBeltCounters.Policy", n, e));
                    AppDomain.CurrentDomain.SetData(Key + ".blackbelt-by", by ?? "native");
                    if (!answer.HasValue) return true;
                    if (answer.Value)
                    {
                        var act = BattleProvider.CreateFightActData(__1, __0, BattleActData.ActType.Interrupt);
                        if (act == null) return true;
                        act.isCounter = true;
                        __result = act;
                    }
                    else __result = null;
                    return false;
                }
                catch (Exception e) { Hooks.WarnOnce("BlackBeltCounters.Roll", e); return true; }
            }
        }
    }
}
