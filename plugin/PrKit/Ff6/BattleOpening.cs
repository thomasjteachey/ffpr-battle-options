using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Last.Battle;
using Last.Data.Master;
using TypePolicy = System.Func<Last.Data.Master.MonsterParty, Last.Battle.BattleUnitData[], Last.Battle.BattleUnitData[], int?>;
using GaugePolicy = System.Action<int, Last.Battle.BattleUnitData[], Last.Battle.BattleUnitData[], System.Func<Last.Battle.BattleUnitData, float>, System.Action<Last.Battle.BattleUnitData, float>>;

namespace PrKit.Ff6
{
    // FF6's battle opening (verified on the PR's GameAssembly, 2026-12-02):
    //  1. BattlePlugManager.Init makes a new BattlePopPlug whose cached type (fixedPreeMptiveState) is Non (-1).
    //  2. BattleProgressATB.Init zeroes every gauge (AddGaugeStatus) and calls SetPreeMptive. Its
    //     BattlePopPlug.Calculation rolls the type while the cache is Non: GetWeight takes the monster party's six
    //     flags times the HIGH_ or LOW_WALKING_* constants (by average level), zeroes side attack for a lone party
    //     member (except party 470) and pincer for a lone monster, lets PassiveContentManagement (relics) adjust
    //     each weight, and CommonUtility.GetRandWeight picks one. The result is cached; later calls return it.
    //     SetPreeMptive then gives each unit a random gauge from (ENEMY_)ACCUMULATION_ATB_<type> (0,0 skips).
    //  3. BattleController.InitBattleFormation calls Calculation again (the cache), forces SideAttack for battle
    //     flag 27, calls SetPreeMptive once more (the last gauge initialization), then turns the formation for a
    //     back attack, pincer or side attack.
    // BattlePopPlug.ChangeState and GetResult share their code with unrelated accessors: never patch them.
    public readonly record struct OpeningCheck(MonsterParty Party, IReadOnlyList<BattleUnitData> Players,
        IReadOnlyList<BattleUnitData> Enemies);

    public sealed class OpeningGauges
    {
        readonly Func<BattleUnitData, float> native;
        readonly Action<BattleUnitData, float> set;

        internal OpeningGauges(BattlePopPlug.PreeMptiveState type, BattleUnitData[] players, BattleUnitData[] enemies,
            Func<BattleUnitData, float> native, Action<BattleUnitData, float> set)
        {
            Type = type;
            Players = players;
            Enemies = enemies;
            this.native = native;
            this.set = set;
        }

        public BattlePopPlug.PreeMptiveState Type { get; }
        public IReadOnlyList<BattleUnitData> Players { get; }
        public IReadOnlyList<BattleUnitData> Enemies { get; }

        // The unit's gauge (0-100) as the game has it now: the native range, or a higher-priority policy's value.
        public float Native(BattleUnitData unit) => native(unit);

        // Sets the unit's starting gauge (0-100). A unit a higher-priority policy already set keeps that value.
        public void Set(BattleUnitData unit, float percent) => set(unit, percent);
    }

    public static class BattleOpening
    {
        const string Key = "pr.ff6.battle-opening.v1";
        static readonly HashSet<(string Kind, Delegate Caller)> registered = new HashSet<(string, Delegate)>();

        // The encounter type, asked once per battle where the game would roll it. Return null to keep the roll.
        // The highest-priority answer wins. Battle flag 27 still forces a side attack afterwards.
        public static bool RegisterType(Harmony h, string name, Func<OpeningCheck, BattlePopPlug.PreeMptiveState?> decide,
            int priority = 0)
        {
            if (decide == null) throw new ArgumentNullException(nameof(decide));
            TypePolicy shared = (party, players, enemies) => (int?)decide(new OpeningCheck(party, players, enemies));
            return Subscribe(h, "type:" + NameOf(name, decide), priority, shared, decide);
        }

        // The starting gauges, after the game's last gauge initialization. Units left unset keep the game's value.
        public static bool RegisterGauges(Harmony h, string name, Action<OpeningGauges> decide, int priority = 0)
        {
            if (decide == null) throw new ArgumentNullException(nameof(decide));
            GaugePolicy shared = (type, players, enemies, native, set) =>
                decide(new OpeningGauges((BattlePopPlug.PreeMptiveState)type, players, enemies, native, set));
            return Subscribe(h, "gauges:" + NameOf(name, decide), priority, shared, decide);
        }

        // The name of the policy that chose this battle's type, or "native".
        public static string TypeDecidedBy => AppDomain.CurrentDomain.GetData(Key + ".type-by") as string ?? "native";

        static string NameOf(string name, Delegate d) => string.IsNullOrEmpty(name) ? d.Method.Name : name;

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
            internal static readonly List<(int Priority, string Name, TypePolicy Decide)> Types = new List<(int, string, TypePolicy)>();
            internal static readonly List<(int Priority, string Name, GaugePolicy Decide)> Gauges = new List<(int, string, GaugePolicy)>();
            static bool? typeHooks, gaugeHooks;

            internal static bool Subscribe(Harmony h, string kind, int priority, Delegate d)
            {
                if (kind.StartsWith("type:", StringComparison.Ordinal) && d is TypePolicy type)
                {
                    if (!Install(ref typeHooks, h, "FF6 battle opening type", g =>
                        g.Add(typeof(BattlePopPlug), "Calculation", prefix: nameof(Hooks_.BeforeRoll), priority: Priority.First))) return false;
                    Insert(Types, priority, kind.Substring(5), type);
                    return true;
                }
                if (kind.StartsWith("gauges:", StringComparison.Ordinal) && d is GaugePolicy gauges)
                {
                    if (!Install(ref gaugeHooks, h, "FF6 battle opening gauges", g => g
                        .Add(typeof(BattleController), "InitBattleFormation", prefix: nameof(Hooks_.FormationStart), postfix: nameof(Hooks_.FormationEnd))
                        .Add(typeof(BattleProgressATB), "SetPreeMptive", postfix: nameof(Hooks_.AfterRanges), priority: Priority.Last))) return false;
                    Insert(Gauges, priority, kind.Substring(7), gauges);
                    return true;
                }
                return false;
            }

            static void Insert<T>(List<(int Priority, string Name, T Decide)> list, int priority, string name, T d)
            {
                int index = list.FindIndex(p => p.Priority < priority);
                list.Insert(index < 0 ? list.Count : index, (priority, name, d));
            }

            static bool Install(ref bool? done, Harmony h, string name, Action<HookGroup> add)
            {
                if (done.HasValue) return done.Value;
                var group = new HookGroup(h, typeof(Hooks_), name);
                add(group);
                done = group.Apply().Success;
                return done.Value;
            }
        }

        static int formationDepth;

        static BattleUnitData[] Units<T>(Il2CppReferenceArray<T> array) where T : BattleUnitData
        {
            var list = new List<BattleUnitData>();
            if (array != null)
                foreach (var u in array)
                    if (u != null) list.Add(u);
            return list.ToArray();
        }

        public static class Hooks_
        {
            public static void BeforeRoll(BattlePopPlug __instance, MonsterParty __0, Il2CppReferenceArray<BattleUnitData> __1,
                Il2CppReferenceArray<BattleUnitData> __2)
            {
                try
                {
                    // the roll happens only while the cache is Non and the debug state is 0
                    if (__instance == null || Engine.Types.Count == 0) return;
                    if (__instance.fixedPreeMptiveState != BattlePopPlug.PreeMptiveState.Non || (int)__instance.preeMptiveState != 0) return;
                    AppDomain.CurrentDomain.SetData(Key + ".type-by", "native");
                    BattleUnitData[] players = null, enemies = null;
                    foreach (var (_, name, decide) in Engine.Types.ToArray())
                    {
                        int? state;
                        try { state = decide(__0, players ??= Units(__1), enemies ??= Units(__2)); }
                        catch (Exception e) { Hooks.WarnOnce("BattleOpening.Type." + name, e); continue; }
                        if (!state.HasValue) continue;
                        if (state.Value < 0 || state.Value > (int)BattlePopPlug.PreeMptiveState.SideAttack)
                        {
                            Hooks.WarnOnce("BattleOpening.Type.Range." + name, new ArgumentOutOfRangeException(name, state.Value, "not an encounter type"));
                            continue;
                        }
                        __instance.fixedPreeMptiveState = (BattlePopPlug.PreeMptiveState)state.Value;
                        AppDomain.CurrentDomain.SetData(Key + ".type-by", name);
                        return;
                    }
                }
                catch (Exception e) { Hooks.WarnOnce("BattleOpening.BeforeRoll", e); }
            }

            public static void FormationStart() => formationDepth++;
            public static void FormationEnd() => formationDepth = Math.Max(0, formationDepth - 1);

            public static void AfterRanges(BattleProgressATB __instance)
            {
                if (formationDepth == 0 || Engine.Gauges.Count == 0 || __instance == null) return;
                try
                {
                    var battle = BattlePlugManager.Instance();
                    var gauges = __instance.gaugeStatusDictionary;
                    if (battle == null || gauges == null) return;
                    var type = battle.BattlePopPlug?.fixedPreeMptiveState ?? BattlePopPlug.PreeMptiveState.Normal;
                    var players = Units(battle.GetPlayerUnits());
                    var enemies = Units(battle.GetEnemyUnits());
                    var set = new HashSet<IntPtr>();
                    float Native(BattleUnitData u) => u != null && gauges.ContainsKey(u) ? gauges[u] : 0f;
                    foreach (var (_, name, decide) in Engine.Gauges.ToArray())
                    {
                        void Set(BattleUnitData u, float percent)
                        {
                            if (u == null || !gauges.ContainsKey(u) || !set.Add(u.Pointer)) return;
                            __instance.ChangeATBGaugeByUnitData(u, Math.Clamp(percent, 0f, 100f));
                        }
                        try { decide((int)type, players, enemies, Native, Set); }
                        catch (Exception e) { Hooks.WarnOnce("BattleOpening.Gauges." + name, e); }
                    }
                }
                catch (Exception e) { Hooks.WarnOnce("BattleOpening.AfterRanges", e); }
            }
        }
    }
}
