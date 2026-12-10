using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using PrKit;

namespace BattleOptions
{
    // Where the SNES stands each monster of a battle: the PR lays its parties out for its own backgrounds, and on the
    // SNES battle backgrounds some monsters then stand above the picture's floor. A party-feet table (the kit's
    // tools/port_encounters.py documents the format: parties[id] = [[slot, monster, x, y]], x/y = the monster's
    // feet in SNES screen pixels) comes with the game's own parties (snes_party_feet_<game>.json, embedded; made by
    // the kit's tools/snes_party_feet.py) and with a mod that adds or changes parties (snes_party_feet.json in its
    // Magicite folder, written by the kit's porter), whose entries come first.
    static class SnesPartyFeet
    {
        internal const string ModFile = "snes_party_feet.json";
        static Dictionary<int, Dictionary<int, (int Monster, float X, float Y)>> builtIn;
        static readonly Dictionary<string, (DateTime Stamp, Dictionary<int, Dictionary<int, (int, float, float)>> Parties)> mods =
            new Dictionary<string, (DateTime, Dictionary<int, Dictionary<int, (int, float, float)>>)>(StringComparer.OrdinalIgnoreCase);
        static List<string> modFiles;
        internal static string Status = "not read";

        // Called when a battle starts: notices a mod's table written since (a seed generated in game).
        internal static void Refresh()
        {
            try
            {
                builtIn ??= ReadBuiltIn();
                modFiles = new List<string>();
                var root = MagiciteDir.ImportDir;
                if (Directory.Exists(root))
                    foreach (var dir in Directory.GetDirectories(root))
                    {
                        var file = Path.Combine(dir, ModFile);
                        if (!File.Exists(file)) continue;
                        modFiles.Add(file);
                        var stamp = File.GetLastWriteTimeUtc(file);
                        if (mods.TryGetValue(file, out var have) && have.Stamp == stamp) continue;
                        using var doc = JsonDocument.Parse(File.ReadAllText(file));
                        mods[file] = (stamp, Parse(doc.RootElement));
                        Kit.Info($"[snes feet] {mods[file].Parties.Count} parties from {file}");
                    }
                Status = $"{builtIn?.Count ?? 0} game parties, mod tables {modFiles.Count}";
            }
            catch (Exception e) { Status = "error: " + e.Message; Kit.Warn($"[snes feet] {e}"); }
        }

        // The SNES feet of party `party`'s slot (1-9) when its monster is `monster`.
        internal static bool TryGet(int party, int slot, int monster, out float x, out float y)
        {
            x = y = 0;
            if (modFiles != null)
                foreach (var file in modFiles)
                    if (mods.TryGetValue(file, out var mod) && mod.Parties.TryGetValue(party, out var slots))
                        return Match(slots, slot, monster, out x, out y);
            return builtIn != null && builtIn.TryGetValue(party, out var own) && Match(own, slot, monster, out x, out y);
        }

        static bool Match(Dictionary<int, (int Monster, float X, float Y)> slots, int slot, int monster, out float x, out float y)
        {
            x = y = 0;
            if (!slots.TryGetValue(slot, out var s) || s.Monster != monster) return false;
            x = s.X;
            y = s.Y;
            return true;
        }

        static Dictionary<int, Dictionary<int, (int, float, float)>> ReadBuiltIn()
        {
            var name = $"BattleOptions.snes_party_feet_ff{(int)Game.Current}.json";
            using var stream = typeof(SnesPartyFeet).Assembly.GetManifestResourceStream(name);
            if (stream == null) return new Dictionary<int, Dictionary<int, (int, float, float)>>();
            using var doc = JsonDocument.Parse(stream);
            return Parse(doc.RootElement);
        }

        static Dictionary<int, Dictionary<int, (int, float, float)>> Parse(JsonElement root)
        {
            var parties = new Dictionary<int, Dictionary<int, (int, float, float)>>();
            foreach (var p in root.GetProperty("parties").EnumerateObject())
            {
                var slots = new Dictionary<int, (int, float, float)>();
                foreach (var s in p.Value.EnumerateArray())
                    slots[s[0].GetInt32()] = (s[1].GetInt32(), s[2].GetSingle(), s[3].GetSingle());
                parties[int.Parse(p.Name)] = slots;
            }
            return parties;
        }
    }
}
