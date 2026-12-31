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
        Check("Battle HP and MP round-trip, including KO and spent MP", Pools);
        Check("Battle rewards: shares, full amounts and the game's own division", Shares);
        Check("Level-up recovery: none, full and the same percentage", LevelUps);
        Check("SNES Tiles: a mod's own room is left alone, every other room gets them", Rooms);
        Check("SNES Tiles: a claim made or given back while the room is up", ClaimChanges);
        Check("SNES Tiles: a sheet the mod repainted, in any room", Sheets);
        Check("SNES Tiles: a switch and trap do not open as a two-cell door", Doors);
        Check("Held Confirm waits for real time at every battle speed", ConfirmDelay);
        Console.WriteLine(failed == 0 ? "all passed" : $"{failed} failed");
        return failed;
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
        Is(LimitRules.Digits(9999) == 4 && LimitRules.Digits(-10000) == 5 && LimitRules.Digits(0) == 1 && LimitRules.Digits(int.MinValue) == 10, "digits");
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
}
