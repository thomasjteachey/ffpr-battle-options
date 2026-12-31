using System;
using System.Collections.Generic;
using HarmonyLib;
using Last.Battle;
using Last.Data;
using Last.Management;
using PrKit;
using Pool = BattleOptions.MultiplierRules.Pool;

namespace BattleOptions
{
    sealed partial class Multipliers
    {
        // ---- the party: everywhere in the game --------------------------------------------------------------------
        //
        // Every maximum the game asks a party member for is scaled, so menus, inns, items, events and battles agree,
        // and the current HP and MP are kept on that same scale. A save file always holds the normal numbers: they
        // are converted as a character is written and read, so a file fits any percentage, and a game without this mod.

        static int hpPercent = 100, mpPercent = 100;   // in force; follow the settings outside battle
        [ThreadStatic] static int normal;              // > 0: this thread wants the unscaled maxima
        // The normal value each character's scaled one was made from, so changing the setting back and forth, or
        // loading and saving, can't heal or hurt anybody by rounding.
        static readonly Dictionary<(int Id, bool Mp), Pool> made = new();

        static void ApplyParty(Harmony h)
        {
            var hooks = typeof(Multipliers);
            var player = typeof(PlayerCharacterParameter);
            if (!Hooks.Patch(h, player, "ToJSON", hooks, prefix: nameof(Saving), finalizer: nameof(Saved)) ||
                !Hooks.Patch(h, player, "FromJson", hooks, prefix: nameof(Loading), postfix: nameof(Loaded), finalizer: nameof(Normally),
                    priority: Priority.Last)) return;
            // FF II raises HP and MP by comparing what a battle cost with the maximum: growth stays the game's own
#if FF2_BUILD
            foreach (string growth in new[] { "ExecutionParameterUpHp", "ExecutionParameterUpMp" })
                if (!Hooks.Patch(h, typeof(Last.Systems.StatusUpProvider), growth, hooks, prefix: nameof(Growing), finalizer: nameof(Normally)))
                    return;
#endif
            partyHp.Available = Hooks.Patch(h, player, "ConfirmedMaxHp", hooks, postfix: nameof(PartyMaxHp), priority: Priority.Last);
            if (partyMp.Entry != null)
                partyMp.Available = Hooks.Patch(h, player, "ConfirmedMaxMp", hooks, postfix: nameof(PartyMaxMp), priority: Priority.Last);
        }

        public static void PartyMaxHp(ref int __result)
        {
            if (hpPercent != 100 && normal == 0) __result = MultiplierRules.Scale(__result, hpPercent);
        }

        public static void PartyMaxMp(ref int __result)
        {
            if (mpPercent != 100 && normal == 0) __result = MultiplierRules.Scale(__result, mpPercent);
        }

        static int NormalMax(PlayerCharacterParameter p, bool mp)
        {
            normal++;
            try { return mp ? p.ConfirmedMaxMp() : p.ConfirmedMaxHp(); }
            finally { normal--; }
        }

        // currentHP and currentMP are the bare fields: the properties cap at the maximum of the moment
        static int ToNormal(PlayerCharacterParameter p, bool mp)
        {
            int now = mp ? p.currentMP : p.currentHP, percent = mp ? mpPercent : hpPercent;
            if (percent == 100) return now;
            int max = NormalMax(p, mp);
            if (p.parent is { } who)
                lock (made)
                    if (made.TryGetValue((who.Id, mp), out var pool) && pool.Maximum == max && pool.Percent == percent) return pool.After(now);
            return new Pool(0, max, percent).After(now);
        }

        static void FromNormal(PlayerCharacterParameter p, bool mp, int value)
        {
            var pool = new Pool(value, NormalMax(p, mp), mp ? mpPercent : hpPercent);
            if (p.parent is { } who) lock (made) made[(who.Id, mp)] = pool;
            if (mp) p.currentMP = pool.Start;
            else p.currentHP = pool.Start;
        }

        // The settings can only be changed in the menu; a battle under way keeps the scale it began with.
        static void Follow()
        {
            int hp = partyHp.Available ? partyHp.Percent : 100, mp = partyMp.Available ? partyMp.Percent : 100;
            if ((hp == hpPercent && mp == mpPercent) || BattleLifecycle.Current != null) return;
            var values = new List<(PlayerCharacterParameter P, int Hp, int Mp)>();
            if (UserDataManager.Instance()?.OwnedCharacterList is { } party)
                foreach (var who in party)
                    if (who?.Parameter is { } p) values.Add((p, ToNormal(p, false), ToNormal(p, true)));
            (bool hpToo, bool mpToo) = (hp != hpPercent, mp != mpPercent);
            (hpPercent, mpPercent) = (hp, mp);
            foreach (var (p, normalHp, normalMp) in values)
            {
                if (hpToo) FromNormal(p, false, normalHp);
                if (mpToo) FromNormal(p, true, normalMp);
            }
            if (TestRun.Running) Kit.Info($"[multipliers] party HP {hp}%, MP {mp}%: {PartyLine()}");
        }

        internal static string PartyLine()
        {
            var parts = new List<string>();
            if (UserDataManager.Instance()?.OwnedCharacterList is { } party)
                foreach (var who in party)
                    if (who?.Parameter is { } p)
                        parts.Add($"{who.Name} {p.CurrentHP}/{p.ConfirmedMaxHp()} ({ToNormal(p, false)}/{NormalMax(p, false)}) " +
                                  $"{p.CurrentMP}/{p.ConfirmedMaxMp()} ({ToNormal(p, true)}/{NormalMax(p, true)})");
            return string.Join("; ", parts);
        }

        // bo rate [<key> <percent> | hurt <hp> | heal <hp> | base <hp> | saved]: the party's HP and MP, scaled (normal); "saved" is
        // what a save file would hold now
        internal static string Test(string[] a)
        {
            var user = UserDataManager.Instance();
            if (a.Length == 2 && int.TryParse(a[1], out int number))
            {
                if (a[0] == "base")
                {
                    foreach (var who in user.OwnedCharacterList)
                        (who.Parameter.AddtionalMaxHp, who.Parameter.AddtionalMaxMp) = (number, Math.Min(number, 999));
                }
                else if (a[0] is "hurt" or "heal")
                {
                    var client = new OwnedCharacterClient();
                    foreach (var who in user.OwnedCharacterList)
                        if (a[0] == "hurt") client.SubtractionHp(who.Id, number); else client.AddHp(who.Id, number);
                }
                else if (Array.Find(Rows, r => r.Entry?.Definition.Key == a[0]) is { } rate) { rate.Entry.Entry.Value = number; Follow(); }
                else return "error: no such multiplier: " + a[0];
            }
            if (a.Length == 1 && a[0] == "saved")
            {
                var parts = new List<string>();
                foreach (var who in user.OwnedCharacterList)
                    if (who?.Parameter is { } p)
                    {
                        var text = System.Text.Json.Nodes.JsonNode.Parse(p.ToJSON());
                        parts.Add($"{who.Name} {text["currentHP"]} {text["currentMP"]}");
                    }
                return "rate saved: " + string.Join("; ", parts) + " | in play " + PartyLine();
            }
            return "rate: " + PartyLine();
        }

        public static void Saving(PlayerCharacterParameter __instance, out (int Hp, int Mp)? __state)
        {
            __state = null;
            if (hpPercent == 100 && mpPercent == 100) return;
            int hp = ToNormal(__instance, false), mp = ToNormal(__instance, true);
            __state = (__instance.currentHP, __instance.currentMP);
            (__instance.currentHP, __instance.currentMP) = (hp, mp);
            if (TestRun.Running) Hooks.NoteOnce("multiplier-saving", () => $"[multipliers] written to a save: HP {hp}, in play {__instance.CurrentHP}");
        }

        public static void Saved(PlayerCharacterParameter __instance, (int Hp, int Mp)? __state)
        {
            if (__state is { } held) (__instance.currentHP, __instance.currentMP) = held;
        }

        public static void Loading() => normal++;

        public static void Loaded(PlayerCharacterParameter __instance)
        {
            int read = __instance.currentHP;
            if (hpPercent != 100) FromNormal(__instance, false, read);
            if (TestRun.Running && hpPercent != 100)
                Hooks.NoteOnce("multiplier-loaded", () => $"[multipliers] read from a save: HP {read}, in play {__instance.currentHP}");
            if (mpPercent != 100) FromNormal(__instance, true, __instance.currentMP);
        }

        public static void Growing()
        {
            normal++;
            if (TestRun.Running) Hooks.NoteOnce("multiplier-growth", () => "[multipliers] FF II growth reads the normal maxima");
        }

        public static void Normally() => normal--;

        // ---- enemies ------------------------------------------------------------------------------------------------

        sealed record EnemyPools(CharacterParameterBase Parameter, Pool? Hp, Pool? Mp);
        static readonly Dictionary<IntPtr, EnemyPools> enemies = new();
        static bool tracking;

        static void ApplyEnemies(Harmony h)
        {
            bool Max(string method, string postfix) =>
                Hooks.Patch(h, typeof(EnemyCharacterParameter), method, typeof(Multipliers), postfix: postfix, priority: Priority.Last);
            enemyHp.Available = Max("ConfirmedMaxHp", nameof(EnemyMaxHp));
            enemyMp.Available = Max("ConfirmedMaxMp", nameof(EnemyMaxMp));
            BattleLifecycle.FormationReady += Start;
            BattleLifecycle.Exited += _ => Forget();
        }

        public static void EnemyMaxHp(CharacterParameterBase __instance, ref int __result)
        {
            if (enemies.Count > 0 && enemies.TryGetValue(__instance.Pointer, out var unit) && unit.Hp is Pool hp) __result = hp.Max;
        }

        public static void EnemyMaxMp(CharacterParameterBase __instance, ref int __result)
        {
            if (enemies.Count > 0 && enemies.TryGetValue(__instance.Pointer, out var unit) && unit.Mp is Pool mp) __result = mp.Max;
        }

        static bool Active(Rate rate) => rate.Available && rate.Percent != 100;

        static void Start(BattlePlugManager battle)
        {
            Forget();
            tracking = Active(enemyHp) || Active(enemyMp);
            if (tracking) Track(battle);
        }

        static void Forget()
        {
            tracking = false;
            enemies.Clear();
        }

        // Include reinforcements. Most frames don't need a new snapshot.
        public override void Update()
        {
            Follow();
            if (tracking && UnityEngine.Time.frameCount % 6 == 0 && BattleLifecycle.Current is { } battle) Track(battle);
        }

        static void Track(BattlePlugManager battle)
        {
            if (battle.GetEnemyUnits() is not { } units) return;
            foreach (var unit in units)
            {
                var p = unit?.BattleUnitDataInfo?.Parameter;
                if (p == null || enemies.ContainsKey(p.Pointer)) continue;
                Pool? hp = Active(enemyHp) ? new Pool(p.CurrentHP, p.ConfirmedMaxHp(), enemyHp.Percent) : null;
                Pool? mp = Active(enemyMp) ? new Pool(p.CurrentMP, p.ConfirmedMaxMp(), enemyMp.Percent) : null;
                enemies.Add(p.Pointer, new EnemyPools(p, hp, mp));
                if (hp.HasValue) p.CurrentHP = hp.Value.Start;
                if (mp.HasValue) p.CurrentMP = mp.Value.Start;
                if (TestRun.Running)
                    Kit.Info($"[multipliers] enemy HP {p.CurrentHP}/{p.ConfirmedMaxHp()}, MP {p.CurrentMP}/{p.ConfirmedMaxMp()}");
            }
        }
    }
}
