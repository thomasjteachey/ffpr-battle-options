using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading.Tasks;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Last.Entity.Field;
using PrKit;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BattleOptions
{
    // SNES Tiles by repainting: the PR's map textures with SNES art painted into their own tile slots. The map's
    // cells, layers, doors, chests, events and water are the game's own; only the texture a layer draws from is a
    // painted copy. snes_repaint.bin (workshop tools/snes_tile_repaint.py: write_bin) lists, per PR texture, the
    // slots to paint: each a 16 x 16 overlay of SNES colours (alpha 255 paints the pixel, at the PR pixel's own
    // alpha, or opaque where the PR's tile is see-through: a coast's foam; alpha 0 keeps the PR's pixel), or the
    // replacement texture's RGBA pixels when the pack supplies them directly. It also contains the
    // frames of the SNES's own animation where its picture moves, redrawn at the SNES's pace. A room whose SNES
    // picture differs from what most rooms of its texture show (FF V's Wind Shrine shares its texture with purple
    // rooms) has its own slots on top, and gets a copy of its own. No PR pixel ships in the file, and a map another
    // mod has re-laid keeps working: only the art is changed.
    // A texture is known by its name, its size and a CRC of the PR's pixels (one name can be two textures: FF V's
    // two world maps' wmap_chip_001); if the pixels differ (another mod), the map ids that use it decide, or the
    // only texture of that name.
    // The PR draws its water's highlights with the room's lowest layer's own shader; in the rooms the file lists
    // (the SNES picture covers their water) that layer is drawn with the plain tile shader instead.
    // Slot 0 is never painted: a cell with no tile draws from it, in every layer.
    // With snes_tiles.bin beside the file (SNES Tiles hybrid, 0.5.71) SnesMaps redirects the few cells of a room
    // where one picture per slot cannot match the SNES (a shadow on the sand, a cliff's edges): it starts its copy
    // of the texture from the painted one (Base), and the painted copy's moving pictures go on in its copy too
    // (Follow), but in the slots it draws its own pictures into. A material showing SnesMaps' copy is left alone.
    // So is a room or a texture a mod draws itself (ModTiles).
    static class SnesRepaint
    {
        internal const string FileName = "snes_repaint.bin";
        const int TileSize = 16, ApplyEveryFrames = 30, OverlayBytes = TileSize * TileSize * 4;
        const string WaterShader = "Last/MapWaterOpaqueTileShader", PlainShader = "Last/MapOpaqueTileShader";

        sealed class Entry
        {
            public string Name;
            public int Width, Height;
            public uint Crc;
            public int[] Maps;
            public long Offset;
            public int Length;
            public bool ReplaceRgba;
            public Block Block;         // read the first time a layer shows the texture
        }

        sealed class Record
        {
            public int Slot;
            public byte[][] Frames;     // overlays
            public byte[] Order;        // frame per tick (null: one frame)
        }

        sealed class Block
        {
            public float TickSeconds;
            public int Ticks;
            public List<Record> Slots = new();
            public Dictionary<int, List<Record>> Rooms = new();
        }

        sealed class Data
        {
            public string Path, Status;
            public int Game;
            public Dictionary<string, List<Entry>> ByName = new();
            public HashSet<int> Plain = new();
        }

        // The moving pictures of one painted texture: each frame of each is written over its slot when its turn comes.
        // (Not Graphics.CopyTexture: it scales a region by the texture quality setting, and lands in the wrong place.)
        sealed class Motion
        {
            public int[] X, Y;
            public Il2CppStructArray<Color32>[][] Frames;   // [picture][frame]: 16 x 16, over the PR's own pixels
            public byte[][] FrameOfTick;                    // [picture][tick] -> frame
            public int Ticks, Shown = -1;
            public float TickSeconds;
        }

        sealed class Painted
        {
            public Texture Source;
            public Texture2D Texture;
            public Entry Entry;
            public int Room;            // the room it is painted for, -1: every room without slots of its own
            public Motion Motion;
            public int Slots;
            public string How;
        }

        static readonly Dictionary<int, MapLayerMesh> layers = new();
        static readonly Dictionary<int, (Texture Source, Entry Entry, string How)> chosen = new();   // by PR texture; Entry null: none
        static readonly Dictionary<(int Source, int Room), Painted> painted = new();
        static readonly Dictionary<int, Painted> ours = new();          // by the painted copy's instance id
        static readonly Dictionary<int, Material> shown = new();        // materials showing a painted copy
        static readonly Dictionary<int, (Material Material, Shader Shader, Texture Texture)> plained = new();
        static readonly Dictionary<Texture2D, Motion> followers = new();  // SnesMaps' copies, with our moving pictures
        static Shader plain;
        static Task<Data> loading;
        static Data data;
        static bool enabled, dirty, showPr;
        static int mapId = -1, framesSinceApply;
        static readonly ModTiles mods = new();
        static string status = "not loaded";

        // A zero-length file is the mode withdrawn: a release that drops the repaint for a game ships it empty, since
        // players unzip over the old version and a file left out of the zip stays behind (0.5.73: FF IV, FF VI).
        internal static bool Offered(string folder) => Present(Path.Combine(folder, FileName));

        internal static bool Present(string path) => new FileInfo(path) is { Exists: true, Length: > 0 };

        internal static void Install(Harmony h)
        {
            if (!Patching.Patch(h, Patching.Find(typeof(MapLayerMesh), "CreatePolygonMesh", 2), typeof(SnesRepaint),
                    postfix: nameof(MeshCreated)))
                Kit.Warn("[snes repaint] map mesh creation hook unavailable");
            if (!Patching.Patch(h, Patching.Find(typeof(MapLayerMesh), "SetupMesh", 4), typeof(SnesRepaint),
                    postfix: nameof(MeshSetup)))
                Kit.Warn("[snes repaint] map mesh setup hook unavailable");
            Patching.Patch(h, Patching.Find(typeof(MapLayerMesh), "Destroy", 0), typeof(SnesRepaint),
                prefix: nameof(MeshDestroyed));
        }

        public static void MeshCreated(MapLayerMesh __instance)
        {
            if (__instance == null) return;
            layers[__instance.GetInstanceID()] = __instance;
            dirty = true;
        }

        // SetupMesh gives the material the game's texture back: the painted copy goes straight back on (no frame of
        // PR art) when it is this room's, or the layer is looked at on the next Apply.
        public static void MeshSetup(MapLayerMesh __instance)
        {
            if (__instance == null) return;
            layers[__instance.GetInstanceID()] = __instance;
            dirty = true;
            if (!enabled) return;
            var material = __instance.meshRenderer?.sharedMaterial;
            var source = material?.mainTexture;
            if (source == null || !mods.Free(source.name) || !chosen.TryGetValue(source.GetInstanceID(), out var choice) || choice.Entry == null) return;
            if (painted.TryGetValue((source.GetInstanceID(), RoomOf(choice.Entry)), out var known) && known.Texture != null)
            {
                material.mainTexture = known.Texture;
                shown[material.GetInstanceID()] = material;
            }
        }

        public static void MeshDestroyed(MapLayerMesh __instance)
        {
            if (__instance != null && layers.Remove(__instance.GetInstanceID())) dirty = true;
        }

        internal static void Update(bool setting, string folder)
        {
            bool wanted = setting && !showPr;
            if (enabled != wanted)
            {
                enabled = wanted;
                dirty = true;
                if (!enabled) RestoreAll();
            }
            if (!enabled) return;
            if (data == null)
            {
                loading ??= Task.Run(() => Load(Path.Combine(folder, FileName)));
                if (!loading.IsCompleted) return;
                data = loading.Result;
                status = data.Status;
                Kit.Info($"[snes repaint] {status}");
                dirty = true;
            }
            int nextMap = MapScripts.MapId;
            if (mods.Look(nextMap) || nextMap != mapId)
            {
                mapId = nextMap;
                dirty = true;
            }
            if (mods.Settling) return;
            try
            {
                if (dirty || ++framesSinceApply >= ApplyEveryFrames)
                {
                    dirty = false;
                    framesSinceApply = 0;
                    Apply();
                }
                Animate();
            }
            catch (Exception e)
            {
                Kit.Warn($"[snes repaint] {e.GetType().Name}: {e.Message}");
            }
        }

        static Data Load(string path)
        {
            var result = new Data { Path = path };
            try
            {
                using var r = new BinaryReader(File.OpenRead(path), Encoding.UTF8);
                if (Encoding.ASCII.GetString(r.ReadBytes(8)) != "SNESPNT\0") throw new InvalidDataException("not SNES Tiles repaint data");
                int version = r.ReadByte();
                if (version is not (1 or 2)) throw new InvalidDataException($"repaint data version {version}");
                result.Game = r.ReadByte();
                if (result.Game != (int)Game.Current)
                {
                    result.Status = $"{FileName} is for FF{result.Game}";
                    return result;
                }
                int count = r.ReadUInt16();
                for (int i = 0; i < count; i++)
                {
                    var entry = new Entry { Name = Encoding.UTF8.GetString(r.ReadBytes(r.ReadByte())) };
                    entry.Width = r.ReadUInt16();
                    entry.Height = r.ReadUInt16();
                    entry.Crc = r.ReadUInt32();
                    entry.Maps = new int[r.ReadUInt16()];
                    for (int m = 0; m < entry.Maps.Length; m++) entry.Maps[m] = r.ReadUInt16();
                    entry.Offset = r.ReadUInt32();
                    entry.Length = (int)r.ReadUInt32();
                    entry.ReplaceRgba = version == 2;
                    if (!result.ByName.TryGetValue(entry.Name, out var list)) result.ByName[entry.Name] = list = new List<Entry>();
                    list.Add(entry);
                }
                int plainCount = r.ReadUInt16();
                for (int i = 0; i < plainCount; i++) result.Plain.Add(r.ReadUInt16());
                result.Status = $"{count} textures to repaint, {plainCount} rooms with SNES water";
            }
            catch (Exception e)
            {
                result.ByName.Clear();
                result.Status = $"{FileName}: {e.Message}";
            }
            return result;
        }

        static Block ReadBlock(Entry entry)
        {
            byte[] bytes;
            using (var file = File.OpenRead(data.Path))
            {
                file.Position = entry.Offset;
                var packed = new byte[entry.Length];
                int read = 0;
                while (read < packed.Length)
                {
                    int n = file.Read(packed, read, packed.Length - read);
                    if (n <= 0) throw new EndOfStreamException();
                    read += n;
                }
                using var inflate = new DeflateStream(new MemoryStream(packed), CompressionMode.Decompress);
                using var unpacked = new MemoryStream();
                inflate.CopyTo(unpacked);
                bytes = unpacked.ToArray();
            }
            using var r = new BinaryReader(new MemoryStream(bytes));
            var block = new Block { TickSeconds = r.ReadSingle(), Ticks = r.ReadUInt16() };
            ReadRecords(r, block.Ticks, r.ReadUInt16(), block.Slots);
            int rooms = r.ReadUInt16();
            for (int i = 0; i < rooms; i++)
            {
                int room = r.ReadUInt16();
                var list = new List<Record>();
                ReadRecords(r, block.Ticks, r.ReadUInt16(), list);
                block.Rooms[room] = list;
            }
            return block;
        }

        static void ReadRecords(BinaryReader r, int ticks, int count, List<Record> into)
        {
            for (int i = 0; i < count; i++)
            {
                var record = new Record { Slot = r.ReadUInt16() };
                int frames = r.ReadByte();
                if (frames > 1) record.Order = r.ReadBytes(ticks);
                record.Frames = new byte[frames][];
                for (int f = 0; f < frames; f++) record.Frames[f] = r.ReadBytes(OverlayBytes);
                into.Add(record);
            }
        }

        static int RoomOf(Entry entry) => entry.Block != null && entry.Block.Rooms.ContainsKey(mapId) ? mapId : -1;

        static void Apply()
        {
            var showing = new HashSet<(int Source, int Room)>();
            var dead = new List<int>();
            foreach (var (id, layer) in layers)
            {
                if (layer == null) { dead.Add(id); continue; }
                var material = layer.meshRenderer?.sharedMaterial;
                var current = material?.mainTexture;
                if (current == null) continue;
                if (SnesMaps.Owns(current))
                {
                    shown[material.GetInstanceID()] = material;     // (its water, below)
                    continue;
                }
                var source = ours.TryGetValue(current.GetInstanceID(), out var was) ? was.Source : current;
                if (source == null) continue;
                var paint = PaintedFor(source);
                if (paint == null)
                {
                    if (was != null) material.mainTexture = source;
                    shown.Remove(material.GetInstanceID());
                    continue;
                }
                if (current != paint.Texture) material.mainTexture = paint.Texture;
                shown[material.GetInstanceID()] = material;
                showing.Add((source.GetInstanceID(), paint.Room));
            }
            foreach (int id in dead) layers.Remove(id);
            foreach (var (id, material) in new List<KeyValuePair<int, Material>>(shown))
                if (material == null || material.mainTexture == null ||
                    (!ours.ContainsKey(material.mainTexture.GetInstanceID()) && !SnesMaps.Owns(material.mainTexture)))
                    shown.Remove(id);
            // painted copies no layer shows any more go (a room's are painted again when it comes back)
            foreach (var (key, paint) in new List<KeyValuePair<(int, int), Painted>>(painted))
                if (!showing.Contains(key))
                {
                    painted.Remove(key);
                    if (paint.Texture != null)
                    {
                        ours.Remove(paint.Texture.GetInstanceID());
                        Object.Destroy(paint.Texture);
                    }
                }
            foreach (var id in new List<int>(chosen.Keys))
                if (chosen[id].Source == null) chosen.Remove(id);
            PlainWater();
        }

        // This room's water drawn without the PR's highlights where its SNES picture covers it; every other material
        // gets its water shader back (only while it still shows the texture it was taken on: the game gives a
        // material the next map's shader itself, and a water shader put back over that map drew water across it).
        static void PlainWater()
        {
            bool wanted = enabled && data != null && data.Plain.Contains(mapId);
            if (wanted)
                foreach (var material in shown.Values)
                {
                    var shader = material.shader;
                    if (shader == null || shader.name != WaterShader) continue;
                    plain ??= FindPlainShader();
                    if (plain == null) break;
                    plained[material.GetInstanceID()] = (material, shader, material.mainTexture);
                    material.shader = plain;
                }
            foreach (var (id, water) in new List<KeyValuePair<int, (Material Material, Shader Shader, Texture Texture)>>(plained))
            {
                if (wanted && water.Material != null && shown.ContainsKey(id)) continue;
                if (water.Material != null && water.Material.shader == plain)
                {
                    var now = water.Material.mainTexture;
                    bool same = now == water.Texture ||
                                (now != null && water.Texture != null && ours.TryGetValue(water.Texture.GetInstanceID(), out var p) && p.Source == now) ||
                                (now != null && water.Texture != null && SnesMaps.SourceOf(water.Texture) == now);
                    if (same) water.Material.shader = water.Shader;
                }
                plained.Remove(id);
            }
        }

        static Shader FindPlainShader()
        {
            foreach (var layer in layers.Values)
            {
                var shader = layer == null ? null : layer.meshRenderer?.sharedMaterial?.shader;
                if (shader != null && shader.name == PlainShader) return shader;
            }
            return Shader.Find(PlainShader);
        }

        // The painted copy of a PR texture for this room, made the first time a layer shows it; null if the file has
        // nothing for it, or a mod draws it itself.
        static Painted PaintedFor(Texture source)
        {
            if (!mods.Free(source.name)) return null;
            int id = source.GetInstanceID();
            byte[] pixels = null;
            if (!chosen.TryGetValue(id, out var choice))
            {
                choice = (source, null, null);
                if (data != null && data.ByName.TryGetValue(source.name, out var candidates))
                {
                    var sized = candidates.FindAll(e => e.Width == source.width && e.Height == source.height);
                    if (sized.Count > 0)
                    {
                        try
                        {
                            pixels = ReadBack(source);
                            var (entry, how) = Choose(sized, Crc32(pixels));
                            if (entry != null) entry.Block ??= ReadBlock(entry);
                            choice = (source, entry, how);
                            if (entry == null) Kit.Info($"[snes repaint] {source.name}: {how}; it keeps the PR's art");
                        }
                        catch (Exception e)
                        {
                            Kit.Warn($"[snes repaint] {source.name}: {e.GetType().Name}: {e.Message}; it keeps the PR's art");
                        }
                    }
                }
                chosen[id] = choice;
            }
            if (choice.Entry == null) return null;
            int room = RoomOf(choice.Entry);
            if (painted.TryGetValue((id, room), out var known)) return known;
            Painted result = null;
            try
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                result = Paint(source, pixels ?? ReadBack(source), choice.Entry, room, choice.How);
                Kit.Info($"[snes repaint] {source.name} ({result.How}{(room >= 0 ? $", room {room}'s own" : "")}): {result.Slots} slots" +
                         $"{(result.Motion == null ? "" : $", {result.Motion.X.Length} moving")} in {clock.Elapsed.TotalMilliseconds:0.0} ms");
                painted[(id, room)] = result;
                ours[result.Texture.GetInstanceID()] = result;
            }
            catch (Exception e)
            {
                Kit.Warn($"[snes repaint] {source.name}: {e.GetType().Name}: {e.Message}; it keeps the PR's art");
                chosen[id] = (source, null, e.Message);
            }
            return result;
        }

        static (Entry, string) Choose(List<Entry> candidates, uint crc)
        {
            var entry = candidates.Find(e => e.Crc == crc);
            if (entry != null) return (entry, "same pixels");
            entry = candidates.Find(e => Array.IndexOf(e.Maps, mapId) >= 0);
            if (entry != null) return (entry, $"pixels differ (crc {crc:x8}); map {mapId}");
            if (candidates.Count == 1) return (candidates[0], $"pixels differ (crc {crc:x8}); the only one of its name");
            return (null, $"pixels differ (crc {crc:x8}) and map {mapId} is none of its maps");
        }

        // The PR texture's pixels (RGBA, its stored row order), through a render texture when it is not readable.
        static byte[] ReadBack(Texture source)
        {
            int width = source.width, height = source.height;
            var original = source.TryCast<Texture2D>();
            if (original != null && original.isReadable && original.format == TextureFormat.RGBA32)
                return original.GetRawTextureData();
            var copy = new Texture2D(width, height, TextureFormat.RGBA32, false);
            var previous = RenderTexture.active;
            var target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32);
            try
            {
                Graphics.Blit(source, target);
                RenderTexture.active = target;
                copy.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                return copy.GetRawTextureData();
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                Object.Destroy(copy);
            }
        }

        static Painted Paint(Texture source, byte[] pr, Entry entry, int room, string how)
        {
            int width = source.width, height = source.height;
            var pixels = (byte[])pr.Clone();
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                name = source.name + ".snes",
                filterMode = source.filterMode,
                wrapModeU = source.wrapModeU,
                wrapModeV = source.wrapModeV,
                hideFlags = HideFlags.HideAndDontSave
            };
            try
            {
                var result = new Painted { Source = source, Texture = texture, Entry = entry, Room = room, How = how };
                var block = entry.Block;
                // this room's own slots over the shared ones
                var records = new Dictionary<int, Record>();
                foreach (var record in block.Slots) records[record.Slot] = record;
                if (room >= 0)
                    foreach (var record in block.Rooms[room]) records[record.Slot] = record;
                var moving = new List<(int X, int Y, byte[] Order, Il2CppStructArray<Color32>[] Frames)>();
                int columns = width / TileSize;
                foreach (var record in records.Values)
                {
                    int x = record.Slot % columns * TileSize, y = record.Slot / columns * TileSize;
                    if (record.Slot == 0 || y + TileSize > height) continue;
                    result.Slots++;
                    if (record.Order != null)
                    {
                        var frames = new Il2CppStructArray<Color32>[record.Frames.Length];
                        for (int f = 0; f < frames.Length; f++)
                        {
                            var tile = new Il2CppStructArray<Color32>(TileSize * TileSize);
                            for (int row = 0; row < TileSize; row++)
                                for (int col = 0; col < TileSize; col++)
                                    tile[row * TileSize + col] = PaintPixel(pr, ((y + row) * width + x + col) * 4,
                                        record.Frames[f], (row * TileSize + col) * 4, entry.ReplaceRgba);
                            frames[f] = tile;
                        }
                        moving.Add((x, y, record.Order, frames));
                    }
                    var first = record.Frames[record.Order != null ? record.Order[0] : 0];
                    for (int row = 0; row < TileSize; row++)
                        for (int col = 0; col < TileSize; col++)
                        {
                            int at = ((y + row) * width + x + col) * 4;
                            var c = PaintPixel(pr, at, first, (row * TileSize + col) * 4, entry.ReplaceRgba);
                            pixels[at] = c.r; pixels[at + 1] = c.g; pixels[at + 2] = c.b; pixels[at + 3] = c.a;
                        }
                }
                if (moving.Count > 0)
                {
                    var motion = new Motion
                    {
                        Ticks = block.Ticks, TickSeconds = block.TickSeconds, X = new int[moving.Count], Y = new int[moving.Count],
                        Frames = new Il2CppStructArray<Color32>[moving.Count][], FrameOfTick = new byte[moving.Count][]
                    };
                    for (int k = 0; k < moving.Count; k++)
                        (motion.X[k], motion.Y[k], motion.FrameOfTick[k], motion.Frames[k]) = moving[k];
                    result.Motion = motion;
                }
                texture.LoadRawTextureData(pixels);
                texture.Apply(false, false);       // kept readable: the moving pictures are written into it later
                return result;
            }
            catch
            {
                Object.Destroy(texture);
                throw;
            }
        }

        static Color32 PaintPixel(byte[] pixels, int at, byte[] overlay, int o, bool replaceRgba)
        {
            if (replaceRgba) return new Color32(overlay[o], overlay[o + 1], overlay[o + 2], overlay[o + 3]);
            if (overlay[o + 3] == 0) return new Color32(pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]);
            byte alpha = pixels[at + 3] == 0 ? (byte)255 : pixels[at + 3];
            return new Color32(overlay[o], overlay[o + 1], overlay[o + 2], alpha);
        }

        static void Animate()
        {
            foreach (var paint in painted.Values)
            {
                var motion = paint.Motion;
                if (motion == null || paint.Texture == null) continue;
                Show(paint.Texture, motion, (int)(Time.time / motion.TickSeconds) % motion.Ticks);
            }
            List<Texture2D> gone = null;
            foreach (var (copy, motion) in followers)
            {
                if (copy == null) { (gone ??= new()).Add(copy); continue; }
                Show(copy, motion, (int)(Time.time / motion.TickSeconds) % motion.Ticks);
            }
            if (gone != null) foreach (var copy in gone) followers.Remove(copy);
        }

        // The PR texture a painted copy was painted from (any other texture: itself).
        internal static Texture SourceOf(Texture texture) =>
            texture != null && ours.TryGetValue(texture.GetInstanceID(), out var paint) && paint.Source != null ? paint.Source : texture;

        // This room's painted copy of a PR texture, for SnesMaps to start its own copy from; null when it has none.
        internal static Texture2D Base(Texture source)
        {
            if (!enabled || data == null || source == null) return null;
            try { return PaintedFor(source)?.Texture; }
            catch (Exception e)
            {
                Kit.Warn($"[snes repaint] {source.name}: {e.GetType().Name}: {e.Message}");
                return null;
            }
        }

        // SnesMaps' copy of source, made from Base: our moving pictures are redrawn in it too, but in the slots it
        // draws its own pictures into (taken).
        internal static void Follow(Texture2D copy, Texture source, ICollection<int> taken)
        {
            if (copy == null || source == null || !chosen.TryGetValue(source.GetInstanceID(), out var choice) || choice.Entry == null) return;
            if (!painted.TryGetValue((source.GetInstanceID(), RoomOf(choice.Entry)), out var paint) || paint.Motion == null) return;
            var motion = paint.Motion;
            int columns = source.width / TileSize;
            var keep = new List<int>();
            for (int k = 0; k < motion.X.Length; k++)
                if (!taken.Contains(motion.Y[k] / TileSize * columns + motion.X[k] / TileSize)) keep.Add(k);
            if (keep.Count == 0) return;
            var mine = new Motion
            {
                Ticks = motion.Ticks, TickSeconds = motion.TickSeconds, X = new int[keep.Count], Y = new int[keep.Count],
                Frames = new Il2CppStructArray<Color32>[keep.Count][], FrameOfTick = new byte[keep.Count][]
            };
            for (int i = 0; i < keep.Count; i++)
            {
                int k = keep[i];
                (mine.X[i], mine.Y[i], mine.Frames[i], mine.FrameOfTick[i]) = (motion.X[k], motion.Y[k], motion.Frames[k], motion.FrameOfTick[k]);
            }
            followers[copy] = mine;
        }

        internal static void Unfollow(Texture2D copy)
        {
            if (copy != null) followers.Remove(copy);
        }

        static void Show(Texture2D texture, Motion motion, int tick)
        {
            if (tick == motion.Shown) return;
            bool changed = false;
            for (int k = 0; k < motion.X.Length; k++)
            {
                int frame = motion.FrameOfTick[k][tick];
                if (motion.Shown >= 0 && frame == motion.FrameOfTick[k][motion.Shown]) continue;
                texture.SetPixels32(motion.X[k], motion.Y[k], TileSize, TileSize, motion.Frames[k][frame]);
                changed = true;
            }
            motion.Shown = tick;
            if (changed) texture.Apply(false, false);
        }

        static void RestoreAll()
        {
            foreach (var material in shown.Values)
            {
                var current = material == null ? null : material.mainTexture;
                if (current != null && ours.TryGetValue(current.GetInstanceID(), out var paint) && paint.Source != null)
                    material.mainTexture = paint.Source;
            }
            shown.Clear();
            PlainWater();
            foreach (var paint in painted.Values)
                if (paint.Texture != null) Object.Destroy(paint.Texture);
            painted.Clear();
            followers.Clear();
            ours.Clear();
            chosen.Clear();
        }

        static uint[] crcTable;
        static uint Crc32(byte[] bytes)
        {
            if (crcTable == null)
            {
                var table = new uint[256];
                for (uint n = 0; n < 256; n++)
                {
                    uint c = n;
                    for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                    table[n] = c;
                }
                crcTable = table;
            }
            uint crc = 0xFFFFFFFFu;
            foreach (byte b in bytes) crc = crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return crc ^ 0xFFFFFFFFu;
        }

        // bo snesmap [pr|snes|redo|mesh|dump DIR]: the state, the PR's own art for a look, the renderers drawing map
        // textures, or each painted texture as a PNG.
        internal static string Harness(string[] args)
        {
            if (args.Length > 1)
            {
                if (args[1] == "pr") showPr = true;
                if (args[1] == "snes") showPr = false;
                if (args[1] == "redo") { RestoreAll(); dirty = true; }
                if (args[1] == "dump" && args.Length > 2) return Dump(args[2]);
                if (args[1] == "mesh") return DescribeRenderers();
            }
            var names = new List<string>();
            int moving = 0;
            foreach (var paint in painted.Values)
            {
                names.Add($"{paint.Source?.name}{(paint.Room >= 0 ? $" room {paint.Room}" : "")} {paint.Slots} slots ({paint.How})");
                if (paint.Motion != null) moving += paint.Motion.X.Length;
            }
            return $"SNES tiles (repaint): {status}; enabled {enabled}; map {MapScripts.MapId}; {shown.Count} materials repainted; " +
                   $"{plained.Count} without water highlights; {moving} moving pictures; textures [{string.Join(", ", names)}]{mods.Describe()}" +
                   (SnesArt.TilesRedirected ? $"; {SnesMaps.Summary()}" : "");
        }

        // For the harness: every renderer in the scene that draws from a map texture (or a painted copy), with its shader.
        static string DescribeRenderers()
        {
            var lines = new List<string>();
            foreach (var renderer in Object.FindObjectsOfType<Renderer>())
            {
                if (renderer == null) continue;
                var material = renderer.sharedMaterial;
                var texture = material == null ? null : material.mainTexture;
                if (texture == null || !texture.name.Contains("chip")) continue;
                var mesh = renderer.GetComponent<MapLayerMesh>();
                var t = renderer.transform;
                string path = t.name;
                for (var up = t.parent; up != null && path.Length < 120; up = up.parent) path = up.name + "/" + path;
                lines.Add($"{renderer.GetIl2CppType().Name} {path} z {t.position.z:0.###} enabled {renderer.enabled} " +
                          $"shader {material.shader?.name} texture {texture.name} #{texture.GetInstanceID()} " +
                          $"{(mesh != null ? "layer" : "object")}");
            }
            lines.Sort(StringComparer.Ordinal);
            return lines.Count == 0 ? "no map renderers" : string.Join("\n", lines);
        }

        static string Dump(string folder)
        {
            Directory.CreateDirectory(folder);
            var names = new List<string>();
            foreach (var paint in painted.Values)
            {
                if (paint.Texture == null) continue;
                if (paint.Motion != null)       // moving pictures at the start of their cycle
                {
                    paint.Motion.Shown = -1;
                    Show(paint.Texture, paint.Motion, 0);
                }
                string name = $"{paint.Source?.name}.{paint.Entry.Crc:x8}{(paint.Room >= 0 ? $".room{paint.Room}" : "")}.png";
                File.WriteAllBytes(Path.Combine(folder, name), ImageConversion.EncodeToPNG(paint.Texture));
                names.Add(name);
            }
            return $"dumped {names.Count} textures to {folder}: {string.Join(", ", names)}";
        }
    }
}
