using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace BattleOptions
{
    // Seed runs use the active run's own rules. Do not read randomizer spoiler logs or
    // assume that the original game's encounters, items, or deadlines still apply.
    sealed class SeedGuide
    {
        public string Title { get; set; }
        public string Kind { get; set; }
        public string Metadata { get; set; }
        public string Checks { get; set; }
        public string GateFlag { get; set; }
        public int RecruitBase { get; set; }
        public int RecruitCount { get; set; }
        public int CheckBank { get; set; }
        public Dictionary<string, string> CheckHints { get; set; }
        public int HuntBank { get; set; }
        public int[] HuntFlags { get; set; }
        public bool OwnEvents { get; set; }   // its events run in an interpreter of its own, not in the game's

        static Dictionary<string, Dictionary<string, SeedGuide>> profiles;

        internal static SeedGuide Find(string game, List<string> tags)
        {
            if (tags?.Count != 1) return null;
            if (profiles == null)
            {
                using var stream = typeof(SeedGuide).Assembly.GetManifestResourceStream("BattleOptions.SeedGuides.json");
                profiles = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, SeedGuide>>>(stream);
            }
            return profiles.TryGetValue(game, out var mods) && mods.TryGetValue(tags[0], out var guide) ? guide : null;
        }

        internal static bool RunsOwnEvents(string game, List<string> tags) =>
            tags != null && tags.Any(t => Find(game, new List<string> { t })?.OwnEvents == true);

        // The library replaces state.json on seed switches, including switches caused by a load.
        // Cache only the mode and flags, never the save's progress or the seed's reward tables.
        (string Path, DateTime State, DateTime Metadata) read;
        string mode, flags;
        internal string Mode => mode;
        internal bool ShuffledRecruits => Kind == "shuffle" && flags != null && Has("r");
        internal bool ShortRun => mode == "katn";
        internal bool Story => Kind == "shuffle" && (mode == "normal" || mode == "katn");

        internal void Refresh(string root)
        {
            var seeds = Path.Combine(root, "seeds");
            var state = Path.Combine(seeds, "state.json");
            var stamp = File.GetLastWriteTimeUtc(state);
            if (read.Path != null && stamp == read.State && Path.GetDirectoryName(Path.GetDirectoryName(read.Path)) == seeds &&
                File.GetLastWriteTimeUtc(read.Path) == read.Metadata) return;
            read = default;
            mode = flags = null;
            if (!File.Exists(state)) return;
            using var doc = JsonDocument.Parse(File.ReadAllBytes(state));
            if (!doc.RootElement.TryGetProperty("active", out var active)) return;
            string id = active.GetString();
            if (string.IsNullOrWhiteSpace(id) || id is "." or ".." || id != Path.GetFileName(id)) return;
            string path = Path.Combine(seeds, id, Metadata);
            if (!File.Exists(path)) return;
            using var seed = JsonDocument.Parse(File.ReadAllBytes(path));
            var data = seed.RootElement;
            string Text(string key) => data.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            string options = Kind == "shuffle" ? Text("effective_flags") ?? Text("flags") : Text("flags");
            if (options == null) return;
            flags = options;
            mode = Text("mode") ?? "normal";
            if (mode == "normal" && Has("worringtriad")) mode = "late";
            read = (path, stamp, File.GetLastWriteTimeUtc(path));
        }

        bool Has(string flag) => flags.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(flag);

        internal sealed class Row
        {
            public string Title, Count, Hint, Reveal;
            public Row(string title, string hint, string count = "", string reveal = null)
            {
                Title = title; Hint = hint; Count = count; Reveal = reveal;
            }
        }

        internal IEnumerable<Row> RunTips()
        {
            if (Kind != "shuffle" || mode == null) yield break;
            if (Has("o")) yield return new Row("Party roles", "Check each recruit's commands. Put a reliable source of healing in every group before splitting up.");
            if (Has("t")) yield return new Row("Treasure hunt", "Check shops as well as chests. Compare drops and arena offers before selling your last copy of anything.");
            if (Has("e")) yield return new Row("Spell lists", "Read the spells and growth bonuses on each stone you find. Swap them between eligible party members as skills are learned.");
            if (Has("i") || Has("q")) yield return new Row("Equipment", "Check who can wear each piece and inspect elemental effects before relying on automatic equipment.");
            if (Has("g")) yield return new Row("Terrain", "Try the dance command on different terrain. Check its effects before relying on a familiar routine.");
            if (ShuffledRecruits) yield return new Row("Finding recruits", "Check each recruitment spot even if a familiar face is already in the party. Try the snowy mines, the mansion and the gaps in the mountains when you can fly.");
            if (Has("madworld")) yield return new Row("Uneven difficulty", "Check every shop and save before exploring unfamiliar terrain. Nearby fights may vary widely in strength.");
        }

        internal List<Row> Rows(string root, Func<int, int, int> flag, Type track)
        {
            var rows = RouteRows(root, flag, track);
            rows.AddRange(RunTips());
            return rows;
        }

        List<Row> RouteRows(string root, Func<int, int, int> flag, Type track)
        {
            if (Kind == "port") return PortRows(track);
            if (mode == null) return new List<Row> { new Row("Seed guide", "Start or load a seed to see guidance for this run.") };
            if (Kind == "checks") return CheckRows(root, flag);
            if (mode == "dragonhunt")
            {
                int won = HuntFlags.Count(f => flag(HuntBank, f) == 1);
                return new List<Row> {
                    new Row("Hunt progress", "Explore by air and search side rooms in dungeons. Wins count wherever you find the target.",
                        $"{won} / {HuntFlags.Length}"),
                    new Row("Hunting route", "Sweep the snowy ridge, rainy mountain and theater. Check the buried castle, the split-party cave and the narrow tower. Search both side paths in the tall southern structure."),
                    new Row("Before the last fight", "The last target ends the run. Finish your other goals before taking it on.")
                };
            }
            if (mode is "ancientcave" or "speedcave" or "racecave")
                return new List<Row> {
                    new Row("Next step", "Start at the wheel with three balanced parties. Follow each route and switch parties when a path is blocked. Sweep the side branches before leaving."),
                    new Row("At each rest stop", "Talk to everyone before moving on. Check your party, stock up and save when the rules allow."),
                    new Row("Before moving on", "Recheck each party's gear and abilities. Leave enough supplies for fights between stops.")
                };
            if (mode == "late")
                return new List<Row> {
                    new Row("Next step", flag(2, 97) == 1 ? "Fly between towns to pick up leads. Check the letters in the house full of flowers."
                        : flag(2, 83) == 1 ? "Check the tomb southwest of the village. Look for switches under the water."
                        : flag(2, 65) == 1 ? "Check the inn across the sea. Go through the cave and explore beneath the castle."
                        : "Explore the coast and visit the port. Follow the group from the pub to the docks."),
                    new Row("Optional paths", "Revisit the snowy mines and search behind the paintings in the auction town. Check the gaps in mountain ranges from the air.")
                };
            return new List<Row> { new Row("Seed guide", "Check your party's commands and equipment after each change. Search side rooms before leaving a dungeon.") };
        }

        static string Region(JsonElement place)
        {
            if (place.TryGetProperty("ship", out _)) return "Aboard the airship";
            // Map markers are positions on the game's 800 x 800 map picture.
            int Sector(string key) => Math.Clamp((int)(place.GetProperty(key).GetDouble() * 3 / 800), 0, 2);
            return sectors[3 * Sector("y") + Sector("x")];
        }

        static readonly string[] sectors = { "Northwest", "North", "Northeast", "West", "Center", "East", "Southwest", "South", "Southeast" };

        // The same check table that drives the seed's map markers. A gate is visible only
        // once recruited. Never list a passed check or one without an implemented flag.
        List<Row> CheckRows(string root, Func<int, int, int> flag)
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "baseline", Checks)));
            bool gated = Has(GateFlag);
            bool Recruited(int id) => flag(CheckBank, RecruitBase + id) == 1;
            int recruited = Enumerable.Range(1, RecruitCount).Count(Recruited);
            int done = 0, total = 0;
            var open = new List<Row>();
            foreach (var check in doc.RootElement.GetProperty("checks").EnumerateArray())
            {
                int mark = check.GetProperty("flag").GetInt32(), gate = check.GetProperty("gate").GetInt32();
                if (mark < 0) continue;
                total++;
                if (flag(CheckBank, mark) == 1) { done++; continue; }
                if (gated && gate > 0 && !Recruited(gate)) continue;
                var spots = new List<string>();
                if (check.TryGetProperty("places", out var places))
                {
                    foreach (var p in places.EnumerateArray())
                    {
                        if (p.TryGetProperty("when", out var when) && !when.EnumerateArray()
                            .All(w => flag(w[0].GetInt32(), w[1].GetInt32()) == w[2].GetInt32())) continue;
                        spots.Add(Region(p) + " (map " + p.GetProperty("world").GetInt32() + ")");
                    }
                    if (places.GetArrayLength() > 0 && spots.Count == 0) continue;
                }
                string hint = spots.Count == 0 ? "Check the Track menu for this location." : string.Join("\n", spots.Distinct());
                string name = check.GetProperty("name").GetString();
                if (name != null && CheckHints.TryGetValue(name, out string clue)) hint += "\n" + clue;
                open.Add(new Row($"Check {open.Count + 1}", hint, spots.FirstOrDefault() ?? "Open", name + "\n" + hint));
            }
            var rows = new List<Row> {
                new Row("Next step", open.Count > 0 ? "Choose an open check below. Turn on map markers under Track > Checks to find the destinations. Check Objectives for this seed's goals."
                    : "Review your objectives and remaining requirements in Track.", $"{open.Count} open"),
                new Row("Run progress", $"Recruits found: {recruited}\nChecks completed: {done} / {total}\n" +
                    (gated ? "New recruits can unlock more checks." : "Character gating is off."), $"{done} / {total} checks")
            };
            rows.AddRange(open);
            return rows;
        }

        // Each plugin embeds its own PrKit. Ask the public Track API in the assembly hosting
        // this port so the save record, current seed and reach rules are the player's live ones.
        static List<Row> PortRows(Type track)
        {
            var rows = new List<Row>();
            if (track == null || track.GetMethod("Load")?.Invoke(null, null) is not true)
                return new List<Row> { new Row("Seed guide", "Load a seed with Track data to see reachable checks. Revisit locked paths whenever you gain a key item.") };
            var data = track.GetProperty("Data").GetValue(null);
            var progress = (IEnumerable)track.GetMethod("ProgressRows").Invoke(null, null);
            static string Field(object row, string name) => (string)row.GetType().GetField(name).GetValue(row);
            string summary = string.Join("\n", progress.Cast<object>().Select(r => Field(r, "Label") + ": " + Field(r, "Value")));
            var type = data.GetType();
            var taken = type.GetMethod("Taken");
            var wayTo = type.GetMethod("WayTo");
            var placeText = type.GetMethod("PlaceText");
            var groups = new Dictionary<(string Place, string Worlds), List<string>>();
            var worlds = ((IEnumerable)type.GetField("Worlds").GetValue(data)).Cast<object>().ToArray();
            var isOpen = type.GetMethod("IsOpen");
            foreach (object check in (IEnumerable)type.GetField("Checks").GetValue(data))
            {
                var args = new[] { check };
                var status = taken.Invoke(data, args);
                if (status is true) continue;
                var way = wayTo.Invoke(data, args);
                if (way.GetType().GetField("Reach").GetValue(way).ToString() != "Open") continue;
                string place = (string)placeText.Invoke(data, args);
                if (string.IsNullOrWhiteSpace(place)) place = "Elsewhere";
                var reachable = ((int[])check.GetType().GetField("Worlds").GetValue(check))
                    .Where(n => n > 0 && n <= worlds.Length && isOpen.Invoke(data, new[] { worlds[n - 1] }) is true);
                string where = string.Join(" or ", reachable.Distinct().Select(n => $"World {n}"));
                var key = (place, where);
                if (!groups.TryGetValue(key, out var checks)) groups[key] = checks = new List<string>();
                checks.Add((status == null ? "? " : "") + Field(check, "Name"));
            }
            foreach (var ((place, where), checks) in groups)
            {
                string hint = (where.Length > 0 ? $"Reachable in {where}. " : "In reach. ") +
                    "Confirm to see the place and checks without the rewards.";
                if (checks.Any(c => c.StartsWith("? "))) hint += " A question mark means the save cannot confirm a pickup.";
                rows.Add(new Row($"Destination {rows.Count + 1}", hint, $"{checks.Count} in reach", place + "\n" + string.Join("\n", checks)));
            }
            rows.Insert(0, new Row("Next step", rows.Count > 0 ? "Check nearby shops, pots and chests before tackling reachable fights. Recheck Track after each key item. Use the warp item to regroup and revisit earlier areas."
                : "Check Track for locks, hints and places with unknown requirements. Review the goal for your seed."));
            rows.Insert(1, new Row("Run progress", summary + "\nCheck this seed's goal in Track. The same place can have different checks in different worlds."));
            return rows;
        }
    }
}
