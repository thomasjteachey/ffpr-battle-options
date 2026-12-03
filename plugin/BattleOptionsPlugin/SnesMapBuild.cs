using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace BattleOptions
{
    // SNES field maps drawn from the player's own FF6 ROM (no game code here: plugin/SnesArt.Tests compiles it too).
    // tools/snes_art.py is the Python twin (map_layers, map_inputs, map_fingerprint): snes_art.json's "maps" says which
    // SNES map a PR map remakes ({PR map id: [SNES map, dx, dy, flags]}, PR cell = SNES cell + (dx, dy); flags 1: no
    // BG2, the PR draws that parallax layer itself) and "map_fingerprint" is the hash of every used map's inputs as the
    // vanilla ROM has them, so a ROM whose maps differ draws none.
    // How the SNES field code builds a map (C0/2690, C0/27D8): map properties at ED/8F00 (33 bytes): bytes 7-12 the
    // four graphics sets (7 bits each: VRAM chars 0-255, 256-383, 384-511, 512-767; data DF/DB00 + 3-byte pointers at
    // DF/DA00) and the BG1/BG2 tilesets (16x16 formations, LZSS, pointers at DF/BA00 from DE/0000); bytes 13-16 the
    // BG1/BG2/BG3 layouts (10 bits each, LZSS, pointers at D9/CD90 from D9/D1B0); byte 23 the layers' sizes; byte 25 the
    // palette (256 bytes at ED/C480); bytes 18/19 BG2's shift in tiles.
    static class SnesMapBuild
    {
        const int Props = 0x2D8F00, LayoutPtrs = 0x19CD90, LayoutBase = 0xD9D1B0, TilesetPtrs = 0x1FBA00, TilesetBase = 0xDE0000;
        const int GfxPtrs = 0x1FDA00, GfxBase = 0xDFDB00, Palettes = 0x2DC480;
        static readonly int[] SizesTab = { 16, 32, 64, 128 };

        internal sealed class Map
        {
            public int M;
            public byte[] Raw;                 // the 33 property bytes
            public byte[][] Layouts = new byte[2][];   // BG1, BG2 (w*h tile numbers) or null
            public int[] W = new int[2], H = new int[2];
            public ushort[][] Forms = new ushort[2][];  // BG1, BG2 tilesets: [tile*4 + quarter] tile words
            public byte[][] Raws = new byte[2][];       // the tilesets as unpacked (2 KB each)
            public byte[] Vram;                // 24 KB: the four graphics sets
            public byte[] PalRaw;              // 256 bytes
        }

        // FF6's LZSS (tools/snes_maps.py lzss): 2-byte size, then per 8 items a control byte (bit set = literal), a reference
        // being 11 bits of a 2 KB window position (starting at 0x7DE) and 5 bits of length - 3
        internal static byte[] Lzss(byte[] rom, int at)
        {
            int n = rom[at] | rom[at + 1] << 8;
            var win = new byte[0x800];
            int wi = 0x7DE, i = 2;
            var outList = new List<byte>(0x1000);
            while (i < n)
            {
                int c = rom[at + i++];
                for (int bit = 0; bit < 8 && i < n; bit++)
                {
                    if ((c >> bit & 1) != 0)
                    {
                        byte v = rom[at + i++];
                        outList.Add(v); win[wi] = v; wi = (wi + 1) & 0x7FF;
                    }
                    else
                    {
                        int w = rom[at + i] | rom[at + i + 1] << 8;
                        i += 2;
                        for (int k = 0; k < (w >> 11) + 3; k++)
                        {
                            byte v = win[((w & 0x7FF) + k) & 0x7FF];
                            outList.Add(v); win[wi] = v; wi = (wi + 1) & 0x7FF;
                        }
                    }
                }
            }
            return outList.ToArray();
        }

        // HiROM: C0-FF banks are the first 4 MB
        static int FileOffset(int snes) => snes - 0xC00000;
        static int Ptr3(byte[] rom, int at) => rom[at] | rom[at + 1] << 8 | rom[at + 2] << 16;
        static int Bank(int snes) => ((snes >> 16) & 0xFF) << 16 | (snes & 0xFFFF);

        internal static Map Read(byte[] rom, int m)
        {
            var map = new Map { M = m, Raw = new byte[33] };
            Array.Copy(rom, Props + 33 * m, map.Raw, 0, 33);
            var p = map.Raw;
            uint layouts = (uint)(p[13] | p[14] << 8 | p[15] << 16 | p[16] << 24);
            int[] idx = { (int)(layouts & 0x3FF), (int)(layouts >> 10 & 0x3FF) };
            Sizes(map);
            for (int l = 0; l < 2; l++)
            {
                if (idx[l] == 0) continue;
                int a = Ptr3(rom, LayoutPtrs + 3 * idx[l]);
                var raw = Lzss(rom, FileOffset(Bank(LayoutBase + a)));
                int need = map.W[l] * map.H[l];
                if (raw.Length == 0) continue;
                // a layout shorter than the map (airship decks 6/10/13: 32x16 under 32x32) leaves the rest tile 0,
                // as tools/snes_maps.py layout_rows pads it
                map.Layouts[l] = new byte[need];
                Array.Copy(raw, map.Layouts[l], Math.Min(need, raw.Length));
            }
            // tools/snes_rooms.py look(): four 7-bit graphics sets, the BG1 tileset ((word 11) >> 2 & 0x7F), BG2 (byte 12 >> 1)
            uint g = (uint)(p[7] | p[8] << 8 | p[9] << 16 | p[10] << 24);
            int ts1 = (p[11] | p[12] << 8) >> 2 & 0x7F, ts2 = p[12] >> 1;
            int[] tss = { ts1, ts2 };
            for (int l = 0; l < 2; l++)
            {
                int a = Ptr3(rom, TilesetPtrs + 3 * tss[l]);
                var raw = Lzss(rom, FileOffset(TilesetBase + a));
                var full = new byte[2048];
                Array.Copy(raw, full, Math.Min(raw.Length, 2048));
                map.Raws[l] = full;
                map.Forms[l] = Forms(full);
            }
            // As the game loads them (C0/2690): 0x2000 bytes of each set, at characters 0, 256, 384 and 512, a later
            // set over the one before. The fourth is not loaded where it is the third again (80 maps: the opera
            // house, most rooms of towns): there characters 512-639 are the third set's second half
            // (tools/snes_tile_sources.py ff6_graphics; tools/snes_tile_emu_ff6.py checks it against the game).
            map.Vram = new byte[0x6000];
            int[] starts = { 0, 0x2000, 0x3000, 0x4000 };
            for (int k = 0; k < 4; k++)
            {
                int set = (int)(g >> 7 * k & 0x7F);
                if (k == 3 && set == (int)(g >> 14 & 0x7F)) break;
                int src = FileOffset(Bank(GfxBase + Ptr3(rom, GfxPtrs + 3 * set)));
                Array.Copy(rom, src, map.Vram, starts[k], Math.Max(0, Math.Min(0x2000, rom.Length - src)));
            }
            map.PalRaw = new byte[256];
            Array.Copy(rom, Palettes + 256 * p[25], map.PalRaw, 0, 256);
            return map;
        }

        // tools/snes_art.py map_inputs: what the picture is drawn from, in that order
        internal static byte[] Inputs(Map map)
        {
            var b = new List<byte>(40000);
            b.AddRange(map.Raw);
            for (int l = 0; l < 2; l++) if (map.Layouts[l] != null) b.AddRange(map.Layouts[l]);
            b.AddRange(map.Raws[0]); b.AddRange(map.Raws[1]);
            b.AddRange(map.Vram);
            b.AddRange(map.PalRaw);
            return b.ToArray();
        }

        internal static string Fingerprint(byte[] rom, IEnumerable<int> maps)
        {
            var all = new Dictionary<int, Map>();
            foreach (var m in new SortedSet<int>(maps)) all[m] = Read(rom, m);
            return Fingerprint(all);
        }

        internal static string Fingerprint(Dictionary<int, Map> maps)
        {
            var sorted = new SortedSet<int>(maps.Keys);
            using var sha = SHA256.Create();
            foreach (var m in sorted)
            {
                var head = Encoding.UTF8.GetBytes($"map/{m}\n");
                sha.TransformBlock(head, 0, head.Length, null, 0);
                var inp = Inputs(maps[m]);
                sha.TransformBlock(inp, 0, inp.Length, null, 0);
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            var sb = new StringBuilder();
            foreach (var x in sha.Hash) sb.Append(x.ToString("x2"));
            return sb.ToString();
        }

        // --- the bundle (no ROM on the player's machine: snes_art/maps.bin, drawn with the sprites by SnesArt.Tests) ---
        // gzip of: "SNESMAPS", int version 1, int blob count, the blobs (int length + bytes: each distinct property block,
        // layout, tileset, VRAM and palette once; maps share graphics), int map count, per map: int m and 7 blob indexes
        // (properties, BG1 layout, BG2 layout, BG1 tileset, BG2 tileset, VRAM, palette; -1 none). Unpack gives the same
        // Map objects Read does (the fingerprint is checked on them).
        internal static byte[] Pack(byte[] rom, IEnumerable<int> maps)
        {
            var blobs = new List<byte[]>();
            var index = new Dictionary<string, int>();
            int Blob(byte[] b)
            {
                if (b == null) return -1;
                var key = Convert.ToBase64String(SHA256.HashData(b)) + b.Length;
                if (!index.TryGetValue(key, out var i)) { i = blobs.Count; blobs.Add(b); index[key] = i; }
                return i;
            }
            var rows = new List<int[]>();
            foreach (var m in new SortedSet<int>(maps))
            {
                var map = Read(rom, m);
                rows.Add(new[] { m, Blob(map.Raw), Blob(map.Layouts[0]), Blob(map.Layouts[1]), Blob(map.Raws[0]), Blob(map.Raws[1]), Blob(map.Vram), Blob(map.PalRaw) });
            }
            using var ms = new System.IO.MemoryStream();
            using (var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionLevel.Optimal, true))
            using (var w = new System.IO.BinaryWriter(gz))
            {
                w.Write(Encoding.ASCII.GetBytes("SNESMAPS"));
                w.Write(1);
                w.Write(blobs.Count);
                foreach (var b in blobs) { w.Write(b.Length); w.Write(b); }
                w.Write(rows.Count);
                foreach (var r in rows) foreach (var v in r) w.Write(v);
            }
            return ms.ToArray();
        }

        internal static Dictionary<int, Map> Unpack(byte[] packed)
        {
            using var gz = new System.IO.Compression.GZipStream(new System.IO.MemoryStream(packed), System.IO.Compression.CompressionMode.Decompress);
            using var r = new System.IO.BinaryReader(gz);
            if (Encoding.ASCII.GetString(r.ReadBytes(8)) != "SNESMAPS" || r.ReadInt32() != 1) throw new System.IO.InvalidDataException("not a maps bundle (version 1)");
            var blobs = new byte[r.ReadInt32()][];
            for (int i = 0; i < blobs.Length; i++) blobs[i] = r.ReadBytes(r.ReadInt32());
            var outMaps = new Dictionary<int, Map>();
            int n = r.ReadInt32();
            for (int k = 0; k < n; k++)
            {
                var v = new int[8];
                for (int j = 0; j < 8; j++) v[j] = r.ReadInt32();
                byte[] B(int i) => i < 0 ? null : blobs[i];
                var map = new Map { M = v[0], Raw = B(v[1]), Vram = B(v[6]), PalRaw = B(v[7]) };
                Sizes(map);
                map.Layouts[0] = B(v[2]); map.Layouts[1] = B(v[3]);
                map.Raws[0] = B(v[4]); map.Raws[1] = B(v[5]);
                map.Forms[0] = Forms(map.Raws[0]); map.Forms[1] = Forms(map.Raws[1]);
                outMaps[map.M] = map;
            }
            return outMaps;
        }

        static void Sizes(Map map)
        {
            var p = map.Raw;
            map.W[0] = SizesTab[p[23] >> 6 & 3]; map.H[0] = SizesTab[p[23] >> 4 & 3];
            map.W[1] = SizesTab[p[23] >> 2 & 3]; map.H[1] = SizesTab[p[23] & 3];
        }

        static ushort[] Forms(byte[] full)
        {
            var f = new ushort[1024];
            for (int t = 0; t < 256; t++)
                for (int q = 0; q < 4; q++) f[t * 4 + q] = (ushort)(full[q * 256 + t] | full[(q + 4) * 256 + t] << 8);
            return f;
        }

        // The SNES map as a W x H (PR cells) picture: PR cell (x, y) shows SNES cell (x - dx, y - dy), wrapped (the SNES's
        // tilemaps wrap). Two RGBA pictures, top-down rows, 16 px a cell: low (priority 0: under the characters) and high
        // (priority 1: over them); BG2 under BG1 within each; colour 0 of a 16-colour row is clear.
        internal static (byte[] Low, byte[] High) Draw(Map map, int W, int H, int dx, int dy, bool bg2)
        {
            int pw = W * 16;
            var low = new byte[W * H * 1024];
            var high = new byte[W * H * 1024];
            var pal = new byte[128 * 4];
            for (int i = 0; i < 128; i++)
            {
                int c = map.PalRaw[2 * i] | map.PalRaw[2 * i + 1] << 8;
                pal[4 * i] = (byte)((c & 31) << 3); pal[4 * i + 1] = (byte)((c >> 5 & 31) << 3); pal[4 * i + 2] = (byte)((c >> 10 & 31) << 3); pal[4 * i + 3] = 255;
            }
            var chars = new Dictionary<int, byte[]>();
            byte[] Char(int n)
            {
                if (chars.TryGetValue(n, out var px)) return px;
                px = new byte[64];
                int o = 32 * n;
                if (o + 32 <= map.Vram.Length)
                    for (int y = 0; y < 8; y++)
                    {
                        int p0 = map.Vram[o + 2 * y], p1 = map.Vram[o + 2 * y + 1], p2 = map.Vram[o + 16 + 2 * y], p3 = map.Vram[o + 17 + 2 * y];
                        for (int x = 0; x < 8; x++)
                        {
                            int s = 7 - x;
                            px[y * 8 + x] = (byte)((p0 >> s & 1) | (p1 >> s & 1) << 1 | (p2 >> s & 1) << 2 | (p3 >> s & 1) << 3);
                        }
                    }
                chars[n] = px;
                return px;
            }
            int sx2 = (sbyte)map.Raw[18], sy2 = (sbyte)map.Raw[19];
            for (int pass = 0; pass < 2; pass++)
            {
                int l = pass == 0 ? 1 : 0;   // BG2 first, BG1 over it
                if (l == 1 && !bg2) continue;
                var lay = map.Layouts[l];
                if (lay == null) continue;
                int w = map.W[l], h = map.H[l];
                int sx = l == 1 ? sx2 : 0, sy = l == 1 ? sy2 : 0;
                var form = map.Forms[l];
                for (int y = 0; y < H; y++)
                    for (int x = 0; x < W; x++)
                    {
                        int tile = lay[Mod(y - dy + sy, h) * w + Mod(x - dx + sx, w)];
                        for (int q = 0; q < 4; q++)
                        {
                            int word = form[tile * 4 + q];
                            var px = Char(word & 0x3FF);
                            var dst = (word & 0x2000) != 0 ? high : low;
                            int pb = (word >> 10 & 7) * 16;
                            bool hf = (word & 0x4000) != 0, vf = (word & 0x8000) != 0;
                            for (int yy = 0; yy < 8; yy++)
                            {
                                int row = (vf ? 7 - yy : yy) * 8;
                                int o = ((y * 16 + 8 * (q >> 1) + yy) * pw + x * 16 + 8 * (q & 1)) * 4;
                                for (int xx = 0; xx < 8; xx++)
                                {
                                    int c = px[row + (hf ? 7 - xx : xx)];
                                    if (c == 0) continue;
                                    int s = (pb + c) * 4, d = o + 4 * xx;
                                    dst[d] = pal[s]; dst[d + 1] = pal[s + 1]; dst[d + 2] = pal[s + 2]; dst[d + 3] = 255;
                                }
                            }
                        }
                    }
            }
            return (low, high);
        }

        static int Mod(int a, int b) { int r = a % b; return r < 0 ? r + b : r; }
    }
}
