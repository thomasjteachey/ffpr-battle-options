"""The Guide's data: look things up in a game's own files, check the hand-written lists, and build what the
plugin reads.

Which places close for good, and when, is written by hand in missables/<game>.json (one file per game, with the script
that proves each line). Everything countable comes from the game: a place's chests and hidden items (treasure_box.csv)
and its enemies (the maps' encounter tables and the battles its scripts start). So a list can't name a chest that isn't
there, or miss one that is.

    python tools/missables.py ff6 places                 every place: maps, chests, hidden items, enemies
    python tools/missables.py ff6 place 22               one place in detail: chests, enemies by map, its scripts' flags
    python tools/missables.py ff6 flag S1:55 [...]       the scripts that set, reset and test a story flag
    python tools/missables.py ff6 story [FROM TO]        the ScenarioFlag1 flags in order with the scene that sets each
    python tools/missables.py ff6 find TEXT              scenes, items, enemies and places with TEXT in their name
    python tools/missables.py ff6 enemies                bestiary entries and everywhere each is met
    python tools/missables.py ff6 check                  check missables/ff6.json against the game
    python tools/missables.py all build                  check, then write plugin/BattleOptionsPlugin/Missables/<game>.json

The game's extracted files: --data DIR, or FFPR_DATA (a folder with ff1..ff6 inside, each holding master/, message/ and
map_*/), else the workshop beside this repository.

Brave New World (bnw) changes FF VI, so its list holds only what differs: "like" names the list it starts from, a place
is added, an event stands in for the one of the same id or is added, "without" drops events (with the reason), and
"plugin_flags" are flags its plugin sets rather than a script. Its files are laid over the game's: --mod with its Magicite
folder or its release zip, or FFPR_BNW, else the newest release the workshop keeps.
T-Edition (ted, FFPR_TED) has a standalone list. Its guide supplies hints for those events alongside the base route.

The player reads an event's `how` and a place's name, floors, items and enemies as soon as the place can be entered.
So `how` says where, what and how, and never tells the story: not who dies, leaves, returns or turns, nor why or when a
place closes. That belongs in `why`, which stays here.

Conditions, in the lists and in the built file:
    S1:55            story flag ScenarioFlag1 number 55 is on (S1..S4)
    T1:12            treasure flag TreasureFlag1 number 12 is on (T1..T4)
    V:3>=2           story variable 3 is at least 2 (also = and <)
    item:120         the party holds content 120, in the bag or worn
    monster:45       monster 45 is in the bestiary
    ally:7           the character with character_status id 7 is in the party's roster
    ! & | ( )        not, and, or, grouping
"""
import argparse
import atexit
import collections
import csv
import functools
import glob
import json
import os
import re
import sys
import tempfile
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(HERE)
SPECS = os.path.join(REPO, "missables")
with open(os.path.join(SPECS, "mods.json"), encoding="utf-8") as f:
    MODS = {mod: game for game, tags in json.load(f).items() for mod in tags.values()}
GAMES = ("ff1", "ff2", "ff3", "ff4", "ff5", "ff6", *MODS)
BUILT = os.path.join(REPO, "plugin", "BattleOptionsPlugin", "Missables")
KINDS = ("item", "ally", "ability", "scene", "enemy")


def mod_files(game, given=None):
    """A mod's changed files (its Magicite folder): --mod with the folder or the mod's release zip, FFPR_<MOD>, or the
    newest release the workshop keeps."""
    path = given or os.environ.get("FFPR_" + game.upper())
    if not path:
        kept = glob.glob(os.path.join(REPO, "..", "..", "workshop", "pr", "build", "release-cache", game, "v*", "*.zip"))
        kept.sort(key=lambda z: [int(n) for n in re.findall(r"\d+", os.path.basename(os.path.dirname(z)))])
        path = kept[-1] if kept else None
    if not path or not os.path.exists(path):
        sys.exit(f"{game}: no mod files (--mod with its Magicite folder or its release zip)")
    print(f"{game}: {os.path.normpath(path)}", file=sys.stderr)
    if os.path.isdir(path):
        return path
    unpacked = tempfile.TemporaryDirectory(prefix="missables-")
    atexit.register(unpacked.cleanup)
    with zipfile.ZipFile(path) as z:
        for name in z.namelist():
            _, found, inner = name.partition("StreamingAssets/Magicite/")
            inner = inner.partition("/")[2]
            # Windows' path limit: only what is read here, and without the folders every asset shares
            if found and inner.endswith((".json", ".csv", ".txt")) and ".." not in name:
                to = os.path.join(unpacked.name, *inner.replace("Assets/GameAssets/Serial/", "").split("/"))
                os.makedirs(os.path.dirname(to), exist_ok=True)
                with open(to, "wb") as f:
                    f.write(z.read(name))
    return unpacked.name


def data_root(game, given=None):
    game = MODS.get(game, game)
    base = given or os.environ.get("FFPR_DATA")
    if base:
        tries = [os.path.join(base, game), os.path.join(base, game, "vanilla")]
    else:
        # worktrees/<name> and repos/<name> both sit two folders below ffpr/
        shop = os.path.join(REPO, "..", "..", "workshop", "pr")
        tries = [os.path.join(shop, "vanilla") if game == "ff6" else os.path.join(shop, "games", game, "vanilla")]
    for t in tries:
        if os.path.isdir(os.path.join(t, "master")):
            return os.path.normpath(t)
    sys.exit(f"{game}: no extracted game data in {' or '.join(tries)} (--data)")


def banked(name, number):
    """A flag as the bank it really is in: the banks of 256 follow each other, and scripts count on past the end."""
    return name[:-1] + str(int(name[-1]) + number // 256), number % 256


def reached(ops):
    """The lines of a script that can run at all, following its jumps, calls and branches from the top. The game goes on
    after the line a jump names (a label, or in a mod's scripts the line it replaced)."""
    seen, todo = set(), [0]
    while todo:
        i = todo.pop()
        if i in seen or not 0 <= i < len(ops):
            continue
        seen.add(i)
        _, op, ints, _ = ops[i]
        if op in ("Jump", "Call") or op.startswith("Branch"):
            todo += [n + 1 for n in ints if n][-1:]
        if op not in ("Jump", "Exit", "Return"):
            todo.append(i + 1)
    return seen


class GameData:
    def __init__(self, game, root, mod=None):
        self.game, self.root, self.mod = game, root, mod
        self.text = {}
        for path in (p for name in ("system_en.txt", "story_mes_en.txt") for p in reversed(self.layers("message", "Data", "Message", name))):
            with open(path, encoding="utf-8-sig") as f:
                for line in f:
                    key, _, value = line.rstrip("\n").partition("\t")
                    self.text.setdefault(key, value.replace("\\n", " "))
        self.areas = {int(a["id"]): self.say(a["area_name"]) for a in self.table("area")}
        self.maps = {int(m["id"]): m for m in self.table("map")}
        self.map_by_name = {m["map_name"].lower(): i for i, m in self.maps.items()}
        self.monsters = {int(m["id"]): self.say(m.get("mes_id_name")) for m in self.table("monster")}
        self.parties = {int(p["id"]): self._party(p) for p in self.table("monster_party")}
        self.sets = {int(s["id"]): self._set(s) for s in self.table("monster_set")}
        self.content = {int(c["id"]): self.say(c.get("mes_id_name")) for c in self.table("content")}
        self.boxes = [{"flag": int(t["flag"]), "area": int(t["gps_area_id"]), "hidden": t["treasure_type"] == "2"}
                      for t in self.table("treasure_box")]
        # a bestiary entry can hold several versions of an enemy (picture_book_group): defeating one fills it
        self.bestiary, self.versions, books = [], {}, {int(b["id"]): int(b["monster_id"]) for b in self.table("picture_book")}
        entries = collections.defaultdict(list)
        for row in self.table("picture_book_group"):
            m = books.get(int(row["picture_book_id"]), 0)
            if m and not any(m in e for e in entries.values()):
                entries[int(row["group"])].append(m)
        for monsters in entries.values():
            self.bestiary.append(monsters[0])
            self.versions[monsters[0]] = monsters

    def layers(self, kind, *parts):
        """The game's own file and then the mod's: a mod's tables and texts hold only the rows it changes or adds."""
        found = [os.path.join(self.root, kind, "Assets", "GameAssets", "Serial", *parts)]
        if self.mod:
            found += [os.path.join(self.mod, kind, "Assets", "GameAssets", "Serial", *parts), os.path.join(self.mod, kind, *parts)]
        return [p for p in found if os.path.exists(p)]

    def map_files(self, *patterns, maps="map_*"):
        """The maps' files, sorted; a mod's file stands in, in its place, for the game's one of the same map and name."""
        found, order = {}, {}
        for root in filter(None, (self.root, self.mod)):
            for pattern in patterns:
                for path in glob.glob(os.path.join(root, maps, "**", pattern), recursive=True):
                    if os.path.join("", "keys", "") not in path:
                        key = os.path.basename(os.path.dirname(path)).lower(), os.path.basename(path).lower()
                        found[key] = path
                        order.setdefault(key, os.path.relpath(path, root))
        return [found[k] for k in sorted(found, key=order.get)]

    def table(self, name):
        rows = []
        for path in self.layers("master", "Data", "Master", name + ".csv"):
            with open(path, encoding="utf-8-sig", newline="") as f:
                layer = list(csv.DictReader(f))
            at = {row.get("id"): i for i, row in enumerate(rows)}   # empty for the game's own, where an id can come twice
            for row in layer:
                if row.get("id") in at:
                    rows[at[row["id"]]] = {**rows[at[row["id"]]], **row}
                else:
                    rows.append(row)
        return rows

    def say(self, key):
        return self.text.get(key, key or "")

    @staticmethod
    def _party(row):
        return sorted({int(v) for k, v in row.items() if re.fullmatch(r"monster\d+", k or "") and v and int(v) > 0})

    @staticmethod
    def _set(row):
        out = []
        for i in range(1, 17):
            party, rate = row.get(f"monster_set{i}"), row.get(f"monster_set{i}_rate")
            if party and int(party) > 0 and int(rate or 0) > 0:
                out.append(int(party))
        return out

    def map_name(self, i):
        m = self.maps.get(i)
        if m is None:
            return f"map {i}"
        title = self.say(m["map_title"]) if m["map_title"] not in ("None", "") else ""
        return f"{i} {m['map_name']}" + (f" '{title}'" if title else "") + (f" floor {m['floor']}" if m.get("floor") not in ("0", None, "") else "")

    # --- the maps' own files -----------------------------------------------------------------------------------------

    @functools.cached_property
    def scripts(self):
        """Every event script: {name, map id, map folder, title, ops [(label, mnemonic, ints, strings)]}."""
        out = []
        for path in self.map_files("sc_*.json"):
            try:
                with open(path, encoding="utf-8") as f:
                    doc = json.load(f)
            except (ValueError, UnicodeDecodeError):
                continue
            folder = os.path.basename(os.path.dirname(path))
            ops, label = [], ""
            for m in doc.get("Mnemonics") or []:
                label = m.get("label") or label
                o = m.get("operands") or {}
                ops.append((label, m["mnemonic"], o.get("iValues") or [], o.get("sValues") or []))
            out.append({"name": os.path.basename(path)[:-5], "map": self.map_by_name.get(folder.lower()),
                        "folder": folder, "title": (doc.get("Title") or {}).get("main", ""), "ops": ops})
        return out

    @functools.cached_property
    def objects(self):
        """Every chest and pickup on the maps: {flag: [{map, x, y, content, num, script}]}."""
        out = collections.defaultdict(list)
        for path in self.map_files("entity_default.json", "ev_*.json", "hidden*.json"):
            with open(path, encoding="utf-8") as f:
                text = f.read()
            if '"flag_id"' not in text:
                continue
            folder = os.path.basename(os.path.dirname(path))
            doc = json.loads(text)
            for layer in doc.get("layers", []):
                for o in layer.get("objects", []) or []:
                    p = {x["name"]: x["value"] for x in o.get("properties", [])}
                    if "flag_id" not in p or "content_id" not in p:
                        continue
                    out[int(p["flag_id"])].append({
                        "map": self.map_by_name.get(folder.lower()), "folder": folder,
                        "width": doc.get("width", 0), "height": doc.get("height", 0), "x": o.get("x", 0), "y": o.get("y", 0),
                        "content": int(p["content_id"] or 0), "num": p.get("content_num"), "script": p.get("script_id", 0)})
        return dict(out)

    @functools.cached_property
    def flags(self):
        """{(category, number): {"set"|"reset"|"test": [(script, label, tested value)]}}"""
        out = collections.defaultdict(lambda: {"set": [], "reset": [], "test": []})
        kinds = {"SetFlag": "set", "ResetFlag": "reset"}
        for s in self.scripts:
            for label, op, ints, strings in s["ops"]:
                if not strings or not ints:
                    continue
                cat = str(strings[0])
                if op in kinds and cat.startswith(("ScenarioFlag", "TreasureFlag")):
                    out[banked(cat, ints[0])][kinds[op]].append((s, label, None))
                elif op == "Branch":
                    for i, name in enumerate(strings[:2]):
                        if str(name).startswith(("ScenarioFlag", "TreasureFlag")):
                            out[banked(str(name), ints[i])]["test"].append((s, label, ints[1] if len(ints) > 1 else None))
        return dict(out)

    @functools.cached_property
    def meets(self):
        """{monster: {"maps": {map id}, "scripts": [script]}}: where each enemy is met."""
        out = collections.defaultdict(lambda: {"maps": set(), "scripts": []})
        for i, sets in self.map_sets.items():
            for party in {p for s in sets for p in self.sets.get(s, [])}:
                for m in self.parties.get(party, []):
                    out[m]["maps"].add(i)
        for s in self.scripts:
            for _, op, ints, _ in s["ops"]:
                if op in ("Encount", "EncountBoss") and ints:
                    # Encount holds up to four parties and picks one; EncountBoss's other numbers are a place on the map
                    for m in {m for party in (ints[:4] if op == "Encount" else ints[:1]) for m in self.parties.get(party, [])}:
                        if s not in out[m]["scripts"]:
                            out[m]["scripts"].append(s)
        return dict(out)

    def met(self, entry):
        """where any version of a bestiary entry's enemy is met (None: nowhere)"""
        found = [self.meets[m] for m in self.versions.get(entry, [entry]) if m in self.meets]
        scripts = {s["name"]: s for w in found for s in w["scripts"]}
        return {"maps": set().union(*(w["maps"] for w in found)), "scripts": list(scripts.values())} if found else None

    @functools.cached_property
    def map_sets(self):
        """{map id: monster_set ids}: the map's own set, or the areas a world map's encount_grid.json lays over it (the
        table's own block of 64 when there is no such file)."""
        grids = {int(g["id"]): g for g in self.table("encount_area_grid")}
        cells = collections.defaultdict(set)
        for row in self.table("encount_area"):
            cells[int(row["encount_area_grid_number"])] |= {
                int(v) for k, v in row.items() if k and k.startswith("foot") and v and int(v) > 0}
        laid = {}
        for path in self.map_files("encount_grid.json", maps="map_1*"):
            world = self.map_by_name.get(os.path.basename(os.path.dirname(path)).lower())
            if world:
                with open(path, encoding="utf-8") as f:
                    laid[int(self.maps[world]["encount_area_grid_id"] or 0)] = {int(n) for n in json.load(f)["unique_grid_number"]}
        out = {}
        for i, m in self.maps.items():
            found = set()
            if int(m["monster_set_id"] or 0) > 0:
                found.add(int(m["monster_set_id"]))
            grid = grids.get(int(m["encount_area_grid_id"] or 0))
            if grid:
                base = int(grid["base_number"])
                block = range(base, base + int(grid["grid_width"]) * int(grid["grid_height"]))
                for n in laid.get(int(grid["id"]), block):
                    found |= cells.get(n, set())
            if found:
                out[i] = found
        return out

    def box(self, flag):
        """[flag, map, content, optional sector] of a chest or hidden item: from the map, or from the script that hands it over (the item
        it gives nearest to where it sets the flag); map and content are 0 when neither says."""
        o = next((o for o in self.objects.get(flag, []) if o["map"]), None)
        if o:
            # Tiled uses 16px tiles, origin at the top left. Keep only a broad direction.
            box = [flag, o["map"], o["content"]]
            w, h = o["width"] * 16, o["height"] * 16
            if 0 <= o["x"] < w and 0 <= o["y"] < h:
                box.append(int(3 * o["x"] / w) + 3 * int(3 * o["y"] / h))
            return box
        name = banked("TreasureFlag1", flag)
        for script, _, _ in self.flags.get(name, {}).get("set", []):
            ops = script["ops"]
            sets = [i for i, (_, op, ints, strings) in enumerate(ops)
                    if op == "SetFlag" and ints and strings and banked(str(strings[0]), ints[0]) == name]
            runs = reached(ops)   # a mod's changed script can keep the game's own gift, jumped over
            gives = [(abs(i - at), ops[i][2][0]) for i, op in enumerate(ops) if op[1] == "GetItem" and op[2] and i in runs for at in sets]
            where = self.map_by_name.get(script["folder"].lower())
            if gives and where:
                return [flag, where, min(gives)[1]]
        return [flag, 0, 0]

    def area_maps(self, area):
        return sorted(i for i, m in self.maps.items() if int(m["area_id"]) == area)


# --- conditions ------------------------------------------------------------------------------------------------------

TOKEN = re.compile(r"\s*(?:(?P<flag>[ST][1-4]:\d+)|(?P<var>V:\d+(?:>=|=|<)\d+)|(?P<has>(?:item|monster|ally):\d+)|(?P<op>[!&|()]))")


def parse(text):
    """A condition as nested lists: a string, ["!", x], ["&", a, b...] or ["|", a, b...]. Raises ValueError."""
    tokens, at = [], 0
    while at < len(text.rstrip()):
        m = TOKEN.match(text, at)
        if not m:
            raise ValueError(f"can't read {text[at:]!r}")
        tokens.append(m.group().strip())
        at = m.end()
    tokens.append(None)
    pos = 0

    def level(op, below):
        nonlocal pos
        parts = [below()]
        while tokens[pos] == op:
            pos += 1
            parts.append(below())
        return parts[0] if len(parts) == 1 else [op] + parts

    def one():
        nonlocal pos
        t = tokens[pos]
        pos += 1
        if t == "!":
            return ["!", one()]
        if t == "(":
            inner = either()
            if tokens[pos] != ")":
                raise ValueError(f"missing ) in {text!r}")
            pos += 1
            return inner
        if t is None or t in "&|)":
            raise ValueError(f"something is missing in {text!r}")
        return t

    def both():
        return level("&", one)

    def either():
        return level("|", both)

    tree = either()
    if tokens[pos] is not None:
        raise ValueError(f"extra {tokens[pos]!r} in {text!r}")
    return tree


def leaves(tree):
    if isinstance(tree, str):
        yield tree
    else:
        for part in tree[1:]:
            yield from leaves(part)


def flag_key(name):
    kind, number = name.split(":")
    return ({"S": "ScenarioFlag", "T": "TreasureFlag"}[kind[0]] + kind[1], int(number))


# --- looking things up -----------------------------------------------------------------------------------------------

def show_places(g):
    boxes = collections.Counter((b["area"], b["hidden"]) for b in g.boxes)
    for a, name in g.areas.items():
        maps = g.area_maps(a)
        foes = {m for m, w in g.meets.items() if w["maps"] & set(maps)}
        print(f"{a:3d} {name}: {len(maps)} maps, {boxes[(a, False)]} chests, {boxes[(a, True)]} hidden, {len(foes)} random enemies")


def show_place(g, area):
    maps = g.area_maps(area)
    print(f"{area} {g.areas.get(area)}")
    for b in g.boxes:
        if b["area"] != area:
            continue
        spots = [f"{g.content.get(o['content'], o['content'])}" + (f" x{o['num']}" if o["num"] not in (None, 1) else "")
                 + f" on {g.map_name(o['map']) if o['map'] else o['folder']}" + (f" script {o['script']}" if o["script"] else "")
                 for o in g.objects.get(b["flag"], [])]
        print(f"  {'hidden' if b['hidden'] else 'chest '} T1:{b['flag']}  {'; '.join(spots) or 'given by a script'}")
    for i in maps:
        foes = sorted(m for m, w in g.meets.items() if i in w["maps"])
        print(f"  map {g.map_name(i)}" + (": " + ", ".join(f"{m} {g.monsters.get(m)}" for m in foes) if foes else ""))
    inside = set(maps)
    for s in g.scripts:
        if s["map"] not in inside:
            continue
        notes = []
        for _, op, ints, strings in s["ops"]:
            if op == "SetFlag" and strings:
                notes.append(f"sets {short(strings[0], ints[0])}")
            elif op in ("Encount", "EncountBoss") and ints:
                notes.append("fights " + "+".join(g.monsters.get(m, str(m)) for m in g.parties.get(ints[0], [])))
            elif op == "GetItem" and ints:
                notes.append(f"gives {ints[0]} {g.content.get(ints[0], '')}")
        if notes:
            print(f"  {s['name']} [{s['folder']}] {s['title']}: {', '.join(dict.fromkeys(notes))}")


def short(category, number):
    return f"{category[0]}{category[-1]}:{number}"


def show_flag(g, name):
    rec = g.flags.get(flag_key(name))
    if not rec:
        print(f"{name}: no script sets or tests it")
        return
    print(f"{name}: set {len(rec['set'])}, reset {len(rec['reset'])}, tested {len(rec['test'])}")
    for kind in ("set", "reset", "test"):
        for s, label, value in rec[kind][:40]:
            area = g.areas.get(int(g.maps[s["map"]]["area_id"])) if s["map"] else ""
            print(f"   {kind}{'' if value is None else f' =={value}'} {s['name']} [{s['folder']} {area}] {s['title']} / {label}")


def show_story(g, low, high):
    for (cat, n), rec in sorted(g.flags.items()):
        if cat == "ScenarioFlag1" and low <= n <= high and rec["set"]:
            s, label, _ = rec["set"][0]
            area = g.areas.get(int(g.maps[s["map"]]["area_id"])) if s["map"] else ""
            print(f"S1:{n:<4d} {s['name']} [{s['folder']} {area}] {s['title']} / {label}" + (f"  (+{len(rec['set']) - 1})" if len(rec["set"]) > 1 else ""))


def show_find(g, text):
    low = text.lower()
    for kind, names in (("place", g.areas), ("item", g.content), ("enemy", g.monsters)):
        for i, name in names.items():
            if low in name.lower():
                print(f"{kind} {i} {name}")
    for s in g.scripts:
        if low in s["title"].lower() or low in s["name"].lower() or any(low in g.text.get(str(v), "").lower() for _, _, _, sv in s["ops"] for v in sv[:1] if v):
            print(f"scene {s['name']} [{s['folder']}] {s['title']}")
        else:
            for _, op, ints, _ in s["ops"]:
                if op == "GetItem" and ints and low in g.content.get(ints[0], "").lower():
                    print(f"scene {s['name']} [{s['folder']}] {s['title']} gives {ints[0]} {g.content[ints[0]]}")
                    break


def show_enemies(g):
    for m in g.bestiary:
        w = g.meets.get(m)
        if not w:
            print(f"{m} {g.monsters.get(m)}: no encounter table or script names it (another enemy brings it, or the game's code)")
            continue
        areas = sorted({g.areas.get(int(g.maps[i]["area_id"]), "?") + f" ({g.maps[i]['map_name']})" for i in w["maps"]})
        print(f"{m} {g.monsters.get(m)}: {', '.join(areas[:12])}{' ...' if len(areas) > 12 else ''}"
              + (f"; scenes {', '.join(s['name'] + ' [' + s['folder'] + ']' for s in w['scripts'][:6])}" if w["scripts"] else ""))


# --- the lists -------------------------------------------------------------------------------------------------------

def load_spec(game):
    path = os.path.join(SPECS, game + ".json")
    if not os.path.exists(path):
        sys.exit(f"{path}: not there yet")
    with open(path, encoding="utf-8") as f:
        spec = json.load(f)
    if spec.get("like"):
        base, own = load_spec(spec["like"]), {e.get("id"): e for e in spec.get("events", [])}
        unknown = [i for i in spec.get("without", {}) if i not in {e["id"] for e in base["events"]}]
        if unknown:
            sys.exit(f"{path}: 'without' names no event of {spec['like']}: {', '.join(unknown)}")
        spec["places"] = base["places"] + spec.get("places", [])
        spec["enemies_always"] = base.get("enemies_always", []) + spec.get("enemies_always", [])
        spec["events"] = [own.pop(e["id"], e) for e in base["events"] if e["id"] not in spec.get("without", {})] + list(own.values())
    return spec


def compile_spec(g, spec):
    """(the plugin's data, errors, notes)"""
    errors, notes = [], []
    by_plugin = spec.get("plugin_flags", [])
    boxes = {b["flag"]: b for b in g.boxes}

    def condition(where, text, needed=True, settable=True):
        if not text:
            if needed:
                errors.append(f"{where}: missing")
            return ""
        try:
            tree = parse(text)
        except ValueError as e:
            errors.append(f"{where}: {e}")
            return ""
        for leaf in leaves(tree):
            kind, _, value = leaf.partition(":")
            if kind[0] in "ST" and kind[1:].isdigit():
                if (settable and leaf not in by_plugin and not (g.flags.get(flag_key(leaf)) or {}).get("set")
                        and not (kind == "T1" and int(value) in boxes)):
                    errors.append(f"{where}: no script sets {leaf}")
            elif kind == "item" and int(value) not in g.content:
                errors.append(f"{where}: no content {value}")
            elif kind == "monster" and int(value) not in g.monsters:
                errors.append(f"{where}: no monster {value}")
        return re.sub(r"\s+", "", text)

    places, claimed, map_places = [], {}, collections.defaultdict(list)
    for n, p in enumerate(spec.get("places", [])):
        area = p.get("area")
        where = f"place {n} ({p.get('name', area)})"
        if area not in g.areas:
            errors.append(f"{where}: no area {area}")
            continue
        if not p.get("why"):
            errors.append(f"{where}: no 'why' (the scene that closes it)")
        here = [b["flag"] for b in g.boxes if b["area"] == area]
        flags = p.get("chests", "all")
        flags = here if flags == "all" else [] if flags == "none" else list(flags)
        flags = [f for f in flags if f not in p.get("keep", [])]
        for f in list(p.get("keep", [])) + flags:
            if f not in here:
                errors.append(f"{where}: chest T1:{f} isn't in area {area}")
        for f in flags:
            if f in claimed:
                errors.append(f"{where}: chest T1:{f} is already in {claimed[f]}")
            claimed[f] = where
        maps = p.get("maps", "all")
        maps = g.area_maps(area) if maps == "all" else [] if maps == "none" else list(maps)
        for i in maps:
            if i not in g.maps:
                errors.append(f"{where}: no map {i}")
            map_places[i].append(n)
        scenes = p.get("scenes", [])
        known = {s["name"] for s in g.scripts}
        for s in scenes:
            if s not in known:
                errors.append(f"{where}: no scene {s}")
        places.append({"area": area, "opens": condition(where + " opens", p.get("opens"), needed=False),
                       "soon": condition(where + " soon", p.get("soon"), needed=False),
                       "closes": condition(where + " closes", p.get("closes")),
                       "chests": [g.box(f) for f in sorted(flags) if f in boxes and not boxes[f]["hidden"]],
                       "hidden": [g.box(f) for f in sorted(flags) if f in boxes and boxes[f]["hidden"]],
                       "maps": maps, "scenes": scenes, "enemies": []})

    # an enemy can be missed when every place it is met closes; it belongs to the places that hold it, and is lost when
    # the last of them closes
    always = set(spec.get("enemies_always", []))
    for m in g.bestiary:
        w = g.met(m)
        if not w or always & set(g.versions[m]):
            continue
        homes, free = set(), False
        for i in w["maps"]:
            if map_places.get(i):
                homes.update(map_places[i])
            else:
                free = True
        for s in w["scripts"]:
            by_scene = [n for n, p in enumerate(places) if s["name"] in p["scenes"]]
            if by_scene:
                homes.update(by_scene)
            elif s["map"] is not None and map_places.get(s["map"]):
                # a battle the story forces can't be missed: only the ones a list names as optional count
                if not w["maps"]:
                    free = True
            else:
                free = True
        if homes and not free:
            for n in homes:
                places[n]["enemies"].append(m)

    events, ids = [], set()
    for e in spec.get("events", []):
        where = f"event {e.get('id')}"
        if not e.get("id") or e["id"] in ids:
            errors.append(f"{where}: needs its own id")
        ids.add(e.get("id"))
        if e.get("kind") not in KINDS:
            errors.append(f"{where}: kind {e.get('kind')!r} isn't one of {', '.join(KINDS)}")
        if e.get("area") not in g.areas:
            errors.append(f"{where}: no area {e.get('area')}")
        for field in ("how", "why"):
            if not e.get(field):
                errors.append(f"{where}: no '{field}'")
        for field in ("how",):
            if len(e.get(field, "")) > 170:
                errors.append(f"{where}: '{field}' is {len(e[field])} characters (170 fit the window)")
        events.append({"id": e.get("id"), "kind": e.get("kind"), "area": e.get("area"),
                       "opens": condition(where + " opens", e.get("opens"), needed=False),
                       "soon": condition(where + " soon", e.get("soon"), needed=False),
                       "closes": condition(where + " closes", e.get("closes")),
                       "done": condition(where + " done", e.get("done")),
                       "how": e.get("how", "")})

    out = []
    for p in places:
        p = {k: v for k, v in p.items() if k not in ("maps", "scenes")}
        if p["chests"] or p["hidden"] or p["enemies"]:
            out.append(p)
        else:
            notes.append(f"place {p['area']} {g.areas[p['area']]}: nothing to miss there, left out")
    chests = sum(len(p["chests"]) for p in out)
    hidden = sum(len(p["hidden"]) for p in out)
    foes = {m for p in out for m in p["enemies"]}
    notes.append(f"{g.game}: {len(out)} places, {chests} of {sum(not b['hidden'] for b in g.boxes)} chests, "
                 f"{hidden} of {sum(b['hidden'] for b in g.boxes)} hidden items, {len(foes)} of {len(g.bestiary)} enemies, {len(events)} events")
    # One pickup may be listed under two area IDs (different versions of the same map).
    # A closing place owns its flags even before it opens. Never leak them into general exploration.
    visits = collections.defaultdict(set)
    for point in g.table("gps_point"):
        area = int(point["area_id"]) or int(point["parent_area_id"])
        flag = int(point["map_flag"])
        if area and flag > 0:
            visits[area].add(flag)
    areas = []
    for area in g.areas:
        here = {b["flag"]: b for b in g.boxes if b["area"] == area and b["flag"] not in claimed}
        if here or visits[area]:
            areas.append(dict(area=area, visits=sorted(visits[area]),
                              chests=[g.box(f) for f, b in here.items() if not b["hidden"]],
                              hidden=[g.box(f) for f, b in here.items() if b["hidden"]]))

    # Only random encounters on the player's actual map. Never suggest grinding for a scripted fight.
    encounters = collections.defaultdict(list)
    for m in g.bestiary:
        where = g.met(m)
        if where:
            for i in where["maps"]:
                encounters[i].append(m)
    maps = [dict(map=i, world=int(g.maps[i]["encount_area_grid_id"] or 0) > 0, enemies=encounters[i])
            for i in sorted(encounters)]

    # Last matching milestone wins. Side trips have independent start and completion conditions.
    with open(os.path.join(REPO, "guides", MODS.get(g.game, g.game) + ".json"), encoding="utf-8") as f:
        guide = json.load(f)
    override = os.path.join(REPO, "guides", g.game + ".json")
    if g.game in MODS:
        guide["goals"] = []
    if g.game in MODS and os.path.isfile(override):
        with open(override, encoding="utf-8") as f:
            for section, hints in json.load(f).items():
                if section == "goals":
                    guide[section] = hints
                else:
                    guide[section].update(hints)
    steps = {}
    for section in ("route", "side"):
        steps[section] = []
        for rule, hint in guide[section].items():
            if not hint.strip():
                errors.append(f"{section} {rule}: empty hint")
            steps[section].append([condition(section, rule, needed=section != "route"), hint])
    # Achievement targets and optional challenges belong to one edition only.
    # A timed reminder without a reliable completion flag never counts as a lost pickup.
    goals = steps["goals"] = []
    for row in guide["goals"]:
        title, hint = row["title"], row["hint"]
        if not title.strip() or not hint.strip() or len(hint) > 180:
            errors.append(f"invalid goal: {title}")
        goals.append(dict(title=title, hint=hint, when=condition(title, row["when"]),
                          soon=condition(title, row.get("soon"), needed=False),
                          answer=row.get("answer", "")))
    if not steps["route"] or steps["route"][0][0]:
        errors.append("route must start with an unconditional hint")
    for place in out:
        place["clue"] = guide["locations"].get(str(place["area"]), "")
        if not place["clue"]:
            errors.append(f"area {place['area']}: missing location clue")
    for event in events:
        event["hint"] = guide["hints"].get(event["id"], "")
        if not event["hint"].strip():
            errors.append(f"{event['id']}: missing spoiler-free hint")

    return {"game": g.game, "versions": [v for v in g.versions.values() if len(v) > 1],
            "bestiary": g.bestiary, "places": out, "events": events, "areas": areas, "maps": maps,
            **steps}, errors, notes


def packed(built):
    """The built file: a line per place and event, so a diff shows what changed."""
    def rows(items):
        return "[\n" + ",\n".join("  " + json.dumps(i, ensure_ascii=False) for i in items) + "\n ]" if items else "[]"
    fields = [f' "{k}": ' + (json.dumps(v) if k in ("game", "versions", "bestiary") else rows(v))
              for k, v in built.items()]
    return "{\n" + ",\n".join(fields) + "\n}\n"



def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("game", choices=GAMES + ("all",))
    ap.add_argument("what", choices=("places", "place", "flag", "story", "find", "enemies", "check", "build"))
    ap.add_argument("args", nargs="*")
    ap.add_argument("--data")
    ap.add_argument("--mod")
    a = ap.parse_args()
    sys.stdout.reconfigure(encoding="utf-8")
    failed = False
    for game in GAMES if a.game == "all" else (a.game,):
        g = GameData(game, data_root(game, a.data), mod_files(game, a.mod) if game in MODS else None)
        if a.what == "places":
            show_places(g)
        elif a.what == "place":
            for area in a.args:
                show_place(g, int(area))
        elif a.what == "flag":
            for name in a.args:
                show_flag(g, name)
        elif a.what == "story":
            low, high = (int(a.args[0]), int(a.args[1])) if len(a.args) == 2 else (0, 9999)
            show_story(g, low, high)
        elif a.what == "find":
            show_find(g, " ".join(a.args))
        elif a.what == "enemies":
            show_enemies(g)
        else:
            built, errors, notes = compile_spec(g, load_spec(game))
            for line in notes:
                print(line)
            for line in errors:
                print("ERROR", line)
            failed |= bool(errors)
            if a.what == "build" and not errors:
                os.makedirs(BUILT, exist_ok=True)
                with open(os.path.join(BUILT, game + ".json"), "w", encoding="utf-8", newline="\n") as f:
                    f.write(packed(built))
    sys.exit(1 if failed else 0)


if __name__ == "__main__":
    main()
