#if PRKIT_PORTS   // the SNES port hosts' parts (FF IV-VI builds: PrKit.props)
using System;
using System.Collections.Generic;
using System.Text.Json;
using HarmonyLib;
using Last.Battle;
using Monster = Last.Data.Master.Monster;

namespace PrKit.Ff5
{
    // A boss that changes form pays once, as on the SNES: a form that gave way to the next one is off the field, not
    // beaten (C2/74A8 leaves it out of the mask C2/52A2 pays by), so only the one that falls gives its EXP and its item.
    // The remaster also counts the form before it (ArchaeAvis through battle flag 22, Gilgamesh through the status that
    // sends him away), which nobody sees there: its own forms have 0 EXP. A mod's have their own.
    // The port names the forms, {"373": 334, ...}: "next_forms" in its combat.json (tools/ff5_battle_forms.py). A form
    // beaten before it changes pays as any monster does.
    // And a monster its friends raise pays once, however often it falls (C2/52A2 goes by who lies there at the end): the
    // remaster counts every fall, so three bosses who raise each other paid ten times over, with ten draws for an item.
    // Harness: the log's [rewards] lines.
    public static class FormRewards
    {
        public const string Setting = "next_forms";
        static readonly PortRule rule = new PortRule("a changed form's reward", Setting);

        public static void Start(Harmony h) => rule.Start(() =>
            Hooks.Patch(h, typeof(BattleAddExpPlug), "SetExpditionMonsters", typeof(FormRewards), postfix: nameof(Counted_Postfix))
                ? null : "the list of beaten monsters isn't hooked");

        // the forms `next` took over from
        static HashSet<int> Before(int next)
        {
            var before = new HashSet<int>();
            if (CombatRules.PortSetting(Setting) is not { ValueKind: JsonValueKind.Object } forms) return before;
            foreach (var f in forms.EnumerateObject())
                if (f.Value.TryGetInt32(out int n) && n == next && int.TryParse(f.Name, out int id)) before.Add(id);
            return before;
        }

        // The game adds a beaten monster to what the battle pays (its item draw comes after, from a list of its own).
        public static void Counted_Postfix(BattleAddExpPlug __instance, Monster monster)
        {
            try
            {
                if (monster == null) return;
                var draws = BattlePlugManager.Instance()?.BattleItemDropPlug?.lotMonsters;
                Raised(__instance.expeditionMonsters, draws, monster.Id);
                var before = Before(monster.Id);
                if (before.Count == 0) return;
                int paid = Drop(__instance.expeditionMonsters, before);
                int items = Drop(draws, before);
                if (paid + items > 0) Kit.Info($"[rewards] monster {monster.Id} took over from {string.Join(", ", before)}: {paid} EXP and {items} item draw(s) not paid");
            }
            catch (Exception e) { Hooks.WarnOnce("rewards.forms", e); }
        }

        // no more of a kind are paid than stand (or lie) in the battle. The item draw of this fall is added after this one.
        static void Raised(Il2CppSystem.Collections.Generic.List<Monster> paid, Il2CppSystem.Collections.Generic.List<Monster> draws, int id)
        {
            int there = 0;
            foreach (var e in BattlePlugManager.Instance()?.GetEnemyUnits() ?? new BattleEnemyData[0])
                if (e?.MonsterMaster?.Id == id) there++;
            if (there == 0) return;          // (not to be told: it is paid as the game has it)
            int over = Trim(paid, id, there), items = Trim(draws, id, there - 1);
            if (over + items > 0) Kit.Info($"[rewards] monster {id} fell again: {over} EXP and {items} item draw(s) not paid");
        }

        static int Trim(Il2CppSystem.Collections.Generic.List<Monster> list, int id, int most)
        {
            int n = 0, gone = 0;
            for (int i = (list?.Count ?? 0) - 1; i >= 0; i--)
                if (list[i] is { } m && m.Id == id && ++n > most) { list.RemoveAt(i); gone++; }
            return gone;
        }

        static int Drop(Il2CppSystem.Collections.Generic.List<Monster> list, HashSet<int> ids)
        {
            int n = 0;
            for (int i = (list?.Count ?? 0) - 1; i >= 0; i--)
                if (list[i] is { } m && ids.Contains(m.Id)) { list.RemoveAt(i); n++; }
            return n;
        }
    }
}
#endif
