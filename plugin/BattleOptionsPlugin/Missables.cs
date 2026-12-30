using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.Json;
using BepInEx.Configuration;
using HarmonyLib;
using Last.Interpreter;
using Last.Management;
using PrKit;
using UnityEngine;

namespace BattleOptions
{
    // The Guide keeps the original setting and harness command. Only Reveal contains names of
    // undiscovered things. Route and event hints are written separately from the detailed answers.
    sealed class Missables : Feature
    {
        internal enum Stage { ClosingSoon, Guide, Open, Side, Explore, Gone }

        sealed class Box { public int Flag, Map, Content, Sector; }

        sealed class Place
        {
            public int Area;
            public string Clue;
            public Rule Opens, Soon, Closes;   // Soon: null when nothing warns of it
            public Box[] Chests, Hidden;
            public int[] Enemies;
            public Stage? Now;   // null: still ahead
        }

        sealed class Event
        {
            public string Hint, How;
            public int Area;
            public Rule Opens, Soon, Closes, Done;
        }

        sealed class Area
        {
            public int Id;
            public int[] Visits;
            public Box[] Chests, Hidden;
        }

        static Area[] areas;
        static (Rule When, string Hint)[] route, side;
        static (Rule When, Rule Soon, string Title, string Hint, string Answer)[] goals;
        static int[] bestiary;
        static Dictionary<int, (bool World, int[] Enemies)> encounters;
        static Box[] allChests, allHidden;

        // One line of the window
        internal sealed class Line
        {
            public Stage Stage;
            public int Area;
            public bool Here;
            public string Title, Count, Detail, Reveal;
        }

        static List<Place> places;
        static List<Event> events;
        static readonly Dictionary<int, int[]> versions = new Dictionary<int, int[]>();   // an enemy: every version its Bestiary entry holds
        static string loaded;   // the list read last

        internal static int Found { get; private set; }
        internal static int Missed { get; private set; }

        internal static string GameId => Game.Current.ToString().ToLowerInvariant();
        static SeedGuide Seed => SeedGuide.Find(GameId, GameFeatures.SaveTags);
        static string SeedRoot => Path.Combine(Game.BepInExDir, GameFeatures.SaveTags[0]);
        internal static string Header => Seed?.Title ?? $"Missables   Found {Found}   Missed {Missed}";
        internal static bool Offered => Seed != null || Load();
        internal static bool Wanted => Settings.Missables?.Value == true && Offered;

        // --- the data --------------------------------------------------------------------------------------------

        static Dictionary<string, Dictionary<string, string>> modLists;

        // A seed alongside a story mod has different rewards. Only use an exact, single save tag.
        static string ListName()
        {
            string game = Game.Current.ToString().ToLowerInvariant();
            var tags = GameFeatures.SaveTags;
            if (tags == null || tags.Count == 0) return game;
            if (tags.Count != 1) return null;
            if (modLists == null)
            {
                using var stream = typeof(Missables).Assembly.GetManifestResourceStream("BattleOptions.Missables.mods.json");
                modLists = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(stream);
            }
            return modLists.TryGetValue(game, out var mods) && mods.TryGetValue(tags[0], out var list) ? list : null;
        }

        static bool Load(bool shuffle = false)
        {
            string list = shuffle ? GameId : ListName();
            if (list == null) return false;
            string name = $"BattleOptions.Missables.{list}.json";
            string key = shuffle ? name + ".shuffle" : name;
            if (loaded == key) return places != null;
            announced.Clear();
            loaded = key;
            places = null;
            events = null;
            try
            {
                using var stream = typeof(Missables).Assembly.GetManifestResourceStream(name);
                if (stream == null) { Kit.Warn($"[missables] no {name}"); return false; }
                using var doc = JsonDocument.Parse(stream);
                var root = doc.RootElement;
                var foundEvents = new List<Event>();
                foreach (var e in root.GetProperty("events").EnumerateArray())
                    foundEvents.Add(new Event
                    {
                        Hint = Text(e, "hint"), How = Text(e, "how"),
                        Area = e.GetProperty("area").GetInt32(),
                        Opens = Rule.Parse(Text(e, "opens")), Soon = Warning(Text(e, "soon")),
                        Closes = Rule.Parse(Text(e, "closes")), Done = Rule.Parse(Text(e, "done")),
                    });
                versions.Clear();
                foreach (var entry in root.GetProperty("versions").EnumerateArray())
                {
                    var all = Numbers(entry);
                    foreach (int m in all) versions[m] = all;
                }
                var foundPlaces = new List<Place>();
                foreach (var p in root.GetProperty("places").EnumerateArray())
                    foundPlaces.Add(new Place
                    {
                        Area = p.GetProperty("area").GetInt32(), Clue = Text(p, "clue"),
                        Opens = Rule.Parse(Text(p, "opens")), Soon = Warning(Text(p, "soon")), Closes = Rule.Parse(Text(p, "closes")),
                        Chests = Boxes(p.GetProperty("chests")), Hidden = Boxes(p.GetProperty("hidden")),
                        Enemies = Numbers(p.GetProperty("enemies")),
                    });
                (Rule, string)[] Steps(string key) => root.GetProperty(key).EnumerateArray()
                    .Select(r => (Rule.Parse(r[0].GetString()), r[1].GetString())).ToArray();
                route = Steps("route");
                side = Steps("side");
                goals = root.GetProperty("goals").EnumerateArray().Select(g =>
                    (Rule.Parse(Text(g, "when")), Warning(Text(g, "soon")), Text(g, "title"), Text(g, "hint"), Text(g, "answer"))).ToArray();
                bestiary = Numbers(root.GetProperty("bestiary"));
                encounters = root.GetProperty("maps").EnumerateArray().ToDictionary(m => m.GetProperty("map").GetInt32(),
                    m => (m.GetProperty("world").GetBoolean(), Numbers(m.GetProperty("enemies"))));
                areas = root.GetProperty("areas").EnumerateArray().Select(a => new Area
                {
                    Id = a.GetProperty("area").GetInt32(), Visits = Numbers(a.GetProperty("visits")),
                    Chests = Boxes(a.GetProperty("chests")), Hidden = Boxes(a.GetProperty("hidden")),
                }).ToArray();
                allChests = areas.SelectMany(a => a.Chests).Concat(foundPlaces.SelectMany(p => p.Chests)).DistinctBy(b => b.Flag).ToArray();
                allHidden = areas.SelectMany(a => a.Hidden).Concat(foundPlaces.SelectMany(p => p.Hidden)).DistinctBy(b => b.Flag).ToArray();
                // In a shuffled story the original chest flags still describe the rooms.
                // Never infer event prizes, enemy availability or chest contents from the base game.
                if (shuffle)
                {
                    foundEvents.Clear();
                    encounters.Clear();
                    foreach (var place in foundPlaces) place.Enemies = Array.Empty<int>();
                }
                events = foundEvents;
                places = foundPlaces;
                Kit.Info($"[missables] {name.Split('.')[2]}: {places.Count} places and {events.Count} events that can close");
            }
            catch (Exception e) { Hooks.WarnOnce("missables data", e); }
            return places != null;
        }

        static Rule Warning(string text) => text.Length == 0 ? null : Rule.Parse(text);
        static string Text(JsonElement from, string name) => from.GetProperty(name).GetString() ?? "";
        static int[] Numbers(JsonElement from) => from.EnumerateArray().Select(n => n.GetInt32()).ToArray();
        static Box[] Boxes(JsonElement from) => from.EnumerateArray()
            .Select(b => new Box { Flag = b[0].GetInt32(), Map = b[1].GetInt32(), Content = b[2].GetInt32(),
                Sector = b.GetArrayLength() > 3 ? b[3].GetInt32() : -1 }).ToArray();

        // A condition of the lists (tools/missables.py documents them): story and chest flags, story variables, what the
        // party holds, the Bestiary and the roster, with ! & | and brackets. "" is always true.
        sealed class Rule
        {
            readonly Func<bool> test;
            Rule(Func<bool> test) => this.test = test;
            public bool Holds => test();

            public static Rule Parse(string text)
            {
                if (text.Length == 0) return new Rule(() => true);
                int at = 0;
                var test = Any(text, ref at);
                if (at != text.Length) throw new FormatException($"'{text}' at {at}");
                return new Rule(test);
            }

            static Func<bool> Any(string s, ref int at)
            {
                var left = All(s, ref at);
                while (at < s.Length && s[at] == '|')
                {
                    at++;
                    Func<bool> a = left, b = All(s, ref at);
                    left = () => a() || b();
                }
                return left;
            }

            static Func<bool> All(string s, ref int at)
            {
                var left = One(s, ref at);
                while (at < s.Length && s[at] == '&')
                {
                    at++;
                    Func<bool> a = left, b = One(s, ref at);
                    left = () => a() && b();
                }
                return left;
            }

            static Func<bool> One(string s, ref int at)
            {
                if (at < s.Length && s[at] == '!') { at++; var not = One(s, ref at); return () => !not(); }
                if (at < s.Length && s[at] == '(')
                {
                    at++;
                    var inner = Any(s, ref at);
                    if (at >= s.Length || s[at] != ')') throw new FormatException($"'{s}': no )");
                    at++;
                    return inner;
                }
                int start = at;
                while (at < s.Length && "&|()!".IndexOf(s[at]) < 0) at++;
                string leaf = s.Substring(start, at - start);
                int colon = leaf.IndexOf(':');
                if (colon < 1) throw new FormatException($"'{s}': '{leaf}'");
                string kind = leaf.Substring(0, colon), value = leaf.Substring(colon + 1);
                if (kind == "V")
                {
                    int sign = value.IndexOfAny(new[] { '>', '=', '<' });
                    int which = int.Parse(value.Substring(0, sign));
                    int than = int.Parse(value.Substring(sign).TrimStart('>', '=', '<'));
                    if (value[sign] == '>') return () => Stored(DataStorage.Category.kScenarioVariable, which) >= than;
                    if (value[sign] == '<') return () => Stored(DataStorage.Category.kScenarioVariable, which) < than;
                    return () => Stored(DataStorage.Category.kScenarioVariable, which) == than;
                }
                int number = int.Parse(value);
                switch (kind)
                {
                    case "item": return () => Holds(number);
                    case "monster": return () => Met(number);
                    case "ally": return () => Joined(number);
                }
                var first = kind[0] == 'S' ? DataStorage.Category.kScenarioFlag1
                    : kind[0] == 'T' ? DataStorage.Category.kTreasureFlag1 : throw new FormatException($"'{s}': '{leaf}'");
                var category = first + (kind[1] - '1');
                return () => Stored(category, number) != 0;
            }
        }

        static int Stored(DataStorage.Category category, int index) => DataStorage.Instance?.Get(category, index) ?? 0;

        static bool Flag(DataStorage.Category first, int id) => Stored(first + id / 256, id % 256) != 0;
        static bool Opened(Box box) => Flag(DataStorage.Category.kTreasureFlag1, box.Flag);

        // The Bestiary: an entry can hold several versions of an enemy, and any of them fills it
        static bool Met(int monster)
        {
            var defeats = PictureBookSaveManager.Instance()?.SaveData?.MonsterDefeats;
            if (defeats == null) return false;
            return versions.TryGetValue(monster, out var all) ? all.Any(m => defeats.ContainsKey(m)) : defeats.ContainsKey(monster);
        }

        static bool Joined(int status)
        {
            var roster = UserDataManager.Instance()?.OwnedCharacterList;
            if (roster != null)
                foreach (var c in roster)
                    if (c != null && c.characterStatusId == status) return true;
            return false;
        }

        // in the bag, among the key items, or worn
        static bool Holds(int content)
        {
#if PRKIT_PORTS
            return PartyContent.Has(content);
#else
            var user = UserDataManager.Instance();
            if (user == null) return false;
            if ((user.SearchOwnedItem(content)?.Count ?? 0) > 0) return true;
            var important = user.GetImportantOwnedItemsClone();
            if (important != null)
                foreach (var item in important)
                    if (item != null && item.ContentId == content && item.Count > 0) return true;
            var roster = user.OwnedCharacterList;
            if (roster != null)
                foreach (var c in roster)
                    if (c?.EquipmentData != null)
                        foreach (var worn in c.EquipmentData)
                            if (worn.Value != null && worn.Value.ContentId == content) return true;
            return false;
#endif
        }

        // --- where the player has been ---------------------------------------------------------------------------

        static int CurrentArea => UserDataManager.Instance()?.CurrentAreaId ?? 0;

        internal static string AreaName(int area)
        {
            string key = Master.Get<Last.Data.Master.Area>(area)?.AreaName;
            string name = string.IsNullOrEmpty(key) ? null : GameText.Get(key);
            return string.IsNullOrEmpty(name) ? Words.MissableNowhere : Plain(name);
        }

        // the game's icon tags (<IC_RING>) and line breaks, out of a name
        static string Plain(string text)
        {
            text = System.Text.RegularExpressions.Regex.Replace(text ?? "", "<[^>]*>", "");
            return text.Replace("\\n", " ").Replace('\n', ' ').Trim();
        }

        static string FloorName(int map)
        {
            string key = map > 0 ? Master.Get<Last.Data.Master.Map>(map)?.MapTitle : null;
            string name = string.IsNullOrEmpty(key) || key == "None" ? null : GameText.Get(key);
            return string.IsNullOrEmpty(name) ? null : Plain(name);
        }

        const int GilContent = 1;

        static string ContentName(int content)
        {
            if (content == GilContent) return Words.MissableGil;
            string key = content > 0 ? Master.Get<Last.Data.Master.Content>(content)?.MesIdName : null;
            string name = string.IsNullOrEmpty(key) ? null : GameText.Get(key);
            return string.IsNullOrEmpty(name) ? null : Plain(name);
        }

        static string MonsterName(int monster)
        {
            string key = Master.Get<Last.Data.Master.Monster>(monster)?.MesIdName;
            string name = string.IsNullOrEmpty(key) ? null : GameText.Get(key);
            return string.IsNullOrEmpty(name) ? null : Plain(name);
        }

        // --- the list --------------------------------------------------------------------------------------------

        static Stage? StageOf(Rule opens, Rule soon, Rule closes)
        {
            if (closes.Holds) return Stage.Gone;
            if (!opens.Holds) return null;
            return soon?.Holds == true ? Stage.ClosingSoon : Stage.Open;
        }

        internal static List<Line> Build()
        {
            var lines = new List<Line>();
            Found = Missed = 0;
            var seed = Seed;
            if (seed != null)
            {
                try
                {
                    if (seed.Metadata != null) seed.Refresh(SeedRoot);
                    if (!seed.Story)
                    {
                        Type track = null;
#if PRKIT_PORTS
                        if (seed.Kind == "port")
                        {
                            // The public host delegate identifies the active copy of the kit.
                            var assembly = PrKit.Events.SnesEventHost.Other?.Method.Module.Assembly ?? typeof(PrKit.Events.PortTrack).Assembly;
                            track = assembly.GetType(typeof(PrKit.Events.PortTrack).FullName);
                        }
#endif
                        return seed.Rows(SeedRoot, (bank, index) => Stored(DataStorage.Category.kScenarioFlag1 + (bank - 1), index), track)
                            .Select(row => new Line { Stage = Stage.Guide, Title = row.Title, Count = row.Count, Detail = row.Hint, Reveal = row.Reveal }).ToList();
                    }
                }
                catch (Exception e)
                {
                    Hooks.WarnOnce("seed guide", e);
                    return new List<Line> { new Line { Stage = Stage.Guide, Title = "Seed guide",
                        Detail = "Could not read this run's progress. Check the active seed and its Track menu." } };
                }
            }
            if (!Load(seed != null)) return lines;
            int here = CurrentArea;
            int map = UserDataManager.Instance()?.CurrentMapId ?? 0;
            var visited = areas.Where(a => a.Id == here || a.Visits.Any(f => Flag(DataStorage.Category.kScenarioFlag1, f)))
                .OrderByDescending(a => a.Id == here).ToList();
            string KnownName(int area, string clue) => area == here || visited.Any(a => a.Id == area) ? AreaName(area) : clue;
            lines.Add(new Line { Stage = Stage.Guide, Title = "Next step", Detail = route.Last(r => r.When.Holds).Hint });
            if (seed?.ShortRun == true)
                lines.Add(new Line { Stage = Stage.Guide, Title = "Short race",
                    Detail = "Finish any detours before defending the snowy town. That battle ends this run." });
            if (seed != null)
                lines.Add(new Line { Stage = Stage.Guide, Title = "Shuffled pickups",
                    Detail = "Check each room before leaving. The guide tracks treasure flags. Contents, enemies and special rewards vary by seed." });
            if (seed != null)
                foreach (var tip in seed.RunTips())
                    lines.Add(new Line { Stage = Stage.Side, Title = tip.Title, Detail = tip.Hint });
            foreach (var p in places) p.Now = StageOf(p.Opens, p.Soon, p.Closes);

            // an enemy is out of reach only when every place it lives in has closed, and counts once
            var homes = new Dictionary<int, List<Place>>();
            foreach (var p in places)
                foreach (int m in p.Enemies)
                {
                    if (!homes.TryGetValue(m, out var list)) homes[m] = list = new List<Place>();
                    list.Add(p);
                }
            var counted = new HashSet<int>();
            var flaggedHere = new HashSet<int>();

            foreach (var group in places.Where(p => p.Now != null).GroupBy(p => (p.Area, p.Now.Value)))
            {
                var stage = group.Key.Value;
                var chests = new List<Box>();
                var hidden = new List<Box>();
                var enemies = new List<int>();
                foreach (var p in group)
                {
                    foreach (var b in p.Chests) if (Opened(b)) Found++; else chests.Add(b);
                    foreach (var b in p.Hidden) if (Opened(b)) Found++; else hidden.Add(b);
                    foreach (int m in p.Enemies)
                    {
                        if (Met(m)) { if (counted.Add(m)) Found++; continue; }
                        if (enemies.Contains(m)) continue;
                        if (stage == Stage.Gone && (homes[m].Any(h => h.Now != Stage.Gone) || !counted.Add(m))) continue;
                        enemies.Add(m);
                    }
                }
                int left = chests.Count + hidden.Count + enemies.Count;
                if (left == 0) continue;
                if (stage == Stage.Gone) Missed += left;
                else if (group.Key.Area == here) flaggedHere.UnionWith(enemies);
                lines.Add(new Line
                {
                    Stage = stage, Area = group.Key.Area, Here = group.Key.Area == here,
                    Title = KnownName(group.Key.Area, group.First().Clue), Count = Counts(chests.Count, hidden.Count, enemies.Count),
                    Detail = SearchHint(chests, hidden, enemies.Count, map, stage),
                    Reveal = AreaName(group.Key.Area) + "\n" + string.Join("\n", new[] { Items("Chests", chests, seed != null), Items("Hidden", hidden, seed != null), Foes(enemies) }.Where(t => t != null)),
                });
            }

            foreach (var e in events)
            {
                var stage = StageOf(e.Opens, e.Soon, e.Closes);
                if (stage == null) continue;
                if (e.Done.Holds) { Found++; continue; }
                if (stage == Stage.Gone) Missed++;
                lines.Add(new Line
                {
                    Stage = stage.Value, Area = e.Area, Here = e.Area == here,
                    Title = KnownName(e.Area, "On the way"), Count = "One-time opportunity",
                    Detail = e.Hint, Reveal = AreaName(e.Area) + "\n" + e.How,
                });
            }
            // The area list contains only pickups with no closing rule. Prefer this map's version
            // when an older and a newer visit share flags.
            var listed = new HashSet<int>();
            foreach (var a in visited)
            {
                var chests = a.Chests.Where(b => !Opened(b) && listed.Add(b.Flag)).ToList();
                var hidden = a.Hidden.Where(b => !Opened(b) && listed.Add(b.Flag)).ToList();
                if (chests.Count + hidden.Count == 0) continue;
                lines.Add(new Line
                {
                    Stage = a.Id == here ? Stage.Guide : Stage.Explore, Area = a.Id, Title = AreaName(a.Id),
                    Count = Counts(chests.Count, hidden.Count, 0), Detail = SearchHint(chests, hidden, 0, map, Stage.Explore),
                    Reveal = string.Join("\n", new[] { Items("Chests", chests, seed != null), Items("Hidden", hidden, seed != null) }.Where(t => t != null)),
                });
            }
            if (encounters.TryGetValue(map, out var pool))
            {
                var unseen = pool.Enemies.Where(m => !flaggedHere.Contains(m) && !Met(m)).ToList();
                if (unseen.Count > 0)
                    lines.Add(new Line
                    {
                        Stage = Stage.Guide, Title = pool.World ? "Across this world map" : "On this floor",
                        Count = Counts(0, 0, unseen.Count),
                        Detail = pool.World ? "These random encounters span the whole map. Try different terrain and regions as you travel."
                            : "These enemies can appear in random battles on this map. Win the fights to add them to your Bestiary.",
                        Reveal = Foes(unseen),
                    });
            }
            int ch = allChests.Count(Opened), hi = allHidden.Count(Opened), met = bestiary.Count(Met);
            lines.Add(new Line
            {
                Stage = Stage.Guide, Title = "Collection record", Count = $"{ch + hi} pickups   {met} enemies",
                Detail = $"Chests opened: {ch}\nHidden items found: {hi}\nBestiary entries: {met}\n" +
                    $"Missable objectives completed: {Found}    Out of reach: {Missed}\n" +
                    "Area counts include rooms you may need to return to. Missables are listed separately.",
                Reveal = $"Chests: {ch}/{allChests.Length}\nHidden items: {hi}/{allHidden.Length}\nBestiary: {met}/{bestiary.Length}\n" +
                    "Counts use unique pickup flags. Achievement totals can differ. Mods may change which entries are available.",
            });
            if (seed == null)
                foreach (var goal in goals)
                {
                    if (!goal.When.Holds) continue;
                    bool urgent = goal.Soon?.Holds == true;
                    lines.Add(new Line
                    {
                        Stage = urgent ? Stage.ClosingSoon : Stage.Side, Title = goal.Title,
                        Count = urgent ? "Check before leaving" : "Guide tip", Detail = goal.Hint,
                        Reveal = goal.Answer.Length > 0 ? goal.Answer : null,
                    });
                }
            int trip = 0;
            foreach (var step in side)
                if (seed?.ShuffledRecruits != true && step.When.Holds)
                    lines.Add(new Line { Stage = Stage.Side, Title = $"Detour {++trip}", Detail = step.Hint });
            return lines.OrderBy(l => l.Stage).ThenByDescending(l => l.Here).ToList();
        }

        static string SearchHint(List<Box> chests, List<Box> hidden, int foes, int map, Stage stage)
        {
            if (stage == Stage.Gone) return "This opportunity has passed. Load an earlier save to try again.";
            var parts = new List<string>();
            string[] sectors = { "Northwest", "North", "Northeast", "West", "Center", "East", "Southwest", "South", "Southeast" };
            var local = chests.Concat(hidden).Where(b => map > 0 && b.Map == map);
            foreach (var sector in local.GroupBy(b => b.Sector).OrderBy(g => g.Key))
            {
                int boxes = sector.Count(chests.Contains);
                parts.Add((sector.Key < 0 ? "On this map" : sectors[sector.Key]) + ": " + Counts(boxes, sector.Count() - boxes, 0) + ".");
            }
            if (chests.Any(b => b.Map != map || map == 0)) parts.Add("Look for chests in side rooms and along alternate paths.");
            if (hidden.Any(b => b.Map != map || map == 0 || b.Sector < 0)) parts.Add("Examine pots, barrels, shelves and corners for hidden items.");
            if (foes > 0) parts.Add("Check different floors and terrain for missing Bestiary entries. Some fights require an interaction.");
            return string.Join(" ", parts);
        }

        static string Counts(int chests, int hidden, int enemies)
        {
            var parts = new List<string>();
            if (chests > 0) parts.Add(chests == 1 ? "1 chest" : $"{chests} chests");
            if (hidden > 0) parts.Add(hidden == 1 ? "1 hidden item" : $"{hidden} hidden items");
            if (enemies > 0) parts.Add(enemies == 1 ? "1 enemy" : $"{enemies} enemies");
            return string.Join(", ", parts);
        }

        // "Chests: 1F - Potion, Ether x2;  2F - Elixir.": what each floor still holds
        static string Items(string label, List<Box> boxes, bool shuffled)
        {
            if (boxes.Count == 0) return null;
            return $"{label}: " + string.Join(";  ", boxes.GroupBy(b => FloorName(b.Map) ?? "").Select(floor =>
                (floor.Key.Length > 0 ? floor.Key + " - " : "") +
                (shuffled ? (floor.Count() == 1 ? "1 pickup" : $"{floor.Count()} pickups") : Listed(floor.Select(b => ContentName(b.Content) ?? Words.MissableUnnamed))))) + ".";
        }

        static string Foes(List<int> enemies)
        {
            var names = enemies.Select(MonsterName).Where(n => n != null).ToList();
            return names.Count == 0 ? null : "Enemies not in your Bestiary: " + Listed(names) + ".";
        }

        static string Listed(IEnumerable<string> names) =>
            string.Join(", ", names.GroupBy(n => n).Select(g => g.Count() > 1 ? $"{g.Key} x{g.Count()}" : g.Key));

        // --- the notice on the field --------------------------------------------------------------------------------

        // the places and events already announced; one that stops being "soon" (an earlier save) may be announced again
        static readonly HashSet<object> announced = new HashSet<object>();
        static float nextLook;

        public override void Apply(Harmony harmony) => MissablesWindow.Apply(harmony);

        public override void Update()
        {
            MissablesWindow.Tick();
            if (Time.unscaledTime < nextLook) return;
            nextLook = Time.unscaledTime + 1f;
            try
            {
                if (!Wanted || !PlayerFree()) return;
                var seed = Seed;
                if (seed != null)
                {
                    if (seed.Kind != "shuffle") return;
                    seed.Refresh(SeedRoot);
                    if (!seed.Story || !Load(true)) return;
                }
                int left = Announce();
                if (left > 0) MissablesWindow.Notify(left == 1 ? Words.MissableNoticeOne : string.Format(Words.MissableNotice, left));
            }
            catch (Exception e) { Hooks.WarnOnce("missables notice", e); }
        }

        static int Announce()
        {
            int left = 0;
            var foes = new HashSet<int>();
            foreach (var p in places)
            {
                bool soon = StageOf(p.Opens, p.Soon, p.Closes) == Stage.ClosingSoon;
                if (!soon) { announced.Remove(p); continue; }
                if (!announced.Add(p)) continue;
                left += p.Chests.Count(b => !Opened(b)) + p.Hidden.Count(b => !Opened(b)) + p.Enemies.Count(m => !Met(m) && foes.Add(m));
            }
            foreach (var e in events)
            {
                bool soon = StageOf(e.Opens, e.Soon, e.Closes) == Stage.ClosingSoon;
                if (!soon) { announced.Remove(e); continue; }
                if (announced.Add(e) && !e.Done.Holds) left++;
            }
            if (Seed == null)
                foreach (var goal in goals)
                {
                    if (goal.Soon == null) continue;
                    if (!goal.When.Holds || !goal.Soon.Holds) announced.Remove(goal.Soon);
                    else if (announced.Add(goal.Soon)) left++;
                }
            return left;
        }

        // the player has the controls: on the field, no script running
        static bool PlayerFree()
        {
            if (FieldMaps.Active == null || FieldMaps.MainGameState != SubSceneManagerMainGame.State.Player) return false;
            var core = Integrator.Instance;
            return core == null || !MapScripts.MainCoreAlive(core);
        }

        // missables flags S1:0-57 T1:12 S4:133=0: sets the game's own flags in this session, to look at a later chapter
        internal static string TestFlags(string[] args)
        {
            int n = 0;
            foreach (var arg in args.Skip(2))
            {
                var m = System.Text.RegularExpressions.Regex.Match(arg, @"^([ST])([1-4]):(\d+)(?:-(\d+))?(?:=(\d))?$");
                if (!m.Success) return $"error: can't read '{arg}'";
                var category = (m.Groups[1].Value == "S" ? DataStorage.Category.kScenarioFlag1 : DataStorage.Category.kTreasureFlag1) + (m.Groups[2].Value[0] - '1');
                int from = int.Parse(m.Groups[3].Value), to = m.Groups[4].Success ? int.Parse(m.Groups[4].Value) : from;
                for (int i = from; i <= to; i++, n++) DataStorage.Instance.Set(category, i, m.Groups[5].Success ? int.Parse(m.Groups[5].Value) : 1);
            }
            return $"{n} flags set";
        }

        internal static string Describe()
        {
            if (!Offered) return "missables: off, another mod's game";
            var lines = Build();
            return $"missables: {(Wanted ? "on" : "off")}; found {Found}, missed {Missed}; area {CurrentArea} {AreaName(CurrentArea)}; " +
                $"{lines.Count} lines; {MissablesWindow.Describe()}" +
                string.Concat(lines.Select(l => $"\n  [{l.Stage}] {(l.Here ? "* " : "")}{l.Title} | {l.Count} | {l.Detail.Replace("\n", " / ")}"));
        }
    }
}
