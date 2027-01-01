using System;
using System.Text.Json;
using System.IO;
using System.Linq;
using PrKit.Events;
using System.Collections.Generic;
using BattleOptions;
using PrKit;

namespace PrKit
{
    // the one thing ArtClaims asks of the kit's Kit.cs, which needs BepInEx
    static class Kit { internal static string ModName = "the mod"; }
}

// Each check prints PASS or FAIL; the exit code is the number that failed.
static class Program
{
    static int failed;

    static int Main()
    {
        Check("Seed guides follow active checks without leaking prizes", SeedGuides);
        Check("Guide covers every game and keeps full answers separate from hints", Guide);
        Check("Multipliers preserve normal values, zero rewards and safe limits", Rates);
        Check("A mod's rules: held, left to the player, and gone again", Rules);
        Check("A mod's rules: every setting counts as gameplay or as looks", RulesCoverSettings);
        Check("Battle HP and MP round-trip, including KO and spent MP", Pools);
        Check("Battle rewards: shares, full amounts and the game's own division", Shares);
        Check("Level-up recovery: none, full and the same percentage", LevelUps);
        Check("SNES Tiles: a mod's own room is left alone, every other room gets them", Rooms);
        Check("SNES Tiles: a claim made or given back while the room is up", ClaimChanges);
        Check("SNES Tiles: a sheet the mod repainted, in any room", Sheets);
        Check("SNES Tiles: a switch and trap do not open as a two-cell door", Doors);
        Check("Held Confirm waits for real time at every battle speed", ConfirmDelay);
        Check("Smart Auto-Battle: rules survive the config file, and none means the game's own", SmartWords);
        Check("Smart Auto-Battle: revive, heal, cure, weakness, in that order", SmartOrder);
        Check("Smart Auto-Battle: healing", SmartHealing);
        Check("Smart Auto-Battle: cures, worst status first", SmartCures);
        Check("Smart Auto-Battle: weaknesses", SmartWeaknesses);
        Check("Other mods' windows: a scene over the whole screen is no window", GuestScenes);
        Check("Other mods' windows: whole, in proportion, inside their place", GuestPlaces);
        Check("Other mods' windows: the menu's column still fits", GuestColumn);
        Check("Config rows: each a number of its own, none of Brave New World's", RowNumbers);
        Console.WriteLine(failed == 0 ? "all passed" : $"{failed} failed");
        return failed;
    }

    static void Rules()
    {
        // (how rules read is the kit's own test, OptionRuleChecks)
        OptionRules.Follow(RunRules.Gameplay);
        OptionRules.GiveText("TurnOrder=player;PartyMaxHP=150;RetryBattle=true;*=Set by this seed.");
        OptionRules.Poll();
        Is(OptionRules.Held("TurnOrder") == null && OptionRules.Held("PartyMaxHP") == "150" && OptionRules.Allows("RetryBattle"), "named");
        Is(OptionRules.Held("TagIn") == "false" && OptionRules.Held("SmoothWalking") == "true" && OptionRules.Held("AutoBattleSpeed") == "1.5", "not named: the game's own");
        Is(OptionRules.Held("CombatLog") == null, "not gameplay");
        OptionRules.GiveText(null);
        OptionRules.Poll();
        Is(!OptionRules.Active && !OptionRules.Locked("PartyMaxHP"), "gone");
    }

    // A new setting has to be put in one list or the other: RunRules.Gameplay, or here
    static void RulesCoverSettings()
    {
        var looks = new HashSet<string>("PauseMode CastBars CombatLog BattleSummary SaveActions EnemyStatus EnemyStatusGlow SnesGraphics SnesBattleUi SnesBattleBackgrounds InterfaceStyle MenuFont PartyFollowers AlwaysWalk HighContrastMap ReduceFlashes TypewriterText WindowColor WindowRed WindowGreen WindowBlue CrtFilter".Split(' '));
        string Source(string name)
        {
            using var reader = new StreamReader(typeof(Program).Assembly.GetManifestResourceStream(name));
            return reader.ReadToEnd();
        }
        var bound = System.Text.RegularExpressions.Regex.Matches(Source("Settings.cs"), "cfg\\.Bind\\(\"(?:Settings|Limits|Growth)\", \"(\\w+)\"").Select(m => m.Groups[1].Value)
            .Concat(System.Text.RegularExpressions.Regex.Matches(Source("Multipliers.cs"), "new\\(\"([^\"]+)\", \"").Select(m => m.Groups[1].Value.Replace(" ", ""))).ToHashSet();
        Is(bound.Count > 50, $"settings found: {bound.Count}");
        foreach (var key in bound) Is(RunRules.Gameplay.ContainsKey(key) != looks.Contains(key), key + " in one list");
        foreach (var key in RunRules.Gameplay.Keys) Is(bound.Contains(key) || key == "RetryBattle", key + " is a setting");
    }

    static class TestTrack
    {
        public static bool Load() => true;
        public static PortChecks Data { get; } = PortChecks.Parse("""
            {"worlds":[{"open":-1},{"open":22}],"key_items":[{"id":1,"content":5}],"checks":[
              {"slot":1,"name":"First","place_text":"Open area","worlds":[1,2],"needs":[],"reward_text":"Secret"},
              {"slot":2,"name":"Second","place_text":"Locked area","needs":[1]},
              {"slot":3,"name":"Unknown","place_text":"Unknown area"}]}
            """);
        public static List<TrackRow> ProgressRows() => new() { new TrackRow { Label = "Count", Value = "1" } };
    }

    static void SeedGuides()
    {
        var asm = typeof(Program).Assembly;
        using var tags = JsonDocument.Parse(asm.GetManifestResourceStream("StoryTags"));
        foreach (var game in tags.RootElement.EnumerateObject())
        foreach (var mod in game.Value.EnumerateObject())
            Is(asm.GetManifestResourceInfo("Guide." + mod.Value.GetString()) != null, "story guide " + mod.Name);
        using var profiles = JsonDocument.Parse(asm.GetManifestResourceStream("BattleOptions.SeedGuides.json"));
        var kinds = new HashSet<string>();
        foreach (var game in profiles.RootElement.EnumerateObject())
        foreach (var mod in game.Value.EnumerateObject())
        {
            var guide = SeedGuide.Find(game.Name, new() { mod.Name });
            Is(guide != null && kinds.Add(guide.Kind), "guide for " + mod.Name);
            Is(SeedGuide.Find(game.Name, new() { mod.Name, "other" }) == null, "mixed mods");
            Is(SeedGuide.RunsOwnEvents(game.Name, new() { "other", mod.Name }) == (guide.Kind == "port"), "own events");
            Is(SeedGuide.Find("ff1", new() { mod.Name }) == null, "wrong game");
            if (guide.Kind == "port")
            {
                var rows = guide.Rows("", null, typeof(TestTrack));
                Is(rows.Count == 3 && rows.Last().Reveal.Contains("First") && !rows.Last().Reveal.Contains("Secret"), "reachable only");
                Is(!rows.Last().Hint.Contains("Open area") && rows.Last().Reveal.Contains("? First"), "unknown pickup");
                Is(rows.Last().Hint.Contains("World 1") && !rows.Last().Hint.Contains("World 2"), "no closed world");
                TestTrack.Data.Bit = n => n == 22;
                Is(guide.Rows("", null, typeof(TestTrack)).Last().Hint.Contains("World 2"), "world opened");
                TestTrack.Data.Give(1, 1);
                TestTrack.Data.Holds = id => id == 5;
                rows = guide.Rows("", null, typeof(TestTrack));
                Is(rows.Count == 3 && rows.Last().Reveal.Contains("Second"), "use current save");
                continue;
            }
            var dir = Directory.CreateTempSubdirectory();
            try
            {
                string root = dir.FullName, seeds = Path.Combine(root, "seeds");
                Directory.CreateDirectory(Path.Combine(seeds, "a"));
                File.WriteAllText(Path.Combine(seeds, "state.json"), """{"active":"a"}""");
                guide.Refresh(root);
                Is(!guide.Story && guide.Mode == null, "no seed metadata");
                string meta = Path.Combine(seeds, "a", guide.Metadata);
                if (guide.Kind == "checks")
                {
                    Is(guide.CheckHints.Count == 62 && guide.CheckHints.Values.All(h => !string.IsNullOrWhiteSpace(h)), "check clue coverage");
                    var example = guide.CheckHints.First();
                    File.WriteAllText(meta, JsonSerializer.Serialize(new { flags = guide.GateFlag }));
                    Directory.CreateDirectory(Path.Combine(root, "baseline"));
                    File.WriteAllText(Path.Combine(root, "baseline", guide.Checks), $$$"""
                        {"checks":[{"flag":1,"gate":1,"name":"Gated"},{"flag":2,"gate":0,"name":"{{{example.Key}}}",
                        "places":[{"world":1,"x":12,"y":54,"when":[[1,20,0]]}]},{"flag":-1,"gate":0,"name":"Missing"}]}
                        """);
                    guide.Refresh(root);
                    var rows = guide.Rows(root, (_, _) => 0, null);
                    Is(rows.Count == 3 && rows.Last().Reveal.Contains(example.Key) && !rows.Last().Hint.Contains(example.Key) && rows.Last().Hint.Contains(example.Value) && rows.Last().Hint.Contains("Northwest"), "open, gated, unsupported");
                    rows = guide.Rows(root, (bank, i) => i == guide.RecruitBase + 1 || i == 2 ? 1 : 0, null);
                    Is(rows.Count == 3 && rows.Last().Reveal.Contains("Gated") && !rows.Last().Title.Contains("Gated"), "gate unlock and taken");
                    Is(guide.Rows(root, (_, i) => i == 20 ? 1 : 0, null).Count == 2, "moving location");
                }
                else
                {
                    File.WriteAllText(meta, JsonSerializer.Serialize(new { mode = "normal", flags = "e", effective_flags = "o t r" }));
                    guide.Refresh(root);
                    Is(guide.ShuffledRecruits && guide.RunTips().Select(t => t.Title).SequenceEqual(new[] { "Party roles", "Treasure hunt", "Finding recruits" }), "effective flags");
                    int revision = 0;
                    foreach (var mode in new[] { "normal", "katn", "dragonhunt", "ancientcave", "racecave", "speedcave", "late" })
                    {
                        File.WriteAllText(meta, JsonSerializer.Serialize(new { mode, flags = "" }));
                        File.SetLastWriteTimeUtc(meta, DateTime.UtcNow.AddMinutes(++revision));
                        guide.Refresh(root);
                        Is(guide.Mode == mode && guide.Story == (mode is "normal" or "katn"), "mode " + mode);
                        Is(!guide.RunTips().Any(), "no stale seed tips");
                        if (guide.Story) continue;
                        var rows = guide.Rows(root, (bank, i) => i == guide.HuntFlags[0] ? 1 : 0, null);
                        Is(rows.Count > 0 && (mode != "dragonhunt" || rows[0].Count == "1 / 8"), "mode-specific guidance");
                    }
                }
                File.Delete(Path.Combine(seeds, "state.json"));
                guide.Refresh(root);
                Is(guide.Mode == null, "unloaded seed");
            }
            finally { dir.Delete(true); }
        }
        Is(kinds.SetEquals(new[] { "checks", "port", "shuffle" }), "all seed types");
    }

    static void Guide()
    {
        var assembly = typeof(Program).Assembly;
        var expected = new Dictionary<string, int>
        {
            ["ff1"] = 249, ["ff2"] = 234, ["ff3"] = 444, ["ff4"] = 400, ["ff5"] = 268, ["ff6"] = 264,
        };
        foreach (string resource in assembly.GetManifestResourceNames())
        {
            if (!resource.StartsWith("Guide.", StringComparison.Ordinal)) continue;
            string game = resource.Substring("Guide.".Length);
            using var stream = assembly.GetManifestResourceStream(resource);
            using var doc = JsonDocument.Parse(stream);
            var data = doc.RootElement;
            Is(data.GetProperty("game").GetString() == game, game);
            var route = data.GetProperty("route");
            Is(route.GetArrayLength() > 1 && route[0][0].GetString() == "", game + " has a starting hint");
            foreach (var step in route.EnumerateArray())
                Is(!string.IsNullOrWhiteSpace(step[1].GetString()), game + " route hint");
            var goals = data.GetProperty("goals").EnumerateArray().ToList();
            Is(goals.Count > 0, game + " completion goals");
            foreach (var goal in goals)
            {
                string hint = goal.GetProperty("hint").GetString();
                Is(!string.IsNullOrWhiteSpace(hint) && hint != goal.GetProperty("answer").GetString(), game + " separate answer");
                Is(!string.IsNullOrWhiteSpace(goal.GetProperty("when").GetString()), game + " gated advice");
            }
            if (game == "ff5")
                for (int i = 220; i <= 227; ++i)
                    Is(goals.Count(g => g.GetProperty("when").GetString().EndsWith("!S1:" + i)) == 1, "individual piano " + i);
            if (game == "ff4")
            {
                var trips = data.GetProperty("side").EnumerateArray().Select(t => t[0].GetString()).ToList();
                Is(trips.Contains("S1:87&!S1:75") && trips.Contains("S1:64&S1:87&!S1:91"), "victory flags for optional summons");
            }
            Is(goals.Any(g => g.GetProperty("title").GetString() == "River dance") == (game == "ff6"), "edition-specific deadlines");
            foreach (var e in data.GetProperty("events").EnumerateArray())
            {
                string hint = e.GetProperty("hint").GetString();
                Is(!string.IsNullOrWhiteSpace(hint) && hint != e.GetProperty("how").GetString(), game + " event hint");
            }
            var flags = new HashSet<int>();
            var closing = new HashSet<int>();
            foreach (var section in new[] { "places", "areas" })
            foreach (var area in data.GetProperty(section).EnumerateArray())
            foreach (var kind in new[] { "chests", "hidden" })
            foreach (var box in area.GetProperty(kind).EnumerateArray())
            {
                int flag = box[0].GetInt32();
                if (section == "places") Is(closing.Add(flag), game + " duplicate missable");
                else Is(!closing.Contains(flag), game + " missable in regular list");
                flags.Add(flag);
                Is(box.GetArrayLength() == 3 || box[3].GetInt32() is >= 0 and <= 8, game + " sector");
            }
            if (expected.Remove(game, out int pickups)) Is(flags.Count == pickups, game + " unique pickups");
        }
        Is(expected.Count == 0, "missing game guides");
    }

    static void Doors()
    {
        var playing = new HashSet<int> { 284, 327 };
        var native = new HashSet<int>();
        Is(DoorPair.Matches(playing, native, 284, 43), "normal door");
        native.Add(327);
        Is(!DoorPair.Matches(playing, native, 284, 43), "native lower half");
        native.Clear();
        native.Add(284);
        Is(!DoorPair.Matches(playing, native, 284, 43), "native upper half");
        native.Clear();
        playing.Add(328);
        Is(!DoorPair.Matches(playing, native, 284, 43), "wider animation");
    }

    static void ConfirmDelay()
    {
        foreach (int fps in new[] { 30, 60, 120 })
        foreach (float speed in new[] { 1f, 1.5f, 2f, 4f })
        {
            float wait = 0f, real = 1f / fps, scaled = real * speed;
            for (int frame = 1; frame <= fps; frame++)
            {
                float before = BattleInputTiming.BeforeTick(wait, scaled, real);
                wait = before <= 0.23f ? before + scaled : before;
                Is((wait >= 0.23f) == (frame * real >= 0.23f), $"{speed}x at {fps} fps, frame {frame}");
            }
        }
        Is(BattleInputTiming.BeforeTick(0.1f, 0f, 0.02f) == 0.1f, "paused");
    }

    static void Rates()
    {
        Is(MultiplierRules.Scale(17, 100) == 17, "default");
        Is(MultiplierRules.Scale(7, 150) == 11, "fractional reward");
        Is(MultiplierRules.Scale(2998, 200) == 5996, "battle gil payout");
        Is(MultiplierRules.ChangeMagicPlan((1, 3, 3), ap => MultiplierRules.Scale(ap, 200)) == (1, 6, 6), "stack learning with the seed, preserve Morph");
        Is(MultiplierRules.ChangeMagicPlan((1, 3, 3), ap => MultiplierRules.Scale(ap, 0)) == (1, 0, 0), "disable AP without disabling Morph");
        Is(MultiplierRules.ChangeMagicPlan((1, 0, 0), ap => MultiplierRules.Scale(ap, 200)) == (1, 0, 0), "respect disabled seed learning");
        Is(MultiplierRules.Scale(7, 0) == 0 && MultiplierRules.Scale(0, 500) == 0, "no reward");
        Is(MultiplierRules.Scale(1, 25) == 1, "positive minimum");
        Is(MultiplierRules.Scale(int.MaxValue, 1000) == int.MaxValue, "overflow");
        Is(Array.IndexOf(MultiplierRules.Rates, 0) < 0 && MultiplierRules.Rewards[0] == 0, "zero only for rewards");
    }

    static void Shares()
    {
        Is(RewardRules.PerHead(1000, 4, true) == 250 && RewardRules.PerHead(1000, 3, true) == 333, "split");
        Is(RewardRules.PerHead(2, 4, true) == 1, "never less than 1");
        Is(RewardRules.PerHead(0, 4, true) == 0 && RewardRules.PerHead(0, 4, false) == 0, "nothing stays nothing");
        Is(RewardRules.PerHead(1000, 4, false) == 1000, "full to each");
        foreach (int total in new[] { 1, 7, 999, 123456 })
        foreach (int earners in new[] { 1, 2, 3, 4 })
        foreach (bool split in new[] { true, false })
        for (int heads = earners; heads <= 14; heads++)
        {
            int each = RewardRules.PerHead(total, heads, split);
            Is(RewardRules.TotalFor(each, earners) / earners == each, "the game divides it back to the same share");
        }
        Is(RewardRules.TotalFor(int.MaxValue, 4) > 0, "overflow");
        Is(RewardRules.Shown(266, 400, 266) == 400 && RewardRules.Shown(532, 400, 266) == 800, "the battle's total, boosts included");
        Is(RewardRules.Shown(0, 0, 0) == 0 && RewardRules.Shown(int.MaxValue / 8, int.MaxValue, 1) == int.MaxValue, "nothing, and overflow");
        Is(LimitRules.Within(12000, 9999) == 9999 && LimitRules.Within(-12000, 9999) == -9999 && LimitRules.Within(5, 9999) == 5, "both signs");
        Is(!LimitRules.OwnDamage(null) && !LimitRules.OwnDamage(new()) && !LimitRules.OwnDamage(new() { "other" }), "the game's own damage");
        using var limits = JsonDocument.Parse(typeof(Program).Assembly.GetManifestResourceStream("BattleOptions.Limits.mods.json"));
        foreach (var mod in limits.RootElement.GetProperty("OwnDamage").EnumerateArray())
            Is(LimitRules.OwnDamage(new() { "other", mod.GetString() }), "a mod with damage rules of its own");
    }

    static void LevelUps()
    {
        const int None = RewardRules.KeepAmount, Full = RewardRules.Full, Share = RewardRules.KeepShare;
        Is(RewardRules.Recover(None, 40, 100, 120) == 40, "none");
        Is(RewardRules.Recover(Full, 40, 100, 120) == 120, "full");
        Is(RewardRules.Recover(Share, 40, 100, 120) == 48, "same percentage");
        Is(RewardRules.Recover(Share, 100, 100, 120) == 120, "a full bar stays full");
        Is(RewardRules.Recover(Share, 0, 100, 120) == 0, "empty stays empty");
        Is(RewardRules.Recover(Share, 1, 9000, 9001) == 1, "at least 1");
        Is(RewardRules.Recover(Share, 0, 0, 5) == 5, "the first MP or charge comes filled");
        Is(RewardRules.Recover(Full, 130, 100, 120) == 130, "never lowers what is there");
        for (int max = 1; max <= 60; max++)
        for (int now = 1; now <= max; now++)
        {
            int after = RewardRules.Recover(Share, now, max, max + 7);
            Is(after >= now && after <= max + 7, "bounds");
        }
    }

    static void Pools()
    {
        foreach (int percent in MultiplierRules.Rates)
        {
            for (int hp = 0; hp <= 103; hp++)
            {
                var pool = new MultiplierRules.Pool(hp, 103, percent);
                Is(pool.Start <= pool.Max && (pool.Start == 0) == (hp == 0), "bounds");
                Is(pool.After(pool.Start) == hp, "unchanged return");
                Is(pool.After(0) == 0, "empty on return");
            }
            var empty = new MultiplierRules.Pool(0, 0, percent);
            Is(empty.Max == 0 && empty.Start == 0, "no MP");
        }
        var mp = new MultiplierRules.Pool(30, 60, 200);
        Is(mp.Start == 60 && mp.Max == 120 && mp.After(40) == 20, "cost");
        // a save read at another percentage, and written back
        foreach (int percent in MultiplierRules.Rates)
            for (int hp = 0; hp <= 103; hp++)
            {
                var played = new MultiplierRules.Pool(0, 103, percent);   // nothing remembered about this character
                int scaled = new MultiplierRules.Pool(hp, 103, percent).Start, saved = played.After(scaled);
                Is(new MultiplierRules.Pool(saved, 103, percent).Start == scaled || percent > 100, "a saved value reads back the same");
                Is(percent < 100 || saved == hp, "nothing lost at a larger scale");
                Is(hp != 103 || saved == 103, "full stays full");
            }
        var hurt = new MultiplierRules.Pool(0, 100, 50);
        Is(hurt.After(25) == 50, "revive");
    }

    static void Check(string what, Action run)
    {
        ArtClaims.Reset(table: true);
        try { run(); Console.WriteLine("PASS " + what); }
        catch (Exception e) { failed++; Console.WriteLine($"FAIL {what}: {e.Message}"); }
    }

    static void Is(bool ok, string what) { if (!ok) throw new Exception(what); }

    static SmartAlly Ally(int hp, int max = 1000, params int[] statuses) => new() { Hp = hp, MaxHp = max, Down = hp == 0, Statuses = new(statuses) };
    static SmartFoe Foe(int hp, int weak = 0, int absorbs = 0) => new() { Hp = hp, Weak = new() { weak }, Absorbs = new() { absorbs } };
    static SmartOption Healing(int cost, int one, int all = 0, bool item = false) => new() { Cost = cost, One = one > 0, All = all > 0, Heal = one, HealAll = all, Item = item };
    static SmartOption Raise(int cost, bool item = false) => new() { Cost = cost, One = true, Revives = true, Item = item };
    static SmartOption Remedy(int cost, bool item, params int[] cures) => new() { Cost = cost, One = true, Cures = new(cures), Item = item };
    static SmartOption Spell(int cost, int power, int element, bool one = true, bool all = false) => new() { Cost = cost, Power = power, Elements = new[] { element }, One = one, All = all, ManyShare = true };

    static string Pick(string rules, SmartAlly[] allies, SmartFoe[] foes, params SmartOption[] options)
    {
        var c = SmartAutoRules.Choose(SmartSettings.Parse(rules), allies, foes, options);
        return c == null ? "own" : $"{c.Rule} {c.Option} on {(c.All ? "all " : "")}{string.Join(",", c.Targets)}";
    }

    static void Picks(string expected, string got, string what) => Is(got == expected, $"{what}: {expected} (got {got})");

    static void SmartWords()
    {
        foreach (var text in new[] { "", "revive", "revive heal=40 cure weakness mp=25 items", "heal=80 items" })
            Is(SmartSettings.Parse(text).ToString() == text, "round trip: " + text);
        Is(!SmartSettings.Parse("").Any && !SmartSettings.Parse(null).Any && !SmartSettings.Parse("nonsense heal=x").Any, "nothing set");
        Is(!SmartSettings.Parse("items").Any, "Use Items alone sets no rule");
        Picks("own", Pick("", new[] { Ally(0), Ally(1) }, new[] { Foe(9, 1) }, Healing(1, 500), Raise(1), Spell(1, 50, 1)), "no rules");
        Picks("own", Pick("revive heal=40 cure weakness", new[] { Ally(1000) }, new[] { Foe(9, 2) }, Healing(1, 500), Raise(1), Spell(1, 50, 1)), "nothing applies");
    }

    static void SmartOrder()
    {
        const string All = "revive heal=40 cure weakness";
        var foes = new[] { Foe(9, 1) };
        var kit = new[] { Healing(1, 900), Raise(5), Remedy(1, false, 10), Spell(4, 50, 1) };
        Picks("Revive 1 on 1", Pick(All, new[] { Ally(100), Ally(0), Ally(900, 1000, 10) }, foes, kit), "a fallen ally first");
        Picks("Heal 0 on 0", Pick(All, new[] { Ally(100), Ally(900, 1000, 10) }, foes, kit), "then the hurt");
        Picks("Cure 2 on 1", Pick(All, new[] { Ally(400), Ally(900, 1000, 10) }, foes, kit), "then the poisoned (40% is not under 40%)");
        Picks("Weakness 3 on 0", Pick(All, new[] { Ally(400), Ally(900) }, foes, kit), "then the weak enemy");
        Picks("Weakness 3 on 0", Pick("weakness", new[] { Ally(100), Ally(0) }, foes, kit), "only the rules that are on");
        var coming = Ally(0); coming.ComingRevive = true;
        Picks("own", Pick("revive", new[] { coming, Ally(5) }, foes, kit), "someone is raising them already");
        var away = Ally(0); away.Reachable = false;
        Picks("Revive 1 on 1", Pick("revive", new[] { away, Ally(0) }, foes, kit), "one who left the battle is passed over");
        Picks("own", Pick("revive", new[] { Ally(0) }, foes, Raise(1, item: true)), "no items without Use Items");
        Picks("Revive 0 on 0", Pick("revive items", new[] { Ally(0) }, foes, Raise(1, item: true)), "items with it");
        Picks("Revive 1 on 0", Pick("revive items", new[] { Ally(0) }, foes, Raise(1, item: true), Raise(9)), "spells before items");
    }

    static void SmartHealing()
    {
        var none = new SmartFoe[0];
        var tiers = new[] { Healing(30, 9999), Healing(3, 200), Healing(9, 750) };
        Picks("Heal 2 on 1", Pick("heal=40", new[] { Ally(300), Ally(100), Ally(1000) }, none, tiers), "the most hurt, with the cheapest that covers it");
        Picks("Heal 1 on 0", Pick("heal=80", new[] { Ally(790) }, none, tiers), "a small wound, a small spell");
        Picks("Heal 1 on 0", Pick("heal=40", new[] { Ally(100, 5000) }, none, Healing(3, 200), Healing(4, 600)), "nothing covers it: the strongest");
        var coming = Ally(100); coming.ComingHp = 750;
        Picks("own", Pick("heal=40", new[] { coming }, none, tiers), "healing is on its way");
        Picks("Heal 2 on 1", Pick("heal=40", new[] { coming, Ally(200) }, none, tiers), "the second healer takes the next one");
        var zombie = Ally(100); zombie.NoHeal = true;
        Picks("own", Pick("heal=40", new[] { zombie }, none, tiers), "healing would hurt them");
        var shell = Ally(100); shell.Reflects = true;
        Picks("own", Pick("heal=40", new[] { shell }, none, tiers), "Reflect turns the spell");
        Picks("Heal 0 on 0", Pick("heal=40 items", new[] { shell }, none, Healing(1, 500, item: true)), "a potion is not turned");
        Picks("Heal 0 on all 0,1,2", Pick("heal=40", new[] { Ally(100), Ally(200), Ally(1000) }, none, Healing(9, 750, 375)), "two hurt: all of them, if that gives as much");
        Picks("Heal 0 on 0", Pick("heal=40", new[] { Ally(100), Ally(1000) }, none, Healing(9, 750, 375)), "one hurt: just them");
        Picks("Heal 0 on 0", Pick("heal=40", new[] { Ally(100), Ally(390), Ally(1000) }, none, Healing(9, 750, 200)), "shared out, it gives less");
        Picks("Heal 0 on all 0,1", Pick("heal=40", new[] { Ally(100), Ally(1000) }, none, Healing(9, 0, 300)), "a spell that only knows everyone");
        Picks("own", Pick("heal=40", new[] { Ally(100), zombie }, none, Healing(9, 0, 300)), "not on everyone with a zombie among them");
        Picks("own", Pick("heal=40", new[] { Ally(100) }, none, new SmartOption { LowMp = true, Power = 5, Elements = new[] { 1 }, One = true }), "no healing known");
        var low = Healing(3, 700); low.LowMp = true;
        Picks("Heal 0 on 0", Pick("heal=40 mp=50", new[] { Ally(100) }, none, low), "healing may use what Keep MP holds back");
    }

    static void SmartCures()
    {
        var none = new SmartFoe[0];
        var kit = new[] { Remedy(3, false, 10), Remedy(18, false, 6, 7, 9, 10, 12), Remedy(1, true, 11) };
        Picks("Cure 1 on 1", Pick("cure", new[] { Ally(9, 9, 10), Ally(9, 9, 12) }, none, kit), "confusion before poison");
        Picks("Cure 0 on 0", Pick("cure", new[] { Ally(9, 9, 10) }, none, kit), "the cheapest that cures it");
        Picks("Cure 0 on 1", Pick("cure items", new[] { Ally(9, 9, 10), Ally(9, 9, 11) }, none, kit[2]), "a needle for the stone");
        Picks("Cure 0 on 0", Pick("cure items", new[] { Ally(9, 9, 10), Ally(9, 9, 11) }, none, kit), "what a spell can cure before what an item can");
        Picks("own", Pick("cure", new[] { Ally(9, 9, 13) }, none, kit), "Berserk is left alone");
        Picks("own", Pick("cure", new[] { Ally(0, 9, 10) }, none, kit), "not on the fallen");
    }

    static void SmartWeaknesses()
    {
        var party = new[] { Ally(900) };
        var fire = new[] { Spell(4, 20, 1), Spell(20, 60, 1), Spell(5, 25, 2) };
        Picks("Weakness 1 on 1", Pick("weakness", party, new[] { Foe(50, 1), Foe(90, 1), Foe(500, 3) }, fire), "the strongest, at the weak enemy with the most HP");
        fire[1].LowMp = true;
        Picks("Weakness 0 on 1", Pick("weakness mp=50", party, new[] { Foe(50, 1), Foe(90, 1) }, fire), "Keep MP holds a spell back");
        fire[0].LowMp = true;
        Picks("own", Pick("weakness mp=50", party, new[] { Foe(50, 1) }, fire), "and every one");
        Picks("own", Pick("weakness", party, new[] { Foe(50, 1, absorbs: 1) }, Spell(4, 20, 1)), "never what it absorbs");
        var both = Spell(4, 20, 1, all: true);
        Picks("Weakness 0 on all 0,1,2", Pick("weakness", party, new[] { Foe(5, 1), Foe(5, 1), Foe(5, 1) }, both), "three weak: all of them");
        Picks("Weakness 0 on 0", Pick("weakness", party, new[] { Foe(9, 1), Foe(5, 1) }, both), "two: one of them, at full strength");
        Picks("Weakness 0 on 0", Pick("weakness", party, new[] { Foe(9, 1), Foe(5, 1), Foe(5, 1), Foe(5, 0, 1) }, both), "all, but one would be healed");
        Picks("own", Pick("weakness", party, new[] { Foe(9, 1), Foe(5, 0, 1) }, Spell(4, 20, 1, one: false, all: true)), "a spell that only knows all would heal one");
        var mirror = Foe(9, 1); mirror.Reflects = true;
        Picks("own", Pick("weakness", party, new[] { mirror }, Spell(4, 20, 1)), "Reflect");
        var gone = Foe(9, 1); gone.Reachable = false;
        Picks("own", Pick("weakness", party, new[] { gone }, Spell(4, 20, 1)), "not one that cannot be reached");
    }

    // what the mod's own copy of the kit does, then this plugin's side of the table again
    static void Mod(params string[] claims)
    {
        ArtClaims.Reset("the mod");
        ArtClaims.Serve(claims, "rooms");
        ArtClaims.Reset();
    }

    static void Rooms()
    {
        Mod(ArtClaims.OfRoom(471), ArtClaims.OfRoom(473));
        var tiles = new ModTiles();
        Is(tiles.Look(22) && tiles.Free("map057") && !tiles.Settling, "the game's room: SNES Tiles, at once");
        Is(!tiles.Look(22), "the same room is no news");
        Is(tiles.Look(471) && tiles.Room == "the mod" && !tiles.Free("map176"), "the mod's room: left alone");
        Is(!tiles.Settling, "nothing to wait for on the way in");
        Is(tiles.Look(473) && !tiles.Free("map178") && !tiles.Settling, "from one of the mod's rooms to another");
        Is(tiles.Look(22) && tiles.Free("map057") && tiles.Settling, "out again: a frame for the mod to put the game's sheet back");
        Is(!tiles.Look(22) && !tiles.Settling, "one frame, no more");
        Is(new ModTiles().Look(471), "a painter switched on in the mod's room asks as well");
    }

    static void ClaimChanges()
    {
        var tiles = new ModTiles();
        Is(tiles.Look(471) && tiles.Free("map176"), "nobody's room yet (this plugin can load before the mod)");
        Mod(ArtClaims.OfRoom(471));
        Is(tiles.Look(471) && !tiles.Free("map176"), "claimed since");
        Mod();
        Is(tiles.Look(471) && tiles.Free("map176") && tiles.Settling, "given back: the sheet is the game's a frame later");
    }

    static void Sheets()
    {
        Mod(ArtClaims.OfAtlas("map024"));
        var tiles = new ModTiles();
        tiles.Look(5);
        Is(tiles.Room == null && !tiles.Free("map024") && !tiles.Free("MAP024") && tiles.Free("map025"), "the sheet, and no other");
    }

    static readonly Box Deck = new(0f, 0f, 1280f, 800f);
    // the Restoration Project's moon window on the Steam Deck: 43 pixels of it are off the screen
    static readonly Box MoonOnDeck = new(851.8f, 0f, 470.6f, 276.5f);

    static void GuestScenes()
    {
        Is(GuestRules.FillsScreen(Deck, Deck), "a curtain");
        Is(GuestRules.FillsScreen(new Box(0f, 40f, 1280f, 720f), Deck), "a 16:9 film on a 16:10 screen");
        Is(!GuestRules.FillsScreen(MoonOnDeck, Deck), "a window");
        Is(!GuestRules.FillsScreen(new Box(0f, 0f, 1280f, 200f), Deck), "a message box as wide as the screen");
    }

    static void GuestPlaces()
    {
        var place = new Box(916f, 190f, 300f, 160f);
        var at = GuestRules.Into(MoonOnDeck, place);
        Is(place.Holds(at, .01f), "inside its place");
        Is(Math.Abs(at.W / at.H - MoonOnDeck.W / MoonOnDeck.H) < .001f, "in its own proportions");
        var small = new Box(10f, 10f, 100f, 50f);
        var kept = GuestRules.Into(small, place);
        Is(kept.W == 100f && kept.H == 50f && place.Holds(kept, .01f), "a small one is not made larger");
        var back = GuestRules.OnScreen(MoonOnDeck, Deck);
        Is(Deck.Holds(back, .01f) && back.W == MoonOnDeck.W && back.Y == 0f, "one that ran off the side comes back in, as large as it was");
        Is(GuestRules.OnScreen(small, Deck) == small, "one that is whole stays put");
        Is(Deck.Holds(GuestRules.OnScreen(new Box(-50f, -50f, 1600f, 400f), Deck), .01f), "one too large for the screen");
    }

    // Brave New World's Config rows are 7201, 7202 and 7301 (ff6pr-bnw-rules); a clash hid every row of ours (0.5.113-0.5.131)
    static void RowNumbers()
    {
        var ours = new List<int>();
        foreach (string file in new[] { "ConfigMenu.cs", "Multipliers.cs", "SmartAutoMenu.cs" })
        {
            using var reader = new StreamReader(typeof(Program).Assembly.GetManifestResourceStream(file));
            string text = reader.ReadToEnd();
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, "\\b\\w+Type = (7\\d{3})\\b"))
                ours.Add(int.Parse(m.Groups[1].Value));
        }
        Is(ours.Count > 40, $"only {ours.Count} row numbers found");
        Is(ours.Distinct().Count() == ours.Count, "two rows with one number");
        Is(!ours.Any(n => n >= 7200 && n < 7400), "a number of Brave New World's");
    }

    static void GuestColumn()
    {
        foreach (bool steps in new[] { false, true })
        foreach (float room in new[] { 114f, 237f })
        {
            var (commands, time, counters) = GuestRules.Column(790f, 8f, room, 120f, steps);
            Is(Math.Abs(commands + time + counters + room + 3f * 8f - 790f) < .01f, "the windows and their gaps fill the column");
            Is(commands >= 9f * 38f, $"room for nine commands (steps {steps}, window {room})");
        }
        Is(GuestRules.Suits(MoonOnDeck, 334f), "the moon's window goes in the column");
        Is(!GuestRules.Suits(new Box(169.4f, 17.6f, 941.2f, 129.4f), 334f), "the DS thoughts, a message across the screen, don't");
        Is(GuestRules.RoomFor(MoonOnDeck, 460f, 237f) == 237f, "a tall window takes no more than its share");
        Is(GuestRules.RoomFor(default, 460f, 237f) == 0f, "none, no room");
    }
}
