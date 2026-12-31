using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading.Tasks;
using Last.Battle;
using PrKit;
using UnityEngine;

namespace BattleOptions
{
    // The SNES battle backgrounds that move, as the SNES moves them: a raft's water, torches, heat waves, a train's
    // scenery. snes_art*/bg_motion_ffN.bin (tools/snes_bg_motion.py, measured in the SNES games and checked against
    // every filmed frame) lists them; a background it doesn't name stands still on the SNES.
    //
    // A background moves in two loops, a tick a SNES frame (60 a second, whatever the game's frame rate): whole pictures
    // in turn (color cycles, tile animations), and shifts, where in the picture each line comes from (waves, scrolling).
    sealed class SnesBattleMotion
    {
        internal int Width, Height, Lines;
        bool wrap;
        byte[] rgb;                 // the colors, 3 bytes each
        byte[][] pictures;          // color numbers, Width x Height from the top
        byte[] sequence;            // the picture of each tick
        short[] dx, dy;             // [tick * Lines + line]
        int shiftTicks;

        // A whole picture falling past (the sky, the waterfall): its lines a tick, else 0. A mod can slow the remaster's
        // (BackdropScroll, for players whom the motion makes ill), and then this falls slower as well.
        internal int Fall { get; private set; }

        internal int PictureCount => pictures.Length;
        internal int ShiftTicks => shiftTicks;

        static Task<Dictionary<int, SnesBattleMotion>> loading;
        static string loadingFrom;

        // The backgrounds that move, by the remaster's number (BG_FF6_14: 14). Read off the main thread from the start.
        internal static void Preload(string folder)
        {
            if (loadingFrom == folder) return;
            loadingFrom = folder;
            var file = Path.Combine(folder, $"bg_motion_ff{(int)Game.Current}.bin");
            loading = File.Exists(file) ? Task.Run(() => Read(file)) : null;
        }

        internal static SnesBattleMotion Of(string folder, string spriteName)
        {
            Preload(folder);
            if (loading == null) return null;
            try
            {
                int at = spriteName.LastIndexOf('_');
                return int.TryParse(spriteName.Substring(at + 1), out int number) && loading.Result.TryGetValue(number, out var motion) ? motion : null;
            }
            catch (Exception e)
            {
                Kit.Warn($"[snes background] {Path.GetFileName(folder)}'s movement: {e.GetBaseException().Message}; the pictures stand still");
                loading = null;
                return null;
            }
        }

        static Dictionary<int, SnesBattleMotion> Read(string file)
        {
            var all = new Dictionary<int, SnesBattleMotion>();
            using var raw = new MemoryStream();
            using (var packed = new GZipStream(File.OpenRead(file), CompressionMode.Decompress)) packed.CopyTo(raw);
            raw.Position = 0;
            using var r = new BinaryReader(raw);
            if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "BGM1") throw new InvalidDataException("not a movement file");
            for (int n = r.ReadByte(); n > 0; n--)
            {
                var numbers = r.ReadBytes(r.ReadByte());
                r.ReadInt32();
                var m = new SnesBattleMotion { Width = r.ReadUInt16(), Height = r.ReadUInt16(), wrap = r.ReadByte() != 0 };
                m.pictures = new byte[r.ReadByte()][];
                int colors = r.ReadUInt16(), ticks = r.ReadUInt16();
                m.shiftTicks = r.ReadUInt16();
                m.Lines = r.ReadUInt16();
                m.rgb = r.ReadBytes(3 * colors);
                for (int k = 0; k < m.pictures.Length; k++)
                {
                    var p = m.pictures[k] = r.ReadBytes(m.Width * m.Height);
                    if (p.Length != m.Width * m.Height) throw new InvalidDataException("cut short");
                    if (k > 0) for (int i = 0; i < p.Length; i++) p[i] ^= m.pictures[0][i];
                }
                m.sequence = r.ReadBytes(ticks);
                m.dx = Shorts(r, m.shiftTicks * m.Lines);
                m.dy = Shorts(r, m.shiftTicks * m.Lines);
                m.Fall = m.FallOf();
                foreach (byte number in numbers) all[number] = m;
            }
            return all;
        }

        int FallOf()
        {
            if (!wrap || shiftTicks < 2) return 0;
            int step = dy[Lines] - dy[0];
            for (int t = 0; t < shiftTicks; t++)
                for (int y = 0; y < Lines; y++)
                    if (dx[t * Lines + y] != 0 || dy[t * Lines + y] != (dy[0] + t * step) % Height) return 0;
            return step;
        }

        static short[] Shorts(BinaryReader r, int count)
        {
            var bytes = r.ReadBytes(2 * count);
            if (bytes.Length != 2 * count) throw new InvalidDataException("cut short");
            var to = new short[count];
            Buffer.BlockCopy(bytes, 0, to, 0, bytes.Length);
            return to;
        }

        // The colors as a picture of one line, so a mod's colors for the place (BackdropLooks) can go over them.
        internal Color32[] Colors()
        {
            var to = new Color32[rgb.Length / 3];
            for (int i = 0; i < to.Length; i++) to[i] = new Color32(rgb[3 * i], rgb[3 * i + 1], rgb[3 * i + 2], 255);
            return to;
        }

        // Whether two ticks draw the same picture
        internal bool Same(long a, long b)
        {
            if (sequence[a % sequence.Length] != sequence[b % sequence.Length]) return false;
            int s = (int)(a % shiftTicks) * Lines, t = (int)(b % shiftTicks) * Lines;
            return s == t || (new ReadOnlySpan<short>(dx, s, Lines).SequenceEqual(new ReadOnlySpan<short>(dx, t, Lines)) &&
                              new ReadOnlySpan<short>(dy, s, Lines).SequenceEqual(new ReadOnlySpan<short>(dy, t, Lines)));
        }

        // The tick's picture, 256 x Lines from the top
        // fallen: where a falling picture is, in lines, instead of the tick's own place (-1)
        internal void Draw(long tick, Color32[] colors, Color32[] to, int fallen = -1)
        {
            var picture = pictures[sequence[tick % sequence.Length]];
            int s = (int)(tick % shiftTicks) * Lines;
            for (int y = 0; y < Lines; y++)
            {
                int row = y + (fallen >= 0 ? fallen : dy[s + y]), x = dx[s + y];
                row = wrap ? row % Height : Math.Clamp(row, 0, Height - 1);      // (a shift of a picture that wraps is never negative)
                int from = row * Width, at = y * 256;
                for (int i = 0; i < 256; i++)
                {
                    to[at + i] = colors[picture[from + x]];
                    if (++x == Width) x = 0;
                }
            }
        }
    }

    // The remaster's own movement of a background (its wave over the drawn background, its picture's scrolling in the
    // sprite's shader) is off while an SNES picture shows: that one stands still or moves as on the SNES.
    static class RemasterBackdropMotion
    {
        // (the sky's and the waterfall's materials also turn their pictures upside down: _UVScrollFlipY)
        static readonly string[] Scrolls = { "_UVScrollX", "_UVScrollY", "_UVScrollFlipY", "_IsUVScroll" };
        static readonly List<(Material Material, string Name, float Was)> scrolls = new List<(Material, string, float)>();
        static BackgroundAnimController waving;
        static BattleBackgroundController controller;
        internal static string Stopped = "";
        internal static float Pace = 1f;       // how fast the picture falls against the game's own: a mod's setting

        // The speeds of the game's own falling pictures, the sky and the waterfall (their materials' _UVScrollY)
        static readonly Dictionary<string, float> OwnFalls = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
        { ["BG_FF6_08"] = -0.6f, ["BG_FF6_32"] = -0.9f };

        internal static void Stop(BattleBackgroundController bg, SpriteRenderer picture, string pictureName)
        {
            Restore();
            var names = new List<string>();
            try
            {
                var material = picture.sharedMaterial;
                foreach (var name in Scrolls)
                {
                    if (material == null || !material.HasProperty(name)) continue;
                    float own = material.GetFloat(name);
                    if (own == 0f) continue;
                    if (name == "_UVScrollY" && OwnFalls.TryGetValue(pictureName, out float normal)) Pace = Math.Clamp(own / normal, 0.05f, 1f);
                    scrolls.Add((material, name, own));
                    material.SetFloat(name, 0f);
                    names.Add($"{name} {own:0.###}");
                }
                var anim = bg.BackgroundAnimController;
                if (anim != null && anim.isRaster)
                {
                    waving = anim;
                    controller = bg;
                    anim.isRaster = false;     // a spell's own wave ends by asking this
                    bg.NotUseRasterAnimation();
                    names.Add("wave");
                }
            }
            catch (Exception e) { Hooks.WarnOnce("remasterbackdropmotion", e); }
            Stopped = string.Join(", ", names);
        }

        internal static void Restore()
        {
            foreach (var (material, name, was) in scrolls)
                try { if (material != null) material.SetFloat(name, was); } catch (Exception) { }
            scrolls.Clear();
            try
            {
                if (waving != null && controller != null)
                {
                    waving.isRaster = true;
                    var raster = controller?.RasterAnimation;
                    if (raster != null)
                    {
                        raster.SetRasterStatus(waving.rasterStatus);
                        controller.UseRasterAnimation();
                    }
                }
            }
            catch (Exception) { }       // gone with its background
            waving = null;
            controller = null;
            Pace = 1f;
            Stopped = "";
        }
    }
}
