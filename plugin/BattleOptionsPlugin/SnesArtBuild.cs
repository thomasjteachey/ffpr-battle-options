using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BattleOptions
{
    // The SNES art, drawn from the player's own FF6 SNES ROM (US 1.0 or 1.1, with or without a copier header)
    // into an ArtSwap folder: PNGs + art.json (the kit's PrKit/ArtSwap.cs format). No game code here (offline
    // checks compile it: plugin/SnesArt.Tests). What is drawn from where is snes_art.json (beside this file), made on the dev PC by
    // tools/snes_art.py (numbers only: ROM offsets, palette and pose numbers, the PR's frame names and addresses),
    // embedded in the DLL. tools/snes_art.py `art` is the Python twin: both hash their images the same way
    // (Fingerprint), and the data file holds the hash of the vanilla ROM's art, so a ROM that draws anything
    // differently (another game, a hacked ROM) is refused instead of showing wrong art.
    //   characters (battle frames, one 32x32 PNG each; field atlases, one PNG per group): an SNES sheet of 4bpp
    //     tiles, a 16-colour palette, each PR frame an SNES pose (tiles table) placed bottom-centre in the frame;
    //   portraits: 5x5 tiles (PortraitTiles), 40x40;
    //   monsters: the ROM's monster graphics (entries D2/7000, tiles E9/7000, palettes D2/7820, stencils D2/A820),
    //     cropped to the opaque box (the PR's image is that box redrawn).
    static class SnesArtBuild
    {
        internal const string BattleAddress = "Assets/GameAssets/Serial/Res/Chara/Battle/{0}/{1}";
        internal const string FaceAddress = "Assets/GameAssets/Serial/Res/Chara/Face/{0}/Default_00";
        const int MonInfo = 0x127000, MonPal = 0x127820, MonGfx = 0x297000, MonComp8 = 0x12A820, MonComp16 = 0x12A822;
        // Poison, Zombie and Berserk: C1/2F0B writes a pair of colours from C2/E3AE (4 bytes a status, in this
        // order) into a body's palette slots 6 and 7, the skin's light and dark shades.
        internal const string SkinFile = "skin.json";
        const int StatusSkin = 0x2E3AE, SkinLight = 6, SkinDark = 7;
        static readonly string[] StatusSkinGroups = { "poison", "zombie", "bersak" };   // the PR's skin_color groups
        static readonly int[][] PortraitTiles =
        {
            new[] { 0, 1, 2, 3, 8 }, new[] { 16, 17, 18, 19, 9 }, new[] { 4, 5, 6, 7, 10 },
            new[] { 20, 21, 22, 23, 11 }, new[] { 13, 14, 15, 24, 12 },
        };

        internal sealed class Image
        {
            public int W, H;
            public byte[] Rgba;   // top-down
        }

        internal sealed class Result
        {
            public int Battle, Field, Faces, Monsters, Backgrounds, Pngs;
            public string Fingerprint;
        }

        // The images the data file asks for, in the fingerprint's order: battle (group, frame), field (group, frame),
        // faces, monsters. Keys: "battle/GROUP/frame", "field/GROUP/frame", "face/GROUP", "monster/<address>".
        internal static List<(string Key, Image Image)> Draw(byte[] rom, JsonElement data)
        {
            var poses = data.GetProperty("poses");
            var specs = data.GetProperty("specs");
            var outList = new List<(string, Image)>();
            foreach (var kind in new[] { "battle", "field" })
            {
                foreach (var g in Sorted(data.GetProperty(kind)))
                {
                    var e = g.Value;
                    var sheet = e.GetProperty("sheet");
                    var tiles = Tiles4(rom, sheet[0].GetInt32(), sheet[1].GetInt32());
                    var pal = Palette(rom, e.GetProperty("pal").GetInt32(), 16);
                    bool objects = e.TryGetProperty("objects", out var ob) && ob.ValueKind == JsonValueKind.True;
                    var idx = new Dictionary<string, (byte[] Px, int W, int H)>(StringComparer.Ordinal);
                    foreach (var f in Sorted(e.GetProperty("frames")))
                    {
                        int w = f.Value[1].GetInt32(), h = f.Value[2].GetInt32();
                        var spec = specs[f.Value[0].GetInt32()];
                        // A walker's pose its sheet holds only part of is not drawn, and the frame stays the PR's
                        // like one with no SNES pose. The townsfolk's sheets end before the tiles of raised hands,
                        // a bowed head or closed eyes: Narshe's old man bowed as a pair of feet.
                        if (!objects && !Whole(tiles, spec, poses)) continue;
                        idx[f.Name] = (Frame(tiles, spec, poses, w, h), w, h);
                    }
                    if (objects) ObjectFrames(idx);
                    var names = new List<string>(idx.Keys);
                    names.Sort(StringComparer.Ordinal);
                    foreach (var n in names)
                    {
                        var (px, w, h) = idx[n];
                        if (!Drawn(px)) continue;
                        outList.Add(($"{kind}/{g.Name}/{n}", Rgba(px, w, h, pal)));
                    }
                }
            }
            foreach (var g in Sorted(data.GetProperty("faces")))
                outList.Add(($"face/{g.Name}", Portrait(rom, g.Value.GetProperty("gfx").GetInt32(), g.Value.GetProperty("pal").GetInt32())));
            foreach (var m in data.GetProperty("monsters").EnumerateArray())
            {
                var img = Monster(rom, m.GetProperty("m").GetInt32());
                if (img != null) outList.Add(($"monster/{m.GetProperty("address").GetString()}", img));
            }
            // Background images are part of the existing ROM fingerprint.
            if (data.TryGetProperty("backgrounds", out var bgs))
                foreach (var b in bgs.EnumerateArray())
                    outList.Add(($"background/{b.GetProperty("address").GetString()}", Background(rom, b.GetProperty("b").GetInt32())));
            return outList;
        }

        // sha256 over each image's key, size and pixels, in Draw's order (tools/snes_art.py fingerprint())
        internal static string Fingerprint(List<(string Key, Image Image)> images)
        {
            using var sha = SHA256.Create();
            foreach (var (key, img) in images)
            {
                var head = Encoding.UTF8.GetBytes($"{key}\n{img.W}x{img.H}\n");
                sha.TransformBlock(head, 0, head.Length, null, 0);
                sha.TransformBlock(img.Rgba, 0, img.Rgba.Length, null, 0);
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            return Convert.ToHexString(sha.Hash).ToLowerInvariant();
        }

        // Draw everything and write folder/art.json + PNGs. Returns the counts; throws on a ROM whose art isn't
        // vanilla's (the fingerprint) unless `anyRom`.
        internal static Result Build(byte[] rom, JsonElement data, string folder, bool anyRom = false)
        {
            var images = Draw(rom, data);
            var res = new Result { Fingerprint = Fingerprint(images) };
            var want = data.TryGetProperty("fingerprint", out var fp) ? fp.GetString() : null;
            if (!anyRom && want != null && want != res.Fingerprint)
                throw new InvalidDataException("this ROM's art isn't the original FF6/FF3 US ROM's (a hacked or other ROM?)");
            Directory.CreateDirectory(folder);
            foreach (var old in Directory.GetFiles(folder, "*.png")) File.Delete(old);
            var byKey = new Dictionary<string, Image>(StringComparer.Ordinal);
            foreach (var (k, img) in images) byKey[k] = img;

            var sprites = new SortedDictionary<string, object>(StringComparer.Ordinal);
            var atlases = new SortedDictionary<string, object>(StringComparer.Ordinal);
            foreach (var g in Sorted(data.GetProperty("battle")))
                foreach (var f in Sorted(g.Value.GetProperty("frames")))
                {
                    if (!byKey.TryGetValue($"battle/{g.Name}/{f.Name}", out var img)) continue;
                    var png = $"b_{g.Name}_{f.Name}.png".ToLowerInvariant();
                    WritePng(Path.Combine(folder, png), img);
                    res.Pngs++;
                    sprites[string.Format(BattleAddress, g.Name, f.Name)] = Entry(png, 0, 0, img.W, img.H, 0.5, 0, true);
                    res.Battle++;
                }
            foreach (var g in Sorted(data.GetProperty("field")))
            {
                var frames = new List<(string Name, Image Img)>();
                foreach (var f in Sorted(g.Value.GetProperty("frames")))
                    if (byKey.TryGetValue($"field/{g.Name}/{f.Name}", out var img)) frames.Add((f.Name, img));
                if (frames.Count == 0) continue;
                const int cell = 32, cols = 8;
                int rows = (frames.Count + cols - 1) / cols;
                var sheet = new Image { W = cols * cell, H = rows * cell };
                sheet.Rgba = new byte[sheet.W * sheet.H * 4];
                var entries = new SortedDictionary<string, object>(StringComparer.Ordinal);
                var pivots = g.Value.GetProperty("pivots");
                var png = $"f_{g.Name}.png".ToLowerInvariant();
                for (int i = 0; i < frames.Count; i++)
                {
                    var (name, img) = frames[i];
                    int x = (i % cols) * cell, y = (i / cols) * cell;
                    for (int r = 0; r < img.H; r++)
                        Buffer.BlockCopy(img.Rgba, r * img.W * 4, sheet.Rgba, ((y + r) * sheet.W + x) * 4, img.W * 4);
                    var pv = pivots.GetProperty(name);
                    entries[name] = Entry(png, x, y, img.W, img.H, pv[0].GetDouble(), pv[1].GetDouble());
                    res.Field++;
                }
                // A pose the SNES sheet lacks (townsfolk's sheets end before a bowed head, raised hands, closed
                // eyes) shows the SNES standing frame facing the same way, not the remaster's sprite: Gestahl looked
                // down in his throne room and turned into the remaster's Gestahl (2026-12-04). Lying and riding
                // poses keep the remaster's (a standing body there would be wrong). Same images, so the
                // fingerprint is unchanged: only art.json names more frames.
                foreach (var f in Sorted(g.Value.GetProperty("frames")))
                    if (!entries.ContainsKey(f.Name) && StandIn(f.Name) is string stand
                        && entries.TryGetValue(stand, out var standEntry))
                        entries[f.Name] = standEntry;
                WritePng(Path.Combine(folder, png), sheet);
                res.Pngs++;
                atlases[g.Name] = entries;
            }
            foreach (var g in Sorted(data.GetProperty("faces")))
            {
                if (!byKey.TryGetValue($"face/{g.Name}", out var img)) continue;
                var png = $"p_{g.Name}.png".ToLowerInvariant();
                WritePng(Path.Combine(folder, png), img);
                res.Pngs++;
                sprites[string.Format(FaceAddress, g.Name)] = Entry(png, 0, 0, img.W, img.H, 0.5, 0.5, true);
                res.Faces++;
            }
            foreach (var m in data.GetProperty("monsters").EnumerateArray())
            {
                var address = m.GetProperty("address").GetString();
                if (!byKey.TryGetValue($"monster/{address}", out var img)) continue;
                var png = $"m_{address.Substring(address.LastIndexOf('/') + 1)}.png".ToLowerInvariant();
                WritePng(Path.Combine(folder, png), img);
                res.Pngs++;
                var pv = m.GetProperty("pivot");
                sprites[address] = Entry(png, 0, 0, img.W, img.H, pv[0].GetDouble(), pv[1].GetDouble(), true);
                res.Monsters++;
            }
            // Keep the complete SNES picture as a separate asset. The older Background() output is
            // still part of the ROM fingerprint, but it discards the top 30 lines to fill PR's frame.
            if (data.TryGetProperty("backgrounds", out var backgrounds))
                foreach (var b in backgrounds.EnumerateArray())
                {
                    int id = b.GetProperty("b").GetInt32();
                    var name = b.GetProperty("address").GetString();
                    name = name.Substring(name.LastIndexOf('/') + 1);
                    var png = $"g_{name}.png".ToLowerInvariant();
                    WritePng(Path.Combine(folder, png), StageBackground(BackgroundNative(rom, id)));
                    res.Backgrounds++;
                    res.Pngs++;
                }
            var art = new SortedDictionary<string, object>(StringComparer.Ordinal) { ["sprites"] = sprites, ["atlases"] = atlases };
            File.WriteAllText(Path.Combine(folder, "art.json"), JsonSerializer.Serialize(art));
            File.WriteAllText(Path.Combine(folder, SkinFile), JsonSerializer.Serialize(Skin(rom, data)));
            return res;
        }

        // skin.json: each battle group's two skin shades and each status's two colours, as "rrggbb" the way the PNGs
        // draw them. The PR recolours a body with a shader that swaps listed colours (SnesSkin.cs).
        internal static SortedDictionary<string, object> Skin(byte[] rom, JsonElement data)
        {
            var groups = new SortedDictionary<string, string[]>(StringComparer.Ordinal);
            foreach (var g in Sorted(data.GetProperty("battle")))
            {
                var pal = Palette(rom, g.Value.GetProperty("pal").GetInt32(), 16);
                groups[g.Name] = new[] { Hex(pal[SkinLight]), Hex(pal[SkinDark]) };
            }
            var status = new SortedDictionary<string, string[]>(StringComparer.Ordinal);
            var pairs = Palette(rom, StatusSkin, 2 * StatusSkinGroups.Length);
            for (int i = 0; i < StatusSkinGroups.Length; i++)
                status[StatusSkinGroups[i]] = new[] { Hex(pairs[2 * i]), Hex(pairs[2 * i + 1]) };
            return new SortedDictionary<string, object>(StringComparer.Ordinal) { ["groups"] = groups, ["status"] = status };
        }

        static string Hex(byte[] rgb) => $"{rgb[0]:x2}{rgb[1]:x2}{rgb[2]:x2}";

        // preload: a sprite address (battle frame, portrait, monster) goes into the game's completeAssetDic when the layer
        // comes on: the battle reads them from that cache without asking CheckCompleteAsset (2026-11-29, headless: no
        // battle frame was served otherwise). Atlas frames are answered live (SpriteAtlas.GetSprite).
        static object Entry(string png, int x, int y, int w, int h, double px, double py, bool preload = false)
        {
            var e = new SortedDictionary<string, object>(StringComparer.Ordinal)
            {
                ["png"] = png, ["rect"] = new[] { x, y, w, h }, ["pivot"] = new[] { px, py },
            };
            if (preload) e["preload"] = true;
            return e;
        }

        static List<JsonProperty> Sorted(JsonElement obj)
        {
            var l = new List<JsonProperty>(obj.EnumerateObject());
            l.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            return l;
        }

        // --- SNES graphics ---------------------------------------------------------------------------------

        internal static byte[] Rgb(int word)
        {
            int r = word & 31, g = (word >> 5) & 31, b = (word >> 10) & 31;
            return new[] { (byte)(r << 3 | r >> 2), (byte)(g << 3 | g >> 2), (byte)(b << 3 | b >> 2) };
        }

        static byte[][] Palette(byte[] rom, int at, int n)
        {
            var p = new byte[n][];
            for (int k = 0; k < n; k++) p[k] = Rgb(rom[at + 2 * k] | rom[at + 2 * k + 1] << 8);
            return p;
        }

        // 4bpp tiles: [tile][y*8+x] palette indexes
        static byte[][] Tiles4(byte[] rom, int at, int size)
        {
            int n = size / 32;
            var t = new byte[n][];
            for (int i = 0; i < n; i++) t[i] = Tile(rom, at + 32 * i, false);
            return t;
        }

        static byte[] Tile(byte[] rom, int at, bool bpp3)
        {
            var px = new byte[64];
            for (int r = 0; r < 8; r++)
            {
                int p0 = rom[at + 2 * r], p1 = rom[at + 2 * r + 1];
                int p2 = bpp3 ? rom[at + 16 + r] : rom[at + 16 + 2 * r];
                int p3 = bpp3 ? 0 : rom[at + 17 + 2 * r];
                for (int x = 0; x < 8; x++)
                {
                    int s = 7 - x;
                    px[r * 8 + x] = (byte)(((p0 >> s) & 1) | ((p1 >> s) & 1) << 1 | ((p2 >> s) & 1) << 2 | ((p3 >> s) & 1) << 3);
                }
            }
            return px;
        }

        // tools/snes_art.py frame(): the pose (spec "pose" in poses: tiles, w tiles across), mirrored, raised by dy,
        // bottom-centred in a w x h frame; "shadow" [x0, x1]: a line of index 1 on a 32x32 frame's bottom row
        static byte[] Frame(byte[][] tiles, JsonElement spec, JsonElement poses, int w, int h)
        {
            var pose = poses.GetProperty(spec.GetProperty("pose").GetInt32().ToString());
            int tw = pose.TryGetProperty("w", out var pw) ? pw.GetInt32() : 2;
            var ids = new List<int>();
            foreach (var t in pose.GetProperty("tiles").EnumerateArray()) ids.Add(t.GetInt32());
            int th = ids.Count / tw, pwid = tw * 8, phei = th * 8;
            var p = new byte[pwid * phei];
            for (int k = 0; k < th * tw; k++)
            {
                int t = ids[k];
                if (t >= tiles.Length) continue;
                int tx = k % tw, ty = k / tw;
                for (int y = 0; y < 8; y++)
                    for (int x = 0; x < 8; x++) p[(ty * 8 + y) * pwid + tx * 8 + x] = tiles[t][y * 8 + x];
            }
            bool mirror = spec.TryGetProperty("mirror", out var mi) && mi.ValueKind == JsonValueKind.True;
            int dy = spec.TryGetProperty("dy", out var d) ? d.GetInt32() : 0;
            // "mirror_bottom" n: the pose's lowest n rows mirrored. A walk's second stride is its first one
            // mirrored below the head (16 of 24 rows): the SNES gives both strides the same feet.
            int mirrorBottom = spec.TryGetProperty("mirror_bottom", out var mb) ? mb.GetInt32() : 0;
            var outPx = new byte[w * h];
            int x0 = FloorDiv(w - pwid, 2), y0 = h - phei - dy;
            for (int y = 0; y < phei; y++)
                for (int x = 0; x < pwid; x++)
                {
                    bool flip = mirror ^ (mirrorBottom > 0 && y >= phei - mirrorBottom);
                    byte v = p[y * pwid + (flip ? pwid - 1 - x : x)];
                    int oy = y0 + y, ox = x0 + x;
                    if (v != 0 && oy >= 0 && oy < h && ox >= 0 && ox < w) outPx[oy * w + ox] = v;
                }
            if (spec.TryGetProperty("shadow", out var sh) && sh.ValueKind == JsonValueKind.Array && w == 32 && h == 32)
                for (int x = sh[0].GetInt32(); x < sh[1].GetInt32(); x++)
                    if (outPx[(h - 1) * w + x] == 0) outPx[(h - 1) * w + x] = 1;
            return outPx;
        }

        // every tile of the frame's pose is in the sheet (tools/snes_art.py whole())
        static bool Whole(byte[][] tiles, JsonElement spec, JsonElement poses)
        {
            var pose = poses.GetProperty(spec.GetProperty("pose").GetInt32().ToString());
            foreach (var t in pose.GetProperty("tiles").EnumerateArray())
                if (t.GetInt32() >= tiles.Length) return false;
            return true;
        }

        // the standing frame a field pose falls back to when the sheet lacks it (Build), or null to keep the remaster's
        internal static string StandIn(string frame)
        {
            switch (frame)
            {
                case "LookDownB_00": case "HandUpB_00": case "HandUpB_01": case "HandsUpB_00":
                    return "WalkB_01";   // SNES pose 3: standing, back to the camera
                case "LookDownL_00": case "LookDownL_01": case "CloseEyesL_00":
                    return "WalkL_02";   // pose 6: standing, facing left
                case "CloseEyesR_00": case "DamageR_00": case "IdleR_00": case "ReadyR_00": case "WinR_00":
                case "LeftAttackR_00": case "RightAttackR_00": case "SurpriseR_00":
                    return "WalkR_02";   // pose 6 mirrored: standing, facing right
                case "LookDown_00": case "LookLeft_00": case "HandUp_00": case "HandUp_01": case "HandsUp_00":
                case "Surprise_00": case "CloseEyes_00": case "Laugh_00": case "Laugh_01": case "Wink_00":
                case "Win_00": case "Ready_00": case "LeftAttack_00": case "RightAttack_00": case "Angry_00":
                case "FingerUp_00": case "FingerUp_01": case "SkillReady_00": case "SkillReady_01": case "Idle_00":
                case "Damage_00": case "Cry_00":
                    return "Default_00";   // pose 0: standing, facing the camera
                default:
                    return null;   // Fall, Down, Dying, Ride, Float, Tent, Wind, the Red set: the remaster's
            }
        }

        static int FloorDiv(int a, int b) => (int)Math.Floor(a / (double)b);

        // an object sheet (a thing per facing, not a walker): each facing's frames all show its fullest one
        static void ObjectFrames(Dictionary<string, (byte[] Px, int W, int H)> idx)
        {
            foreach (var facing in new[] { "Default", "WalkB", "WalkL", "WalkR" })
            {
                var names = new List<string>();
                foreach (var n in idx.Keys) if (n.StartsWith(facing + "_", StringComparison.Ordinal)) names.Add(n);
                if (names.Count == 0) continue;
                names.Sort(StringComparer.Ordinal);
                string best = null;
                int most = -1;
                foreach (var n in names)
                {
                    int c = 0;
                    foreach (var v in idx[n].Px) if (v != 0) c++;
                    if (c > most) { most = c; best = n; }
                }
                foreach (var n in names) idx[n] = idx[best];
            }
        }

        static bool Drawn(byte[] px)
        {
            foreach (var v in px) if (v != 0) return true;
            return false;
        }

        static Image Rgba(byte[] px, int w, int h, byte[][] pal)
        {
            var o = new byte[w * h * 4];
            for (int i = 0; i < px.Length; i++)
            {
                int v = px[i];
                if (v == 0) continue;
                o[4 * i] = pal[v][0]; o[4 * i + 1] = pal[v][1]; o[4 * i + 2] = pal[v][2]; o[4 * i + 3] = 255;
            }
            return new Image { W = w, H = h, Rgba = o };
        }

        static Image Portrait(byte[] rom, int gfx, int palAt)
        {
            var tiles = Tiles4(rom, gfx, 0x320);
            var px = new byte[40 * 40];
            for (int ty = 0; ty < 5; ty++)
                for (int tx = 0; tx < 5; tx++)
                {
                    var t = tiles[PortraitTiles[ty][tx]];
                    for (int y = 0; y < 8; y++)
                        for (int x = 0; x < 8; x++) px[(ty * 8 + y) * 40 + tx * 8 + x] = t[y * 8 + x];
                }
            return Rgba(px, 40, 40, Palette(rom, palAt, 16));
        }

        // tools/snes_sprites.py Sprites.sprite + cropped
        static Image Monster(byte[] rom, int i)
        {
            int comp8 = 0x120000 + (rom[MonComp8] | rom[MonComp8 + 1] << 8);
            int comp16 = 0x120000 + (rom[MonComp16] | rom[MonComp16 + 1] << 8);
            int e = MonInfo + 5 * i;
            int ptr = rom[e] | rom[e + 1] << 8;
            bool big = (rom[e + 2] & 0x80) != 0;
            int palIndex = (rom[e + 2] & 3) << 8 | rom[e + 3];
            int sk = rom[e + 4];
            bool bpp3 = (ptr & 0x8000) != 0;
            int tsize = bpp3 ? 24 : 32;
            int bas = MonGfx + (ptr & 0x7FFF) * 8;
            int width = big ? 16 : 8;
            var rows = new int[width];
            for (int y = 0; y < width; y++)
                rows[y] = big ? rom[comp16 + 32 * sk + 2 * y] << 8 | rom[comp16 + 32 * sk + 2 * y + 1] : rom[comp8 + 8 * sk + y];
            int side = width * 8;
            var px = new byte[side * side];
            int t = 0;
            for (int ty = 0; ty < width; ty++)
                for (int tx = 0; tx < width; tx++)
                {
                    if ((rows[ty] & (1 << (width - 1 - tx))) == 0) continue;
                    var tile = Tile(rom, bas + tsize * t, bpp3);
                    t++;
                    for (int y = 0; y < 8; y++)
                        for (int x = 0; x < 8; x++) px[(ty * 8 + y) * side + tx * 8 + x] = tile[y * 8 + x];
                }
            int x0 = side, y0 = side, x1 = -1, y1 = -1;
            for (int y = 0; y < side; y++)
                for (int x = 0; x < side; x++)
                    if (px[y * side + x] != 0) { x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y); }
            if (x1 < 0) return null;
            int w = x1 - x0 + 1, h = y1 - y0 + 1;
            var crop = new byte[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++) crop[y * w + x] = px[(y0 + y) * side + x0 + x];
            return Rgba(crop, w, h, Palette(rom, MonPal + 16 * palIndex, bpp3 ? 8 : 16));
        }

        // --- battle backgrounds (tools/snes_art.py background(): the twin) ----------------------------------------
        // The table (6 bytes an entry at 0x270000: graphics sets x3, layouts x2, palette & 0x7F), graphics pointers at
        // 0x271650 (3 bytes, set & 0x7F; LZSS in banks E7+, raw below: 8 KB with bit 7, else 4 KB), layout offsets at
        // 0x271848 (2 bytes from 0x270000, LZSS -> a 32x32 tilemap), palettes at 0x270150 (48 colours). VRAM as the battle
        // loads it: set 1 at chars 0-127 (an 8 KB set: 0-255), set 2 at 128-255, set 3 at 896-1023; tile palettes 5-7 are
        // the 48 colours' rows. The top 152 lines are the picture (the menu covers the rest); the PR's sprite is 512x256
        // (pivot centre, 1 px a unit): the SNES picture at 2x, lines 30-151, its bottom at the PR painting's bottom (y 244).
        const int BgTable = 0x270000, BgGfx = 0x271650, BgLayouts = 0x271848, BgPals = 0x270150, BgTop = 30;
        internal const int BgLines = 152;

        static byte[] BgSet(byte[] rom, int i, int size)
        {
            var d = new byte[size];
            if (i == 0xFF) return d;
            int ptr = rom[BgGfx + 3 * (i & 0x7F)] | rom[BgGfx + 3 * (i & 0x7F) + 1] << 8 | rom[BgGfx + 3 * (i & 0x7F) + 2] << 16;
            int p = ptr - 0xC00000;
            if (ptr >= 0xE70000)
            {
                var src = SnesMapBuild.Lzss(rom, p);
                Array.Copy(src, d, Math.Min(src.Length, size));
            }
            else Array.Copy(rom, p, d, 0, Math.Min(size, (i & 0x80) != 0 ? 0x2000 : 0x1000));
            return d;
        }

        // All 152 rows of the SNES battle picture, before PR-specific framing.
        internal static Image BackgroundNative(byte[] rom, int b)
        {
            int e = BgTable + 6 * b;
            var low = BgSet(rom, rom[e], 0x2000);
            // 0xFF means no first set, but the second set still occupies chars 128-255.
            // BG 09 (Narshe) uses exactly this layout; skipping it made most of the scene black.
            if (rom[e + 1] != 0xFF && (rom[e] == 0xFF || (rom[e] & 0x80) == 0))
                Array.Copy(BgSet(rom, rom[e + 1], 0x1000), 0, low, 0x1000, 0x1000);
            var top = BgSet(rom, rom[e + 2], 0x1000);
            int la = BgTable + (rom[BgLayouts + 2 * rom[e + 3]] | rom[BgLayouts + 2 * rom[e + 3] + 1] << 8);
            var lay = new byte[2048];
            var raw = SnesMapBuild.Lzss(rom, la);
            Array.Copy(raw, lay, Math.Min(raw.Length, 2048));
            int pa = BgPals + 0x60 * (rom[e + 5] & 0x7F);
            var pal = new byte[48 * 4];
            for (int i = 0; i < 48; i++)
            {
                int c = rom[pa + 2 * i] | rom[pa + 2 * i + 1] << 8;
                pal[4 * i] = (byte)((c & 31) << 3); pal[4 * i + 1] = (byte)((c >> 5 & 31) << 3); pal[4 * i + 2] = (byte)((c >> 10 & 31) << 3); pal[4 * i + 3] = 255;
            }
            var snes = new byte[256 * BgLines * 4];
            for (int i = 3; i < snes.Length; i += 4) snes[i] = 255;   // black
            for (int t = 0; t < 32 * ((BgLines + 7) / 8); t++)
            {
                int w = lay[2 * t] | lay[2 * t + 1] << 8, ch = w & 0x3FF;
                byte[] src; int o;
                if (ch >> 8 == 0) { src = low; o = 32 * ch; }
                else if (ch >> 7 == 7) { src = top; o = 32 * (ch & 0x7F); }
                else continue;
                int pb = (((w >> 10 & 7) - 5) % 3 + 3) % 3 * 16;
                for (int y = 0; y < 8; y++)
                {
                    int Y = (t / 32) * 8 + y;
                    if (Y >= BgLines) break;
                    int yy = (w & 0x8000) != 0 ? 7 - y : y;
                    int p0 = src[o + 2 * yy], p1 = src[o + 2 * yy + 1], p2 = src[o + 16 + 2 * yy], p3 = src[o + 17 + 2 * yy];
                    for (int x = 0; x < 8; x++)
                    {
                        int sh = (w & 0x4000) != 0 ? x : 7 - x;
                        int c = (p0 >> sh & 1) | (p1 >> sh & 1) << 1 | (p2 >> sh & 1) << 2 | (p3 >> sh & 1) << 3;
                        if (c == 0) continue;
                        Buffer.BlockCopy(pal, (pb + c) * 4, snes, (Y * 256 + (t % 32) * 8 + x) * 4, 4);
                    }
                }
            }
            return new Image { W = 256, H = BgLines, Rgba = snes };
        }

        // Keep the complete native picture in a centered 288px strip. The renderer
        // draws the cached image as supplied.
        // Black margins in this cached image preserve the ROM builder's output format.
        internal const int BackgroundWidth = 512, BackgroundHeight = 256;
        internal const int StageWidth = 288, StageTop = 20;
        // The battle shows the picture's line r on screen line r - 1 (matched against an emulator capture).
        internal const int ScreenLineOffset = 1;

        internal static Image StageBackground(Image native)
        {
            const int w = BackgroundWidth, h = BackgroundHeight;
            int fittedW = StageWidth;
            int fittedH = (int)Math.Round(native.H * (double)fittedW / native.W);
            int x0 = (w - fittedW) / 2, y0 = StageTop;
            var img = new Image { W = w, H = h, Rgba = new byte[w * h * 4] };
            for (int p = 3; p < img.Rgba.Length; p += 4) img.Rgba[p] = 255;
            for (int y = 0; y < fittedH; y++)
            {
                int sy = Math.Min(native.H - 1, (int)((y + 0.5) * native.H / fittedH));
                for (int x = 0; x < fittedW; x++)
                {
                    int sx = Math.Min(native.W - 1, (int)((x + 0.5) * native.W / fittedW));
                    Buffer.BlockCopy(native.Rgba, (sy * native.W + sx) * 4,
                        img.Rgba, ((y + y0) * w + x + x0) * 4, 4);
                }
            }
            return img;
        }

        // Unity's pixel arrays run from bottom to top. Remove the stage margins
        // before the background shader scrolls and wraps the whole render target.
        internal static T[] ExpandScrollingBackground<T>(T[] staged, int width, int height)
        {
            const int left = (BackgroundWidth - StageWidth) / 2;
            const int stageHeight = (BgLines * StageWidth + 128) / 256;
            const int stageBottom = BackgroundHeight - StageTop - stageHeight;
            int fittedHeight = (BgLines * width + 128) / 256;
            int bottom = (height - fittedHeight) / 2;
            var pixels = new T[width * height];
            for (int y = 0; y < height; y++)
            {
                // Reflect the cloud rows into the overscan above and below the visible sky.
                int row = y - bottom;
                if (row < 0) row = -row - 1;
                row %= 2 * fittedHeight;
                if (row >= fittedHeight) row = 2 * fittedHeight - row - 1;
                int sy = stageBottom + (2 * row + 1) * stageHeight / (2 * fittedHeight);
                for (int x = 0; x < width; x++)
                    pixels[y * width + x] = staged[sy * BackgroundWidth + left + (2 * x + 1) * StageWidth / (2 * width)];
            }
            return pixels;
        }

        // Legacy cropped preview retained for the ROM fingerprint in snes_art.json.
        internal static Image Background(byte[] rom, int b)
        {
            var native = BackgroundNative(rom, b);
            var img = new Image { W = 512, H = 256, Rgba = new byte[512 * 256 * 4] };
            for (int Y = 0; Y < 256; Y++)
            {
                int sy = BgTop + (Y >> 1);
                for (int X = 0; X < 512; X++)
                {
                    int d = (Y * 512 + X) * 4;
                    if (sy >= BgLines) { img.Rgba[d + 3] = 255; continue; }
                    Buffer.BlockCopy(native.Rgba, (sy * 256 + (X >> 1)) * 4, img.Rgba, d, 4);
                }
            }
            return img;
        }

        // --- the ROM -----------------------------------------------------------------------------------------

        // The ROM's bytes without a copier header (a 512-byte header makes the size 512 more than a multiple of 32 KB).
        internal static byte[] Unheadered(byte[] raw)
        {
            if (raw.Length % 0x8000 != 0x200) return raw;
            var r = new byte[raw.Length - 0x200];
            Buffer.BlockCopy(raw, 0x200, r, 0, r.Length);
            return r;
        }

        // The US HiROM image (3 MB, "FINAL FANTASY 3" in its header: 1.0 and 1.1 draw the same art). The Japanese ROM's
        // tables are elsewhere: its art fails the fingerprint.
        internal static bool LooksLikeFf6(byte[] rom)
        {
            if (rom.Length < 0x300000) return false;
            return Encoding.ASCII.GetString(rom, 0xFFC0, 21).StartsWith("FINAL FANTASY 3", StringComparison.Ordinal);
        }

        // --- PNG ------------------------------------------------------------------------------------------------

        internal static void WritePng(string path, Image img)
        {
            using var f = File.Create(path);
            f.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
            var ihdr = new byte[13];
            Be(ihdr, 0, img.W); Be(ihdr, 4, img.H);
            ihdr[8] = 8; ihdr[9] = 6;   // 8 bits, RGBA
            Chunk(f, "IHDR", ihdr);
            var raw = new byte[(img.W * 4 + 1) * img.H];
            for (int y = 0; y < img.H; y++) Buffer.BlockCopy(img.Rgba, y * img.W * 4, raw, y * (img.W * 4 + 1) + 1, img.W * 4);
            using (var ms = new MemoryStream())
            {
                using (var z = new ZLibStream(ms, CompressionLevel.Optimal, true)) z.Write(raw, 0, raw.Length);
                Chunk(f, "IDAT", ms.ToArray());
            }
            Chunk(f, "IEND", Array.Empty<byte>());
        }

        static void Be(byte[] b, int at, int v)
        {
            b[at] = (byte)(v >> 24); b[at + 1] = (byte)(v >> 16); b[at + 2] = (byte)(v >> 8); b[at + 3] = (byte)v;
        }

        static void Chunk(Stream s, string kind, byte[] data)
        {
            var len = new byte[4];
            Be(len, 0, data.Length);
            s.Write(len);
            var k = Encoding.ASCII.GetBytes(kind);
            s.Write(k);
            s.Write(data);
            uint crc = Crc(Crc(0xFFFFFFFF, k), data) ^ 0xFFFFFFFF;
            var c = new byte[4];
            Be(c, 0, (int)crc);
            s.Write(c);
        }

        static uint[] crcTable;
        static uint Crc(uint crc, byte[] data)
        {
            if (crcTable == null)
            {
                var t = new uint[256];
                for (uint n = 0; n < 256; n++)
                {
                    uint c = n;
                    for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                    t[n] = c;
                }
                crcTable = t;
            }
            foreach (var b in data) crc = crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return crc;
        }
    }
}
