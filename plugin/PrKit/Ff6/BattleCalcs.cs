using System;
using System.Collections.Generic;
using HarmonyLib;
using Last.Battle;
using Last.Data.Master;
using Last.Systems;
using UniqueCaller = Last.Battle.Function.BattleFunction23;
using ResultDic = Il2CppSystem.Collections.Generic.Dictionary<Last.Battle.BattleUnitData, Last.Systems.ICalcResult>;
using ValuePolicy = System.Func<Last.Systems.CalcControllerProvider, Last.Systems.ICalcResult, Last.Battle.BattleActData, Last.Battle.BattleUnitData, string, int, int, int, int, int, int?>;
using FactorPolicy = System.Func<Last.Systems.CalcControllerProvider, Last.Systems.ICalcResult, Last.Battle.BattleActData, Last.Battle.BattleUnitData, string, int, int, int, int, int, double?>;
using OverridePolicy = System.Func<Last.Systems.CalcControllerProvider, Last.Systems.ICalcResult, Last.Battle.BattleActData, Last.Battle.BattleUnitData, string, int, int, int, int, int, System.ValueTuple<int, int, int[]>?>;
using ClampPolicy = System.Func<Last.Systems.CalcControllerProvider, Last.Systems.ICalcResult, Last.Battle.BattleActData, Last.Battle.BattleUnitData, string, int, int, int, int, int, System.ValueTuple<int, int>?>;
using CalcObserver = System.Action<Last.Systems.CalcControllerProvider, Last.Systems.ICalcResult, Last.Battle.BattleActData, Last.Battle.BattleUnitData, string, int, int, int, int, double, string, string>;

namespace PrKit.Ff6
{
    // Where a result was produced. Kind groups the sites as physical, magic, recovery or special.
    public static class CalcSite
    {
        public const int Fight = 1, Magic = 2, FixedBaseMagic = 3, Recovery = 4, FixedBaseRecovery = 5,
                         FixedRecovery = 6, FixedRecoveryShare = 7, FixedResultRecovery = 8,
                         Throw = 9, Unique = 10, HolyWater = 11, UniqueProvider = 12;
        public const int Physical = 1, MagicKind = 2, RecoveryKind = 3, Special = 4;

        public static int KindOf(int site) => site switch
        {
            Fight or Throw => Physical,
            Magic or FixedBaseMagic => MagicKind,
            Recovery or FixedBaseRecovery or FixedRecovery or FixedRecoveryShare or FixedResultRecovery => RecoveryKind,
            Unique or HolyWater or UniqueProvider => Special,
            _ => 0,
        };

        public static string Name(int site) => site switch
        {
            Fight => "GetFightStatus", Magic => "GetMagicStatus", FixedBaseMagic => "GetFixedBaseValueMagicStatus",
            Recovery => "GetRecoveryStatus", FixedBaseRecovery => "GetFixedBaseValueRecoveryStatus",
            FixedRecovery => "GetFixedRecoveryStatus()", FixedRecoveryShare => "GetFixedRecoveryStatus(int)",
            FixedResultRecovery => "GetFixedResultValueRecoveryStatus", Throw => "GetThrowStatus", Unique => "GetUniqueStatus",
            HolyWater => "GetHolyWaterValue", UniqueProvider => "UniqueUpdateParameterProvider", _ => "site " + site,
        };
    }

    // One result as policies see it. Provider is the game's calculator for its own sites, null for UniqueProvider.
    // Target is the unit hit. Act and UniqueKey are set for UniqueProvider only. Argument is GetMagicStatus's
    // standardValue or the int the Fixed sites take (base value or denominator), else 0. Value is the current value:
    // the native value for base policies, the base value for multipliers, and the multiplied value for overrides and clamps.
    public readonly record struct BattleCalc(CalcControllerProvider Provider, ICalcResult Result, BattleActData Act, BattleUnitData Target,
        string UniqueKey, int Site, int Argument, int NativeValue, HitType NativeHitType, int Value)
    {
        public int Kind => CalcSite.KindOf(Site);
    }

    // An override's value, a new hit type or null to keep it, and condition ids to add to the result (such as KO).
    public readonly record struct CalcOverride(int Value, HitType? HitType = null, int[] AddConditions = null);

    // What reached the result after every postfix. Base and Override name the winning policies, or null.
    // Factor is the product of the policies' multipliers. Value and HitType are read when observers run.
    public readonly record struct BattleCalcOutcome(CalcControllerProvider Provider, ICalcResult Result, BattleActData Act, BattleUnitData Target,
        string UniqueKey, int Site, int Argument, int NativeValue, HitType NativeHitType, int Value, HitType HitType, double Factor,
        string Base, string Override)
    {
        public int Kind => CalcSite.KindOf(Site);
    }

    // FF6 battle calculator policies in fixed phases on every native producer of a battle number:
    // base, multipliers, override, clamp, then observers. See hooks.md, "FF6 battle calculator policies".
    public static class BattleCalcs
    {
        const string Key = "pr.ff6.battle-calcs.v1";
        static readonly HashSet<(string Kind, Delegate Caller)> registered = new HashSet<(string, Delegate)>();

        static BattleCalc Calc(CalcControllerProvider c, ICalcResult r, BattleActData act, BattleUnitData unit, string key,
            int site, int arg, int native, int hit, int value) =>
            new BattleCalc(c, r, act, unit, key, site, arg, native, (HitType)hit, value);

        // Replace the native value before multipliers. The first answer in descending priority wins.
        public static bool RegisterBase(Harmony h, string name, Func<BattleCalc, int?> choose, int priority = 0)
        {
            if (choose == null) throw new ArgumentNullException(nameof(choose));
            ValuePolicy shared = (c, r, act, unit, key, site, arg, native, hit, value) => choose(Calc(c, r, act, unit, key, site, arg, native, hit, value));
            return Subscribe(h, "base:" + Name(name, choose), priority, shared, choose);
        }

        // A factor on the base value. Every answer joins one product, applied once and rounded half to even.
        // A policy that needs an integer step (the SNES's LSR) can return wanted / Value: alone, it reproduces the step.
        public static bool RegisterMultiplier(Harmony h, string name, Func<BattleCalc, double?> factor, int priority = 0)
        {
            if (factor == null) throw new ArgumentNullException(nameof(factor));
            FactorPolicy shared = (c, r, act, unit, key, site, arg, native, hit, value) => factor(Calc(c, r, act, unit, key, site, arg, native, hit, value));
            return Subscribe(h, "multiply:" + Name(name, factor), priority, shared, factor);
        }

        // A value, and optionally a hit type and added conditions, after multipliers. The first answer in descending
        // priority wins; later overrides are not asked.
        public static bool RegisterOverride(Harmony h, string name, Func<BattleCalc, CalcOverride?> choose, int priority = 0)
        {
            if (choose == null) throw new ArgumentNullException(nameof(choose));
            OverridePolicy shared = (c, r, act, unit, key, site, arg, native, hit, value) =>
                choose(Calc(c, r, act, unit, key, site, arg, native, hit, value)) is CalcOverride o
                    ? (o.Value, o.HitType.HasValue ? (int)o.HitType.Value : BattleCalcRules.Keep, o.AddConditions) : null;
            return Subscribe(h, "override:" + Name(name, choose), priority, shared, choose);
        }

        // The limits for a value a policy changed. The first answer in descending priority wins.
        public static bool RegisterClamp(Harmony h, string name, Func<BattleCalc, (int Min, int Max)?> limits, int priority = 0)
        {
            if (limits == null) throw new ArgumentNullException(nameof(limits));
            ClampPolicy shared = (c, r, act, unit, key, site, arg, native, hit, value) => limits(Calc(c, r, act, unit, key, site, arg, native, hit, value));
            return Subscribe(h, "clamp:" + Name(name, limits), priority, shared, limits);
        }

        // Each result after every postfix on its producer, including postfixes outside BattleCalcs.
        public static bool Observe(Harmony h, Action<BattleCalcOutcome> observer)
        {
            if (observer == null) throw new ArgumentNullException(nameof(observer));
            CalcObserver shared = (c, r, act, unit, key, site, arg, native, hit, factor, by, over) =>
                observer(new BattleCalcOutcome(c, r, act, unit, key, site, arg, native, (HitType)hit, r.GetValue(false), r.GetHitType(),
                                               factor, by, over));
            return Subscribe(h, "observe", 0, shared, observer);
        }

        static string Name(string name, Delegate d) => string.IsNullOrEmpty(name) ? d.Method.Name : name;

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
            internal static readonly List<(int Priority, string Name, ValuePolicy P)> Bases = new List<(int, string, ValuePolicy)>();
            internal static readonly List<(int Priority, string Name, FactorPolicy P)> Factors = new List<(int, string, FactorPolicy)>();
            internal static readonly List<(int Priority, string Name, OverridePolicy P)> Overrides = new List<(int, string, OverridePolicy)>();
            internal static readonly List<(int Priority, string Name, ClampPolicy P)> Clamps = new List<(int, string, ClampPolicy)>();
            internal static readonly List<CalcObserver> Observers = new List<CalcObserver>();
            static bool? policyHooks, observerHooks;

            internal static bool Subscribe(Harmony h, string kind, int priority, Delegate d)
            {
                if (!Install(ref policyHooks, h, "FF6 battle calcs", Priority.First, false)) return false;
                int colon = kind.IndexOf(':');
                string phase = colon < 0 ? kind : kind.Substring(0, colon), name = colon < 0 ? kind : kind.Substring(colon + 1);
                switch (phase)
                {
                    case "base" when d is ValuePolicy p: Insert(Bases, priority, name, p); return true;
                    case "multiply" when d is FactorPolicy p: Insert(Factors, priority, name, p); return true;
                    case "override" when d is OverridePolicy p: Insert(Overrides, priority, name, p); return true;
                    case "clamp" when d is ClampPolicy p: Insert(Clamps, priority, name, p); return true;
                    case "observe" when d is CalcObserver o:
                        if (!Install(ref observerHooks, h, "FF6 battle calc observers", Priority.Last, true)) return false;
                        Observers.Add(o);
                        return true;
                }
                return false;
            }

            static void Insert<T>(List<(int Priority, string Name, T P)> list, int priority, string name, T p)
            {
                int index = list.FindIndex(x => x.Priority < priority);
                list.Insert(index < 0 ? list.Count : index, (priority, name, p));
            }

            static bool Install(ref bool? done, Harmony h, string name, int priority, bool observers)
            {
                if (done.HasValue) return done.Value;
                var g = new HookGroup(h, typeof(Hooks_), name);
                var none = Type.EmptyTypes;
                var one = new[] { typeof(int) };
                string P(string site) => observers ? "Seen" + site : site;
                var calc = typeof(CalcControllerProvider);
                g.Add(calc, "GetFightStatus", postfix: P("Fight"), priority: priority)
                 .Add(calc, "GetMagicStatus", postfix: P("Magic"), priority: priority)
                 .Add(calc, "GetFixedBaseValueMagicStatus", postfix: P("FixedBaseMagic"), args: one, priority: priority)
                 .Add(calc, "GetRecoveryStatus", postfix: P("Recovery"), priority: priority)
                 .Add(calc, "GetFixedBaseValueRecoveryStatus", postfix: P("FixedBaseRecovery"), args: one, priority: priority)
                 .Add(calc, "GetFixedRecoveryStatus", postfix: P("FixedRecovery"), args: none, priority: priority)
                 .Add(calc, "GetFixedRecoveryStatus", postfix: P("FixedRecoveryShare"), args: one, priority: priority)
                 .Add(calc, "GetFixedResultValueRecoveryStatus", postfix: P("FixedResultRecovery"), args: one, priority: priority)
                 .Add(calc, "GetThrowStatus", postfix: P("Throw"), priority: priority)
                 .Add(calc, "GetUniqueStatus", postfix: P("Unique"), priority: priority)
                 .Add(calc, "GetHolyWaterValue", postfix: P("HolyWater"), priority: priority);
                // the unique-ability provider's HitCalc takes its dictionaries by ref, which Il2CppInterop's trampoline
                // can't patch (InvalidProgramException); BattleFunction23.HitCalc, its only caller, takes nothing
                if (observers) g.Add(typeof(UniqueCaller), "HitCalc", postfix: nameof(Hooks_.SeenUniqueProvider), priority: priority);
                else g.Add(typeof(UniqueCaller), "HitCalc", prefix: nameof(Hooks_.UniqueStart), postfix: nameof(Hooks_.UniqueProvider),
                           priority: priority);
                done = g.Apply().Success;
                return done.Value;
            }

            sealed class Record
            {
                public int Site, Argument, Native, Hit;
                public double Factor = 1.0;
                public string Base, Override, Key;
                public BattleActData Act;
                public BattleUnitData Unit;
            }

            static readonly Dictionary<IntPtr, Record> pending = new Dictionary<IntPtr, Record>();

            static bool Any => Bases.Count + Factors.Count + Overrides.Count + Clamps.Count + Observers.Count > 0;

            // --- the calculator's own sites ------------------------------------------------------------------

            internal static void Site(CalcControllerProvider c, ICalcResult r, int site, int arg)
            {
                if (c == null || r == null || !Any) return;
                try
                {
                    if (!Hooks.IsA<CalcControllerProvider>(c)) return;
                    var target = c.target;
                    BattleUnitData unit = null;
                    try { unit = target != null ? c.GetUnitData(target) : null; } catch { unit = null; }
                    var (value, hit) = Decide(c, r, null, unit, null, site, arg);
                    if (target != null && scopes.Count > 0)
                    {
                        var composed = scopes[scopes.Count - 1].Composed;
                        if (!composed.TryGetValue(target.Pointer, out var list)) composed[target.Pointer] = list = new List<(IntPtr, int, int)>();
                        list.Add((r.Pointer, value, hit));
                    }
                }
                catch (Exception e) { Hooks.WarnOnce("BattleCalcs.Site", e); }
            }

            // -> the value and hit type the result carries afterwards
            static (int Value, int Hit) Decide(CalcControllerProvider c, ICalcResult r, BattleActData act, BattleUnitData unit, string key, int site, int arg)
            {
                int native = r.GetValue(false), hit = (int)r.GetHitType();
                var bases = new List<(string, Func<int, int?>)>(Bases.Count);
                foreach (var (_, name, p) in Bases.ToArray()) bases.Add((name, v => p(c, r, act, unit, key, site, arg, native, hit, v)));
                var factors = new List<(string, Func<int, double?>)>(Factors.Count);
                foreach (var (_, name, p) in Factors.ToArray()) factors.Add((name, v => p(c, r, act, unit, key, site, arg, native, hit, v)));
                var overrides = new List<(string, Func<int, (int, int, int[])?>)>(Overrides.Count);
                foreach (var (_, name, p) in Overrides.ToArray()) overrides.Add((name, v => p(c, r, act, unit, key, site, arg, native, hit, v)));
                var clamps = new List<(string, Func<int, (int, int)?>)>(Clamps.Count);
                foreach (var (_, name, p) in Clamps.ToArray()) clamps.Add((name, v => p(c, r, act, unit, key, site, arg, native, hit, v)));
                var o = BattleCalcRules.Compose(native, hit, bases, factors, overrides, clamps,
                    (name, e) => Hooks.WarnOnce("BattleCalcs." + name, e));
                if (o.Changed) Write(r, o, hit);
                var after = o.Changed ? (o.Value, o.HitType) : (native, hit);
                if (Observers.Count == 0) return after;
                if (pending.Count > 256) pending.Clear();   // results whose observer postfix never ran
                pending[r.Pointer] = new Record { Site = site, Argument = arg, Native = native, Hit = hit, Factor = o.Factor,
                                                  Base = o.Base, Override = o.Override, Key = key, Act = act, Unit = unit };
                return after;
            }

            static void Write(ICalcResult r, BattleCalcRules.Composed o, int nativeHit)
            {
                if (o.AddConditions == null && o.HitType == nativeHit) { r.SetValue(o.Value); return; }
                var conditions = r.GetConditions();
                if (o.AddConditions != null)
                {
                    conditions ??= new Il2CppSystem.Collections.Generic.List<Condition>();
                    foreach (int id in o.AddConditions)
                    {
                        bool present = false;
                        foreach (var have in conditions) if (have != null && have.Id == id) { present = true; break; }
                        var add = present ? null : MasterManager.Instance?.GetData<Condition>(id);
                        if (add != null) conditions.Add(add);
                    }
                }
                r.SetStatus(o.Value, (HitType)o.HitType, r.GetHitCount(), conditions, false);
            }

            internal static void Report(ICalcResult r, int site, CalcControllerProvider c)
            {
                if (r == null || Observers.Count == 0) return;
                try
                {
                    if (!pending.Remove(r.Pointer, out var rec) || rec.Site != site)
                        rec = new Record { Site = site, Native = r.GetValue(false), Hit = (int)r.GetHitType() };
                    foreach (var observer in Observers.ToArray())
                    {
                        try { observer(c, r, rec.Act, rec.Unit, rec.Key, rec.Site, rec.Argument, rec.Native, rec.Hit, rec.Factor, rec.Base, rec.Override); }
                        catch (Exception e) { Hooks.WarnOnce("BattleCalcs.Observe." + observer.Method.Name, e); }
                    }
                }
                catch (Exception e) { Hooks.WarnOnce("BattleCalcs.Report", e); }
            }

            // --- the unique-ability provider's own results ---------------------------------------------------
            // BattleFunction23.HitCalc calls UniqueUpdateParameterProvider.HitCalc (interface slot 5, its only caller),
            // which fills the function's result dictionary per target, from a calculator site (composed there) or from
            // its own HitCalc* helpers and SetStatusClacResult. The prefix records the entries; the postfix composes
            // the entries this call added or changed that no site composed: a site's own result object, or a copy
            // of its value and hit type for the same target, is skipped (FLARE_STAR's helper asks GetUniqueStatus for a
            // throwaway 0 Miss and builds the hit itself; GP Rain keeps GetFixedBaseValueMagicStatus's result).

            internal sealed class Scope
            {
                public int Frame;
                public readonly Dictionary<IntPtr, (IntPtr Result, int Value, int Hit)> Before = new Dictionary<IntPtr, (IntPtr, int, int)>();
                // per target parameter: the results a site composed, with the value and hit type they carry
                public readonly Dictionary<IntPtr, List<(IntPtr Result, int Value, int Hit)>> Composed =
                    new Dictionary<IntPtr, List<(IntPtr, int, int)>>();
            }

            static readonly List<Scope> scopes = new List<Scope>();

            internal static Scope UniqueStart(ResultDic dic)
            {
                if (!Any) return null;
                try
                {
                    int frame = UnityEngine.Time.frameCount;
                    scopes.RemoveAll(s => s.Frame != frame);   // a HitCalc that threw before its postfix
                    var scope = new Scope { Frame = frame };
                    if (dic != null)
                        foreach (var kv in dic)
                            if (kv.Key != null && kv.Value != null)
                                scope.Before[kv.Key.Pointer] = (kv.Value.Pointer, kv.Value.GetValue(false), (int)kv.Value.GetHitType());
                    scopes.Add(scope);
                    return scope;
                }
                catch (Exception e) { Hooks.WarnOnce("BattleCalcs.UniqueStart", e); return null; }
            }

            internal static void UniqueEnd(Scope scope, BattleActData act, ResultDic dic, string key)
            {
                if (scope == null) return;
                scopes.Remove(scope);
                if (dic == null || !Any) return;
                try
                {
                    var entries = new List<(BattleUnitData Unit, ICalcResult Result)>();
                    foreach (var kv in dic)
                    {
                        var unit = kv.Key;
                        var r = kv.Value;
                        if (unit == null || r == null) continue;
                        int value = r.GetValue(false), hit = (int)r.GetHitType();
                        var parameter = unit.BattleUnitDataInfo?.Parameter;
                        if (parameter != null && scope.Composed.TryGetValue(parameter.Pointer, out var sites) &&
                            sites.Exists(x => x.Result == r.Pointer || (x.Value == value && x.Hit == hit))) continue;
                        if (scope.Before.TryGetValue(unit.Pointer, out var was) && was.Result == r.Pointer &&
                            was.Value == value && was.Hit == hit) continue;
                        entries.Add((unit, r));
                    }
                    foreach (var (unit, r) in entries) Decide(null, r, act, unit, key, CalcSite.UniqueProvider, 0);
                }
                catch (Exception e) { Hooks.WarnOnce("BattleCalcs.UniqueEnd", e); }
            }

            internal static void UniqueReport(ResultDic dic)
            {
                if (dic == null || Observers.Count == 0 || pending.Count == 0) return;
                try
                {
                    var results = new List<ICalcResult>();
                    foreach (var kv in dic)
                        if (kv.Value != null && pending.TryGetValue(kv.Value.Pointer, out var rec) && rec.Site == CalcSite.UniqueProvider)
                            results.Add(kv.Value);
                    foreach (var r in results) Report(r, CalcSite.UniqueProvider, null);
                }
                catch (Exception e) { Hooks.WarnOnce("BattleCalcs.UniqueReport", e); }
            }
        }

        public static class Hooks_
        {
            public static void Fight(CalcControllerProvider __instance, ICalcResult __result) => Engine.Site(__instance, __result, CalcSite.Fight, 0);
            public static void Magic(CalcControllerProvider __instance, int standardValue, ICalcResult __result) => Engine.Site(__instance, __result, CalcSite.Magic, standardValue);
            public static void FixedBaseMagic(CalcControllerProvider __instance, int __0, ICalcResult __result) => Engine.Site(__instance, __result, CalcSite.FixedBaseMagic, __0);
            public static void Recovery(CalcControllerProvider __instance, ICalcResult __result) => Engine.Site(__instance, __result, CalcSite.Recovery, 0);
            public static void FixedBaseRecovery(CalcControllerProvider __instance, int __0, ICalcResult __result) => Engine.Site(__instance, __result, CalcSite.FixedBaseRecovery, __0);
            public static void FixedRecovery(CalcControllerProvider __instance, ICalcResult __result) => Engine.Site(__instance, __result, CalcSite.FixedRecovery, 0);
            public static void FixedRecoveryShare(CalcControllerProvider __instance, int __0, ICalcResult __result) => Engine.Site(__instance, __result, CalcSite.FixedRecoveryShare, __0);
            public static void FixedResultRecovery(CalcControllerProvider __instance, int __0, ICalcResult __result) => Engine.Site(__instance, __result, CalcSite.FixedResultRecovery, __0);
            public static void Throw(CalcControllerProvider __instance, ICalcResult __result) => Engine.Site(__instance, __result, CalcSite.Throw, 0);
            public static void Unique(CalcControllerProvider __instance, ICalcResult __result) => Engine.Site(__instance, __result, CalcSite.Unique, 0);
            public static void HolyWater(CalcControllerProvider __instance, ICalcResult __result) => Engine.Site(__instance, __result, CalcSite.HolyWater, 0);

            public static void UniqueStart(UniqueCaller __instance, out object __state)
            {
                __state = null;
                try { __state = Hooks.IsA<UniqueCaller>(__instance) ? Engine.UniqueStart(__instance.ICalcResultDic) : null; }
                catch (Exception e) { PrKit.Hooks.WarnOnce("BattleCalcs.UniqueStart", e); }
            }

            public static void UniqueProvider(UniqueCaller __instance, object __state)
            {
                if (__state is not Engine.Scope scope) return;
                string key = null;
                try { key = __instance.GetUniqueKey(); } catch (Exception) { key = null; }
                Engine.UniqueEnd(scope, __instance.battleActData, __instance.ICalcResultDic, key);
            }

            public static void SeenFight(CalcControllerProvider __instance, ICalcResult __result) => Engine.Report(__result, CalcSite.Fight, __instance);
            public static void SeenMagic(CalcControllerProvider __instance, ICalcResult __result) => Engine.Report(__result, CalcSite.Magic, __instance);
            public static void SeenFixedBaseMagic(CalcControllerProvider __instance, ICalcResult __result) => Engine.Report(__result, CalcSite.FixedBaseMagic, __instance);
            public static void SeenRecovery(CalcControllerProvider __instance, ICalcResult __result) => Engine.Report(__result, CalcSite.Recovery, __instance);
            public static void SeenFixedBaseRecovery(CalcControllerProvider __instance, ICalcResult __result) => Engine.Report(__result, CalcSite.FixedBaseRecovery, __instance);
            public static void SeenFixedRecovery(CalcControllerProvider __instance, ICalcResult __result) => Engine.Report(__result, CalcSite.FixedRecovery, __instance);
            public static void SeenFixedRecoveryShare(CalcControllerProvider __instance, ICalcResult __result) => Engine.Report(__result, CalcSite.FixedRecoveryShare, __instance);
            public static void SeenFixedResultRecovery(CalcControllerProvider __instance, ICalcResult __result) => Engine.Report(__result, CalcSite.FixedResultRecovery, __instance);
            public static void SeenThrow(CalcControllerProvider __instance, ICalcResult __result) => Engine.Report(__result, CalcSite.Throw, __instance);
            public static void SeenUnique(CalcControllerProvider __instance, ICalcResult __result) => Engine.Report(__result, CalcSite.Unique, __instance);
            public static void SeenHolyWater(CalcControllerProvider __instance, ICalcResult __result) => Engine.Report(__result, CalcSite.HolyWater, __instance);
            public static void SeenUniqueProvider(UniqueCaller __instance) => Engine.UniqueReport(__instance?.ICalcResultDic);
        }
    }
}
