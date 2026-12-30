using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using HarmonyLib;
using Last.Data.Master;
using Last.Defaine;
using Last.Interpreter;
using Last.Management;
using Last.UI.KeyInput;
using PrKit;

namespace BattleOptions
{
    // New Game+: a new game that starts with a finished file's party behind it.
    //
    // Carried: gil, everything in the bag or worn (not key items), and for each character their level, stats, learned
    // abilities, job levels and weapon skills. Left behind: the story, key items, espers, crystals' jobs and everything
    // else the story hands out. A character gets theirs back the moment they join, first hour or last.
    //
    // The finished file is only read. What it holds goes into a small file of its own beside the saves (a "pack"), and
    // the new game keeps the pack's number in a story variable no game uses, so a save, its copies and its cloud twin
    // all know where they came from. Without the pack a save still loads; late joiners then arrive as in a plain game.
    //
    // The save's own text is what gets merged (UserDataManager.ToJSON: the same layout in all six games), so nothing
    // here knows a game's levels, spells or jobs. The question on the title is NewGamePlusPrompt.cs.
    sealed class NewGamePlus : Feature
    {
        const int PackVariable = 15;   // of the 16 saved story variables; the games use 0-13 (scripts and engine code)
        const int KeepPacks = 12;      // packs no save list names, kept anyway (a save may be elsewhere)
        // Brave New World's saves lie in the same folder with a list of their own, so their packs have a name of their own
        // (Tidy knows only the packs its own list names)
        static string FilePrefix => "ExtraOptions_newgameplus_" + (GameFeatures.BraveNewWorld ? "BraveNewWorld_" : "");

        internal static bool Wanted => Settings.NewGamePlus?.Value == true && !GameFeatures.OtherGame;

        // Taken from the finished file as it is; the rest of a character (name, commands, equipment, place in the
        // party, worn abilities, esper, current job) is the new game's.
        static readonly string[] Carried =
        {
            "currentExp", "abilityList", "additionOrderOwnedAbilityIds", "sortOrderOwnedAbilityIds", "abilityDictionary",
            "abilitySlotDataList", "skillLevelTargets", "learningAbilitys", "numberOfButtles",
        };

        sealed class Pack
        {
            public int Id, Slot, Gil;
            public List<int[]> Items = new List<int[]>();   // content, count
            public List<int> Magic = new List<int>(), Learned = new List<int>();
            public List<JsonObject> Characters = new List<JsonObject>();
            public List<int> BnwGrowth = new List<int>();   // Brave New World's esper levels (NewGamePlusBnw.cs)
        }

        static Pack chosen;            // for the new game being started
        static bool starting, begun;   // New Game was picked; its data has been set up since
        static Pack loaded;            // the pack of the game being played
        static int missing;            // a pack number whose file isn't there
        static string note = "none started";

        public override void Apply(Harmony harmony)
        {
            NewGamePlusPrompt.Apply(harmony);
            Hooks.Patch(harmony, AccessTools.Method(typeof(UserDataManager), nameof(UserDataManager.Initialize), Type.EmptyTypes),
                typeof(NewGamePlus), postfix: nameof(Initialized));
            Hooks.Patch(harmony, AccessTools.Method(typeof(OwnedCharacterClient), "AddFromMaster"),
                typeof(NewGamePlus), postfix: nameof(Joined));
            Hooks.Patch(harmony, AccessTools.Method(typeof(OwnedCharacterClient), "ChangeChracterStatusId"),
                typeof(NewGamePlus), postfix: nameof(StatusChanged));
        }

        // --- the finished files --------------------------------------------------------------------------------------

        // The files that can start a New Game+: saved after the ending, newest first
        internal static List<SaveSlotData> Finished()
        {
            var found = new List<SaveSlotData>();
            var slots = SaveSlotManager.Instance()?.SaveSlotDataList;
            if (slots != null)
                foreach (var slot in slots)
                    if (slot != null && (slot.IsClearFlag || slot.IsCompleteFlag) && !string.IsNullOrEmpty(slot.UserData)) found.Add(slot);
            return found.OrderByDescending(s => DateTime.TryParse(s.TimeStamp, out var t) ? t : DateTime.MinValue).ToList();
        }

        // "Lv 66": the file's highest level (none in FF II, which has no levels)
        internal static string Describe(SaveSlotData slot)
        {
            try
            {
                int level = 0;
                foreach (var c in Characters(JsonNode.Parse(slot.UserData).AsObject()))
                    level = Math.Max(level, Level(c));
                double hours = slot.PlayTime / 3600;
                string time = hours > 0 ? $"{(int)hours}:{(int)(hours * 60) % 60:00}" : "";
                return string.Join("  ", new[] { $"File {MoreSaves.FileNumber(slot.Id)}", Game.Current == PrGame.FF2 || level <= 0 ? "" : $"Lv {level}", time }.Where(t => t.Length > 0));
            }
            catch (Exception e) { Hooks.WarnOnce("new game+ file", e); return $"File {MoreSaves.FileNumber(slot.Id)}"; }
        }

        // --- starting ------------------------------------------------------------------------------------------------

        // the title's choice: a plain new game (null) or one from this file
        internal static void Begin(SaveSlotData from)
        {
            chosen = null;
            loaded = null;
            starting = true;
            begun = false;
            if (from == null) { note = "plain new game"; return; }
            chosen = Read(JsonNode.Parse(from.UserData).AsObject(), from.Id);
            note = $"New Game+ from file {from.Id}: {chosen.Characters.Count} characters, {chosen.Items.Count} kinds of item, {chosen.Gil} gil";
            Kit.Info($"[new game+] {note}");
        }

        internal static void Cancelled() { chosen = null; starting = begun = false; }

        public static void Initialized() { if (starting) begun = true; }

        static Pack Read(JsonObject user, int slot)
        {
            var pack = new Pack
            {
                Id = (int)(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 1_600_000_000), Slot = slot, Gil = (int?)user["owendGil"] ?? 0,
            };
            foreach (var list in new[] { "normalOwnedItemList", "warehouseItemList" })
                foreach (var item in Targets(user, list))
                {
                    var i = JsonNode.Parse((string)item);
                    int content = (int?)i["contentId"] ?? 0, count = (int?)i["count"] ?? 0;
                    if (content > 0 && count > 0) pack.Items.Add(new[] { content, count });
                }
            pack.Magic = Targets(user, "ownedMagicList").Select(n => (int)n).Distinct().ToList();
            pack.Learned = Targets(user, "learnedAbilityList").Select(n => (int)n).Distinct().ToList();
            pack.Characters = Characters(user);
            if (GameFeatures.BraveNewWorld) pack.BnwGrowth = NewGamePlusBnw.Read(Targets(user, "ownedKeyWaordList").Select(n => (int)n).ToList());
            return pack;
        }

        static List<JsonObject> Characters(JsonObject user) =>
            Targets(user, "ownedCharacterList").Select(c => JsonNode.Parse((string)c).AsObject()).ToList();

        // a field of the save that is a list written as text: {"target":[...]}
        static IEnumerable<JsonNode> Targets(JsonObject from, string field) =>
            Inner(from, field)?["target"]?.AsArray().Where(n => n != null) ?? Enumerable.Empty<JsonNode>();

        static JsonObject Inner(JsonObject from, string field)
        {
            string text = (string)from[field];
            return string.IsNullOrEmpty(text) ? null : JsonNode.Parse(text).AsObject();
        }

        static JsonNode Copy(JsonNode node) => node == null ? null : JsonNode.Parse(node.ToJsonString());

        // the pack of the game being set up or played
        static Pack Current()
        {
            if (starting) return chosen;
            if (GameFeatures.OtherGame) return null;
            int id = DataStorage.Instance?.Get(DataStorage.Category.kScenarioVariable, PackVariable) ?? 0;
            if (id <= 0) return loaded = null;
            if (loaded?.Id == id || missing == id) return loaded?.Id == id ? loaded : null;
            loaded = Load(id);
            if (loaded == null) { missing = id; Kit.Warn($"[new game+] this save's file {FilePrefix}{id}.json is missing: characters who join later start fresh"); }
            return loaded;
        }

        // The new game's field is up: its story variables are set up now, so the pack can be named in them, and the bag
        // is the new game's own.
        public override void Update()
        {
            NewGamePlusPrompt.Tick();
            NewGamePlusBnw.Update();
            if (!starting || !begun || FieldMaps.Active == null) return;
            var pack = chosen;
            starting = begun = false;
            chosen = null;
            if (pack == null) return;
            try
            {
                loaded = pack;
                Save(pack);
                DataStorage.Instance.Set(DataStorage.Category.kScenarioVariable, PackVariable, pack.Id);
                Give(pack);
            }
            catch (Exception e) { Hooks.WarnOnce("new game+ start", e); }
        }

        static void Give(Pack pack)
        {
            var bag = new OwnedItemClient();
            int kinds = 0;
            foreach (var item in pack.Items)
            {
                if (Master.Get<Content>(item[0]) == null) continue;
                bag.AddOwnedItem(item[0], item[1]);
                kinds++;
            }
            if (pack.Gil > 0) bag.AddGil(pack.Gil);
            var user = UserDataManager.Instance();
            foreach (int id in pack.Learned) user.LearnedAbilityList?.Add(id);
            foreach (int id in pack.Magic) bag.AddAbility(id);
            if (GameFeatures.BraveNewWorld) NewGamePlusBnw.Give(pack.BnwGrowth);
            note += $"; gave {kinds} kinds of item and {pack.Gil} gil";
            Kit.Info($"[new game+] gave {kinds} kinds of item, {pack.Gil} gil, {pack.Magic.Count} spells");
        }

        // --- the characters ------------------------------------------------------------------------------------------

        // a character was added to the roster (the first party, or someone the story brings)
        public static void Joined(CharacterStatus __0)
        {
            try
            {
                var pack = __0 == null ? null : Current();
                if (pack == null) return;
                var old = Remembered(pack, __0.Id) ?? Namesake(pack, __0);
                if (old != null) Merge(__0.Id, old, false);
                else if (Game.Current == PrGame.FF1) Grow(pack);
            }
            catch (Exception e) { Hooks.WarnOnce("new game+ join", e); }
        }

        // a character became someone else (FF IV's Cecil): the finished file may know who they are now
        public static void StatusChanged(int __1)
        {
            try
            {
                var pack = Current();
                var old = pack == null ? null : Find(pack, __1);
                if (old != null) Merge(__1, old, true);
            }
            catch (Exception e) { Hooks.WarnOnce("new game+ status", e); }
        }

        static JsonObject Find(Pack pack, int status) => pack.Characters.FirstOrDefault(c => (int?)c["characterStatusId"] == status);

        // the same person under another number: FF IV's Cecil starts as the dark knight and ends as the paladin
        static JsonObject Namesake(Pack pack, CharacterStatus status)
        {
            string name = status.MesIdName;
            if (string.IsNullOrEmpty(name) || name == "None") return null;
            return pack.Characters.FirstOrDefault(c =>
                Master.Get<CharacterStatus>((int?)c["characterStatusId"] ?? 0)?.MesIdName == name);
        }

        const int Galuf = 3, Krile = 5;   // FF V

        static JsonObject Remembered(Pack pack, int status)
        {
            if (Game.Current == PrGame.FF1) return OfClass(pack, status);
            var old = Find(pack, status);
            // FF V: Krile takes over everything Galuf learned, so Galuf gets back whichever of the two went further
            if (Game.Current == PrGame.FF5 && status == Galuf && Find(pack, Krile) is JsonObject heir &&
                (old == null || Level(heir) > Level(old))) return heir;
            return old;
        }

        static int Level(JsonObject character) => (int?)Inner(character, "parameter")?["addtionalLevel"] ?? 0;

        // FF I's numbers are the classes picked at the start, and two of the four can be of one class: the new game's
        // second Warrior is the finished party's second
        static JsonObject OfClass(Pack pack, int status)
        {
            var roster = UserDataManager.Instance().OwnedCharacterList;
            int before = -1;
            for (int i = 0; i < roster.Count; i++) if (roster[i]?.characterStatusId == status) before++;
            return pack.Characters.Where(c => (int?)c["characterStatusId"] == status).ElementAtOrDefault(Math.Max(0, before));
        }

        // A class the finished party didn't have: the experience of whoever stood in that place, earned as after a battle
        // (the level-ups give this class's own HP, stats and spell charges).
        static void Grow(Pack pack)
        {
            var roster = UserDataManager.Instance().OwnedCharacterList;
            int at = roster.Count - 1;
            var old = pack.Characters.ElementAtOrDefault(at) ?? pack.Characters.LastOrDefault();
            if (at < 0 || old == null) return;
            Kit.Info($"[new game+] a class the finished party didn't have: {Earn(at, ((int?)old["currentExp"] ?? 0) - roster[at].CurrentExp)}");
        }

        static string Earn(int at, int exp)
        {
            var results = BattleResultProviderInstanceManager.Instance()?.GetCurrentProvider();
            var grown = UserDataManager.Instance().OwnedCharacterList[at];
            if (exp <= 0 || results == null) return $"{grown.Name}: nothing to earn";
            int id = grown.Id;
            var one = new Il2CppSystem.Collections.Generic.List<Last.Data.User.OwnedCharacterData>();
            one.Add(grown);
            var result = results.Genelate(one.Cast<Il2CppSystem.Collections.Generic.IEnumerable<Last.Data.User.OwnedCharacterData>>(),
                exp, 0, new Il2CppSystem.Collections.Generic.List<Last.Data.DropItemData>(), null);
            var client = new OwnedCharacterClient();
            if (result?.CharacterList != null)
                foreach (var row in result.CharacterList)
                    if (row?.AfterData != null && row.AfterData.Id == id) client.SetOwnedCharacter(row.AfterData);
            client.AddHp(id, 99999);
            client.AddMp(id, 9999);
            client.AddMpCount(id, 99);
            grown = UserDataManager.Instance().OwnedCharacterList[at];
            return $"{grown.Name} ({grown.characterStatusId}): level {grown.Parameter?.ConfirmedLevel()}, {grown.CurrentExp} exp, HP {grown.Parameter?.ConfirmedMaxHp()}";
        }

        static void Merge(int status, JsonObject old, bool onlyUp)
        {
            var user = UserDataManager.Instance();
            var roster = user.OwnedCharacterList;
            int at = roster.Count - 1;
            while (at >= 0 && roster[at]?.characterStatusId != status) at--;
            if (at < 0) return;
            int id = roster[at].Id;
            var fresh = Characters(JsonNode.Parse(SaveText(user)).AsObject()).FirstOrDefault(c => (int?)c["id"] == id);
            if (fresh == null) return;
            var stats = Inner(old, "parameter");
            if (onlyUp && Level(fresh) > Level(old)) return;
            foreach (var field in Carried)
                if (old.ContainsKey(field) && fresh.ContainsKey(field)) fresh[field] = Copy(old[field]);
            // a save counts experience from what the character joins with, which differs between Cecil's two numbers
            int before = (int?)old["characterStatusId"] ?? status;
            if (before != status)
                fresh["currentExp"] = Math.Max(0, ((int?)old["currentExp"] ?? 0) + StartingExp(before) - StartingExp(status));
            fresh["jobList"] = Jobs(fresh, old);
            if (stats != null)
            {
                stats["currentConditionList"] = "{\"target\":[]}";   // the final battle's wounds stay there
                fresh["parameter"] = stats.ToJsonString();
            }

            // the game's own way from a save's text to a character, put where the new one stood
            if (!FromSaveText(fresh.ToJsonString())) return;
            int last = roster.Count - 1;
            if (last <= at || roster[last]?.Id != id) { Kit.Warn($"[new game+] {status}: the game didn't take the merged character"); return; }
            var merged = roster[last];
            roster.RemoveAt(last);
            roster[at] = merged;
            new OwnedItemClient().FiexedEquipCount();
            Heal(id);
            if (GameFeatures.BraveNewWorld) NewGamePlusBnw.Joined(merged);
            Kit.Info($"[new game+] {merged.Name} ({status}): level {merged.Parameter?.ConfirmedLevel()}, {merged.CurrentExp} exp, HP {merged.Parameter?.ConfirmedMaxHp()}");
        }

        internal static void Heal(int id)
        {
            var client = new OwnedCharacterClient();
            client.AddHp(id, 99999);
            client.AddMp(id, 9999);
            client.AddMpCount(id, 99);   // FF I and III: charges per spell level
        }

        static int StartingExp(int status) => Master.Get<CharacterStatus>(status)?.Exp ?? 0;

        // the job levels of both: the finished file's, and any job only the new game's character has
        static string Jobs(JsonObject fresh, JsonObject old)
        {
            var jobs = Targets(old, "jobList").Select(j => (string)j).ToList();
            var ids = jobs.Select(j => (int?)JsonNode.Parse(j)["id"]).ToHashSet();
            jobs.AddRange(Targets(fresh, "jobList").Select(j => (string)j).Where(j => !ids.Contains((int?)JsonNode.Parse(j)["id"])));
            return JsonSerializer.Serialize(new Dictionary<string, List<string>> { ["target"] = jobs });
        }

        // the games' versions of these two take different numbers of switches, all off for a normal save
        static string SaveText(UserDataManager user) => (string)Call(typeof(UserDataManager), "ToJSON", user);
        static bool FromSaveText(string text)
        {
            Call(typeof(OwnedCharacterClient), "AddFromJson", new OwnedCharacterClient(), text);
            return true;
        }

        static object Call(Type type, string name, object on, params object[] first)
        {
            var method = AccessTools.GetDeclaredMethods(type).First(m => m.Name == name);
            var args = method.GetParameters().Select((p, i) => i < first.Length ? first[i]
                : p.ParameterType == typeof(bool) ? false : p.HasDefaultValue ? p.DefaultValue : null).ToArray();
            return method.Invoke(on, args);
        }

        // --- the packs -----------------------------------------------------------------------------------------------

        static string Folder()
        {
            if (TestRun.Running) return Path.Combine(Game.BepInExDir, "test-sidecars");
            return SaveSlotManager.Instance()?.GetSavePath();
        }

        static string PathOf(int id) => Path.Combine(Folder(), $"{FilePrefix}{id}.json");

        static void Save(Pack pack)
        {
            Directory.CreateDirectory(Folder());
            var doc = new JsonObject
            {
                ["game"] = Game.Current.ToString(), ["id"] = pack.Id, ["slot"] = pack.Slot, ["gil"] = pack.Gil,
                ["items"] = JsonNode.Parse(JsonSerializer.Serialize(pack.Items)),
                ["magic"] = JsonNode.Parse(JsonSerializer.Serialize(pack.Magic)),
                ["learned"] = JsonNode.Parse(JsonSerializer.Serialize(pack.Learned)),
                ["characters"] = new JsonArray(pack.Characters.Select(Copy).ToArray()),
                ["bnwGrowth"] = JsonNode.Parse(JsonSerializer.Serialize(pack.BnwGrowth)),
            };
            string path = PathOf(pack.Id);
            File.WriteAllText(path + ".tmp", doc.ToJsonString());
            File.Move(path + ".tmp", path, true);
            missing = 0;
            Tidy(pack.Id);
        }

        static Pack Load(int id)
        {
            try
            {
                string path = PathOf(id);
                if (!File.Exists(path)) return null;
                var doc = JsonNode.Parse(File.ReadAllText(path)).AsObject();
                return new Pack
                {
                    Id = id, Slot = (int)doc["slot"], Gil = (int)doc["gil"],
                    Items = JsonSerializer.Deserialize<List<int[]>>(doc["items"].ToJsonString()),
                    Magic = JsonSerializer.Deserialize<List<int>>(doc["magic"].ToJsonString()),
                    Learned = JsonSerializer.Deserialize<List<int>>(doc["learned"].ToJsonString()),
                    Characters = doc["characters"].AsArray().Select(c => Copy(c).AsObject()).ToList(),
                    BnwGrowth = doc["bnwGrowth"]?.AsArray().Select(n => (int)n).ToList() ?? new List<int>(),
                };
            }
            catch (Exception e) { Hooks.WarnOnce("new game+ pack", e); return null; }
        }

        // A New Game+ never saved leaves its pack behind: the newest few are kept, and any a save in the list names.
        static void Tidy(int now)
        {
            var named = new HashSet<int> { now };
            var slots = SaveSlotManager.Instance()?.SaveSlotDataList;
            if (slots == null || !MoreSaves.AllListed) return;
            foreach (var slot in slots) Name(slot);
            foreach (var slot in MoreSaves.OlderAutosaves) Name(slot);
            void Name(SaveSlotData slot)
            {
                if (slot == null || string.IsNullOrEmpty(slot.DataStorage)) return;
                var variables = JsonNode.Parse(slot.DataStorage)["global"]?.AsArray();
                if (variables != null && variables.Count > PackVariable) named.Add((int)variables[PackVariable]);
            }
            var spare = new DirectoryInfo(Folder()).GetFiles(FilePrefix + "*.json")
                .Where(f => int.TryParse(Path.GetFileNameWithoutExtension(f.Name).Substring(FilePrefix.Length), out int id) && !named.Contains(id))
                .OrderByDescending(f => f.LastWriteTimeUtc).Skip(KeepPacks);
            foreach (var file in spare) file.Delete();
        }

        // --- tests ---------------------------------------------------------------------------------------------------

        // ngplus                   what was started and who the pack holds
        // ngplus mark <slot>       this session's list shows the slot as finished (nothing is written)
        // ngplus live              the next New Game starts from the game being played now
        // ngplus title | ask       the title's menu; its New Game, as the player's press picks it
        // ngplus join <status>     that character joins, as the story brings them
        // ngplus become <id> <s>   a character's status changes (FF IV's Cecil: 1 13)
        // ngplus as <s> <s>        in the pack, a character's status is another (FF IV's Cecil: 1 13)
        // ngplus stow 0 | 1        keep the game being played as a save's text; after loading another, take its story back
        // ngplus json <n>          the nth character as a save writes them
        internal static string Test(string[] args)
        {
            if (args.Length > 2 && args[1] == "mark" && int.TryParse(args[2], out int slot))
            {
                var saves = SaveSlotManager.Instance();
                var data = saves?.GetTargetSaveSlotData(slot);
                if (data == null)
                {
                    // the autosave and the quick save are kept apart: shown as a file of the list for the test
                    data = saves?.AutoSlot?.Id == slot ? saves.AutoSlot : saves?.SuspendedSlot?.Id == slot ? saves.SuspendedSlot : null;
                    if (data != null) saves.SaveSlotDataList[slot % 2] = data;
                }
                if (data == null || string.IsNullOrEmpty(data.UserData)) return $"error: no file {slot}";
                data.clearFlag = 1;
                return $"file {slot} counts as finished: {Describe(data)}";
            }
            if (args.Length > 1 && args[1] == "live")
            {
                var user = UserDataManager.Instance();
                testPack = Read(JsonNode.Parse(SaveText(user)).AsObject(), 0);
                return $"the next New Game carries {testPack.Characters.Count} characters, {testPack.Items.Count} kinds of item, {testPack.Gil} gil";
            }
            if (args.Length > 1 && args[1] is "title" or "ask") return NewGamePlusPrompt.TestTitle(args[1] == "ask");
            if (args.Length > 2 && args[1] == "join" && int.TryParse(args[2], out int status))
            {
                var master = Master.Get<CharacterStatus>(status);
                if (master == null) return $"error: no character status {status}";
                Call(typeof(OwnedCharacterClient), "AddFromMaster", new OwnedCharacterClient(), master, "");
                return "joined; " + Test(new[] { "ngplus" });
            }
            if (args.Length > 3 && args[1] == "become" && int.TryParse(args[2], out int who1) && int.TryParse(args[3], out int into))
            {
                Call(typeof(OwnedCharacterClient), "ChangeChracterStatusId", new OwnedCharacterClient(), who1, into);
                return "changed; " + Test(new[] { "ngplus" });
            }
            if (args.Length > 2 && args[1] == "exp" && int.TryParse(args[2], out int exp))
                return string.Join("; ", Enumerable.Range(0, UserDataManager.Instance().OwnedCharacterList.Count).Select(i => Earn(i, exp)));
            if (args.Length > 2 && args[1] == "json" && int.TryParse(args[2], out int nth))
                return Characters(JsonNode.Parse(SaveText(UserDataManager.Instance())).AsObject())[nth].ToJsonString();
            if (args.Length > 2 && args[1] == "stow" && int.TryParse(args[2], out int into2))
            {
                if (into2 == 0)
                {
                    stowed = (SaveText(UserDataManager.Instance()), DataStorage.Instance.Serialize());
                    return "the game being played is kept";
                }
                if (stowed.User == null) return "error: nothing kept";
                DataStorage.Instance.Deserialize(stowed.Story);   // as loading a save does
                return "the kept game's story is back";
            }
            if (args.Length > 3 && args[1] == "as" && int.TryParse(args[2], out int was) && int.TryParse(args[3], out int now))
            {
                if ((testPack ?? Current()) is not Pack edited || Find(edited, was) is not JsonObject one) return $"error: no {was} in the pack";
                one["characterStatusId"] = now;
                return $"the pack's {was} is {now}";
            }
            if (args.Length > 4 && args[1] == "put" && int.TryParse(args[2], out int whose) && int.TryParse(args[4], out int value))
            {
                if ((testPack ?? Current()) is not Pack edited || Find(edited, whose) is not JsonObject one || Inner(one, "parameter") is not JsonObject stats)
                    return $"error: no {whose} in the pack";
                stats[args[3]] = value;
                one["parameter"] = stats.ToJsonString();
                return $"the pack's {whose} has {args[3]} {value}";
            }
            if (args.Length > 1 && args[1] is "up" or "down" or "left" or "right" or "ok" or "cancel") return NewGamePlusPrompt.Test(args[1]);
            var pack = Current();
            var roster = UserDataManager.Instance()?.OwnedCharacterList;
            var who = new List<string>();
            if (roster != null)
                foreach (var c in roster)
                    if (c != null) who.Add($"{c.Name} ({c.characterStatusId}) lv {c.Parameter?.ConfirmedLevel()} exp {c.CurrentExp} hp {c.Parameter?.CurrentHP}/{c.Parameter?.ConfirmedMaxHp()} abilities {c.OwnedAbilityList?.Count} jobs {c.OwnedJobDataList?.Count}");
            return $"new game+: {(Wanted ? "on" : "off")}; {note}; pack {pack?.Id.ToString() ?? "none"}; gil {UserDataManager.Instance()?.OwendGil}; " +
                $"items {UserDataManager.Instance()?.GetOwnedItemsClone()?.Count}; {NewGamePlusPrompt.Describe()}{NewGamePlusBnw.Describe()}\n  " + string.Join("\n  ", who);
        }

        static Pack testPack;
        static (string User, string Story) stowed;

        internal static bool BeginTest()
        {
            if (testPack == null) return false;
            Begin(null);
            chosen = testPack;
            note = "test: the game before";
            testPack = null;
            return true;
        }
    }
}
