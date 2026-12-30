using System;
using System.Text.Json;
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
        Check("Guide covers every game and keeps full answers separate from hints", Guide);
        Check("Multipliers preserve normal values, zero rewards and safe limits", Rates);
        Check("Battle HP and MP round-trip, including KO and spent MP", Pools);
        Check("SNES Tiles: a mod's own room is left alone, every other room gets them", Rooms);
        Check("SNES Tiles: a claim made or given back while the room is up", ClaimChanges);
        Check("SNES Tiles: a sheet the mod repainted, in any room", Sheets);
        Check("SNES Tiles: a switch and trap do not open as a two-cell door", Doors);
        Check("Held Confirm waits for real time at every battle speed", ConfirmDelay);
        Console.WriteLine(failed == 0 ? "all passed" : $"{failed} failed");
        return failed;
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
        Is(MultiplierRules.ScaleMagicPlan((1, 3, 3), 200) == (1, 6, 6), "stack learning with the seed, preserve Morph");
        Is(MultiplierRules.ScaleMagicPlan((1, 3, 3), 0) == (1, 0, 0), "disable AP without disabling Morph");
        Is(MultiplierRules.ScaleMagicPlan((1, 0, 0), 200) == (1, 0, 0), "respect disabled seed learning");
        Is(MultiplierRules.Scale(7, 0) == 0 && MultiplierRules.Scale(0, 500) == 0, "no reward");
        Is(MultiplierRules.Scale(1, 25) == 1, "positive minimum");
        Is(MultiplierRules.Scale(int.MaxValue, 1000) == int.MaxValue, "overflow");
        Is(Array.IndexOf(MultiplierRules.Rates, 0) < 0 && MultiplierRules.Rewards[0] == 0, "zero only for rewards");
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
