using System;
using System.Collections.Generic;
using HarmonyLib;
using Last.Battle;
using Last.Data;
using PrKit;
using Pool = BattleOptions.MultiplierRules.Pool;

namespace BattleOptions
{
    sealed partial class Multipliers
    {
        // Only the live battle parameters get different maxima. Keep the party's normal
        // values for SaveParameter, including escapes, and for characters leaving via Tag In.
        sealed record Pools(CharacterParameterBase Parameter, bool Party, Pool? Hp, Pool? Mp);
        static readonly Dictionary<IntPtr, Pools> pools = new();
        static bool tracking;

        static void ApplyPools(Harmony h)
        {
            var hooks = typeof(Multipliers);
            if (!Hooks.Patch(h, typeof(BattleController), "SaveParameter", hooks, prefix: nameof(Finish)) ||
                !Hooks.Patch(h, typeof(BattleController), "Exit", hooks, prefix: nameof(Finish)) ||
                !BattleLifecycle.ObserveVictory(h, _ => Finish())) return;
            bool Max(Type type, string method, string postfix) =>
                Hooks.Patch(h, type, method, hooks, postfix: postfix, priority: Priority.Last);
            partyHp.Available = Max(typeof(PlayerCharacterParameter), "ConfirmedMaxHp", nameof(MaxHp));
            if (partyMp.Entry != null) partyMp.Available = Max(typeof(PlayerCharacterParameter), "ConfirmedMaxMp", nameof(MaxMp));
            enemyHp.Available = Max(typeof(EnemyCharacterParameter), "ConfirmedMaxHp", nameof(MaxHp));
            enemyMp.Available = Max(typeof(EnemyCharacterParameter), "ConfirmedMaxMp", nameof(MaxMp));
            BattleLifecycle.FormationReady += Start;
            BattleLifecycle.Exited += _ => Finish();
        }

        public static void MaxHp(CharacterParameterBase __instance, ref int __result)
        {
            if (pools.Count > 0 && pools.TryGetValue(__instance.Pointer, out var unit) && unit.Hp is Pool hp) __result = hp.Max;
        }

        public static void MaxMp(CharacterParameterBase __instance, ref int __result)
        {
            if (pools.Count > 0 && pools.TryGetValue(__instance.Pointer, out var unit) && unit.Mp is Pool mp) __result = mp.Max;
        }

        static bool Active(Rate rate) => rate.Available && rate.Percent != 100;
        static void Start(BattlePlugManager battle)
        {
            tracking = Active(partyHp) || Active(partyMp) || Active(enemyHp) || Active(enemyMp);
            if (tracking) Track(battle);
        }

        // Include reinforcements and party changes. Most frames don't need a new snapshot.
        public override void Update()
        {
            if (tracking && UnityEngine.Time.frameCount % 6 == 0 && BattleLifecycle.Current is { } battle) Track(battle);
        }

        static void Track(BattlePlugManager battle)
        {
            if ((Active(partyHp) || Active(partyMp)) && battle.GetPlayerUnits() is { } players)
                foreach (var unit in players) Enter(unit, true);
            if ((Active(enemyHp) || Active(enemyMp)) && battle.GetEnemyUnits() is { } enemies)
                foreach (var unit in enemies) Enter(unit, false);
        }

        static void Enter(BattleUnitData unit, bool party)
        {
            var p = unit?.BattleUnitDataInfo?.Parameter;
            if (p == null || pools.ContainsKey(p.Pointer)) return;
            var hpRate = party ? partyHp : enemyHp;
            var mpRate = party ? partyMp : enemyMp;
            Pool? hp = Active(hpRate) ? new Pool(p.CurrentHP, p.ConfirmedMaxHp(), hpRate.Percent) : null;
            Pool? mp = Active(mpRate) ? new Pool(p.CurrentMP, p.ConfirmedMaxMp(), mpRate.Percent) : null;
            pools.Add(p.Pointer, new Pools(p, party, hp, mp));
            if (hp.HasValue) p.CurrentHP = hp.Value.Start;
            if (mp.HasValue) p.CurrentMP = mp.Value.Start;
            if (TestRun.Running)
                Kit.Info($"[multipliers] {(party ? "party" : "enemy")} HP {p.CurrentHP}/{p.ConfirmedMaxHp()}, MP {p.CurrentMP}/{p.ConfirmedMaxMp()}");
        }

        internal static void Leave(CharacterParameterBase p)
        {
            if (p == null || !pools.Remove(p.Pointer, out var unit) || !unit.Party) return;
            if (unit.Hp is Pool hp) p.CurrentHP = hp.After(p.CurrentHP);
            if (unit.Mp is Pool mp) p.CurrentMP = mp.After(p.CurrentMP);
            if (TestRun.Running) Kit.Info($"[multipliers] restored HP {p.CurrentHP}/{p.ConfirmedMaxHp()}, MP {p.CurrentMP}/{p.ConfirmedMaxMp()}");
        }

        public static void Finish()
        {
            tracking = false;
            if (pools.Count == 0) return;
            foreach (var unit in new List<Pools>(pools.Values))
            {
                if (!unit.Party) continue;
                try { Leave(unit.Parameter); }
                catch (Exception e) { Hooks.WarnOnce("multipliers.restore", e); }
            }
            pools.Clear();
        }
    }
}
