using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace BattleOptions
{
    // SNES map tiles (no game code here: plugin/SnesTiles.Tests compiles it too).
    // snes_tiles.bin (tools/snes_tile_table.py has the format) names, for each PR field map, the SNES tile each cell
    // shows: a look (a tile sheet with its palette), a BG1 tile and a BG2 tile. It holds no art. The looks' tiles
    // come with the mod in snes_tiles_art.bin (Baked), which is Draw's output kept: Draw reads a look's tiles from
    // a ROM the way the SNES game builds them, and still does where the art file is missing and a ROM is there.
    // Compose makes one cell's picture from a look.
    // tools/snes_tile_sources.py is the Python twin: a look is used only if its checksum here equals the one the
    // table carries, so a ROM whose tiles differ (another version, a hack) draws none of that look.
    static class SnesTileRom
    {
        internal const string TableName = "snes_tiles.bin";
        internal const int Blank = 0, Full = 1, Low = 2, High = 3, Outline = 4;
        // A picture's flag: the PR's tiles in its slots show where the SNES picture has nothing.
        internal const int Fill = 2;
        // An Outline picture's flag: it covers characters as the PR's own tile in its slot does. The game draws a
        // tile pixel whose alpha is 255 over a whole character and any fainter one over the body only, under the
        // head: the remaster's bush tops and counter edges are alpha 252. Such a picture keeps the PR tile's pixels
        // from alpha 240 up (fainter ones are shade or glass) and gives 252 to those the PR does not draw at 255.
        internal const int Cover = 4, Covers = 240;
        internal const byte Soft = 252;
        // An Outline picture's flag (0.4.76): only the pixels the SNES draws over its sprites (the High part). A character
        // is hidden where the SNES hides it: the remaster's tile over Narshe's south gate is solid over the dark archway,
        // which the SNES draws under the party, and hid Cyan's head there (the user, 2026-12-04: "follow the SNES").
        internal const int HighOnly = 8;

        internal sealed class Look
        {
            public int Tiles;            // tiles per layer
            public byte[][] Low, High;   // [layer]: tiles x 16 x 16 RGBA, top row first; the same array twice if the layers share a tileset
            // Animation (water, torches): the look at each tick of its cycle (Ticks[0] is this look) and which tiles
            // change during it ([layer][tile]). Null when nothing moves or the ROM's frames are not the table's.
            public Look[] Ticks;
            public bool[][] Moving;
            public float TickSeconds;
        }

        internal sealed class Picture
        {
            public int Slot, Kind, Look, Upper, Lower, Flags;   // Lower -1: no BG2
            public int[] Slots;
        }

        internal sealed class Atlas
        {
            public int Width, Height;             // the texture, in pixels
            public int CellsWide, CellsHigh;      // the map
            public Picture[] Pictures;
            public Dictionary<string, int[]> Cells;   // layer -> (cell, PR tile id, new tile id) triples
            public Dictionary<string, uint> LayerCrcs;   // layer -> CRC-32 of its PR tile ids (two bytes each, every cell)
            // The PR's dressing for the tiles replaced: SNES pictures stand where its water was (its water
            // highlights go), and the effect objects at these places (x, y pairs, pixels) are flames over tiles
            // that now have the SNES's own.
            public bool PlainWater;
            public short[] Effects;
            // Tiles a scene plays (table version 5): layer -> cell -> the tile id each frame of its animation shows,
            // SNES pictures in every frame, so the cell stays the SNES's when the scene starts it.
            public Dictionary<string, Dictionary<int, int[]>> Frames;
            public readonly HashSet<int> ChangingSceneCells = new();
        }

        internal sealed class Table
        {
            public int Game;
            public int[][] Checks;        // offset, length, CRC-32
            public int[] SheetBits;       // FFIV: bits per pixel of each sheet's palette rows
            public int[][][] SheetRuns;   // FFIV: per sheet, runs of (first character, count, ROM offset, bits per pixel)
            public int[][][] SheetSteps;  // FFIV: per sheet, animated characters: (character, then ROM offset and bits per pixel for each of 4 steps)
            public int[][][] SheetFlows;  // FFIV: per sheet, flowing pairs of characters: (first character, ROM offset, bits per pixel, 8 row phases)
            public int[][] LookKeys;
            public uint[] LookCrcs, LookStepCrcs;
            public Dictionary<string, Atlas> Atlases;
        }

        internal static Table Read(string path)
        {
            using var file = File.OpenRead(path);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var r = new BinaryReader(gzip, Encoding.UTF8);
            if (Encoding.ASCII.GetString(r.ReadBytes(8)) != "SNESCELL") throw new InvalidDataException("not a SNES Tiles table");
            int version = r.ReadByte();
            if (version != 4 && version != 5) throw new InvalidDataException($"SNES Tiles table version {version}");
            var table = new Table { Game = r.ReadByte() };
            table.Checks = new int[r.ReadByte()][];
            for (int i = 0; i < table.Checks.Length; i++)
                table.Checks[i] = new[] { (int)r.ReadUInt32(), (int)r.ReadUInt32(), unchecked((int)r.ReadUInt32()) };
            if (table.Game == 4)
            {
                table.SheetBits = new int[16];
                table.SheetRuns = new int[16][][];
                table.SheetSteps = new int[16][][];
                table.SheetFlows = new int[16][][];
                for (int sheet = 0; sheet < 16; sheet++)
                {
                    table.SheetBits[sheet] = r.ReadByte();
                    table.SheetRuns[sheet] = new int[r.ReadUInt16()][];
                    for (int i = 0; i < table.SheetRuns[sheet].Length; i++)
                        table.SheetRuns[sheet][i] = new[] { r.ReadUInt16(), r.ReadUInt16(), (int)r.ReadUInt32(), r.ReadByte() };
                    table.SheetSteps[sheet] = new int[r.ReadUInt16()][];
                    for (int i = 0; i < table.SheetSteps[sheet].Length; i++)
                    {
                        var row = new int[9];
                        row[0] = r.ReadUInt16();
                        for (int step = 0; step < 4; step++)
                        {
                            row[1 + 2 * step] = r.ReadInt32();
                            row[2 + 2 * step] = r.ReadByte();
                        }
                        table.SheetSteps[sheet][i] = row;
                    }
                    table.SheetFlows[sheet] = new int[r.ReadByte()][];
                    for (int i = 0; i < table.SheetFlows[sheet].Length; i++)
                    {
                        var row = new int[11];
                        row[0] = r.ReadUInt16();
                        row[1] = (int)r.ReadUInt32();
                        row[2] = r.ReadByte();
                        for (int y = 0; y < 8; y++) row[3 + y] = r.ReadUInt16();
                        table.SheetFlows[sheet][i] = row;
                    }
                }
            }
            int looks = r.ReadUInt16();
            table.LookKeys = new int[looks][];
            table.LookCrcs = new uint[looks];
            table.LookStepCrcs = new uint[looks];
            for (int i = 0; i < looks; i++)
            {
                table.LookKeys[i] = new int[r.ReadByte()];
                for (int k = 0; k < table.LookKeys[i].Length; k++) table.LookKeys[i][k] = r.ReadUInt16();
                table.LookCrcs[i] = r.ReadUInt32();
                table.LookStepCrcs[i] = r.ReadUInt32();
            }
            int atlases = r.ReadUInt16();
            table.Atlases = new Dictionary<string, Atlas>(atlases, StringComparer.Ordinal);
            for (int i = 0; i < atlases; i++)
            {
                string key = Encoding.UTF8.GetString(r.ReadBytes(r.ReadByte()));
                var atlas = new Atlas { Width = r.ReadUInt16(), Height = r.ReadUInt16(), CellsWide = r.ReadUInt16(), CellsHigh = r.ReadUInt16() };
                atlas.Pictures = new Picture[r.ReadUInt16()];
                for (int p = 0; p < atlas.Pictures.Length; p++)
                {
                    var picture = new Picture { Slot = r.ReadUInt16(), Kind = r.ReadByte(), Look = r.ReadUInt16(), Upper = r.ReadUInt16() };
                    int lower = r.ReadUInt16();
                    picture.Lower = lower == 0xFFFF ? -1 : lower;
                    picture.Flags = r.ReadByte();
                    picture.Slots = new int[r.ReadByte()];
                    for (int k = 0; k < picture.Slots.Length; k++) picture.Slots[k] = r.ReadUInt16();
                    atlas.Pictures[p] = picture;
                }
                int layers = r.ReadByte();
                atlas.Cells = new Dictionary<string, int[]>(layers, StringComparer.Ordinal);
                atlas.LayerCrcs = new Dictionary<string, uint>(layers, StringComparer.Ordinal);
                for (int l = 0; l < layers; l++)
                {
                    string layer = Encoding.ASCII.GetString(r.ReadBytes(r.ReadByte()));
                    atlas.LayerCrcs[layer] = r.ReadUInt32();
                    var cells = new int[checked((int)r.ReadUInt32()) * 3];
                    for (int k = 0; k < cells.Length; k++) cells[k] = r.ReadUInt16();
                    atlas.Cells[layer] = cells;
                }
                int flags = r.ReadByte();
                atlas.PlainWater = (flags & 1) != 0;
                bool stillScenes = (flags & 2) != 0;    // (FF VI's Phoenix Cave: a pressed switch's plate stays as it was)
                atlas.Effects = new short[r.ReadUInt16() * 2];
                for (int k = 0; k < atlas.Effects.Length; k++) atlas.Effects[k] = r.ReadInt16();
                atlas.Frames = new Dictionary<string, Dictionary<int, int[]>>(StringComparer.Ordinal);
                int frameLayers = version >= 5 ? r.ReadByte() : 0;
                for (int l = 0; l < frameLayers; l++)
                {
                    string layer = Encoding.ASCII.GetString(r.ReadBytes(r.ReadByte()));
                    var rows = new List<(int Cell, int Frame, int Id)>();
                    int count = checked((int)r.ReadUInt32());
                    for (int k = 0; k < count; k++) rows.Add((r.ReadUInt16(), r.ReadUInt16(), r.ReadUInt16()));
                    var cells = new Dictionary<int, int[]>();
                    foreach (var group in rows.GroupBy(row => row.Cell))
                    {
                        var ids = new int[group.Max(row => row.Frame) + 1];
                        foreach (var row in group) ids[row.Frame] = row.Id;
                        cells[group.Key] = ids;
                        // (the NES games' tables list only cells whose every frame is known, one the NES leaves as it
                        // is among them: the second column of FF III's Altar Cave passage; FF V's table the same)
                        if (table.Game < 4 || table.Game == 5 || stillScenes || ids.Any(id => id != ids[0])) atlas.ChangingSceneCells.Add(group.Key);
                    }
                    atlas.Frames[layer] = cells;
                }
                table.Atlases[key] = atlas;
            }
            return table;
        }

        // A ROM image without its copier header.
        internal static byte[] Unheadered(byte[] raw)
        {
            if (raw.Length % 0x8000 != 0x200) return raw;
            var rom = new byte[raw.Length - 0x200];
            Buffer.BlockCopy(raw, 0x200, rom, 0, rom.Length);
            return rom;
        }

        // Is this the game the table was made for? The ranges are the tables the tile reader starts from.
        internal static bool Matches(Table table, byte[] rom)
        {
            foreach (var check in table.Checks)
            {
                if (check[0] < 0 || check[1] < 0 || check[0] + check[1] > rom.Length) return false;
                if (Crc32(rom, check[0], check[1], 0) != unchecked((uint)check[2])) return false;
            }
            return table.Checks.Length > 0;
        }

        // A look's tiles, or null if the ROM does not give the pictures the table was made from. Its moving tiles
        // come with it (Ticks) if the ROM gives the table's frames for them too.
        internal static Look Draw(Table table, byte[] rom, int index)
        {
            var key = table.LookKeys[index];
            Look look;
            Func<int, Look> at;
            try
            {
                if (key.Length == 2 && key[0] == WorldKey) at = tick => World(table.Game, rom, key[1]);
                else switch (table.Game)
                {
                    case 4: at = tick => Ff4(table, rom, key[0], key[1], tick); break;
                    case 5: at = tick => Ff5(rom, key[0], key[1], key[2], key[3], key[4], tick * Ff5TickFrames); break;
                    case 6:
                        var data = SnesMapBuild.Read(rom, key[0]);
                        // A map under another palette the game shows it in (an entrance event's tint, a scene's
                        // grey): the table names such a look by the map and its 128 colours
                        // (tools/snes_tile_sources.py Source.variants).
                        if (key.Length == 129)
                            for (int c = 0; c < 128; c++)
                            {
                                data.PalRaw[2 * c] = (byte)key[1 + c];
                                data.PalRaw[2 * c + 1] = (byte)(key[1 + c] >> 8);
                            }
                        at = tick => Ff6(rom, data, tick);
                        break;
                    default: return null;
                }
                look = at(0);
            }
            catch (Exception e) when (e is IndexOutOfRangeException || e is ArgumentException || e is InvalidDataException)
            {
                return null;
            }
            if (look == null || Crc(look) != table.LookCrcs[index]) return null;
            if (table.LookStepCrcs[index] != 0)
            {
                try { Animate(table, index, look, at, table.Game == 5 && key.Length == 5 ? Ff5Ticks(rom, key) : TickCount(table, index)); }
                catch (Exception e) when (e is IndexOutOfRangeException || e is ArgumentException || e is InvalidDataException) { }
            }
            return look;
        }

        // An animation cycle: FFIV swaps characters every 8 video frames, four steps, and a sheet with flowing
        // water is back where it began after 64 (a pixel every 32 frames, 16 pixels); FFVI steps its animated
        // characters every 2 video frames, at each entry's own speed, and all are back where they began after 16
        // (tools/snes_tile_sources.py TICKS, Source.ticks).
        const int Ff4Steps = 4, Ff4StepFrames = 8, FlowPeriod = 32, FlowSteps = 16 * FlowPeriod / Ff4StepFrames;
        static int TickCount(Table table, int index) =>
            table.Game == 4 ? (table.SheetFlows[table.LookKeys[index][0]].Length > 0 ? FlowSteps : Ff4Steps) : table.Game == 6 ? 16 : 1;
        static float TickLength(int game) => game == 4 ? Ff4StepFrames / 60f : game == 5 ? Ff5TickFrames / 60f : 2 / 60f;

        static void Animate(Table table, int index, Look look, Func<int, Look> at, int count)
        {
            if (count < 2) return;
            var ticks = new Look[count];
            ticks[0] = look;
            for (int tick = 1; tick < count; tick++) ticks[tick] = at(tick);
            int layers = ReferenceEquals(look.Low[0], look.Low[1]) ? 1 : 2;
            var moving = new bool[2][];
            bool any = false;
            for (int layer = 0; layer < layers; layer++)
            {
                moving[layer] = new bool[look.Tiles];
                for (int tile = 0; tile < look.Tiles; tile++)
                    for (int tick = 1; tick < count && !moving[layer][tile]; tick++)
                        if (!Same(look.Low[layer], ticks[tick].Low[layer], tile) || !Same(look.High[layer], ticks[tick].High[layer], tile))
                            moving[layer][tile] = any = true;
            }
            if (layers == 1) moving[1] = moving[0];
            if (!any) return;
            uint crc = 0;
            for (int tick = 1; tick < count; tick++)
                for (int layer = 0; layer < layers; layer++)
                    for (int tile = 0; tile < look.Tiles; tile++)
                        if (moving[layer][tile])
                        {
                            crc = Crc32(ticks[tick].Low[layer], tile * 1024, 1024, crc);
                            crc = Crc32(ticks[tick].High[layer], tile * 1024, 1024, crc);
                        }
            if (crc != table.LookStepCrcs[index]) return;
            look.Ticks = ticks;
            look.Moving = moving;
            look.TickSeconds = TickLength(table.Game);
        }

        static bool Same(byte[] a, byte[] b, int tile)
        {
            if (ReferenceEquals(a, b)) return true;
            for (int i = tile * 1024, end = i + 1024; i < end; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        // Does this picture change during its look's animation cycle?
        internal static bool Moves(Look look, Picture picture) =>
            look?.Moving != null && picture.Kind != Blank &&
            (look.Moving[0][picture.Upper] || (picture.Lower >= 0 && look.Moving[1][picture.Lower]));

        internal static uint Crc(Look look)
        {
            uint crc = 0;
            int layers = ReferenceEquals(look.Low[0], look.Low[1]) ? 1 : 2;
            for (int layer = 0; layer < layers; layer++)
                for (int tile = 0; tile < look.Tiles; tile++)
                {
                    crc = Crc32(look.Low[layer], tile * 1024, 1024, crc);
                    crc = Crc32(look.High[layer], tile * 1024, 1024, crc);
                }
            return crc;
        }

        // One cell's picture, 16 x 16 RGBA, top row first. native(slot) gives a PR slot's own pixels, laid out the
        // same way, for the pictures that take something from them: the Outline kind (its shape) and the
        // pictures with the Fill flag (what shows where the SNES picture has nothing). A pixel of a PR tile
        // counts if its alpha is over 32 (an Outline with the Cover flag: see Cover). It may be null for the
        // other pictures.
        internal static byte[] Compose(Look look, Picture picture, Func<int, byte[]> native)
        {
            var result = new byte[1024];
            if (picture.Kind == Blank || look == null) return result;
            int upper = picture.Upper * 1024, lower = picture.Lower * 1024;
            bool back = picture.Lower >= 0;
            byte[] low0 = look.Low[0], high0 = look.High[0], low1 = look.Low[1], high1 = look.High[1];
            bool[] outline = null, hard = null;
            byte[] under = null;
            bool cover = picture.Kind == Outline && (picture.Flags & Cover) != 0;
            if (picture.Kind == Outline)
            {
                outline = new bool[256];
                hard = new bool[256];
                // with the Fill flag: the PR tile's own pixel where the SNES picture has none
                if ((picture.Flags & Fill) != 0) under = new byte[1024];
                foreach (int slot in picture.Slots)
                {
                    var tile = native?.Invoke(slot);
                    if (tile == null) continue;
                    for (int i = 0; i < 256; i++)
                    {
                        int alpha = tile[i * 4 + 3];
                        hard[i] |= alpha == 255;
                        if (alpha < (cover ? Covers : 33)) continue;
                        outline[i] = true;
                        if (under != null) Buffer.BlockCopy(tile, i * 4, under, i * 4, 4);
                    }
                }
            }
            else if ((picture.Flags & Fill) != 0)
            {
                // the PR's tiles one over the other, the last slot on top
                under = new byte[1024];
                foreach (int slot in picture.Slots)
                {
                    var tile = native?.Invoke(slot);
                    if (tile == null) continue;
                    for (int at = 0; at < 1024; at += 4)
                        if (tile[at + 3] > 32) Buffer.BlockCopy(tile, at, under, at, 4);
                }
            }
            for (int i = 0; i < 256; i++)
            {
                int at = i * 4;
                bool mine = low0[upper + at + 3] > 0 || high0[upper + at + 3] > 0;
                // under the party: BG1's low pixel, else BG2's; over it: BG1's high pixel, else BG2's
                byte[] low = low0; int lowAt = upper + at;
                if (low0[lowAt + 3] == 0 && back) { low = low1; lowAt = lower + at; }
                byte[] high = high0; int highAt = upper + at;
                if (high0[highAt + 3] == 0 && back) { high = high1; highAt = lower + at; }
                byte[] from; int fromAt;
                switch (picture.Kind)
                {
                    case Low: from = low; fromAt = lowAt; break;
                    case High: from = high; fromAt = highAt; break;
                    default:
                        if (high[highAt + 3] > 0) { from = high; fromAt = highAt; }
                        else { from = low; fromAt = lowAt; }
                        if (picture.Kind == Outline)
                        {
                            if (!outline[i]) continue;
                            if (from[fromAt + 3] == 0) { if (under == null) continue; }
                            else if ((picture.Flags & 1) != 0 && !mine) continue;
                            else if ((picture.Flags & HighOnly) != 0 && high[highAt + 3] == 0) continue;
                        }
                        break;
                }
                if (under != null && from[fromAt + 3] == 0) { from = under; fromAt = at; }
                result[at] = from[fromAt];
                result[at + 1] = from[fromAt + 1];
                result[at + 2] = from[fromAt + 2];
                result[at + 3] = cover && !hard[i] && from[fromAt + 3] != 0 ? Soft : from[fromAt + 3];
            }
            return result;
        }

        // --- the three games -------------------------------------------------------------------------------------

        static int LoRom(int address) => (address >> 16) * 0x8000 + (address & 0x7FFF);
        static int Word(byte[] rom, int at) => rom[at] | rom[at + 1] << 8;

        // One 8 x 8 character's colour numbers: planes 0 and 1 a byte pair per row, then plane 2 (3 bits: a byte per
        // row) or planes 2 and 3 (4 bits: a byte pair per row).
        static void Character(byte[] rom, int at, int bits, byte[] to, int toAt)
        {
            for (int y = 0; y < 8; y++)
            {
                int a = rom[at + 2 * y], b = rom[at + 2 * y + 1];
                int c = bits == 3 ? rom[at + 16 + y] : rom[at + 16 + 2 * y];
                int d = bits == 3 ? 0 : rom[at + 16 + 2 * y + 1];
                for (int x = 0; x < 8; x++)
                {
                    int bit = 7 - x;
                    to[toAt + y * 8 + x] = (byte)((a >> bit & 1) | (b >> bit & 1) << 1 | (c >> bit & 1) << 2 | (d >> bit & 1) << 3);
                }
            }
        }

        // A 15-bit colour as FFIV's and FFV's Python reader makes it: each 5-bit part spread over 8 bits.
        static void Colour(byte[] rom, int at, byte[] to, int toAt)
        {
            int word = Word(rom, at);
            for (int k = 0; k < 3; k++)
            {
                int part = word >> 5 * k & 31;
                to[toAt + k] = (byte)(part << 3 | part >> 2);
            }
            to[toAt + 3] = 255;
        }

        // Tiles from four character words each (top left, top right, bottom left, bottom right): bits 0-9 the
        // character, 10-12 the palette row, 13 over the party, 14 mirrored, 15 upside down. Colour 0 is clear.
        static Look Assemble(int tiles, Func<int, int, int> word, byte[] characters, byte[] colours)
        {
            var low = new byte[tiles * 1024];
            var high = new byte[tiles * 1024];
            int count = characters.Length / 64;
            for (int tile = 0; tile < tiles; tile++)
                for (int corner = 0; corner < 4; corner++)
                {
                    int w = word(tile, corner);
                    int character = w & 0x3FF;
                    if (character >= count) continue;
                    int row = (w >> 10 & 7) * 16;
                    var to = (w & 0x2000) != 0 ? high : low;
                    int ox = corner % 2 * 8, oy = corner / 2 * 8;
                    for (int y = 0; y < 8; y++)
                        for (int x = 0; x < 8; x++)
                        {
                            int sy = (w & 0x8000) != 0 ? 7 - y : y, sx = (w & 0x4000) != 0 ? 7 - x : x;
                            int colour = characters[character * 64 + sy * 8 + sx];
                            if (colour == 0) continue;
                            int at = tile * 1024 + ((oy + y) * 16 + ox + x) * 4;
                            Buffer.BlockCopy(colours, (row + colour) * 4, to, at, 4);
                        }
                }
            return new Look { Tiles = tiles, Low = new[] { low, low }, High = new[] { high, high } };
        }

        // FFIV: a sheet (128 tiles; their words at 14/9E00, 1 KB a sheet, the four corners one after another) and a
        // palette (14/DE00, 128 bytes: 8 rows of 8 colours; a 4-bit sheet takes the next 128 bytes as colours 8-15).
        // Where the game loads each character from differs by sheet: the table lists it.
        static Look Ff4(Table table, byte[] rom, int sheet, int palette, int step)
        {
            var characters = new byte[1024 * 64];
            foreach (var run in table.SheetRuns[sheet])
                for (int n = 0; n < run[1]; n++)
                    Character(rom, run[2] + n * run[3] * 8, run[3], characters, (run[0] + n) * 64);
            int swap = step % Ff4Steps;
            if (swap > 0)
                foreach (var row in table.SheetSteps[sheet])
                {
                    int from = row[1 + 2 * swap];
                    if (from == -2) continue;                       // not in the ROM: as at the first step
                    if (from < 0) Array.Clear(characters, row[0] * 64, 64);
                    else Character(rom, from, row[2 + 2 * swap], characters, row[0] * 64);
                }
            // Flowing water: a pair of characters side by side whose rows the game turns to the right, a pixel
            // every 32 frames, each row at its own moment.
            var pair = new byte[128];
            foreach (var flow in table.SheetFlows[sheet])
            {
                Character(rom, flow[1], flow[2], pair, 0);
                Character(rom, flow[1] + flow[2] * 8, flow[2], pair, 64);
                for (int y = 0; y < 8; y++)
                {
                    int turn = (step * Ff4StepFrames + flow[3 + y]) / FlowPeriod % 16;
                    for (int x = 0; x < 16; x++)
                    {
                        int from = (x - turn + 16) % 16;
                        characters[(flow[0] + x / 8) * 64 + y * 8 + x % 8] = pair[from / 8 * 64 + y * 8 + from % 8];
                    }
                }
            }
            var colours = new byte[128 * 4];
            int at = LoRom(0x14DE00) + palette * 128;
            for (int row = 0; row < 8; row++)
                for (int c = 0; c < 8; c++)
                {
                    Colour(rom, at + (row * 8 + c) * 2, colours, (row * 16 + c) * 4);
                    if (table.SheetBits[sheet] == 4) Colour(rom, at + 128 + (row * 8 + c) * 2, colours, (row * 16 + 8 + c) * 4);
                }
            int words = LoRom(0x149E00) + sheet * 1024;
            return Assemble(128, (tile, corner) => Word(rom, words + (corner * 128 + tile) * 2), characters, colours);
        }

        // FFV's ring compression: a 2-byte length, then groups of 8 items under a flag byte (bit set: a byte as is;
        // clear: two bytes naming 3-34 bytes of the last 2 KB written, which starts at position 0x7DE).
        static byte[] Ff5Unpack(byte[] rom, int at)
        {
            int length = Word(rom, at);
            at += 2;
            var ring = new byte[0x800];
            int cursor = 0x7DE, done = 0;
            var result = new byte[length];
            while (done < length)
            {
                int flags = rom[at++];
                for (int bit = 0; bit < 8 && done < length; bit++)
                {
                    if ((flags & 1 << bit) != 0)
                    {
                        byte value = rom[at++];
                        result[done++] = value;
                        ring[cursor] = value;
                        cursor = (cursor + 1) & 0x7FF;
                    }
                    else
                    {
                        int a = rom[at], b = rom[at + 1];
                        at += 2;
                        int start = a | (b & 0xE0) << 3;
                        for (int n = 0; n < (b & 31) + 3 && done < length; n++)
                        {
                            byte value = ring[(start + n) & 0x7FF];
                            result[done++] = value;
                            ring[cursor] = value;
                            cursor = (cursor + 1) & 0x7FF;
                        }
                    }
                }
            }
            return result;
        }

        // FFV: a tileset (256 tiles, compressed, pointers at 0F/0000), three character sheets of up to 256 4-bit
        // characters (pointers at 1C/2D84, data from 1C/2E24) and a palette (128 colours at 03/BB00 + 256 x number).
        static Look Ff5(byte[] rom, int tileset, int first, int second, int third, int palette, int frame)
        {
            var forms = Ff5Unpack(rom, 0xF0000 + Word(rom, 0xF0000 + tileset * 2));
            if (forms.Length != 2048) throw new InvalidDataException("FFV tileset length");
            var characters = new byte[1024 * 64];
            int page = 0;
            foreach (int sheet in new[] { first, second, third })
            {
                int start = BitConverter.ToInt32(rom, 0x1C2D84 + 4 * sheet), end = BitConverter.ToInt32(rom, 0x1C2D84 + 4 * sheet + 4);
                int count = Math.Min(256, (end - start) / 32);
                for (int n = 0; n < count; n++) Character(rom, 0x1C2E24 + start + n * 32, 4, characters, (page * 256 + n) * 64);
                page++;
            }
            if (Ff5Animates(rom, tileset, first, second, third, palette))
            {
                var animated = Ff5Animated(rom, tileset, frame);
                for (int n = 0; n < 32; n++) Character(animated, n * 32, 4, characters, (Ff5AnimatedFirst + n) * 64);
            }
            var colours = new byte[128 * 4];
            for (int c = 0; c < 128; c++) Colour(rom, 0x3BB00 + palette * 256 + c * 2, colours, c * 4);
            return Assemble(256, (tile, corner) => Word(forms, (corner * 256 + tile) * 2), characters, colours);
        }

        // FFV's animated characters (water, waterfalls, torches): 0x2E0-0x2FF, four for each of eight entries of the
        // map's tileset. C0/9D9B holds 36 bytes a tileset: twelve flags, then twelve addresses (the last four are
        // BG3's, not drawn here). Each entry's counter starts at 0 as the map loads; every video frame it adds 1-8
        // (C0/9A8E, flags bits 2-4) and wraps at 0x20/0x40/0x80/0x100 (C0/9A8A, flags bits 0-1), and the entry shows
        // frame counter >> 4: 0x80 bytes from DF/address + frame x 0x80. With flags bit 7 the frames are made from one
        // picture at DF/9B00 + address, its rows turned in a wave (C0/9B01, Ff5Flowing). A map with property byte 4
        // bit 7 set loads no animation (all of a look's maps or none). tools/snes_tile_atlases_45.py ff5_animated.
        const int Ff5AnimatedFirst = 0x2E0, Ff5Animation = 0x9D9B, Ff5Bank = 0x1F0000, Ff5TickFrames = 2;

        static bool Ff5Animates(byte[] rom, int tileset, int first, int second, int third, int palette)
        {
            for (int map = 5; map < 512; map++)
            {
                int at = 0xE9C00 + map * 26;
                if (rom[at + 8] != tileset || rom[at + 22] != palette || (rom[at + 9] & 63) != first ||
                    (Word(rom, at + 9) >> 6 & 63) != second || (Word(rom, at + 10) >> 4 & 63) != third) continue;
                if ((rom[at + 4] & 0x80) == 0) return true;
            }
            return false;
        }

        static int Ff5EntryFrame(byte[] rom, int flags, int frame) =>
            (frame * rom[0x9A8E + (flags >> 2 & 7)] & rom[0x9A8A + (flags & 3)]) >> 4;

        static byte[] Ff5Animated(byte[] rom, int tileset, int frame)
        {
            var output = new byte[0x400];
            for (int entry = 0; entry < 8; entry++)
            {
                int flags = rom[Ff5Animation + tileset * 36 + entry], address = Word(rom, Ff5Animation + tileset * 36 + 12 + 2 * entry);
                int shown = Ff5EntryFrame(rom, flags, frame);
                if ((flags & 0x80) != 0) Array.Copy(Ff5Flowing(rom, address)[shown & 15], 0, output, entry * 0x80, 0x80);
                else
                    for (int n = 0; n < 0x80; n++) output[entry * 0x80 + n] = rom[Ff5Bank + (address + shown * 0x80 + n & 0xFFFF)];
            }
            return output;
        }

        // C0/9B01: five copies of the picture (four characters: upper left, upper right, lower left, lower right) with
        // each 16-pixel row turned 2 and 1 pixels left, not at all, 1 and 2 right; then sixteen frames, each row from
        // the copy the wave tables (C0/9D1B upper half, C0/9D2B lower half) name, a step further each row and frame.
        static byte[][] Ff5Flowing(byte[] rom, int address)
        {
            int start = Ff5Bank + (0x9B00 + address & 0xFFFF);
            var shifted = new byte[0x280];
            for (int k = 0; k < 5; k++)
            {
                int turn = k - 2;
                for (int half = 0; half <= 0x40; half += 0x40)
                    for (int y = 0; y < 0x20; y++)
                    {
                        int row = rom[start + half + y] << 8 | rom[start + half + 0x20 + y];
                        row = turn >= 0 ? (row >> turn | row << 16 - turn) & 0xFFFF : (row << -turn | row >> 16 + turn) & 0xFFFF;
                        shifted[k * 0x80 + half + y] = (byte)(row >> 8);
                        shifted[k * 0x80 + half + 0x20 + y] = (byte)row;
                    }
            }
            var frames = new byte[16][];
            int phase = 0;
            for (int f = 0; f < 16; f++)
            {
                var output = frames[f] = new byte[0x80];
                for (int row = 0; row < 0x10; row += 2)
                {
                    for (int half = 0; half <= 0x40; half += 0x40)
                    {
                        int at = Word(rom, (half == 0 ? 0x9D1B : 0x9D2B) + phase) + row;
                        for (int part = 0; part < 0x40; part += 0x10)
                        {
                            output[half + part + row] = shifted[at + half + part];
                            output[half + part + row + 1] = shifted[at + half + part + 1];
                        }
                    }
                    phase = phase + 2 & 0x1F;
                }
                phase = phase + 0x12 & 0x1F;
            }
            return frames;
        }

        // Ticks (Ff5TickFrames video frames each) until every entry the look's tiles use is back on its first frame.
        static int Ff5Ticks(byte[] rom, int[] key)
        {
            if (!Ff5Animates(rom, key[0], key[1], key[2], key[3], key[4])) return 1;
            var forms = Ff5Unpack(rom, 0xF0000 + Word(rom, 0xF0000 + key[0] * 2));
            int cycle = 0;
            for (int i = 0; i < 1024; i++)
            {
                int character = Word(forms, i * 2) & 0x3FF;
                if (character < Ff5AnimatedFirst || character >= Ff5AnimatedFirst + 32) continue;
                int flags = rom[Ff5Animation + key[0] * 36 + (character - Ff5AnimatedFirst) / 4];
                int size = rom[0x9A8A + (flags & 3)] + 1, period = size / Gcd(rom[0x9A8E + (flags >> 2 & 7)], size);
                cycle = cycle == 0 ? period : cycle / Gcd(cycle, period) * period;
            }
            return Math.Max(1, cycle / Ff5TickFrames);
        }

        static int Gcd(int a, int b) => b == 0 ? a : Gcd(b, a % b);

        // FFVI: the tiles of one SNES map (SnesMapBuild reads its graphics sets, two tilesets and palette). Its two
        // layers have a tileset each. Colours are 5 bits shifted up, as tools/snes_rooms.py Look has them.
        static Look Ff6(byte[] rom, SnesMapBuild.Map data, int tick)
        {
            var colours = new byte[128 * 4];
            for (int c = 0; c < 128; c++)
            {
                if (c % 16 == 0) continue;
                int word = data.PalRaw[2 * c] | data.PalRaw[2 * c + 1] << 8;
                colours[c * 4] = (byte)((word & 31) << 3);
                colours[c * 4 + 1] = (byte)((word >> 5 & 31) << 3);
                colours[c * 4 + 2] = (byte)((word >> 10 & 31) << 3);
                colours[c * 4 + 3] = 255;
            }
            // The game loads its animated characters over the graphics sets (C0/8EDC): characters 640-703 are
            // one frame of sixteen entries of the map's animation set (property byte 27, low five bits), four
            // characters each from E6/0000. An entry at C0/91FF + the set's pointer at C0/91D5 is a speed and four
            // frame offsets. Every tick the first eight entries add their speed to a counter and show frame
            // (counter >> 9) & 3 (C0/9050); the other eight stay on their first (tools/snes_tile_sources.py
            // ff6_animated).
            int entries = 0x91FF + Word(rom, 0x91D5 + 2 * (data.Raw[27] & 0x1F));
            for (int entry = 0; entry < 16; entry++)
            {
                int frame = entry < 8 ? (tick * Word(rom, entries + 10 * entry) >> 9) & 3 : 0;
                int start = Word(rom, entries + 10 * entry + 2 + 2 * frame);
                for (int n = 0; n < 0x80; n++)
                    data.Vram[(640 + entry * 4) * 32 + n] = rom[0x260000 + (start + n & 0xFFFF)];
            }
            var characters = new byte[768 * 64];
            for (int n = 0; n < 768; n++) Character(data.Vram, n * 32, 4, characters, n * 64);
            var look = new Look { Tiles = 256, Low = new byte[2][], High = new byte[2][] };
            for (int layer = 0; layer < 2; layer++)
            {
                var forms = data.Forms[layer];
                var one = Assemble(256, (tile, corner) => forms[tile * 4 + corner], characters, colours);
                look.Low[layer] = one.Low[0];
                look.High[layer] = one.High[0];
            }
            return look;
        }

        // A world map's tiles: the table names the look (WorldKey, graphics). One layer, nothing over the party, every
        // pixel solid, and read still (the sea does not move). Each game keeps 256 8 x 8 characters of 4-bit pixels,
        // two to a byte (the low half first), a number per character that is added to its colour numbers, and four
        // characters per tile (tools/snes_tile_atlases.py world_tiles, snes_tile_atlases_45.py world_data):
        //   FFIV  graphics 0-2 (overworld, underworld, moon): pixels 1D/8000, 8 KB each; 128 tiles, their corners
        //         at 14/8000 (512 bytes each: all top left, then all top right, ...), the characters' numbers at
        //         14/8600, 64 colours at 14/8900
        //   FFV   graphics 0-2: pixels at 1B8000, 8 KB each; 192 tiles, corners at FF0C0 (768 bytes each), the
        //         characters' numbers at FF9C0, 128 colours at FFCC0
        //   FFVI  graphics 0-1 (World of Balance, World of Ruin): LZSS at 2F114F and 2F4A46: 1 KB of corners (four
        //         per tile, 256 tiles), 8 KB of pixels, then a palette row per character, two to a byte; 128 colours
        //         at 12EC00 and 12ED00, 5 bits shifted up
        internal const int WorldKey = 0xFFFF;

        static Look World(int game, byte[] rom, int graphics)
        {
            byte[] pixels = rom;
            int pixelsAt, tiles, mask;
            Func<int, int> added;
            Func<int, int, int> corner;
            var colours = new byte[128 * 4];
            if (game == 4)
            {
                if (graphics > 2) return null;
                pixelsAt = LoRom(0x1D8000) + graphics * 8192;
                tiles = 128;
                mask = 63;
                int numbers = LoRom(0x148600) + graphics * 256, corners = LoRom(0x148000) + graphics * 512;
                for (int c = 0; c < 64; c++) Colour(rom, LoRom(0x148900) + graphics * 128 + 2 * c, colours, c * 4);
                added = character => rom[numbers + character];
                corner = (tile, q) => rom[corners + q * 128 + tile];
            }
            else if (game == 5)
            {
                if (graphics > 2) return null;
                pixelsAt = 0x1B8000 + graphics * 8192;
                tiles = 192;
                mask = 127;
                int numbers = 0xFF9C0 + graphics * 256, corners = 0xFF0C0 + graphics * 768;
                for (int c = 0; c < 128; c++) Colour(rom, 0xFFCC0 + graphics * 256 + 2 * c, colours, c * 4);
                added = character => rom[numbers + character];
                corner = (tile, q) => rom[corners + q * 192 + tile];
            }
            else if (game == 6)
            {
                if (graphics > 1) return null;
                var data = SnesMapBuild.Lzss(rom, graphics == 0 ? 0x2F114F : 0x2F4A46);
                if (data.Length < 0x2480) return null;
                pixels = data;
                pixelsAt = 0x400;
                tiles = 256;
                mask = 127;
                for (int c = 0; c < 128; c++)
                {
                    int word = Word(rom, 0x12EC00 + graphics * 256 + 2 * c);
                    colours[c * 4] = (byte)((word & 31) << 3);
                    colours[c * 4 + 1] = (byte)((word >> 5 & 31) << 3);
                    colours[c * 4 + 2] = (byte)((word >> 10 & 31) << 3);
                    colours[c * 4 + 3] = 255;
                }
                added = character => 16 * (data[0x2400 + character / 2] >> character % 2 * 4 & 15);
                corner = (tile, q) => data[tile * 4 + q];
            }
            else return null;
            var low = new byte[tiles * 1024];
            var high = new byte[tiles * 1024];
            for (int tile = 0; tile < tiles; tile++)
                for (int q = 0; q < 4; q++)
                {
                    int character = corner(tile, q), add = added(character);
                    int ox = q % 2 * 8, oy = q / 2 * 8;
                    for (int y = 0; y < 8; y++)
                        for (int x = 0; x < 8; x++)
                        {
                            int pair = pixels[pixelsAt + character * 32 + y * 4 + x / 2];
                            int colour = ((x % 2 == 0 ? pair & 15 : pair >> 4) + add) & mask;
                            Buffer.BlockCopy(colours, colour * 4, low, tile * 1024 + ((oy + y) * 16 + ox + x) * 4, 4);
                        }
                }
            return new Look { Tiles = tiles, Low = new[] { low, low }, High = new[] { high, high } };
        }

        // --- The drawn tiles, bundled --------------------------------------------------------------------------
        // snes_tiles_art.bin holds every look of the table as Draw makes it from the ROM, so that no ROM is
        // needed: plugin/SnesTiles.Tests writes it from Draw's own output. "SNESLOOK", version 1, the game, the
        // number of looks, then for each look its offset, length and checksum (the table's: art made for another
        // table is not used), then the looks, each deflated by itself:
        //   tiles (2 bytes), layers (1: both layers share a tileset), ticks of the animation cycle (1: still),
        //   bytes per pixel (1 or 2), colours (2 bytes), the colours (RGBA),
        //   per layer the low then the high tiles (a colour number per pixel),
        //   and if it moves: per layer a flag per tile (moving), then per later tick, per layer, each moving
        //   tile's low and high pixels.

        internal const string ArtName = "snes_tiles_art.bin";

        internal sealed class Art
        {
            public string Path;
            public int Game;
            public int[] Offsets, Lengths;
            public uint[] Crcs;
        }

        internal static Art ReadArt(string path)
        {
            using var file = File.OpenRead(path);
            using var r = new BinaryReader(file, Encoding.UTF8);
            if (Encoding.ASCII.GetString(r.ReadBytes(8)) != "SNESLOOK") throw new InvalidDataException("not SNES Tiles art");
            int version = r.ReadByte();
            if (version != 1) throw new InvalidDataException($"SNES Tiles art version {version}");
            var art = new Art { Path = path, Game = r.ReadByte() };
            int count = r.ReadUInt16();
            art.Offsets = new int[count];
            art.Lengths = new int[count];
            art.Crcs = new uint[count];
            for (int i = 0; i < count; i++)
            {
                art.Offsets[i] = (int)r.ReadUInt32();
                art.Lengths[i] = (int)r.ReadUInt32();
                art.Crcs[i] = r.ReadUInt32();
            }
            return art;
        }

        // Is this the art of the table's looks?
        internal static bool Matches(Table table, Art art)
        {
            if (art.Game != table.Game || art.Crcs.Length != table.LookCrcs.Length) return false;
            for (int i = 0; i < art.Crcs.Length; i++)
                if (art.Crcs[i] != table.LookCrcs[i]) return false;
            return art.Crcs.Length > 0;
        }

        // A look's tiles from the bundled art: what Draw gives from the ROM, or null if the file is damaged.
        internal static Look Baked(Table table, Art art, int index)
        {
            try
            {
                var packed = new byte[art.Lengths[index]];
                using (var file = File.OpenRead(art.Path))
                {
                    file.Seek(art.Offsets[index], SeekOrigin.Begin);
                    for (int got = 0; got < packed.Length;)
                    {
                        int n = file.Read(packed, got, packed.Length - got);
                        if (n <= 0) throw new InvalidDataException("SNES Tiles art is cut short");
                        got += n;
                    }
                }
                using var r = new BinaryReader(new DeflateStream(new MemoryStream(packed), CompressionMode.Decompress));
                int tiles = r.ReadUInt16(), layers = r.ReadByte(), ticks = r.ReadByte(), wide = r.ReadByte();
                if (layers < 1 || layers > 2 || wide < 1 || wide > 2) throw new InvalidDataException("SNES Tiles art look");
                var colours = Exactly(r, r.ReadUInt16() * 4);
                var look = new Look { Tiles = tiles, Low = new byte[2][], High = new byte[2][] };
                for (int layer = 0; layer < layers; layer++)
                {
                    look.Low[layer] = new byte[tiles * 1024];
                    look.High[layer] = new byte[tiles * 1024];
                    Unpack(Exactly(r, tiles * 256 * wide), tiles * 256, wide, colours, look.Low[layer], 0);
                    Unpack(Exactly(r, tiles * 256 * wide), tiles * 256, wide, colours, look.High[layer], 0);
                }
                if (layers == 1) { look.Low[1] = look.Low[0]; look.High[1] = look.High[0]; }
                if (Crc(look) != table.LookCrcs[index]) return null;
                if (ticks > 1 && table.LookStepCrcs[index] != 0) BakedSteps(r, table, index, look, layers, ticks, wide, colours);
                return look;
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is IndexOutOfRangeException || e is ArgumentException)
            {
                return null;
            }
        }

        // The look at the later ticks of its cycle: the still tiles are the look's own.
        static void BakedSteps(BinaryReader r, Table table, int index, Look look, int layers, int count, int wide, byte[] colours)
        {
            var moving = new bool[2][];
            for (int layer = 0; layer < layers; layer++)
            {
                var flags = Exactly(r, look.Tiles);
                moving[layer] = new bool[look.Tiles];
                for (int tile = 0; tile < look.Tiles; tile++) moving[layer][tile] = flags[tile] != 0;
            }
            if (layers == 1) moving[1] = moving[0];
            var ticks = new Look[count];
            ticks[0] = look;
            uint crc = 0;
            int movingTiles = 0;
            for (int layer = 0; layer < layers; layer++)
                for (int tile = 0; tile < look.Tiles; tile++)
                    if (moving[layer][tile]) movingTiles++;
            // A tick that shows what an earlier one showed is that tick's look again: FFV's cycles run up to 64
            // ticks with fewer different pictures, and each look is a whole copy of the tiles.
            var shown = new List<(byte[] Packed, Look Look)>();
            for (int tick = 1; tick < count; tick++)
            {
                var packed = Exactly(r, movingTiles * 2 * 256 * wide);
                Look step = null;
                foreach (var (other, earlier) in shown)
                    if (((ReadOnlySpan<byte>)other).SequenceEqual(packed)) { step = earlier; break; }
                if (step == null)
                {
                    step = new Look { Tiles = look.Tiles, Low = new byte[2][], High = new byte[2][] };
                    int at = 0;
                    for (int layer = 0; layer < layers; layer++)
                    {
                        step.Low[layer] = (byte[])look.Low[layer].Clone();
                        step.High[layer] = (byte[])look.High[layer].Clone();
                        for (int tile = 0; tile < look.Tiles; tile++)
                        {
                            if (!moving[layer][tile]) continue;
                            Unpack(packed, at, 256, wide, colours, step.Low[layer], tile * 1024);
                            at += 256 * wide;
                            Unpack(packed, at, 256, wide, colours, step.High[layer], tile * 1024);
                            at += 256 * wide;
                        }
                    }
                    if (layers == 1) { step.Low[1] = step.Low[0]; step.High[1] = step.High[0]; }
                    shown.Add((packed, step));
                }
                ticks[tick] = step;
                for (int layer = 0; layer < layers; layer++)
                    for (int tile = 0; tile < look.Tiles; tile++)
                        if (moving[layer][tile])
                        {
                            crc = Crc32(step.Low[layer], tile * 1024, 1024, crc);
                            crc = Crc32(step.High[layer], tile * 1024, 1024, crc);
                        }
            }
            if (crc != table.LookStepCrcs[index]) return;
            look.Ticks = ticks;
            look.Moving = moving;
            look.TickSeconds = TickLength(table.Game);
        }

        static byte[] Exactly(BinaryReader r, int count)
        {
            var bytes = r.ReadBytes(count);
            if (bytes.Length != count) throw new InvalidDataException("SNES Tiles art is cut short");
            return bytes;
        }

        static void Unpack(byte[] packed, int count, int wide, byte[] colours, byte[] pixels, int to) =>
            Unpack(packed, 0, count, wide, colours, pixels, to);

        static void Unpack(byte[] packed, int from, int count, int wide, byte[] colours, byte[] pixels, int to)
        {
            for (int i = 0; i < count; i++, to += 4)
            {
                int c = (wide == 1 ? packed[from + i] : packed[from + 2 * i] | packed[from + 2 * i + 1] << 8) * 4;
                pixels[to] = colours[c];
                pixels[to + 1] = colours[c + 1];
                pixels[to + 2] = colours[c + 2];
                pixels[to + 3] = colours[c + 3];
            }
        }

        // --- CRC-32 (zlib's) -----------------------------------------------------------------------------------

        static readonly uint[] crcTable = MakeCrcTable();

        static uint[] MakeCrcTable()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                table[n] = c;
            }
            return table;
        }

        internal static uint Crc32(byte[] data, int at, int length, uint crc)
        {
            crc ^= 0xFFFFFFFFu;
            for (int i = at; i < at + length; i++) crc = crcTable[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
            return crc ^ 0xFFFFFFFFu;
        }
    }
}
