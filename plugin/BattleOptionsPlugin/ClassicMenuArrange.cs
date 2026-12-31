using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace BattleOptions
{
    // The SNES arrangement of a submenu's panels. A spot names a native panel group by its path in the page and gives
    // its window on the SNES screen (256x224 pixels, mapped onto the whole menu area). The group moves as one piece,
    // so its cursor, hit areas and values go with it, and its frame takes the SNES size but never less than its own
    // text and icons need (plus a margin): nothing can overflow. Groups that open later are placed when they appear.
    static partial class ClassicMenuLayout
    {
        enum Kind
        {
            Window,   // move the group onto the rectangle and size its own frame to it
            Move,     // move the group's content (no frame of its own): its top-left corner to the rectangle's
            Center,   // move the group's content to the rectangle's centre
            Box,      // draw a frame around the group where it is (after any moves), as the SNES boxes its lists
            Hide,     // hide the group's separator lines (they would cross a new frame)
            Frameless,// hide the group's own frame (a neighbour's frame now holds it)
            Tab,      // the SNES page tab over the page's corner (Path is unused)
            Fit,      // size the group's frame to the rectangle and wrap its text inside it
            Each,     // a window of its own behind every row of a list (the SNES save files)
            Picture,  // hide the group's pictures (the page's own sprite, when the tab carries the portrait)
            Flow,     // stack the listed groups (those this game's page has) down a column of the rectangle
            Columns,  // a stats window's "contents" groups: the first in a left column, the others stacked on the right
            Anchor,   // move the group by its own rectangle's top-left (L/R keys: their icons measure differently per game)
        }

        // a group in a flow, shifted right by Indent SNES pixels (a list under its label); a boxed group keeps its
        // box's margin clear of the groups around it
        readonly struct Item
        {
            internal readonly string Path;
            internal readonly float Indent;
            internal readonly bool Boxed;
            internal Item(string path, float indent = 0, bool boxed = false) { Path = path; Indent = indent; Boxed = boxed; }
        }

        readonly struct Spot
        {
            internal readonly string Path;
            internal readonly UnityEngine.Rect Snes;
            internal readonly Kind Kind;
            internal readonly bool Portrait;
            internal readonly Item[] Items;
            internal Spot(string path, float x, float y, float w, float h, Kind kind = Kind.Window)
            { Path = path; Snes = new UnityEngine.Rect(x, y, w, h); Kind = kind; Portrait = false; Items = null; }
            internal Spot(string path, Kind kind) { Path = path; Snes = default; Kind = kind; Portrait = false; Items = null; }
            internal Spot(float x, float y, float w, float h, bool portrait)
            { Path = "tab"; Snes = new UnityEngine.Rect(x, y, w, h); Kind = Kind.Tab; Portrait = portrait; Items = null; }
            internal Spot(float x, float y, float w, float h, Item[] items)
            {
                Items = items; Snes = new UnityEngine.Rect(x, y, w, h); Kind = Kind.Flow; Portrait = false;
                var names = new List<string>();
                foreach (var item in items) names.Add(item.Path);
                Path = string.Join("|", names);
            }
        }

        const float Margin = 18f;

        static Spot W(string path, float x, float y, float w, float h) => new Spot(path, x, y, w, h);
        static Spot M(string path, float x, float y, float w, float h) => new Spot(path, x, y, w, h, Kind.Move);
        static Spot C(string path, float x, float y, float w, float h) => new Spot(path, x, y, w, h, Kind.Center);
        static Spot B(string path) => new Spot(path, Kind.Box);
        static Spot H(string path) => new Spot(path, Kind.Hide);
        static Spot F(string path) => new Spot(path, Kind.Frameless);
        static Spot T(float x, float y, float w, float h, bool portrait = false) => new Spot(x, y, w, h, portrait);
        static Spot X(string path, float x, float y, float w, float h) => new Spot(path, x, y, w, h, Kind.Fit);
        static Spot E(string path) => new Spot(path, Kind.Each);
        static Spot P(string path) => new Spot(path, Kind.Picture);
        static Spot K(string path, float x, float y, float w, float h) => new Spot(path, x, y, w, h, Kind.Columns);
        static Spot A(string path, float x, float y, float w, float h) => new Spot(path, x, y, w, h, Kind.Anchor);
        static Item I(string path, float indent = 0, bool boxed = false) => new Item(path, indent, boxed);

        // a column (x, y, w, h in SNES pixels) of groups stacked in order; groups this game's page lacks are left out
        static Spot Flow(float x, float y, float w, float h, params object[] parts)
        {
            var items = new List<Item>();
            foreach (var part in parts)
                if (part is Item item) items.Add(item);
                else if (part is string path) items.Add(new Item(path));
                else items.AddRange((IEnumerable<Item>)part);
            return new Spot(x, y, w, h, items.ToArray());
        }

        // Each game's status rows (one shared name): the base stats first, then the combat stats. Every style's
        // arrangement places this game's rows, so the FF IV look works on FF VI's nine rows and the other way round.
#if FF4_BUILD
        const int BaseStats = 5, AllStats = 11;  // Strength..Spirit; Attack, Accuracy, Defense, Evasion, Magic Defense, Magic Evasion
#elif FF5_BUILD
        const int BaseStats = 4, AllStats = 8;   // Strength..Magic; Attack, Defense, Evasion, Magic Defense
#else
        const int BaseStats = 4, AllStats = 9;   // Strength..Magic; Attack, Defense, Evasion, Magic Defense, Magic Evasion
#endif
        const string StatRow = "parameters/status_parameters_content";
        // only FF IV has SNES menu faces for the tab; FF V's and FF VI's tabs show the page's own picture
#if FF4_BUILD
        const bool PageFaceDuplicatesTab = false;
#else
        const bool PageFaceDuplicatesTab = true;
#endif

        static IEnumerable<Item> Stats(int from, int count, float indent = 0)
        {
            for (int i = 0; i < count; i++) yield return new Item($"{StatRow}#{from + i}", indent);
        }

        internal static bool HasArrangement(string name) => name == "ff4" || name == "ff5" || name == "ff6";

        // The SNES equip screens differ per game (build/bo_menu_layouts/snes/ff*_equip.png):
        //   FF IV: one window at the top with the character and the five slots, nothing above it. The PR's command bar
        //          (Equip / Optimal / Remove All) goes under it, then the item's description and the stats.
        //   FF V:  the command bar with the tab beside it, the slots window under it, then an empty box on the left
        //          (here the item's description) and the stats on the right.
        //   FF VI: the command bar, the slots window, and one wide window under them with the stats in its right half
        //          (the description shares that window, on the left).
        // While choosing, the item list and the character take the slots window's place. The PR's three columns of
        // stats are folded into two.
        static Spot[] Equip(string style, float x, float w, Spot? tab)
        {
            const string stats = "root/equipment_status_window(Clone)", description = "root/equipment_description_window(Clone)";
            float bar = tab.HasValue ? w - tab.Value.Snes.width - 2 : w, side = 100f, right = x + side + 2;
            bool top = style == "ff4", joined = style == "ff6";
            float slots = top ? 3 : 27, low = top ? 127 : 143, lowHeight = 221 - low;
            return Spec(
                W("menu", x, top ? 101 : 3, bar, 22),
                tab.HasValue ? new[] { tab.Value } : new Spot[0],
                W("equip_window/equip_info", x, slots, w, top ? 96 : 94),
                W("equip_window/select_info/equip_select", x, slots, 118, top ? 96 : 94),
                W("equip_window/select_info/charactor_info", x + 120, slots, w - 120, top ? 96 : 94),
                X(description, joined ? x + 3 : x, joined ? low + 3 : low, joined ? side - 3 : side, joined ? lowHeight - 6 : lowHeight),
                joined ? new[] { F(description) } : new Spot[0],
                W(stats + "/window", joined ? x : right, low, joined ? w : x + w - right, lowHeight),
                H(stats),
                // FF IV's two groups of three side by side; FF V's and FF VI's base stats on the left and the other two
                // groups stacked on the right
                K(stats, right + 5, low + 6, x + w - right - 10, lowHeight - 12));
        }

        // every save file in a window of its own, as all three SNES games show them
        static Spot[] Save()
        {
            const string rows = "menu/content_list/Scroll View/Viewport/Content";
            return Spec(F("menu"), H(rows), E(rows));
        }

        static Spot[] Spec(params object[] parts)
        {
            var spots = new List<Spot>();
            foreach (var part in parts)
                if (part is Spot spot) spots.Add(spot);
                else spots.AddRange((IEnumerable<Spot>)part);
            return spots.ToArray();
        }

        // Measured on the SNES screens (build/bo_menu_layouts/snes_windows.json and the shots beside it). Paths are
        // relative to the page's clone; groups the PR page lacks or has not opened yet are skipped until they appear.
        static readonly Dictionary<string, Spot[]> Arrangements = new Dictionary<string, Spot[]>
        {
            // FF IV: the portrait tab over the top-right corner; name, HP/MP and experience on top, then the two
            // columns of abilities (base left, combat right) as the SNES prints them
            // (Each page's other groups go where the style has room: FF V's ABP, FF VI's magicite and level-up bonus.)
            ["ff4/Status"] = Spec(
                T(145, 0, 110, 46, portrait: true),
                // FF IV shows the field sprite beside the stats (the tab has the SNES face); elsewhere the tab
                // already shows the page's picture, which is hidden
                PageFaceDuplicatesTab ? new[] { P("character_info/status/charactor/root#0") } : new Spot[0],
                W("window", 1, 8, 246, 206),
                H("character_info"),
                M("character_info/names", 8, 14, 120, 18),
                // with the page's picture hidden, HP/MP and the level take its place on the left
                PageFaceDuplicatesTab
                    ? Flow(8, 28, 128, 50, I("character_info/status/root"), I("character_info/status/charactor/root#1"))
                    : M("character_info/status", 8, 28, 128, 50),
                M("points", 148, 50, 96, 26),
                Flow(8, 84, 112, 124, Stats(0, BaseStats), I("fiexed_command"), I("battle_commands", 8)),
                Flow(128, 84, 116, 100, Stats(BaseStats, AllStats - BaseStats), I("other/root#0"), I("other/root#1"), I("ability_point")),
                // L/R as a pager in the bottom-right corner, clear of the columns
                A("LR/L", 188, 186, 26, 16),
                A("LR/R", 212, 186, 26, 16)),
            ["ff4/Equip"] = Equip("ff4", 3, 250, null),
            ["ff5/Equip"] = Equip("ff5", 9, 238, T(193, 3, 54, 22)),
            ["ff6/Equip"] = Equip("ff6", 8, 239, T(190, 3, 57, 22)),
            ["ff4/Save"] = Save(),
            ["ff5/Save"] = Save(),
            ["ff6/Save"] = Save(),
            // FF V: "Stats" tab top right, the commands framed under their label like the SNES "Menu" box, the
            // parameters down the right side, experience and ABP down the left
            ["ff5/Status"] = Spec(
                T(190, 4, 58, 24),
                W("window", 9, 12, 238, 202),
                H("character_info"),
                M("character_info/names", 16, 18, 110, 14),
                M("character_info/status", 16, 36, 120, 46),
                // FF IV's eleven rows do not fit one column: its base stats go down the left under the experience
                Flow(128, 30, 116, 172, I("fiexed_command", 12), I("battle_commands", 18, boxed: true),
                     Stats(AllStats > 9 ? BaseStats : 0, AllStats > 9 ? AllStats - BaseStats : AllStats)),
                B("battle_commands"),
                Flow(16, 108, 108, 78, I("points"), I("ability_point"), I("other"), Stats(0, AllStats > 9 ? BaseStats : 0)),
                A("LR/L", 20, 192, 26, 14),
                A("LR/R", 50, 192, 26, 14)),
            // FF VI: tab top left; portrait with LV/HP/MP, experience under it, the command box on the right, the
            // four base stats bottom left and the five combat stats bottom right
            ["ff6/Status"] = Spec(
                T(8, 4, 63, 22),
                W("status_root/window", 8, 12, 239, 202),
                H("status_root/character_info"),
                M("status_root/character_info/names", 30, 28, 100, 12),
                M("status_root/character_info/status", 12, 44, 124, 48),
                M("status_root/default_root/points", 12, 100, 112, 26),
                A("status_root/default_root/LR/L", 18, 136, 26, 12),
                A("status_root/default_root/LR/R", 96, 136, 26, 12),
                Flow(14, 152, 110, 58, Stats(0, BaseStats)),
                Flow(140, 18, 104, 186, I("status_root/default_root/other"), I("ability_point"), I("status_root/default_root/fiexed_command"),
                     I("status_root/default_root/battle_commands", 6, boxed: true), Stats(BaseStats, AllStats - BaseStats, -12)),
                B("status_root/default_root/battle_commands")),
        };

        // a group is placed only once it has stopped moving: PR pages slide their panels in, and a group measured
        // mid-slide would land off by the rest of the slide
        static readonly Dictionary<string, (UnityEngine.Rect rect, int frame, int still)> settling =
            new Dictionary<string, (UnityEngine.Rect, int, int)>();
        const int StillFrames = 4;
        // once the page is open, a group that comes on later (hidden until placed) waits only this long: two frames
        // without a move is a slide that has ended, and a shorter gap before it shows
        const int LateStillFrames = 2;
        static int NeedStill => motionPanel != null ? StillFrames : LateStillFrames;
        static bool arrangePending;

        // A group the page has just opened (FF VI's item list for a slot, a page's late panels) stays hidden until it
        // is in its SNES place, so it never shows sliding in natively and then jumping. Groups are found once and then
        // only watched, so a new one is noticed on the frame it appears.
        static readonly Dictionary<string, RectTransform> located = new Dictionary<string, RectTransform>();
        static readonly Dictionary<string, int> lookedAt = new Dictionary<string, int>();
        static readonly Dictionary<RectTransform, CanvasGroup> concealed = new Dictionary<RectTransform, CanvasGroup>();
        static readonly Dictionary<string, int> waitingSince = new Dictionary<string, int>();
        const int ConcealFrames = 45; // a group that never stops moving is shown where it is after this

        static RectTransform Spotted(RectTransform panel, string path)
        {
            if (located.TryGetValue(path, out var node) && node != null) return node;
            int frame = Time.frameCount;
            if (lookedAt.TryGetValue(path, out var last) && frame - last < 5) return null;
            lookedAt[path] = frame;
            node = Locate(panel, path);
            if (node != null) located[path] = node;
            return node;
        }

        // How many transforms the menu holds: it changes on the frame the game creates a panel (a page's sub-windows
        // are made the first time they open), which is when to look for new groups and restyle window frames at once.
        static bool hierarchyCountWorks = true;
        internal static int TreeSize(Transform node)
        {
            if (node == null) return 0;
            if (hierarchyCountWorks)
                try { return node.hierarchyCount; }
                catch (Exception e)
                {
                    hierarchyCountWorks = false;
                    PrKit.Kit.Warn($"[interfaces] hierarchyCount unavailable ({e.GetType().Name}): counting transforms");
                }
            return node.GetComponentsInChildren<Transform>(true).Length;
        }

        static int pageTreeSize;

        // true when a group not placed yet has just come on (so Arrange should run this frame)
        static bool NewGroupShown()
        {
            if (pageSpec == null || pagePanel == null) return false;
            int size = TreeSize(pagePanel);
            if (size != pageTreeSize) { pageTreeSize = size; lookedAt.Clear(); }
            foreach (var spot in pageSpec)
            {
                if (spot.Kind == Kind.Tab || arranged.Contains(spot.Kind + ":" + spot.Path)) continue;
                if (spot.Kind == Kind.Flow)
                {
                    foreach (var item in spot.Items)
                    {
                        var part = Spotted(pagePanel, item.Path);
                        if (part != null && part.gameObject.activeInHierarchy) return true;
                    }
                    continue;
                }
                var node = Spotted(pagePanel, spot.Path);
                if (node != null && node.gameObject.activeInHierarchy) return true;
            }
            return false;
        }

        static void Conceal(RectTransform node, string key)
        {
            int frame = Time.frameCount;
            if (!waitingSince.TryGetValue(key, out var since)) waitingSince[key] = since = frame;
            if (frame - since > ConcealFrames) { Reveal(node); return; }
            if (concealed.ContainsKey(node)) return;
            // a group the game fades itself is left alone (its own alpha is the game's)
            if (node.GetComponent<CanvasGroup>() != null) return;
            var group = node.gameObject.AddComponent<CanvasGroup>();
            group.alpha = 0f;
            concealed[node] = group;
        }

        static void Reveal(RectTransform node)
        {
            if (node == null || !concealed.TryGetValue(node, out var group)) return;
            concealed.Remove(node);
            if (group != null) { group.alpha = 1f; UnityEngine.Object.Destroy(group); }
        }

        static void RevealAll()
        {
            foreach (var group in concealed.Values)
                if (group != null) { group.alpha = 1f; UnityEngine.Object.Destroy(group); }
            concealed.Clear();
            located.Clear();
            pageTreeSize = 0;
            lookedAt.Clear();
            waitingSince.Clear();
        }

        static bool Settled(string key, UnityEngine.Rect now)
        {
            int frame = Time.frameCount;
            if (!settling.TryGetValue(key, out var seen)) { settling[key] = (now, frame, 0); return false; }
            if (seen.frame == frame) return seen.still >= NeedStill;
            bool same = Mathf.Abs(now.x - seen.rect.x) < .5f && Mathf.Abs(now.y - seen.rect.y) < .5f &&
                        Mathf.Abs(now.width - seen.rect.width) < .5f && Mathf.Abs(now.height - seen.rect.height) < .5f;
            int still = same ? seen.still + 1 : 0;
            settling[key] = (now, frame, still);
            return still >= NeedStill;
        }

        static void Arrange()
        {
            var panel = pagePanel;
            arrangePending = false;
            if (panel == null || pageSpec == null) return;
            foreach (var spot in pageSpec)
            {
                string key = spot.Kind + ":" + spot.Path;
                if (arranged.Contains(key)) continue;
                if (spot.Kind == Kind.Tab)
                {
                    arranged.Add(key);
                    AddTab(panel, SnesRect(panel, spot.Snes), pageTitleText, spot.Portrait);
                    continue;
                }
                if (spot.Kind == Kind.Flow)
                {
                    if (PlaceFlow(panel, spot, key)) arranged.Add(key);
                    continue;
                }
                // a box goes round its group where the moves before it left it
                if (spot.Kind == Kind.Box && arrangePending) continue;
                var node = Spotted(panel, spot.Path);
                if (node == null || !node.gameObject.activeInHierarchy || node.rect.width <= 0) continue;
                if (spot.Kind != Kind.Hide && spot.Kind != Kind.Frameless && spot.Kind != Kind.Each && spot.Kind != Kind.Picture && !Settled(key, PageRect(panel, node)))
                {
                    arrangePending = true;
                    if (spot.Kind != Kind.Box) Conceal(node, key);
                    continue;
                }
                arranged.Add(key);
                Reveal(node);
                switch (spot.Kind)
                {
                    case Kind.Window: PlaceWindow(panel, node, SnesRect(panel, spot.Snes)); break;
                    case Kind.Move: PlaceContent(panel, node, SnesRect(panel, spot.Snes), false); break;
                    case Kind.Center: PlaceContent(panel, node, SnesRect(panel, spot.Snes), true); break;
                    case Kind.Box: BoxContent(panel, node); break;
                    case Kind.Fit: FitContent(panel, node, SnesRect(panel, spot.Snes)); break;
                    case Kind.Each: FrameRows(node); break;
                    case Kind.Columns: PlaceColumns(panel, node, SnesRect(panel, spot.Snes)); break;
                    case Kind.Anchor:
                    {
                        // the right key keeps its right edge in the box (its arrow points outward; FF V's group is wider)
                        var at = PageRect(panel, node);
                        var to = SnesRect(panel, spot.Snes);
                        bool right = spot.Path.EndsWith("/R", StringComparison.Ordinal);
                        Shift(panel, node, new Vector2(right ? to.xMax - at.xMax : to.xMin - at.xMin, to.yMax - at.yMax));
                        break;
                    }
                    case Kind.Picture:
                        foreach (var image in node.GetComponentsInChildren<Image>(true))
                            if (image != null && !IsFrame(image)) HideImage(image);
                        break;
                    case Kind.Hide:
                        foreach (var image in node.GetComponentsInChildren<Image>(true))
                            if (image != null && !IsFrame(image) && image.sprite != null && image.sprite.name.StartsWith("UI_Common_WhiteLine", StringComparison.Ordinal))
                                HideImage(image);
                        break;
                    case Kind.Frameless:
                        var own = OwnFrame(node);
                        if (own != null) { HideFrame(own); stretched.Add(own); }
                        break;
                }
            }
        }

        // A path in the page; "name#2" is the third child of that name (rows of a list share one name). Each game's
        // page nests the same groups its own way (FF VI's status keeps them under status_root/default_root), and any
        // style can run in any game: a path not found as written is found by its longest tail anywhere in the page,
        // the shallowest match first.
        static RectTransform Locate(Transform root, string path)
        {
            var parts = path.Split('/');
            var exact = Resolve(root, parts, 0);
            if (exact != null) return Rect(exact);
            for (int from = 0; from < parts.Length; from++)
            {
                string first = BaseName(parts[from]);
                // a tail that starts at a generic name ("root", "window#2") would match any group's inner node
                if (from > 0 && Generic(first)) break;
                var queue = new Queue<Transform>();
                for (int i = 0; i < root.childCount; i++) queue.Enqueue(root.GetChild(i));
                while (queue.Count > 0)
                {
                    var node = queue.Dequeue();
                    for (int i = 0; i < node.childCount; i++) queue.Enqueue(node.GetChild(i));
                    if (node.name != first || (from == 0 && node.parent == root)) continue;
                    var found = Resolve(node.parent, parts, from);
                    if (found != null) return Rect(found);
                }
            }
            return null;
        }

        static bool Generic(string name) => name == "root" || name == "Image" || name == "image" || name == "content" ||
                                             name == "contents" || name == "values" || name == "L" || name == "R";

        static string BaseName(string part)
        {
            int hash = part.LastIndexOf('#');
            return hash < 0 ? part : part.Substring(0, hash);
        }

        static Transform Resolve(Transform node, string[] parts, int from)
        {
            for (int p = from; p < parts.Length && node != null; p++)
            {
                string part = parts[p];
                int hash = part.LastIndexOf('#');
                if (hash < 0) { node = node.Find(part); continue; }
                string name = part.Substring(0, hash);
                int index = int.Parse(part.Substring(hash + 1)), seen = 0;
                Transform found = null;
                for (int i = 0; i < node.childCount && found == null; i++)
                    if (node.GetChild(i).name == name && seen++ == index) found = node.GetChild(i);
                node = found;
            }
            return node;
        }

        const float FlowGap = 4f; // SNES pixels between the groups of a flow (rows of one list touch)

        // Stacks a flow's groups down its column. Each group takes the height of its slots (a command list's empty
        // slots too, so the column does not change with the character on L/R); a column that would run past its
        // rectangle closes its gaps and then draws its rows closer, never past the bottom.
        static bool PlaceFlow(RectTransform panel, Spot spot, string key)
        {
            var nodes = new List<(RectTransform node, Item item)>();
            bool waiting = false;
            for (int i = 0; i < spot.Items.Length; i++)
            {
                var node = Spotted(panel, spot.Items[i].Path);
                if (node == null || !node.gameObject.activeInHierarchy || node.rect.width <= 0) continue;
                if (!Settled(key + "#" + i, PageRect(panel, node))) waiting = true;
                nodes.Add((node, spot.Items[i]));
            }
            if (waiting)
            {
                arrangePending = true;
                foreach (var (node, _) in nodes) Conceal(node, key);
                return false;
            }
            foreach (var (node, _) in nodes) Reveal(node);
            if (nodes.Count == 0) return false;
            var target = SnesRect(panel, spot.Snes);
            float gap = target.height / spot.Snes.height * FlowGap;
            var bounds = new UnityEngine.Rect[nodes.Count];
            var gaps = new float[nodes.Count];
            var boxGap = new bool[nodes.Count];
            float heights = 0f, gapSum = 0f, keptSum = 0f;
            for (int i = 0; i < nodes.Count; i++)
            {
                // a list's rows step by their own rectangles: their texts draw at different heights (FF IV's "%"
                // rows), and measuring those would space the rows unevenly
                bool row = (i > 0 && BaseName(nodes[i].item.Path) == BaseName(nodes[i - 1].item.Path)) ||
                           (i + 1 < nodes.Count && BaseName(nodes[i].item.Path) == BaseName(nodes[i + 1].item.Path));
                bounds[i] = row ? PageRect(panel, nodes[i].node) : SlotBounds(panel, nodes[i].node);
                heights += bounds[i].height;
                bool sameList = i > 0 && BaseName(nodes[i].item.Path) == BaseName(nodes[i - 1].item.Path);
                gaps[i] = i == 0 || sameList ? 0f : gap;
                // a box's frame reaches Margin past its group, on both sides
                boxGap[i] = i > 0 && (nodes[i].item.Boxed || nodes[i - 1].item.Boxed);
                if (boxGap[i]) { gaps[i] = Mathf.Max(gaps[i], Margin * 1.6f); keptSum += gaps[i]; }
                else gapSum += gaps[i];
            }
            float excess = heights + gapSum + keptSum - target.height, gapScale = 1f, step = 1f;
            if (excess > 0 && gapSum > 0) { gapScale = Mathf.Max(0f, 1f - excess / gapSum); excess -= gapSum * (1f - gapScale); }
            // only rows of one list draw closer (a group's own height stays, or the next group would cover it)
            var rows = new bool[nodes.Count];
            float rowHeights = 0f;
            for (int i = 0; i + 1 < nodes.Count; i++)
                if (BaseName(nodes[i].item.Path) == BaseName(nodes[i + 1].item.Path)) { rows[i] = true; rowHeights += bounds[i].height; }
            if (excess > 0 && rowHeights > 0) step = Mathf.Max(.7f, 1f - excess / rowHeights);
            // A flow takes groups out of the page's own layout groups. What stays behind keeps its place: without them
            // the group would lay it out again (FF V's status centers its picture column once the HP/MP block leaves,
            // carrying the Lv row away).
            foreach (var (node, _) in nodes)
            {
                var parent = node.parent;
                if (parent == null || parent.GetComponent<LayoutGroup>() == null) continue;
                for (int c = 0; c < parent.childCount; c++)
                {
                    var sibling = Rect(parent.GetChild(c));
                    if (sibling != null && sibling.gameObject.activeSelf) FreeFromLayout(sibling);
                }
            }
            float top = target.yMax;
            for (int i = 0; i < nodes.Count; i++)
            {
                top -= boxGap[i] ? gaps[i] : gaps[i] * gapScale;
                float x = SnesRect(panel, new UnityEngine.Rect(spot.Snes.x + nodes[i].item.Indent, spot.Snes.y, 1, 1)).xMin;
                Shift(panel, nodes[i].node, new Vector2(x - bounds[i].xMin, top - bounds[i].yMax));
                top -= bounds[i].height * (rows[i] ? step : 1f);
            }
            AlignValues(panel, nodes.ConvertAll(n => n.node));
            return true;
        }

        // The numbers of a column end on one edge: each group's value block ("values", "values (1)") moves right to
        // the rightmost number's edge in the column (the PR sizes those blocks differently per group, so experience
        // and the stats below it ended a few pixels apart). Labels stay; a "%" or "x" moves with its number.
        static void AlignValues(RectTransform panel, List<RectTransform> groups)
        {
            var blocks = new List<(RectTransform group, List<RectTransform> values, float right)>();
            float edge = float.NegativeInfinity;
            foreach (var group in groups)
            {
                var values = new List<RectTransform>();
                float right = float.NegativeInfinity;
                foreach (var node in group.GetComponentsInChildren<RectTransform>(false))
                {
                    if (node == group || !node.name.StartsWith("values", StringComparison.Ordinal)) continue;
                    if (values.Exists(v => node.IsChildOf(v))) continue;
                    values.Add(node);
                    foreach (var text in node.GetComponentsInChildren<Text>(false))
                        if (text != null && text.enabled && IsNumber(text.text)) right = Mathf.Max(right, TextBounds(panel, text).xMax);
                }
                if (values.Count == 0 || float.IsNegativeInfinity(right)) continue;
                blocks.Add((group, values, right));
                edge = Mathf.Max(edge, right);
            }
            foreach (var (_, values, right) in blocks)
            {
                float delta = edge - right;
                if (delta < .5f) continue;
                foreach (var node in values) Shift(panel, node, new Vector2(delta, 0f));
            }
        }

        static bool IsNumber(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return false;
            foreach (char c in s.Trim()) if (!char.IsDigit(c) && c != ',' && c != '.') return false;
            return true;
        }

        // what a group draws, with its empty text slots counted (a list's unused rows)
        static UnityEngine.Rect SlotBounds(RectTransform panel, RectTransform group)
        {
            var r = ContentBounds(panel, group, null, out bool any);
            foreach (var text in group.GetComponentsInChildren<Text>(false))
            {
                if (text == null || !string.IsNullOrWhiteSpace(text.text)) continue;
                var slot = PageRect(panel, text.rectTransform);
                if (slot.height <= 0) continue;
                slot = new UnityEngine.Rect(any ? r.xMin : slot.xMin, slot.yMin, 1f, slot.height);
                r = any ? Union(r, slot) : slot;
                any = true;
            }
            return r;
        }

        // A stats window's groups ("contents", "contents (1)"...): the first in a left column, the rest stacked in a
        // right column, as wide as they draw. FF IV has two groups of three, FF V and FF VI three groups (base stats,
        // then the combat stats in two).
        static void PlaceColumns(RectTransform panel, RectTransform window, UnityEngine.Rect target)
        {
            var groups = new List<RectTransform>();
            for (int i = 0; i < window.childCount; i++)
            {
                var child = Rect(window.GetChild(i));
                if (child != null && child.gameObject.activeSelf && child.name.StartsWith("contents", StringComparison.Ordinal)) groups.Add(child);
            }
            if (groups.Count == 0) return;
            var first = ContentBounds(panel, groups[0], null);
            Shift(panel, groups[0], new Vector2(target.xMin - first.xMin, target.yMax - first.yMax));
            float width = 0f;
            var bounds = new List<UnityEngine.Rect>();
            for (int i = 1; i < groups.Count; i++) { var b = ContentBounds(panel, groups[i], null); bounds.Add(b); width = Mathf.Max(width, b.width); }
            float x = Mathf.Max(target.center.x, target.xMin + first.width + Margin);
            if (x + width > target.xMax) x = Mathf.Max(target.xMin + first.width + Margin * .5f, target.xMax - width);
            float top = target.yMax;
            for (int i = 1; i < groups.Count; i++)
            {
                var b = bounds[i - 1];
                Shift(panel, groups[i], new Vector2(x - b.xMin, top - b.yMax));
                top -= b.height;
            }
        }

        // the SNES rectangle in page units: the full menu area, the command rail's width included
        static UnityEngine.Rect SnesRect(RectTransform panel, UnityEngine.Rect snes)
        {
            var area = panel.rect;
            float left = area.xMin - pageExtra / 2f, width = area.width + pageExtra, top = area.yMax, height = area.height;
            return UnityEngine.Rect.MinMaxRect(left + snes.xMin / 256f * width, top - snes.yMax / 224f * height,
                                   left + snes.xMax / 256f * width, top - snes.yMin / 224f * height);
        }

        static UnityEngine.Rect PageRect(RectTransform panel, RectTransform node)
        {
            var a = panel.InverseTransformPoint(node.TransformPoint(new Vector3(node.rect.xMin, node.rect.yMin)));
            var b = panel.InverseTransformPoint(node.TransformPoint(new Vector3(node.rect.xMax, node.rect.yMax)));
            return UnityEngine.Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
        }

        // the window node holding this group's frame images
        static RectTransform OwnFrame(RectTransform group)
        {
            if (group.name == "window" && HasFrame(group)) return group;
            for (int i = 0; i < group.childCount; i++)
            {
                var child = Rect(group.GetChild(i));
                if (child != null && child.name == "window" && HasFrame(child)) return child;
            }
            for (int i = 0; i < group.childCount; i++)
            {
                var child = Rect(group.GetChild(i));
                if (child == null || !child.gameObject.activeSelf) continue;
                for (int j = 0; j < child.childCount; j++)
                {
                    var grand = Rect(child.GetChild(j));
                    if (grand != null && grand.name == "window" && HasFrame(grand)) return grand;
                }
            }
            return null;
        }

        // what the group draws besides its frame: texts at the width they need, icons, portraits, gauges, cursors' rows
        static UnityEngine.Rect ContentBounds(RectTransform panel, RectTransform group, RectTransform frame)
        {
            return ContentBounds(panel, group, frame, out _);
        }

        static UnityEngine.Rect ContentBounds(RectTransform panel, RectTransform group, RectTransform frame, out bool any)
        {
            any = false;
            UnityEngine.Rect bounds = default;
            bool found = false;
            void Add(UnityEngine.Rect r)
            {
                if (r.width <= 0 || r.height <= 0) return;
                bounds = found ? UnityEngine.Rect.MinMaxRect(Mathf.Min(bounds.xMin, r.xMin), Mathf.Min(bounds.yMin, r.yMin),
                                               Mathf.Max(bounds.xMax, r.xMax), Mathf.Max(bounds.yMax, r.yMax)) : r;
                found = true;
            }
            foreach (var text in group.GetComponentsInChildren<Text>(false))
            {
                if (text == null || !text.enabled || string.IsNullOrWhiteSpace(text.text) || Under(text.transform, frame)) continue;
                Add(Clipped(panel, group, text.transform, TextBounds(panel, text)));
            }
            foreach (var image in group.GetComponentsInChildren<Image>(false))
            {
                if (image == null || !image.enabled || image.sprite == null || IsFrame(image) || Under(image.transform, frame)) continue;
                var name = image.sprite.name;
                // separators, cursors and the bobbing scroll arrows (measured mid-bob they would misplace their group)
                if (name.StartsWith("UI_Common_WhiteLine", StringComparison.Ordinal) || name.StartsWith("UI_Common_ScrollArrow", StringComparison.Ordinal) ||
                    name.Contains("Cursor") || name == "UIMask") continue;
                Add(Clipped(panel, group, image.transform, PageRect(panel, image.rectTransform)));
            }
            any = found;
            return found ? bounds : PageRect(panel, group);
        }

        // what a scrolling list's mask lets show: rows scrolled out of view do not size the window
        static UnityEngine.Rect Clipped(RectTransform panel, RectTransform group, Transform node, UnityEngine.Rect r)
        {
            for (var up = node.parent; up != null && up != group.parent; up = up.parent)
            {
                if (up.GetComponent<RectMask2D>() == null && up.GetComponent<Mask>() == null) continue;
                var clip = PageRect(panel, Rect(up));
                return UnityEngine.Rect.MinMaxRect(Mathf.Max(r.xMin, clip.xMin), Mathf.Max(r.yMin, clip.yMin),
                                                   Mathf.Min(r.xMax, clip.xMax), Mathf.Min(r.yMax, clip.yMax));
            }
            return r;
        }

        static bool Under(Transform node, Transform root)
        {
            for (var up = node; up != null && root != null; up = up.parent) if (up == root) return true;
            return false;
        }

        // the text as drawn: the span its line takes, per its alignment (past its rect when it may overflow); wrapped
        // and best-fit texts keep their rect
        static UnityEngine.Rect TextBounds(RectTransform panel, Text text)
        {
            var rect = PageRect(panel, text.rectTransform);
            if (text.resizeTextForBestFit) return rect;
            float scale = text.rectTransform.lossyScale.x / Mathf.Max(1e-5f, panel.lossyScale.x);
            float need = text.preferredWidth * scale;
            if (need > rect.width && text.horizontalOverflow != HorizontalWrapMode.Overflow) return rect;
            switch (text.alignment)
            {
                case TextAnchor.UpperLeft: case TextAnchor.MiddleLeft: case TextAnchor.LowerLeft:
                    return UnityEngine.Rect.MinMaxRect(rect.xMin, rect.yMin, rect.xMin + need, rect.yMax);
                case TextAnchor.UpperRight: case TextAnchor.MiddleRight: case TextAnchor.LowerRight:
                    return UnityEngine.Rect.MinMaxRect(rect.xMax - need, rect.yMin, rect.xMax, rect.yMax);
                default:
                    return UnityEngine.Rect.MinMaxRect(rect.center.x - need / 2f, rect.yMin, rect.center.x + need / 2f, rect.yMax);
            }
        }

        static UnityEngine.Rect Grow(UnityEngine.Rect r, float by) => UnityEngine.Rect.MinMaxRect(r.xMin - by, r.yMin - by, r.xMax + by, r.yMax + by);
        static UnityEngine.Rect Union(UnityEngine.Rect a, UnityEngine.Rect b) => UnityEngine.Rect.MinMaxRect(Mathf.Min(a.xMin, b.xMin), Mathf.Min(a.yMin, b.yMin), Mathf.Max(a.xMax, b.xMax), Mathf.Max(a.yMax, b.yMax));

        // moves a node by a page-unit offset (its own parent may be scaled), with undo
        static void Shift(RectTransform panel, RectTransform node, Vector2 delta)
        {
            var parent = node.parent;
            float scale = parent == null || parent.lossyScale.x == 0 ? 1f : panel.lossyScale.x / parent.lossyScale.x;
            FreeFromLayout(node);
            Move(node, delta * scale);
            Remember(node);
        }

        static void Remember(RectTransform node)
        {
            for (int i = 0; i < kept.Count; i++)
                if (kept[i].node == node) { kept[i] = (node, node.anchoredPosition); return; }
            kept.Add((node, node.anchoredPosition));
        }

        // some pages put their name rows back every frame (FF VI's status): a placed group stays where it was put
        static readonly List<(RectTransform node, Vector2 at)> kept = new List<(RectTransform, Vector2)>();

        static void KeepPlaced()
        {
            foreach (var (node, at) in kept)
                if (node != null && (node.anchoredPosition - at).sqrMagnitude > .25f) node.anchoredPosition = at;
        }

        // a parent layout group would put a moved child back on its next rebuild
        static void FreeFromLayout(RectTransform node)
        {
            if (node.parent == null || node.parent.GetComponent<LayoutGroup>() == null) return;
            var element = node.GetComponent<LayoutElement>();
            if (element == null)
            {
                element = node.gameObject.AddComponent<LayoutElement>();
                var added = element;
                undo.Add(() => { if (added != null) UnityEngine.Object.Destroy(added); });
            }
            if (element.ignoreLayout) return;
            // keep the slot the layout gave it: ignoring the layout from here on freezes the current position
            var position = node.anchoredPosition;
            var size = node.sizeDelta;
            var keep = element;
            undo.Add(() => { if (keep != null) keep.ignoreLayout = false; });
            element.ignoreLayout = true;
            node.anchoredPosition = position;
            node.sizeDelta = size;
        }

        static void SetPageRect(RectTransform panel, RectTransform node, UnityEngine.Rect target)
        {
            var now = PageRect(panel, node);
            var parent = node.parent;
            float scale = parent == null || parent.lossyScale.x == 0 ? 1f : panel.lossyScale.x / parent.lossyScale.x;
            var offsetMin = node.offsetMin;
            var offsetMax = node.offsetMax;
            undo.Add(() => { if (node != null) { node.offsetMin = offsetMin; node.offsetMax = offsetMax; } });
            node.offsetMin = offsetMin + new Vector2(target.xMin - now.xMin, target.yMin - now.yMin) * scale;
            node.offsetMax = offsetMax + new Vector2(target.xMax - now.xMax, target.yMax - now.yMax) * scale;
            // a resize moves the anchored position too: what is kept is the node as sized here
            for (int i = 0; i < kept.Count; i++)
                if (kept[i].node == node) kept[i] = (node, node.anchoredPosition);
        }

        static void PlaceWindow(RectTransform panel, RectTransform group, UnityEngine.Rect target)
        {
            var frame = OwnFrame(group);
            var frameRect = frame != null ? PageRect(panel, frame) : PageRect(panel, group);
            var content = ContentBounds(panel, group, frame, out bool any);
            // centre the content in the SNES window: the PR's own padding stays as it was around the content
            var delta = target.center - (frame != null ? frameRect.center : content.center);
            Shift(panel, group, delta);
            content.position += delta;
            // The window takes its SNES box exactly, whatever it holds right now: sizing it to the content made windows
            // differ with the state the page opened in (and grow into their neighbours with wider menu fonts). The
            // boxes are measured to hold the content; `bo overflow` checks every font.
            var final = target;
            if (frame == null) return;
            var twins = Twins(frame);
            SetPageRect(panel, frame, final);
            foreach (var twin in twins) SetPageRect(panel, twin, final);
            stretched.Add(frame);
            FollowWindow(frame);
        }

        static void PlaceContent(RectTransform panel, RectTransform group, UnityEngine.Rect target, bool centred)
        {
            var content = ContentBounds(panel, group, null);
            Shift(panel, group, centred ? target.center - content.center
                                        : new Vector2(target.xMin - content.xMin, target.yMax - content.yMax));
        }

        static void FitContent(RectTransform panel, RectTransform group, UnityEngine.Rect target)
        {
            var frame = OwnFrame(group);
            if (frame != null)
            {
                var twins = Twins(frame);
                SetPageRect(panel, frame, target);
                foreach (var twin in twins) SetPageRect(panel, twin, target);
                stretched.Add(frame);
                FollowWindow(frame);
            }
            var inner = Grow(target, -Margin * 1.5f);
            foreach (var text in group.GetComponentsInChildren<Text>(false))
            {
                if (text == null || Under(text.transform, frame)) continue;
                FreeFromLayout(text.rectTransform);
                SetPageRect(panel, text.rectTransform, inner);
                var wrap = text.horizontalOverflow;
                undo.Add(() => { if (text != null) text.horizontalOverflow = wrap; });
                text.horizontalOverflow = HorizontalWrapMode.Wrap;
            }
        }

        // a frame behind each row, in the list's own content so it scrolls and clips with the row
        static void FrameRows(RectTransform content)
        {
            framedRows = content;
            undo.Add(() => framedRows = null);
            FrameNewRows(content, RowClip(content));
        }

        static void FrameNewRows(RectTransform content, float inset)
        {
            rowInset = inset;
            for (int i = content.childCount - 1; i >= 0; i--)
            {
                var row = Rect(content.GetChild(i));
                if (row == null || !row.gameObject.activeSelf || row.name.StartsWith("Battle Options", StringComparison.Ordinal)) continue;
                if (fittedRows.ContainsKey(row.GetInstanceID())) continue;
                Vector2 center = content.InverseTransformPoint(row.TransformPoint(row.rect.center));
                var frame = AddFrame(content, center, row.rect.size + new Vector2(16f, -6f - 2f * inset), row.name + " window", front: true);
                frame.SetSiblingIndex(row.GetSiblingIndex());
                KeepTextsInside(row, frame);
            }
            rowsAndFrames = content.childCount;
        }

        // The list whose rows are framed. More Save Files gives it more or fewer rows as its pages turn.
        static RectTransform framedRows;
        static float rowInset;
        static int rowsAndFrames;

        // The list's viewport is a little shorter than the rows it shows whole (FF V: three files, 12 px short at
        // 1080p), and the game scrolls a file just inside it: the file at the top or the bottom edge is cut by that
        // much, which the PR's thin row line hides and a window's rim doesn't (the bottom file's window lost its lower
        // rim, a tester's report 2026-12-17). Each row's window comes in by the cut at both ends, so the files the
        // viewport shows are whole windows wherever the list stands. 0: the rows fit, or the list shows part rows by design.
        static float RowClip(RectTransform content)
        {
            var viewport = Rect(content.parent);
            if (viewport == null) return 0f;
            var tops = new List<float>();
            float height = 0f;
            for (int i = 0; i < content.childCount; i++)
            {
                var row = Rect(content.GetChild(i));
                if (row == null || !row.gameObject.activeSelf || row.name.StartsWith("Battle Options", StringComparison.Ordinal)) continue;
                tops.Add(viewport.InverseTransformPoint(row.TransformPoint(new Vector3(0f, row.rect.yMax))).y);
                height = Mathf.Max(height, viewport.InverseTransformVector(row.TransformVector(new Vector3(0f, row.rect.height))).y);
            }
            if (tops.Count < 2 || height <= 0f) return 0f;
            tops.Sort();
            float pitch = tops[tops.Count - 1] - tops[tops.Count - 2];
            float room = viewport.rect.height;
            if (pitch <= 0f || room < height) return 0f;
            int shown = Mathf.RoundToInt((room - height) / pitch) + 1;
            float cut = (shown - 1) * pitch + height - room;
            bool near = cut > 0f && cut < height / 6f;
            float inset = near ? viewport.TransformVector(new Vector3(0f, cut + 2f)).y / Mathf.Max(1e-4f, content.TransformVector(Vector3.up).y) : 0f;
            PrKit.Kit.Info($"[menu] save rows: viewport {room:0.#} px, rows {height:0.#} px every {pitch:0.#}, {shown} shown, cut {cut:0.#} px: " +
                (near ? $"windows {inset:0.#} px in at each end" : "windows as the rows"));
            return inset;
        }

        // The PR prints a save file's texts against the row's edges (its only border is a thin line), so under the
        // style's thicker rim they would touch it. The row's shown texts move in, clear of the rim.
        // (Objects are keyed by instance id: each lookup of a game object gives a new interop wrapper.)
        sealed class FittedRow
        {
            public RectTransform Row, Frame;
            public Text[] Texts;
            public long Shape;
            public readonly List<(RectTransform Target, Vector2 At)> Moved = new List<(RectTransform, Vector2)>();
        }
        static readonly Dictionary<int, FittedRow> fittedRows = new Dictionary<int, FittedRow>();

        static void KeepTextsInside(RectTransform row, RectTransform frame)
        {
            int id = row.GetInstanceID();
            if (fittedRows.ContainsKey(id)) return;
            var fitted = fittedRows[id] = new FittedRow { Row = row, Frame = frame };
            undo.Add(() => fittedRows.Remove(id));
            FitTexts(fitted);
        }

        // Which texts a row shows, and which of them are blank: saving to an empty file hides its "Empty" and shows
        // the date, location, time, leader and party, which the game left where its prefab put them. Those stood
        // outside the press done for the empty file, so the File line sat on the date and the location stood above
        // the window (the Deck, FF V, 2026-12-18). A row whose shown texts change is fitted again, from where the
        // game put its texts.
        static long RowShape(FittedRow fitted)
        {
            long shape = 17;
            foreach (var text in fitted.Texts)
                shape = shape * 31 + (text == null || !text.isActiveAndEnabled ? 1 : string.IsNullOrWhiteSpace(text.text) ? 2 : 3);
            return shape;
        }

        // Every frame, before it is drawn: a list that turns its page has other files in the same rows, and a row fitted a
        // moment later would jump (the user, 2026-12-30: File 1 to File 100 and back).
        static void RefitRows()
        {
            if (framedRows != null && framedRows.childCount != rowsAndFrames)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(framedRows);
                FrameNewRows(framedRows, rowInset);
            }
            foreach (var fitted in fittedRows.Values)
            {
                if (fitted.Row == null || fitted.Frame == null) continue;
                bool shown = fitted.Row.gameObject.activeSelf;
                if (fitted.Frame.gameObject.activeSelf != shown) fitted.Frame.gameObject.SetActive(shown);
                if (!shown || !fitted.Row.gameObject.activeInHierarchy || RowShape(fitted) == fitted.Shape) continue;
                // back where the game put them (the undo list still holds each first move's starting place)
                for (int i = fitted.Moved.Count - 1; i >= 0; i--)
                    if (fitted.Moved[i].Target != null) fitted.Moved[i].Target.anchoredPosition = fitted.Moved[i].At;
                fitted.Moved.Clear();
                LayoutRebuilder.ForceRebuildLayoutImmediate(fitted.Row);   // texts that came on this frame have no size yet
                FitTexts(fitted, again: true);
            }
        }

        static void FitTexts(FittedRow fitted, bool again = false)
        {
            var row = fitted.Row;
            var frame = fitted.Frame;
            fitted.Texts = row.GetComponentsInChildren<Text>(true);
            fitted.Shape = RowShape(fitted);
            float clear = (InterfaceThemes.Active?.Frame.Thickness ?? 14) + 6f;
            var inside = frame.rect;
            var box = UnityEngine.Rect.MinMaxRect(inside.xMin + clear, inside.yMin + clear, inside.xMax - clear, inside.yMax - clear);
            // each text's drawn box in frame space, gathered by what moves it
            var lines = new Dictionary<int, (RectTransform Target, List<UnityEngine.Rect> Drawn)>();
            UnityEngine.Rect all = default;
            bool any = false;
            string topName = null, bottomName = null;
            foreach (var text in fitted.Texts)
            {
                // (an empty file's hidden details stand where the prefab left them, outside the row)
                if (text == null || !text.isActiveAndEnabled) continue;
                // a text in a layout group moves with its group (the group would put it back)
                var target = text.rectTransform;
                while (target.parent != row && target.parent != null && target.parent.GetComponent<LayoutGroup>() != null)
                    target = Rect(target.parent);
                var r = text.rectTransform.rect;
                float size = Mathf.Min(r.height, text.fontSize);
                float top = text.alignment switch
                {
                    TextAnchor.UpperLeft or TextAnchor.UpperCenter or TextAnchor.UpperRight => r.yMax,
                    TextAnchor.LowerLeft or TextAnchor.LowerCenter or TextAnchor.LowerRight => r.yMin + size,
                    _ => r.center.y + size / 2f,
                };
                // the glyphs' width from the aligned edge (a blank text: just that edge, for when it is filled)
                float width = string.IsNullOrWhiteSpace(text.text) ? 0f : Mathf.Min(text.preferredWidth, r.width);
                float left = text.alignment switch
                {
                    TextAnchor.UpperRight or TextAnchor.MiddleRight or TextAnchor.LowerRight => r.xMax - width,
                    TextAnchor.UpperCenter or TextAnchor.MiddleCenter or TextAnchor.LowerCenter => r.center.x - width / 2f,
                    _ => r.xMin,
                };
                float right = left + width;
                Vector2 low = frame.InverseTransformPoint(text.rectTransform.TransformPoint(new Vector3(left, top - size)));
                Vector2 high = frame.InverseTransformPoint(text.rectTransform.TransformPoint(new Vector3(right, top)));
                var drawn = UnityEngine.Rect.MinMaxRect(low.x, low.y, high.x, high.y);
                if (!lines.TryGetValue(target.GetInstanceID(), out var line))
                    lines[target.GetInstanceID()] = line = (target, new List<UnityEngine.Rect>());
                line.Drawn.Add(drawn);
                all = any ? Union(all, drawn) : drawn;
                any = true;
                if (drawn.yMax >= all.yMax) topName = text.name;
                if (drawn.yMin <= all.yMin) bottomName = text.name;
            }
            if (!any || box.Contains(all.min) && box.Contains(all.max)) return;
            // The texts' block keeps its arrangement and moves inside the rim; one taller (or wider) than the room
            // left there is pressed together, its lines keeping their order: rows of text never meet. Its first line stays
            // where the game has it when that is inside, so "File 5" stands at one height in a full row and an empty one.
            float head = Mathf.Min(all.yMax, box.yMax);
            float Map(float v, float from, float length, float min, float room)
            {
                float scale = length > room ? room / length : 1f;
                float start = Mathf.Clamp(from, min, min + room - length * scale);
                return start + (v - from) * scale;
            }
            // Down the row it is the lines' tops that are pressed together, so the first line is as high however many follow
            float Height(UnityEngine.Rect line)
            {
                float room = head - box.yMin, play = all.height - line.height;
                if (all.height <= room || play <= 0f) return Mathf.Clamp(all.yMin, box.yMin, head - all.height) - all.yMin;
                float down = (all.yMax - line.yMax) / play * Mathf.Max(0f, room - line.height);
                return head - down - line.yMax;
            }
            int moved = 0;
            foreach (var (target, drawn) in lines.Values)
            {
                var parent = target.parent;
                if (parent == null) continue;
                var span = drawn[0];
                foreach (var r in drawn) span = Union(span, r);
                var shift = new Vector2(
                    Map(span.center.x, all.xMin, all.width, box.xMin, box.width) - span.center.x,
                    Height(span));
                if (shift.sqrMagnitude < .25f) continue;
                fitted.Moved.Add((target, target.anchoredPosition));
                Move(target, parent.InverseTransformVector(frame.TransformVector(shift)));
                moved++;
            }
            if (again || row.GetSiblingIndex() <= 1)
                PrKit.Kit.Info($"[menu] save file texts {(again ? $"fitted again ({row.name}, its texts changed)" : "kept inside the frame")}: {moved} moved, block {all.width:0}x{all.height:0} in {box.width:0}x{box.height:0} (top {topName} {all.yMax:0}, bottom {bottomName} {all.yMin:0}, left {all.xMin:0}, right {all.xMax:0})");
        }

        static void BoxContent(RectTransform panel, RectTransform group)
        {
            var content = Grow(ContentBounds(panel, group, null), Margin);
            var parent = Rect(group.parent);
            if (parent == null) return;
            var center = (Vector2)parent.InverseTransformPoint(panel.TransformPoint(content.center));
            float scale = parent.lossyScale.x == 0 ? 1f : panel.lossyScale.x / parent.lossyScale.x;
            var box = AddFrame(parent, center - (parent.pivot - new Vector2(.5f, .5f)) * 0f, content.size * scale, group.name + " box", front: true);
            box.SetSiblingIndex(Math.Max(0, group.GetSiblingIndex()));
            // AddFrame anchors at the parent's pivot; the centre above is relative to that pivot already
        }

        // Overlays laid over a window beside it (FF VI's description "filter", a dimmer the page shows while there is no
        // text) keep the window's rectangle every frame: the page sizes some of them again when they appear, after
        // the window was widened or moved, and they would show as a dark band inside it.
        static readonly List<(RectTransform window, RectTransform overlay)> overlays = new List<(RectTransform, RectTransform)>();

        static void FollowWindow(RectTransform window)
        {
            var parent = window.parent;
            if (parent == null) return;
            for (int i = 0; i < parent.childCount; i++)
            {
                var overlay = Rect(parent.GetChild(i));
                if (overlay == null || overlay == window || overlay.GetComponent<Graphic>() == null || HasFrame(overlay)) continue;
                if (overlay.GetComponent<Text>() != null || overlay.childCount > 0) continue;
                if (!overlay.name.Equals("filter", StringComparison.OrdinalIgnoreCase) && !overlay.name.Contains("dimmer")) continue;
                bool known = false;
                foreach (var pair in overlays) if (pair.overlay == overlay) { known = true; break; }
                if (known) continue;
                var offsetMin = overlay.offsetMin;
                var offsetMax = overlay.offsetMax;
                var keep = overlay;
                var graphic = overlay.GetComponent<Graphic>();
                bool shown = graphic.enabled;
                undo.Add(() => { if (keep != null) { keep.offsetMin = offsetMin; keep.offsetMax = offsetMax; } if (graphic != null) graphic.enabled = shown; });
                overlays.Add((window, overlay));
            }
            SyncOverlays();
        }

        static void SyncOverlays()
        {
            foreach (var (window, overlay) in overlays)
            {
                if (window == null || overlay == null || overlay.parent == null) continue;
                // the SNES windows never dim: the PR's dimmer over an empty description stays off
                var graphic = overlay.GetComponent<Graphic>();
                if (graphic != null && graphic.enabled) graphic.enabled = false;
                var parent = overlay.parent;
                Vector2 min = parent.InverseTransformPoint(window.TransformPoint(new Vector3(window.rect.xMin, window.rect.yMin)));
                Vector2 max = parent.InverseTransformPoint(window.TransformPoint(new Vector3(window.rect.xMax, window.rect.yMax)));
                Vector2 nowMin = parent.InverseTransformPoint(overlay.TransformPoint(new Vector3(overlay.rect.xMin, overlay.rect.yMin)));
                Vector2 nowMax = parent.InverseTransformPoint(overlay.TransformPoint(new Vector3(overlay.rect.xMax, overlay.rect.yMax)));
                if ((min - nowMin).sqrMagnitude < .25f && (max - nowMax).sqrMagnitude < .25f) continue;
                overlay.offsetMin += min - nowMin;
                overlay.offsetMax += max - nowMax;
            }
        }

        // overlays drawn at the window's size beside it (the description's dimmer)
        static List<RectTransform> Twins(RectTransform node)
        {
            var twins = new List<RectTransform>();
            var parent = node.parent;
            if (parent == null) return twins;
            Vector3 center = parent.InverseTransformPoint(node.TransformPoint(node.rect.center));
            for (int i = 0; i < parent.childCount; i++)
            {
                var twin = Rect(parent.GetChild(i));
                if (twin == null || twin == node || twin.GetComponent<Image>() == null) continue;
                if ((twin.rect.size - node.rect.size).sqrMagnitude < 9f &&
                    (parent.InverseTransformPoint(twin.TransformPoint(twin.rect.center)) - center).sqrMagnitude < 9f)
                    twins.Add(twin);
            }
            return twins;
        }

        // bo overflow: every visible text of the open menu inside the smallest frame around its centre; texts that
        // spill out of that frame are listed. A test checks "overflow 0".
        internal static string OverflowReport()
        {
            var root = CampRoot();
            if (root == null) return "overflow: no main menu open";
            var canvas = root.GetComponentInParent<Canvas>()?.rootCanvas;
            var space = canvas != null ? canvas.transform.TryCast<RectTransform>() : root.transform.TryCast<RectTransform>();
            var frames = new List<Rect>();
            var owners = new List<string>();
            foreach (var image in root.GetComponentsInChildren<Image>(false))
                if (image != null && image.enabled && IsFrame(image) && Visible(image.transform))
                {
                    frames.Add(PageRect(space, image.rectTransform));
                    owners.Add(image.transform.parent != null ? image.transform.parent.name : image.name);
                }
            // windows that cut into each other (a tab over its page's corner is meant to)
            var overlaps = new List<string>();
            bool Holds(Rect a, Rect b) => a.xMin <= b.xMin + 1 && a.yMin <= b.yMin + 1 && a.xMax >= b.xMax - 1 && a.yMax >= b.yMax - 1;
            for (int i = 0; i < frames.Count; i++)
                for (int j = i + 1; j < frames.Count; j++)
                {
                    Rect a = frames[i], b = frames[j];
                    float w = Mathf.Min(a.xMax, b.xMax) - Mathf.Max(a.xMin, b.xMin), h = Mathf.Min(a.yMax, b.yMax) - Mathf.Max(a.yMin, b.yMin);
                    if (w <= 6 || h <= 6 || Holds(a, b) || Holds(b, a)) continue;
                    if (owners[i].Contains(" tab") || owners[j].Contains(" tab") || owners[i].Contains("title") || owners[j].Contains("title")) continue;
                    string pair = $"{owners[i]} x {owners[j]}";
                    if (!overlaps.Contains(pair)) overlaps.Add(pair);
                }
            int checkedTexts = 0, loose = 0;
            var spills = new List<string>();
            foreach (var text in root.GetComponentsInChildren<Text>(false))
            {
                if (text == null || !text.enabled || string.IsNullOrWhiteSpace(text.text) || !Visible(text.transform)) continue;
                var bounds = TextBounds(space, text);
                var center = bounds.center;
                UnityEngine.Rect? best = null;
                foreach (var f in frames)
                    if (f.Contains(center) && (best == null || f.width * f.height < best.Value.width * best.Value.height)) best = f;
                if (best == null) { loose++; continue; }
                checkedTexts++;
                var inner = Grow(best.Value, -2f);
                // a line's own rect is often taller than its glyphs: only the horizontal spill and the centre count
                if (bounds.xMin < inner.xMin || bounds.xMax > inner.xMax)
                    spills.Add($"'{text.text.Replace("\n", " ")}' {bounds.xMin:0}..{bounds.xMax:0} in {inner.xMin:0}..{inner.xMax:0}");
            }
            return $"overflow {spills.Count} of {checkedTexts} framed texts ({loose} outside frames); overlap {overlaps.Count}" +
                   (overlaps.Count > 0 ? " (" + string.Join("; ", overlaps.GetRange(0, Math.Min(6, overlaps.Count))) + ")" : "") +
                   (spills.Count > 0 ? ": " + string.Join("; ", spills.GetRange(0, Math.Min(8, spills.Count))) : "");
        }

        static bool Visible(Transform node)
        {
            for (var up = node; up != null; up = up.parent)
            {
                var group = up.GetComponent<CanvasGroup>();
                if (group != null && group.alpha <= .01f) return false;
            }
            return true;
        }
    }
}
