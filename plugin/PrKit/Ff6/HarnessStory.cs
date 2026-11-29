using System;
using System.Collections.Generic;
using System.Linq;
using Last.Management;

namespace PrKit.Ff6
{
    // Story-state fixtures over the harness (2026-11-28, first for T-Edition's scenes past the first act): a test
    // puts the game at a point of the story (the flags a room's load script reads to show an NPC layer, the party
    // members it checks) and then warps in, so the NPCs of later story layers are there to talk to. The flags
    // come from tools/story_layers.py (the load script walked symbolically). A plugin opts in with Register().
    //   story                               the flags this fixture changed (old -> now) and the party
    //   story flags CAT:I=V [CAT:I=V ...]   set story flags / variables (ScenarioFlag1-4, TreasureFlag1-4, ...),
    //                                       remembering each one's value before the first change
    //   story undo                          put every flag the fixture changed back, and the party as it was before
    //                                       its first join/leave (a test's next request starts from the game's own state)
    //   story join ID [ID ...]              characters (status ids 1 Terra .. 14 Umaro) join the active party, as the
    //                                       game's own join call does (SystemCall.JoinCharacter); ones already in it stay
    //   story leave ID [ID ...]             characters leave it (SystemCall.SecedeCharacter; the last one stays)
    //   answer N [N ...]                    the next script menus answered N... (0 = the first choice; test runs only)
    //   cores / endscript                   where a running scene waits / end it (Integrator.ExitAll; not in a battle),
    //                                       and `state` says "waits: ..." once the main script holds one instruction 5 s
    // Test runs only (a test run never saves); nothing calls it in a player's game.
    public static class HarnessStory
    {
        static bool registered;
        static readonly Dictionary<(string cat, int index), int> before = new Dictionary<(string, int), int>();
        static List<int> partyBefore;    // the active party before the fixture's first join/leave (undo puts it back)

        // h: the plugin's Harmony, for `answer` (its Select hook goes in only in a harness run, never a player's game)
        public static void Register(HarmonyLib.Harmony h = null)
        {
            if (registered) return;
            registered = true;
            if (h != null && Harness.Active)
                Hooks.Patch(h, HarmonyLib.AccessTools.Method(typeof(Last.Interpreter.Instructions.External.Message), "Select"),
                            typeof(HarnessStory), prefix: nameof(Select_Prefix));
            Harness.Register("answer", Answer, "answer [N ...]: the next script menus (Select) answered N... at once, as the player " +
                "would pick (0 = the first choice); no argument: the menus answered so far and the answers left");
            Harness.Register("story", Story, "story [flags CAT:I=V ... | undo | join ID ... | leave ID ...]: a story-state fixture: set story flags " +
                "(the values before remembered; undo puts them back) and party members, then warp into a room (tools/story_layers.py)");
            Harness.Register("cores", _ => Cores(false), "cores: every interpreter core running a script: its address and instruction");
            // a scene that hangs fails its test, but the game goes on: the interpreter's own ExitAll ends every core
            Harness.Register("endscript", _ =>
            {
                var integ = Last.Interpreter.Integrator.Instance;
                if (integ == null || !integ.IsMainCoreAlive()) return "endscript: no script running";
                var bm = Last.Battle.BattlePlugManager.Instance();
                if (bm != null && bm.IsBattle()) return "endscript: in a battle: not ended (its script waits for the battle; killall ends that)";
                string where = Cores(true), name = integ.scriptName;
                integ.ExitAll();
                return $"endscript: ended {name} (it waited at: {where})";
            }, "endscript: end a running script (Integrator.ExitAll), saying where it waited: a test's hung scene fails without losing the game");
            // a scene that never ends: `state` says where it waits once the main core has held one instruction 5 s
            Harness.StateParts.Add(() => Stuck());
        }

        // --- answer: a scene's menus picked from a queue (BC's bcanswer, for any FF6 mod) ---------------------------
        static readonly Queue<int> answers = new Queue<int>();
        static readonly List<string> answered = new List<string>();

        static string Answer(string[] a)
        {
            if (a.Length == 0) return $"answer: menus answered {(answered.Count == 0 ? "none" : string.Join(" | ", answered))}; left {answers.Count}";
            answers.Clear();
            foreach (var x in a)
                if (int.TryParse(x, out int n) && n >= 0) answers.Enqueue(n);
                else return $"error: '{x}' is not a choice number";
            return $"answer: the next {answers.Count} menus answered {string.Join(" ", answers)}";
        }

        public static bool Select_Prefix(Last.Interpreter.MainCore mc, ref int __result)
        {
            if (answers.Count == 0) return true;   // the game's own menu
            int pick = answers.Dequeue();
            Last.Interpreter.DataStorage.Instance?.SetMessageSelection(pick);
            try { answered.Add(string.Join("/", (mc?.op?.sValues ?? new string[0]).Where(v => !string.IsNullOrEmpty(v))) + $" -> {pick}"); }
            catch (Exception) { }
            Kit.Info($"[harness] menu answered {pick} (script {MapScripts.Current})");
            __result = 0;
            return false;
        }

        // --- where a running scene waits (2026-11-28: ted-story-act1's scenes that never ended) ------------------

        static int stuckAddr = -1;
        static float stuckSince;

        static string Stuck()
        {
            try
            {
                var integ = Last.Interpreter.Integrator.Instance;
                if (integ == null || !integ.IsMainCoreAlive()) { stuckAddr = -1; return null; }
                var main = integ.cores?[0];
                int addr = main?.programCounter?.currentAddress ?? -1;
                float now = UnityEngine.Time.realtimeSinceStartup;
                if (addr != stuckAddr) { stuckAddr = addr; stuckSince = now; return null; }
                return now - stuckSince < 5f ? null : "waits: " + Cores(true);
            }
            catch (Exception) { return null; }
        }

        static string Cores(bool brief)
        {
            var parts = new List<string>();
            try
            {
                var integ = Last.Interpreter.Integrator.Instance;
                if (integ?.cores == null) return "no interpreter";
                foreach (var c in integ.cores)
                {
                    var ins = c?.currentInstruction;
                    if (c == null || ins == null || (brief && c.type != 1 && c.type != 2)) continue;   // main, puppets
                    var sv = string.Join(",", ins.operands?.sValues ?? new string[0]).Trim(',');
                    var iv = ins.operands?.iValues == null ? "" : string.Join(",", ins.operands.iValues.Take(4));
                    parts.Add($"core {c.coreID}{(c.type == 1 ? " main" : c.type == 2 ? " puppet" : $" type {c.type}")} at " +
                              $"{c.programCounter?.currentAddress}: {ins.mnemonic} [{iv}]{(sv.Length > 0 ? " " + sv : "")}");
                }
            }
            catch (Exception e) { parts.Add("cores: " + e.Message); }
            return parts.Count == 0 ? "no core runs" : string.Join(" | ", parts);
        }

        static string Story(string[] a)
        {
            var ds = Last.Interpreter.DataStorage.Instance;
            if (ds == null) return "error: no DataStorage (not in a game yet)";
            if (a.Length == 0) return Summary(ds);
            switch (a[0])
            {
                case "flags":
                {
                    var done = new List<string>();
                    foreach (var arg in a.Skip(1))
                    {
                        int colon = arg.IndexOf(':'), eq = arg.IndexOf('=');
                        if (colon < 1 || eq < colon + 2 || !int.TryParse(arg.Substring(colon + 1, eq - colon - 1), out int i) ||
                            !int.TryParse(arg.Substring(eq + 1), out int v))
                            return $"error: '{arg}' is not CAT:INDEX=VALUE";
                        string cat = arg.Substring(0, colon);
                        int old;
                        try { old = ds.Get(cat, i); }
                        catch (Exception e) { return $"error: {cat} {i}: {e.Message}"; }
                        if (!before.ContainsKey((cat, i))) before[(cat, i)] = old;
                        ds.Set(cat, i, v);
                        done.Add($"{cat}:{i} {old}->{ds.Get(cat, i)}");
                    }
                    return "story flags: " + (done.Count == 0 ? "none given" : string.Join(" ", done));
                }
                case "undo":
                {
                    int n = 0;
                    foreach (var kv in before) { ds.Set(kv.Key.cat, kv.Key.index, kv.Value); n++; }
                    before.Clear();
                    string party = "";
                    if (partyBefore != null)
                    {
                        // the party as it was before the fixture's first join/leave: joiners leave, leavers come back
                        var now = PartyIds();
                        foreach (var id in now.Where(x => !partyBefore.Contains(x) && x >= 1 && x <= 14).ToList())
                            if (PartyIds().Count > 1) Last.Interpreter.Instructions.SystemCall.Current.SecedeCharacter(id, false);
                        foreach (var id in partyBefore.Where(x => !now.Contains(x) && x >= 1 && x <= 14))
                            Last.Interpreter.Instructions.SystemCall.Current.JoinCharacter(id, -1, (Last.Defaine.User.CorpsId)1, true, false, false);
                        party = $"; party back to {string.Join(" ", PartyIds())}";
                        partyBefore = null;
                    }
                    return $"story undo: {n} flags back to their values before{party}";
                }
                case "join":
                {
                    var joined = new List<string>();
                    var have = PartyIds();
                    if (partyBefore == null) partyBefore = new List<int>(have);
                    foreach (var arg in a.Skip(1))
                    {
                        if (!int.TryParse(arg, out int id) || id < 1 || id > 14) return $"error: '{arg}' is not a character status id 1-14";
                        if (have.Contains(id)) { joined.Add($"{id} (already in the party)"); continue; }
                        Last.Interpreter.Instructions.SystemCall.Current.JoinCharacter(id, -1, (Last.Defaine.User.CorpsId)1, true, false, false);
                        joined.Add(id.ToString());
                    }
                    return $"story join: {string.Join(" ", joined)}; party now {string.Join(" ", PartyIds())}";
                }
                case "leave":
                {
                    // a room that shows whoever is away (Map_20171_2: one NPC layer per character not with you)
                    var left = new List<string>();
                    var have = PartyIds();
                    if (partyBefore == null) partyBefore = new List<int>(have);
                    foreach (var arg in a.Skip(1))
                    {
                        if (!int.TryParse(arg, out int id) || id < 1 || id > 14) return $"error: '{arg}' is not a character status id 1-14";
                        if (!have.Contains(id)) { left.Add($"{id} (not in the party)"); continue; }
                        if (have.Count <= 1) { left.Add($"{id} (the last one: stays)"); continue; }
                        Last.Interpreter.Instructions.SystemCall.Current.SecedeCharacter(id, false);
                        have.Remove(id);
                        left.Add(id.ToString());
                    }
                    return $"story leave: {string.Join(" ", left)}; party now {string.Join(" ", PartyIds())}";
                }
                default:
                    return "error: story [flags CAT:I=V ... | undo | join ID ... | leave ID ...]";
            }
        }

        static string Summary(Last.Interpreter.DataStorage ds) =>
            $"story: {before.Count} flags changed" +
            (before.Count == 0 ? "" : ": " + string.Join(" ", before.Select(kv => $"{kv.Key.cat}:{kv.Key.index} {kv.Value}->{ds.Get(kv.Key.cat, kv.Key.index)}"))) +
            $"; party {string.Join(" ", PartyIds())}";

        // the active party's character status ids (corps 1), as BNW's DreamTest reads them
        static List<int> PartyIds()
        {
            var ids = new List<int>();
            var udm = UserDataManager.Instance();
            var owned = udm?.GetOwnedCharactersClone(true);
            if (udm == null || owned == null) return ids;
            foreach (var c in udm.GetCorpsListClone())
            {
                if (c == null || (int)c.Id != 1) continue;
                foreach (var o in owned) if (o != null && o.Id == c.CharacterId) { ids.Add(o.characterStatusId); break; }
            }
            return ids;
        }
    }
}
