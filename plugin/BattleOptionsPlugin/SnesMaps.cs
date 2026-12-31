using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Last.Entity.Field;
using PrKit;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BattleOptions
{
    // SNES tiles on field and world maps. snes_tiles.bin (made by tools/snes_tile_retile.py, no art
    // in it) names the SNES tile each cell of a PR map shows; snes_tiles_art.bin beside it holds the
    // tiles, so no ROM is needed (without that file a SNES ROM in BepInEx/BattleOptions is read instead).
    // For the map on screen: each named tile is drawn (SnesTileRom) into a spare slot of
    // a copy of the map's texture, and the cell is pointed at that slot on whichever layer holds it.
    // The PR still decides which layers are above the player. Its water cells go blank and the SNES
    // picture is drawn under them; a cell it animates (a torch, a waterfall) shows the SNES picture
    // on every frame; doors and chests, which an event plays, stay its own. A SNES picture that
    // moves is redrawn in the texture at the SNES's own pace. The PR's dressing for a replaced tile
    // goes with it: the flame object over a torch (the SNES tile has its own flame) is hidden, and a
    // map with SNES water is drawn without the highlights of the PR's water shader. A layer is only
    // touched if the cells the table redirects hold the tiles it was made from (all but one in fifty:
    // the game itself swaps an event's tile for its other frame), so a map another mod has changed
    // keeps its own tiles. World maps are maps like any other here; the tiles an event plays on them
    // are redrawn in their own slots (the table lists a picture for a PR tile's own slot).
    // Slot 0 is never drawn into: a cell with no tile draws from it, in every layer.
    // SNES Tiles hybrid (0.5.71): with snes_repaint.bin beside the table, SnesRepaint paints every texture and this
    // table lists only the cells where the repaint cannot match the SNES (workshop tools/snes_tile_hybrid.py). A
    // texture SnesRepaint shows is known by the PR texture it was painted from, and the copy made here starts from
    // the painted pixels.
    // A room or a texture a mod draws itself is left alone (ModTiles).
    static class SnesMaps
    {
        const int TileSize = 16;
        const int WriteChecksPerFrame = 128;
        const string WaterShader = "Last/MapWaterOpaqueTileShader", PlainShader = "Last/MapOpaqueTileShader";
        sealed record Redirected(MapTileUVData Tile, int NativeId, int SnesId, Il2CppReferenceArray<TileMapTileAnimData> Frames,
            int Cell, Il2CppReferenceArray<MapTileUVData> Tiles, bool NativeScene, int[] SceneIds)
        {
            public IntPtr Data => Tiles.Pointer;
            public Il2CppReferenceArray<TileMapTileAnimData> ReplacementFrames { get; init; }
            public bool StillFrames { get; init; }
        }
        sealed record DoorBacking(Redirected Entry, List<Redirected> Animations);
        sealed record Binding(Material Material, Texture Source, Texture2D Replacement, SnesTileRom.Atlas Patch, IntPtr? LayerData);
        sealed record Loaded(SnesTileRom.Table Table, byte[] Rom, SnesTileRom.Art Art, string Status);

        // The moving pictures of one replacement texture: each frame of each is written over the picture's
        // slot when its turn comes. (Not Graphics.CopyTexture: it scales a region by the texture quality
        // setting even for a texture that has no smaller copies, and lands in the wrong place.)
        sealed class Motion
        {
            public int[] X, Y;                              // each picture's slot in the replacement texture
            public Il2CppStructArray<Color32>[][] Frames;   // [picture][frame]: 16 x 16 pixels
            public byte[][] FrameOfTick;                    // [picture][tick] -> frame
            public int Ticks, Shown = -1;
            public float TickSeconds;
        }

        static readonly Dictionary<int, MapLayerMesh> layers = new();
        static readonly Dictionary<int, Binding> bindings = new();
        static readonly Dictionary<(int Texture, SnesTileRom.Atlas Patch), Texture2D> replacements = new();
        static readonly Dictionary<int, Texture> copies = new();      // a replacement's instance id -> its PR texture
        static readonly Dictionary<Texture2D, Motion> motions = new();
        static readonly Dictionary<(IntPtr Frames, int Id), Il2CppReferenceArray<TileMapTileAnimData>> stills = new();
        static readonly HashSet<SnesTileRom.Atlas> mismatched = new();     // this map's layout is not the table's
        static readonly HashSet<IntPtr> redirectedLayerData = new();
        // mesh -> the tile data it was last redirected and redrawn for (the game gives a mesh other data at times)
        static readonly Dictionary<int, IntPtr> redirectedMeshes = new();
        // a texture's layer -> the tile data redirected for it last: other data for that layer has replaced it
        static readonly Dictionary<(SnesTileRom.Atlas Atlas, string Layer), IntPtr> layerData = new();
        static readonly List<Redirected> redirected = new();
        static int writeCheckIndex;
        // Cells where the tile an event plays (a door, a chest) is on another frame than the table's: every layer
        // keeps its own tile there.
        static readonly HashSet<int> held = new();
        // The cells WatchWrites held, by the layer data they were held from: a rebuild of that data the game
        // spreads over frames looks like writes until the rebuild is seen, and those cells go back when the data
        // is dropped (Drop). Apply holds again any whose tile is not the table's (a real event's write).
        static readonly Dictionary<int, IntPtr> heldFrom = new();
        // When each layer data was last dropped as remade, and data written since then (the rebuild still going,
        // over frames) with the time of its last write: dropped once more after SettleQuiet without writes.
        static readonly Dictionary<IntPtr, float> droppedAt = new();
        static readonly Dictionary<IntPtr, float> settling = new();
        const float SettleAfterRebuild = 3f, SettleQuiet = 0.5f;
        // bo snesmap remake (test): the cells still to go back, and how many a frame.
        static List<Redirected> remakeQueue;
        static int remakeRate;
        // The redirected tiles an event plays: watched every frame for the game starting them (Watch).
        static readonly List<Redirected> played = new();
        static readonly List<DoorBacking> doorBackings = new();
        static readonly Dictionary<int, SnesTileRom.Look> looks = new();          // null: the ROM draws it differently
        static readonly Dictionary<SnesTileRom.Atlas, bool> usable = new();
        // material -> its water shader, and the map texture it showed when the shader was taken from it
        static readonly Dictionary<int, (Material Material, Shader Shader, Texture Source)> plained = new();
        static readonly List<Renderer> hiddenRenderers = new();     // of the PR's effect objects
        static readonly HashSet<int> hiddenEffects = new();
        // The void around a room. The remaster's map camera clears to its own dark colour, and the cells around
        // the room are tiles of mostly that colour (FF V: a shade on the top layer over the room's edge, or clear
        // on the bottom layer); the SNES shows its backdrop colour there, which the table's pictures for those
        // cells have. Each replacement texture keeps, for each PR main colour (-1: clear), the SNES main colour
        // most of its cells show (in at least BackdropCells cells), and a camera that clears to one of those PR
        // colours while it draws such a layer clears to the SNES's instead, so the void past the map's cells matches them (the user and a tester, 2026-12-17:
        // lighter bars at the screen's sides outside FF V's ruins, light patches beside a Tule house).
        static readonly Dictionary<int, Dictionary<int, Color32>> backdrops = new();   // by the texture's instance id
        static readonly Dictionary<int, (Camera Camera, Color Own, Color Set)> recoloured = new();
        static Shader plain;
        static float dressAt, dressFrom;
        static int dressesDone;
        static readonly float[] DressAfter = { .1f, .5f, 1.5f, 4f };
        static Task<Loaded> loading;
        static SnesTileRom.Table table;
        static byte[] rom;
        static SnesTileRom.Art art;
        static bool enabled, dirty, showPr;
        static string status = "not loaded";
        static int mapId = -1;
        static readonly ModTiles mods = new();
        static Transform stepVisual;
        static float nativeStepZ, appliedStepZ;

        // FFVI lowers sprite priority before stepping into cover and raises it after leaving.
        // Pixel Remaster switches the entity's floor at arrival. Move only the body/head
        // renderers to the deeper floor during the step, leaving the entity's position alone.
        internal static void ApplyStepDepth(FieldPlayer player)
        {
            if (!enabled || mapId <= 2 || redirectedMeshes.Count == 0 || !Game.Is(PrGame.FF6) ||
                player.moveTime <= 0 || (int)player.moveState is not (0 or 1))
                return;
            float depth = player.destPos.z - player.transform.localPosition.z;
            if (depth <= 0) return;
            var visual = player.SpriteRenderer?.transform.parent;
            if (visual == null || visual == player.transform) return;
            var position = visual.position;
            nativeStepZ = visual.localPosition.z;
            position.z += depth;
            visual.position = position;
            appliedStepZ = visual.localPosition.z;
            stepVisual = visual;
        }

        // how much deeper than the entity its sprite is drawn now
        internal static float StepDepth => stepVisual != null ? appliedStepZ - nativeStepZ : 0f;

        internal static void RestoreStepDepth()
        {
            var visual = stepVisual;
            stepVisual = null;
            if (visual == null) return;
            var position = visual.localPosition;
            if (!Mathf.Approximately(position.z, appliedStepZ)) return;
            position.z = nativeStepZ;
            visual.localPosition = position;
        }

        // The row is offered when the table is installed with its tile art (both come with the mod;
        // no ROM is ever read).
        // (an empty table is the mode withdrawn, as SnesRepaint.Present says: 0.5.73's FF IV and FF V)
        internal static bool Offered(string folder) =>
            SnesRepaint.Present(Path.Combine(folder, SnesTileRom.TableName)) &&
            SnesRepaint.Present(Path.Combine(folder, SnesTileRom.ArtName));

        internal static void Install(Harmony h)
        {
            if (!Patching.Patch(h, Patching.Find(typeof(MapLayerMesh), "CreatePolygonMesh", 2), typeof(SnesMaps),
                    postfix: nameof(MeshCreated)))
                Kit.Warn("[snes tiles] map mesh creation hook unavailable");
            if (!Patching.Patch(h, Patching.Find(typeof(MapLayerMesh), "SetupMesh", 4), typeof(SnesMaps),
                    postfix: nameof(MeshSetup)))
                Kit.Warn("[snes tiles] map mesh setup hook unavailable");
            Patching.Patch(h, Patching.Find(typeof(MapLayerMesh), "Destroy", 0), typeof(SnesMaps),
                prefix: nameof(MeshDestroyed));
        }

        public static void MeshCreated(MapLayerMesh __instance)
        {
            if (__instance == null) return;
            layers[__instance.GetInstanceID()] = __instance;
            dirty = true;
        }

        // The renderer reuses meshes. SetupMesh restores the game's texture, so rebind the cached
        // replacement when the mesh still uses the same map data.
        public static void MeshSetup(MapLayerMesh __instance)
        {
            if (!enabled || __instance == null) return;
            var material = __instance.meshRenderer?.sharedMaterial;
            var source = SnesRepaint.SourceOf(material?.mainTexture);
            if (source == null) return;
            if (bindings.TryGetValue(material.GetInstanceID(), out var binding) &&
                binding.LayerData == __instance.LayerData?.Pointer && binding.Replacement != null)
            {
                if (source == binding.Replacement) return;
                if (source == binding.Source)
                {
                    material.mainTexture = binding.Replacement;
                    return;
                }
            }
            if (binding != null || (table != null && AtlasFor(source) != null))
                MeshCreated(__instance);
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
            if (table == null)
            {
                if (loading == null)
                {
                    var profile = LayoutProfile(folder);
                    loading = Task.Run(() => LoadTiles(folder, profile));
                }
                if (!loading.IsCompleted) return;
                var loaded = loading.Result;
                status = loaded.Status;
                Kit.Info($"[snes tiles] {status}");
                table = loaded.Table ?? new SnesTileRom.Table { Atlases = new Dictionary<string, SnesTileRom.Atlas>() };
                rom = loaded.Rom;
                art = loaded.Art;
                dirty = true;
            }
            int nextMap = MapScripts.MapId;
            if (mods.Look(nextMap) || nextMap != mapId)
            {
                RestoreCells();
                ShowEffects();
                mapId = nextMap;
                mismatched.Clear();
                held.Clear();
                heldFrom.Clear();
                droppedAt.Clear();
                settling.Clear();
                looks.Clear();
                dirty = true;
            }
            if (mods.Settling) return;
            try
            {
                // A layer whose tiles are not the table's turns its texture down and asks for another pass.
                bool applied = dirty;
                for (int pass = 0; dirty && pass < 2; pass++)
                {
                    dirty = false;
                    Apply();
                }
                if (applied) SyncBackdrop();
                // The map's objects arrive a little after its tiles: Dress looks a few times after each apply, then
                // stops. It searches the whole scene (FindObjectsOfType), which run on a timer while walking made the
                // field hitch (the user, 2026-12-04: the camera jerks every few tiles). Verify reads only our layers:
                // about once a second.
                float now = Time.unscaledTime;
                if (applied) { dressFrom = now; dressesDone = 0; }
                if (applied || (dressesDone < DressAfter.Length && now - dressFrom >= DressAfter[dressesDone]))
                {
                    dressesDone++;
                    Dress();
                }
                if (!applied && now >= dressAt)
                {
                    dressAt = now + 1f;
                    Verify();
                    SyncBackdrop();
                }
                RemakeStep();
                bool redraw = Watch();
                redraw |= WatchWrites();
                if (SyncDoorBackings() || redraw)
                    foreach (int id in new List<int>(redirectedMeshes.Keys))
                        if (layers.TryGetValue(id, out var layer) && layer != null) Refresh(layer);
                Animate();
            }
            catch (Exception e)
            {
                Hooks.WarnOnce("snes tiles", e);
                RestoreAll();
            }
        }

        // A map provider can supply a complete tile table compiled against its layouts.
        // Selection happens once after plugins are loaded; the usual cell and texture checks
        // still apply to the selected table. Other parts of SNES Graphics use the usual folder.
        static string LayoutProfile(string folder)
        {
            var plugins = IL2CPPChainloader.Instance?.Plugins;
            if (plugins == null) return null;
            var profiles = Path.Combine(folder, "tile_layouts");
            string selected = null;
            foreach (var id in plugins.Keys)
            {
                if (id.Length == 0 || id == "." || id == ".." || id != Path.GetFileName(id) ||
                    id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
                var path = Path.Combine(profiles, id);
                if (!File.Exists(Path.Combine(path, SnesTileRom.TableName))) continue;
                if (selected != null)
                {
                    Kit.Warn("[snes tiles] multiple loaded mods have layout profiles; using the standard table");
                    return null;
                }
                selected = path;
            }
            return selected;
        }

        static Loaded LoadTiles(string folder, string profile)
        {
            if (profile == null) return Load(folder, folder);
            var artFolder = File.Exists(Path.Combine(profile, SnesTileRom.ArtName)) ? profile : folder;
            var result = Load(profile, artFolder);
            if (result.Table != null)
                return result with { Status = $"{result.Status}; layout profile {Path.GetFileName(profile)}" };
            Kit.Warn($"[snes tiles] layout profile {Path.GetFileName(profile)}: {result.Status}");
            return Load(folder, folder);
        }

        // The table and its tile art.
        static Loaded Load(string folder, string artFolder)
        {
            try
            {
                var path = Path.Combine(folder, SnesTileRom.TableName);
                if (!File.Exists(path)) return new Loaded(null, null, null, $"no {SnesTileRom.TableName} in {folder}");
                var read = SnesTileRom.Read(path);
                if (read.Game != (int)Game.Current) return new Loaded(null, null, null, $"{SnesTileRom.TableName} is for FF{read.Game}");
                var artPath = Path.Combine(artFolder, SnesTileRom.ArtName);
                if (!File.Exists(artPath)) return new Loaded(null, null, null, $"no {SnesTileRom.ArtName} in {artFolder}");
                try
                {
                    var bundled = SnesTileRom.ReadArt(artPath);
                    if (SnesTileRom.Matches(read, bundled))
                        return new Loaded(read, null, bundled, $"{read.Atlases.Count} texture atlases ready (bundled tiles)");
                    return new Loaded(null, null, null, $"{SnesTileRom.ArtName} is not this tile table's art");
                }
                catch (Exception e) when (e is IOException || e is InvalidDataException)
                {
                    return new Loaded(null, null, null, $"{SnesTileRom.ArtName}: {e.Message}");
                }
            }
            catch (Exception e)
            {
                return new Loaded(null, null, null, $"failed to load: {e.Message}");
            }
        }

        static void Apply()
        {
            var active = new HashSet<int>();
            var dead = new List<int>();
            foreach (var (id, layer) in layers)
            {
                if (layer == null) { dead.Add(id); continue; }
                var material = layer.meshRenderer?.sharedMaterial;
                var source = material?.mainTexture;
                if (source == null) continue;
                int materialId = material.GetInstanceID();
                if (bindings.TryGetValue(materialId, out var binding))
                {
                    if (source == binding.Replacement)
                    {
                        if (AtlasFor(binding.Source) == binding.Patch)
                        {
                            ApplyCells(layer, binding.Patch);
                            active.Add(materialId);
                            continue;
                        }
                        Restore(materialId);
                        source = binding.Source;
                    }
                    // (the game has set the material up for another map: the shader on it is that map's)
                    bindings.Remove(materialId);
                    plained.Remove(materialId);
                }
                source = SnesRepaint.SourceOf(source);      // (the PR texture behind the repaint's copy)
                var patch = AtlasFor(source);
                if (patch == null) continue;
                var cacheKey = (source.GetInstanceID(), patch);
                if (!replacements.TryGetValue(cacheKey, out var replacement))
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    replacement = MakeTexture(source, patch);
                    replacements[cacheKey] = replacement;
                    Kit.Info($"[snes tiles] {source.name}: {patch.Pictures.Length} tiles in {clock.Elapsed.TotalMilliseconds:0.0} ms");
                }
                bindings[materialId] = new Binding(material, source, replacement, patch, layer.LayerData?.Pointer);
                material.mainTexture = replacement;
                ApplyCells(layer, patch);
                active.Add(materialId);
            }
            foreach (int id in dead) layers.Remove(id);
            foreach (int id in new List<int>(bindings.Keys))
                if (!active.Contains(id)) Restore(id);
            var used = new HashSet<(int Texture, SnesTileRom.Atlas Patch)>();
            foreach (var binding in bindings.Values)
                if (binding.Source != null) used.Add((binding.Source.GetInstanceID(), binding.Patch));
            foreach (var key in new List<(int Texture, SnesTileRom.Atlas Patch)>(replacements.Keys))
                if (!used.Contains(key))
                {
                    Discard(replacements[key]);
                    replacements.Remove(key);
                }
        }

        // A slot's colour: 0xRRGGBB when every pixel is that colour and opaque (main: when most pixels are that
        // colour, seen through or not; the PR's margin is a shade over the room's edge on its top layer, with a
        // few border pixels of the room), -1 when all are clear, -2 otherwise.
        // (The pixels stay the game's array: a Color32[] would be a copy of the whole texture each call.)
        static int Flat(Il2CppStructArray<Color32> pixels, int width, int columns, int slot, bool main)
        {
            int x = slot % columns * TileSize, y = slot / columns * TileSize;
            if (slot <= 0 || (y + TileSize) * width > pixels.Length) return -2;
            var counts = new Dictionary<int, int>();
            int clear = 0;
            for (int row = 0; row < TileSize; row++)
                for (int col = 0; col < TileSize; col++)
                {
                    var p = pixels[(y + row) * width + x + col];
                    if (p.a == 0) { clear++; continue; }
                    if (p.a != 255 && !main) continue;
                    int rgb = p.r << 16 | p.g << 8 | p.b;
                    counts.TryGetValue(rgb, out int n);
                    counts[rgb] = n + 1;
                }
            const int All = TileSize * TileSize;
            if (clear == All) return -1;
            foreach (var (rgb, n) in counts)
                if (main ? n * 2 > All : n == All) return rgb;
            return -2;
        }

        // A camera that clears to the remaster's margin colour behind a layer drawn from a replacement texture
        // clears to the SNES's backdrop instead (see backdrops); every other camera keeps or gets back its own.
        const int VoidLevel = 48;       // no channel of the SNES's backdrop colour above this
        const int BackdropCells = 4;    // cells that must agree on the colours (the camera's own colour is the test)
        static void SyncBackdrop()
        {
            var shown = new List<(int Mask, Dictionary<int, Color32> Colours)>();
            if (enabled)
                foreach (var layer in layers.Values)
                {
                    if (layer == null) continue;
                    var texture = layer.meshRenderer?.sharedMaterial?.mainTexture;
                    if (texture != null && backdrops.TryGetValue(texture.GetInstanceID(), out var backdrop))
                        shown.Add((1 << layer.gameObject.layer, backdrop));
                }
            var seen = new HashSet<int>();
            foreach (var camera in Camera.allCameras)
            {
                if (camera == null || camera.clearFlags != CameraClearFlags.SolidColor) continue;
                // (a camera that draws every layer isn't the map's: the battle's effect cameras clear to black too, and
                // their four pictures are added over the battle: a pale haze on the Lete River, 2026-12-30)
                if (camera.cullingMask == ~0) continue;
                int id = camera.GetInstanceID();
                // (a colour the game has set since is the camera's own now)
                var own = recoloured.TryGetValue(id, out var was) && camera.backgroundColor == was.Set ? was.Own : camera.backgroundColor;
                Color32 own32 = own;
                int ownRgb = own32.r << 16 | own32.g << 8 | own32.b;
                Color32? to = null;
                foreach (var (mask, colours) in shown)
                {
                    if ((camera.cullingMask & mask) == 0) continue;
                    if (colours.TryGetValue(ownRgb, out var colour) || (own.a > .99f && colours.TryGetValue(-1, out colour))) { to = colour; break; }
                }
                if (to is { } snes)
                {
                    seen.Add(id);
                    var set = new Color(snes.r / 255f, snes.g / 255f, snes.b / 255f, own.a);
                    recoloured[id] = (camera, own, set);
                    camera.backgroundColor = set;
                }
            }
            foreach (var id in new List<int>(recoloured.Keys))
                if (!seen.Contains(id))
                {
                    var (camera, own, set) = recoloured[id];
                    if (camera != null && camera.backgroundColor == set) camera.backgroundColor = own;
                    recoloured.Remove(id);
                }
        }

        // For the harness: the cameras on the SNES backdrop, their own colour and the SNES's.
        static string Backdrops()
        {
            var pairs = new SortedSet<string>();
            foreach (var (_, (camera, own, set)) in recoloured)
            {
                Color32 a = own, b = set;
                pairs.Add($"{(camera == null ? "?" : camera.name)} {a.r},{a.g},{a.b} -> {b.r},{b.g},{b.b}");
            }
            return pairs.Count == 0 ? "" : $" ({string.Join("; ", pairs)})";
        }

        static void Discard(Texture2D replacement)
        {
            motions.Remove(replacement);
            SnesRepaint.Unfollow(replacement);
            if (replacement != null) copies.Remove(replacement.GetInstanceID());
            if (replacement != null) backdrops.Remove(replacement.GetInstanceID());
            if (replacement != null)
            {
                int id = replacement.GetInstanceID();
                foreach (var key in new List<(int Texture, int Slot)>(doorOriginals.Keys))
                    if (key.Texture == id) doorOriginals.Remove(key);
            }
            Object.Destroy(replacement);
        }

        // This map's part of the table for a texture, if every look it names can be drawn.
        static SnesTileRom.Atlas AtlasFor(Texture source)
        {
            if (source == null || table == null || (rom == null && art == null)) return null;
            if (!table.Atlases.TryGetValue($"{source.name}#{mapId}", out var atlas) ||
                source.width != atlas.Width || source.height != atlas.Height || mismatched.Contains(atlas) || !mods.Free(source.name)) return null;
            if (!usable.TryGetValue(atlas, out bool ok))
            {
                ok = true;
                foreach (var picture in atlas.Pictures)
                    if (picture.Kind != SnesTileRom.Blank && LookFor(picture.Look) == null) { ok = false; break; }
                usable[atlas] = ok;
                if (!ok) Kit.Warn($"[snes tiles] {source.name} on map {mapId}: {(art != null ? "the bundled tiles are damaged" : "this ROM's tiles differ from the table's")}; the map keeps its own tiles");
            }
            return ok ? atlas : null;
        }

        static SnesTileRom.Look LookFor(int index)
        {
            if (!looks.TryGetValue(index, out var look))
                looks[index] = look = art != null ? SnesTileRom.Baked(table, art, index) : SnesTileRom.Draw(table, rom, index);
            return look;
        }

        static void ApplyCells(MapLayerMesh layer, SnesTileRom.Atlas atlas)
        {
            var data = layer.LayerData;
            string layerName = data?.LayerName;
            if (layerName == null || !atlas.Cells.TryGetValue(layerName, out var edits) || edits.Length == 0) return;
            var tiles = data.MapTileUvDatas;
            if (tiles == null) return;
            int mesh = layer.GetInstanceID();
            if (redirectedMeshes.TryGetValue(mesh, out var done) && done == tiles.Pointer) return;
            // Other tile data than this layer had, or data that only looks known: see Drop.
            var key = (atlas, layerName);
            if (layerData.TryGetValue(key, out var old) && old != tiles.Pointer && !InUse(old)) Drop(old);
            if (redirectedLayerData.Contains(tiles.Pointer) && Lost(tiles, edits)) Drop(tiles.Pointer);
            layerData[key] = tiles.Pointer;
            redirectedMeshes[mesh] = tiles.Pointer;
            if (redirectedLayerData.Add(tiles.Pointer))
            {
                atlas.Frames.TryGetValue(layerName, out var sceneFrames);
                int previous = redirected.Count;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                // Only the layout the table was made from: the same size, and in the cells the table redirects the
                // tile it expects there. With the layer's checksum the table's, that is every cell. But the game
                // puts an event's tile on its other frame where the story stands so (its TileId is the frame's
                // then: FFIV's Damcyan and twenty cells of FFV's first world at the start of a new game), and the
                // checksum of such a layer is another. So then the redirected cells are counted: one in fifty
                // of the cells the table redirects on the whole map may hold another tile (they keep the PR's,
                // below); with more it is another mod's map. Of the whole map, not of this layer: a layer can
                // be little else than such tiles (FFVI's Thamasa has 22 redirected cells on its ceiling layer,
                // every one on its second frame from the first visit on), and a map another mod has laid out
                // anew differs on its big layers. A tile an event plays is not counted at all.
                bool sized = tiles.Length == atlas.CellsWide * atlas.CellsHigh;
                int differing = 0;
                if (sized)
                {
                    var ids = new byte[tiles.Length * 2];
                    for (int i = 0; i < tiles.Length; i++)
                    {
                        var tile = tiles[i];
                        int id = tile == null ? 0 : tile.TileId;
                        ids[2 * i] = (byte)id;
                        ids[2 * i + 1] = (byte)(id >> 8);
                    }
                    if (SnesTileRom.Crc32(ids, 0, ids.Length, 0) != atlas.LayerCrcs[layerName])
                        for (int i = 0; i < edits.Length; i += 3)
                        {
                            var tile = edits[i] < tiles.Length ? tiles[edits[i]] : null;
                            if ((tile == null ? 0 : tile.TileId) != edits[i + 1] &&
                                !(tile != null && tile.IsExistAnimation && (tile.isTrigger || SceneId(tile, sceneFrames, edits[i]) >= 0)))
                                differing++;
                        }
                }
                int redirects = 0;
                foreach (var rows in atlas.Cells.Values) redirects += rows.Length / 3;
                if (!sized || differing * 50 > redirects)
                {
                    Kit.Warn($"[snes tiles] map {mapId} {layerName}: not the layout the tile table was made from (another mod's map?); the map keeps its own tiles");
                    mismatched.Add(atlas);
                    RestoreCells();
                    dirty = true;
                    return;
                }
                if (differing > 0) Kit.Info($"[snes tiles] map {mapId} {layerName}: {differing} cells hold another tile than the table's; they keep their own");
                // A cell that holds another tile than the table expects keeps the PR's: a door that stands open,
                // an opened chest, a house the story has burnt (the table's picture is the cell with that tile on
                // its first frame). A cell is one picture across its layers (the table may have put the SNES
                // picture on another layer and blanked this one), so every layer keeps its own tile there, also
                // a layer that was redirected before this one came.
                // (a scene's tile the game has put on a later frame of its animation, as it does when the map is
                // entered after the scene, shows that frame's SNES picture: SceneId)
                int heldBefore = held.Count;
                for (int i = 0; i < edits.Length; i += 3)
                {
                    if (edits[i] >= tiles.Length) continue;
                    var tile = tiles[edits[i]];
                    if ((tile == null ? 0 : tile.TileId) != edits[i + 1] &&
                        (!atlas.ChangingSceneCells.Contains(edits[i]) || SceneId(tile, sceneFrames, edits[i]) < 0))
                        held.Add(edits[i]);
                }
                bool undone = false;
                if (held.Count > heldBefore)
                {
                    doorBackings.RemoveAll(backing => held.Contains(backing.Entry.Cell));
                    for (int n = redirected.Count - 1; n >= 0; n--)
                    {
                        var entry = redirected[n];
                        if (!held.Contains(entry.Cell)) continue;
                        RestoreCell(entry);
                        redirected.RemoveAt(n);
                        played.Remove(entry);
                        undone = true;
                    }
                }
                previous = redirected.Count;
                int scenes = 0;
                for (int i = 0; i < edits.Length; i += 3)
                {
                    if (edits[i] >= tiles.Length || held.Contains(edits[i])) continue;
                    var tile = tiles[edits[i]];
                    if (tile == null) continue;
                    int nativeId = tile.TileId, snesId = edits[i + 2];
                    if (nativeId != edits[i + 1])
                    {
                        snesId = SceneId(tile, sceneFrames, edits[i]);
                        if (snesId < 0) continue;
                    }
                    Il2CppReferenceArray<TileMapTileAnimData> frames = null;
                    // (a tile an event plays keeps its frames: the game leaves it alone until the event, and
                    // then its own frames must show. Watch sees that.)
                    bool scripted = tile.IsExistAnimation && tile.isTrigger;
                    // A tile a scene plays that the table has SNES pictures for, frame by frame (the Blackjack's
                    // railing while the Air Force attacks, the Floating Continent's paths as it falls apart):
                    // it plays those, and the cell stays the SNES's (until 0.5.9 the cell was the remaster's
                    // from then on: its railing over Celes's legs, the stairs gone; the user's Deck, 2026-12-11).
                    int[] ids = null;
                    sceneFrames?.TryGetValue(edits[i], out ids);
                    var nativeFrames = tile.IsExistAnimation ? tile.tileAnimDatas : null;
                    bool mapped = ids != null && atlas.ChangingSceneCells.Contains(edits[i]) && nativeFrames?.Length == ids.Length;
                    // A repeated classic frame is the resting artwork. Keep the game's frames when
                    // the table cannot represent the cell changing, including instantaneous cues.
                    bool nativeScene = ids != null && !mapped && nativeFrames != null;
                    if (mapped)
                    {
                        frames = nativeFrames;
                        tile.tileAnimDatas = Scene(frames, ids);
                        scripted = false;
                        scenes++;
                    }
                    else if (!nativeScene && !scripted && nativeFrames != null)
                    {
                        frames = nativeFrames;
                        tile.tileAnimDatas = Still(frames, snesId);
                    }
                    tile.tileId = snesId;
                    var entry = new Redirected(tile, nativeId, snesId, frames, edits[i], tiles, nativeScene, mapped ? ids : null)
                    {
                        ReplacementFrames = frames != null ? tile.tileAnimDatas : null,
                        StillFrames = frames != null && !mapped,
                    };
                    redirected.Add(entry);
                    if (scripted || nativeScene) played.Add(entry);
                }
                if (undone)
                    foreach (int id in redirectedMeshes.Keys)
                        if (id != layer.GetInstanceID() && layers.TryGetValue(id, out var other) && other != null) Refresh(other);
                Kit.Info($"[snes tiles] map {mapId} {layerName}: {redirected.Count - previous} of {edits.Length / 3} cells redirected" +
                         (scenes > 0 ? $", {scenes} play SNES frames when a scene starts them" : "") +
                         $" in {clock.Elapsed.TotalMilliseconds:0.0} ms");
            }
            Refresh(layer);
        }

        // The game makes a map's tile data anew now and then (the world's, each time the airship lands) and
        // gives it to the meshes it has. The new data holds the PR's tile ids, and under the SNES texture those
        // point at other pictures: the map is a jumble of tiles. So a mesh is done only for the data it was
        // redirected for, and the data a layer had before is let go of here: what is left of its redirects is
        // undone (the game may keep it and bring it back), and the meshes drawn for it come back for their
        // cells and a redraw.
        static void Drop(IntPtr data)
        {
            played.RemoveAll(entry => entry.Data == data);
            doorBackings.RemoveAll(backing =>
            {
                if (backing.Entry.Data == data) return true;
                if (!backing.Animations.Exists(entry => entry.Data == data)) return false;
                SetDoorBacking(backing.Entry, open: false);
                return true;
            });
            int cells = redirected.RemoveAll(entry =>
            {
                if (entry.Data != data) return false;
                RestoreCell(entry);
                return true;
            });
            redirectedLayerData.Remove(data);
            foreach (int id in new List<int>(redirectedMeshes.Keys))
                if (redirectedMeshes[id] == data) redirectedMeshes.Remove(id);
            foreach (var key in new List<(SnesTileRom.Atlas, string)>(layerData.Keys))
                if (layerData[key] == data) layerData.Remove(key);
            // Cells WatchWrites held from this data were the rebuild under way; Apply judges them afresh.
            var released = new List<int>();
            foreach (var (cell, from) in heldFrom)
                if (from == data) released.Add(cell);
            foreach (int cell in released)
            {
                held.Remove(cell);
                heldFrom.Remove(cell);
            }
            droppedAt[data] = Time.unscaledTime;
            settling.Remove(data);
            dirty = true;
            Kit.Info($"[snes tiles] map {mapId}: the game made a layer's tiles anew ({cells} redirects let go" +
                     (released.Count > 0 ? $", {released.Count} held cells back" : "") + ")");
        }

        static bool InUse(IntPtr data)
        {
            foreach (var layer in layers.Values)
                if (layer != null && layer.LayerData?.MapTileUvDatas?.Pointer == data) return true;
            return false;
        }

        // Tile data is known by its address, and new data may sit where data now gone was. So what counts as
        // redirected is looked at again, about sixty-four of its cells: most of them holding the PR's tile
        // where a SNES one was put says it is other data, or that the game put its own tiles back.
        static bool Lost(Il2CppReferenceArray<MapTileUVData> tiles, int[] edits)
        {
            var (ours, native) = Standing(tiles, edits, Math.Max(1, edits.Length / 3 / 64));
            return native > ours;
        }

        // That look, about once a second, at everything redirected: data whose cells are the PR's again, data
        // no mesh draws that its layer has other data for, and a mesh that has not had its turn with its data.
        static void Verify()
        {
            if (redirectedLayerData.Count == 0 && bindings.Count == 0) return;
            var drawn = new Dictionary<IntPtr, (Il2CppReferenceArray<MapTileUVData> Tiles, int[] Edits)>();
            foreach (var (id, layer) in layers)
            {
                if (layer == null) continue;
                var data = layer.LayerData;
                var tiles = data?.MapTileUvDatas;
                if (tiles == null) continue;
                if (!drawn.TryGetValue(tiles.Pointer, out var use))
                {
                    int[] edits = null;
                    var material = layer.meshRenderer?.sharedMaterial;
                    if (material != null && bindings.TryGetValue(material.GetInstanceID(), out var binding))
                        binding.Patch.Cells.TryGetValue(data.LayerName ?? "", out edits);
                    drawn[tiles.Pointer] = use = (tiles, edits);
                }
                if (use.Edits != null && use.Edits.Length > 0 && !(redirectedMeshes.TryGetValue(id, out var done) && done == tiles.Pointer))
                    dirty = true;
            }
            foreach (var data in new List<IntPtr>(redirectedLayerData))
                if (drawn.TryGetValue(data, out var use))
                {
                    if (use.Edits != null && use.Edits.Length > 0 && Lost(use.Tiles, use.Edits)) Drop(data);
                }
                else if (!layerData.ContainsValue(data)) Drop(data);
        }

        // An event started the tile of a redirected cell (a door opens, a chest, a house catches fire). From
        // then on the cell is the PR's on every layer, as it is when the map is entered with the tile on that
        // frame: the table's picture is the cell before the event. The game shows that two ways: a story
        // command puts another tile id in the cell (Thamasa's fire), and a door the party walks into is
        // permitted to play (FieldTileAnimRegionEntity: canAnimation, its clock runs) with its tile id left as
        // it was, the frames drawn from its own animation (Narshe's inn door, user's Deck 2026-12-04: the SNES
        // door stayed shut when the PR's opened).
        static bool Started(Redirected entry)
        {
            var tile = entry.Tile;
            if (tile.TileId != entry.SnesId) return true;
            if (!tile.canAnimation && tile.elapsedMilliSecond <= 0f) return false;
            if (!entry.NativeScene) return true;
            var frames = tile.tileAnimDatas;
            if (frames == null || frames.Length == 0 || frames[0] == null) return false;
            int current = tile.GetCurrentTileId(tile.elapsedMilliSecond);
            return current != entry.SnesId && current != frames[0].tileid;
        }

        static bool Watch()
        {
            if (played.Count == 0) return false;
            var starting = new HashSet<int>();
            int wide = 0;
            for (int n = played.Count - 1; n >= 0; n--)
            {
                var entry = played[n];
                if (!Started(entry)) continue;
                starting.Add(entry.Cell);
                if (wide == 0) wide = CellsWide(entry.Data);
            }
            if (starting.Count == 0) return false;
            // A door: one cell wide and two tall, both cells playing, nothing playing beside it (the remaster's
            // doors: FFVI's Narshe, a window above, the planks below). The cell keeps its SNES picture for
            // the closed frame, and each other frame of the door's animation is drawn as the SNES picture with
            // the remaster's own frame where that frame differs from its closed one (the leaf swung away). The
            // frame and the arch around the door stay SNES (user's Deck 2026-12-04: handing the cells to the
            // remaster lost the arch, and holding the top on its SNES picture left the top of the door shut).
            // A switch and a trap can start together in a vertical pair. A native
            // scene on either half needs the original frames on both cells.
            var nativeScenes = new HashSet<int>();
            foreach (var entry in played)
                if (entry.NativeScene && starting.Contains(entry.Cell)) nativeScenes.Add(entry.Cell);
            var doors = new HashSet<int>();
            if (wide > 0)
                foreach (int cell in starting)
                {
                    int below = cell + wide;
                    bool pair = DoorPair.Matches(starting, nativeScenes, cell, wide);
                    if (pair)
                    {
                        doors.Add(cell);
                        doors.Add(below);
                    }
                }
            var exposedLayers = new Dictionary<int, int>();
            var doorAnimations = new Dictionary<int, List<Redirected>>();
            int started = 0, drawn = 0;
            for (int n = played.Count - 1; n >= 0; n--)
            {
                var entry = played[n];
                if (!starting.Contains(entry.Cell)) continue;
                played.RemoveAt(n);
                if (!entry.NativeScene && doors.Contains(entry.Cell) && OpenDoor(entry, out var frames, out bool exposesBacking))
                {
                    int at = redirected.IndexOf(entry);
                    entry = entry with { Frames = entry.Tile.tileAnimDatas, ReplacementFrames = frames };
                    if (at >= 0) redirected[at] = entry;
                    entry.Tile.tileAnimDatas = frames;
                    if (!doorAnimations.TryGetValue(entry.Cell, out var animations))
                        doorAnimations[entry.Cell] = animations = new List<Redirected>();
                    animations.Add(entry);
                    int rank = LayerRank(entry.Data);
                    if (exposesBacking && rank > exposedLayers.GetValueOrDefault(entry.Cell, -1))
                        exposedLayers[entry.Cell] = rank;
                    drawn++;
                }
                else doors.Remove(entry.Cell);
            }
            foreach (int cell in starting)
                if (!doors.Contains(cell) && held.Add(cell)) started++;
            if (started > 0)
                doorBackings.RemoveAll(backing => held.Contains(backing.Entry.Cell));
            for (int n = redirected.Count - 1; n >= 0; n--)
            {
                var entry = redirected[n];
                if (!held.Contains(entry.Cell))
                {
                    if (!exposedLayers.TryGetValue(entry.Cell, out int front) || (entry.Tile.IsExistAnimation && entry.Tile.isTrigger))
                        continue;
                    int rank = LayerRank(entry.Data);
                    if (rank >= 0 && rank < front)
                        doorBackings.Add(new DoorBacking(entry, doorAnimations[entry.Cell]));
                    continue;
                }
                RestoreCell(entry);
                redirected.RemoveAt(n);
            }
            Kit.Info($"[snes tiles] map {mapId}: an event plays the tile of {starting.Count} cells; {started} are the PR's from here on" +
                     (doors.Count > 0 ? $", {doors.Count} door cells open in SNES pictures ({drawn} drawn)" : ""));
            return true;
        }

        // Some scripts replace a tile directly, including mods that write a new UV-data object.
        // Look for those writes independently of the trigger flags, with bounded work per frame.
        // Not a write: the game making a layer's tile data anew (each return from a battle). Data no layer
        // draws any more is left to Drop (ApplyCells, Verify). Data still drawn whose tile objects were
        // nearly all swapped at once was made anew in place: it is dropped and redirected again. Holding
        // those cells instead kept the whole map on PR tile ids under the SNES texture, a jumble of tiles
        // (0.5.51-0.5.57; the user's Deck 2026-12-16, map 540 after its first battle).
        static bool WatchWrites()
        {
            bool changed = false;
            int end = Math.Min(redirected.Count, writeCheckIndex + WriteChecksPerFrame);
            var drawn = new Dictionary<IntPtr, bool>();
            var remade = new HashSet<IntPtr>();
            var writes = new List<Redirected>();
            for (int i = writeCheckIndex; i < end; i++)
            {
                var entry = redirected[i];
                if (!drawn.TryGetValue(entry.Data, out bool inUse)) drawn[entry.Data] = inUse = InUse(entry.Data);
                if (!inUse || remade.Contains(entry.Data)) continue;
                var current = entry.Tiles[entry.Cell];
                if (Swapped(entry) && Remade(entry.Data))
                {
                    remade.Add(entry.Data);
                    continue;
                }
                if (current?.Pointer == entry.Tile.Pointer)
                {
                    int id = current.TileId;
                    if (id != entry.SnesId && id == entry.NativeId && doorBackings.Count > 0 &&
                        doorBackings.Exists(backing => backing.Entry == entry)) continue;
                    bool known = id == entry.SnesId || (entry.SceneIds != null && Array.IndexOf(entry.SceneIds, id) >= 0);
                    // Some regions mark their tiles as triggered only after the mesh is set up.
                    bool lateTrigger = entry.StillFrames && current.isTrigger &&
                                       (current.canAnimation || current.elapsedMilliSecond > 0f);
                    if (known && (entry.ReplacementFrames == null ||
                                  current.tileAnimDatas?.Pointer == entry.ReplacementFrames.Pointer) && !lateTrigger) continue;
                }
                writes.Add(entry);
            }
            writeCheckIndex = end >= redirected.Count ? 0 : end;
            float now = Time.unscaledTime;
            foreach (var entry in writes)
            {
                if (remade.Contains(entry.Data)) continue;
                // Writes to data dropped as remade a moment ago are that rebuild still going: no holds; the data
                // is dropped once more when they stop (below).
                if (droppedAt.TryGetValue(entry.Data, out float dropped) && now - dropped <= SettleAfterRebuild)
                {
                    settling[entry.Data] = now;
                    continue;
                }
                if (held.Add(entry.Cell))
                {
                    heldFrom[entry.Cell] = entry.Data;
                    changed = true;
                }
            }
            foreach (var (data, last) in new List<KeyValuePair<IntPtr, float>>(settling))
                if (now - last >= SettleQuiet)
                {
                    settling.Remove(data);
                    if (InUse(data)) remade.Add(data);
                }
            foreach (var data in remade) Drop(data);
            if (remade.Count > 0) writeCheckIndex = 0;
            if (!changed) return remade.Count > 0;
            doorBackings.RemoveAll(backing => held.Contains(backing.Entry.Cell));
            played.RemoveAll(entry => held.Contains(entry.Cell));
            redirected.RemoveAll(entry =>
            {
                if (!held.Contains(entry.Cell)) return false;
                RestoreCell(entry);
                return true;
            });
            return true;
        }

        // A redirected cell that no longer shows what was put there: another tile object, or the same object
        // set back to a tile id that is neither the SNES one nor one of its scene frames.
        static bool Swapped(Redirected entry)
        {
            var current = entry.Tiles[entry.Cell];
            if (current?.Pointer != entry.Tile.Pointer) return true;
            int id = current.TileId;
            return id != entry.SnesId && (entry.SceneIds == null || Array.IndexOf(entry.SceneIds, id) < 0);
        }

        // About thirty-two of the data's redirected cells: most of them swapped says the game made the data
        // anew (in place, or object by object); a script's write changes one cell or a few. A partial hold
        // here left a band of map rows on the PR's art (the World of Ruin on the Deck, 2026-12-17).
        static bool Remade(IntPtr data)
        {
            int total = 0;
            foreach (var entry in redirected) if (entry.Data == data) total++;
            int step = Math.Max(1, total / 32), n = 0, seen = 0, swapped = 0;
            foreach (var entry in redirected)
            {
                if (entry.Data != data || n++ % step != 0) continue;
                seen++;
                if (Swapped(entry)) swapped++;
            }
            return swapped >= Math.Min(4, seen) && swapped * 2 > seen;
        }

        static void RemakeStep()
        {
            if (remakeQueue == null) return;
            int n = Math.Min(remakeRate, remakeQueue.Count);
            for (int i = 0; i < n; i++) RestoreCell(remakeQueue[i]);
            remakeQueue.RemoveRange(0, n);
            if (remakeQueue.Count == 0) remakeQueue = null;
        }

        static void RestoreCell(Redirected entry)
        {
            var tile = entry.Tile;
            int id = tile.TileId;
            if (id == entry.SnesId) tile.tileId = entry.NativeId;
            if (entry.ReplacementFrames == null || tile.tileAnimDatas?.Pointer != entry.ReplacementFrames.Pointer) return;
            if (id != entry.SnesId && entry.SceneIds != null)
            {
                int frame = Array.IndexOf(entry.SceneIds, id);
                if (frame >= 0 && entry.Frames[frame] != null) tile.tileId = entry.Frames[frame].tileid;
            }
            tile.tileAnimDatas = entry.Frames;
        }

        // The closed SNES door may be drawn entirely on a layer below its animation. Show the
        // native backdrop only while the opening is transparent, and put the SNES door back on close.
        static bool SyncDoorBackings()
        {
            bool changed = false;
            foreach (var backing in doorBackings)
                changed |= SetDoorBacking(backing.Entry, backing.Animations.Exists(IsDoorOpen));
            return changed;
        }

        static bool IsDoorOpen(Redirected entry)
        {
            var tile = entry.Tile;
            // Map teardown may clear a tile's frames before the layer leaves the view.
            // GetCurrentTileId dereferences that array, even for a stopped animation.
            if (tile.tileAnimDatas?.Pointer != entry.ReplacementFrames.Pointer) return false;
            int frame = tile.GetCurrentTileId(tile.elapsedMilliSecond);
            return frame != entry.SnesId && frame != entry.NativeId;
        }

        static bool SetDoorBacking(Redirected entry, bool open)
        {
            int current = entry.Tile.TileId;
            int wanted = open ? entry.NativeId : entry.SnesId;
            if (current == wanted || (current != entry.SnesId && current != entry.NativeId)) return false;
            entry.Tile.tileId = wanted;
            if (entry.Frames != null)
                entry.Tile.tileAnimDatas = open ? entry.Frames : Still(entry.Frames, entry.SnesId);
            return true;
        }

        // The remaster's pixels of a texture's slots, read before a door's picture is drawn over them (every door
        // of a map plays the same frames).
        static readonly Dictionary<(int Texture, int Slot), Color[]> doorOriginals = new();

        // A door cell's frames for its SNES picture: the closed frame shows the cell's SNES picture, each other
        // frame's slot is drawn over (see Watch). False where the texture or the frames are not to be had.
        static bool OpenDoor(Redirected entry, out Il2CppReferenceArray<TileMapTileAnimData> result, out bool exposesBacking)
        {
            result = null;
            exposesBacking = false;
            var tile = entry.Tile;
            var frames = tile.tileAnimDatas;
            var texture = TextureFor(entry.Data);
            if (frames == null || frames.Length < 2 || texture == null || !texture.isReadable) return false;
            int columns = texture.width / TileSize;
            Color[] Pixels(int id)
            {
                int slot = id - 1, x = slot % columns * TileSize, y = slot / columns * TileSize;
                if (slot < 0 || y + TileSize > texture.height) return null;
                var key = (texture.GetInstanceID(), slot);
                if (doorOriginals.TryGetValue(key, out var kept)) return kept;
                return texture.GetPixels(x, y, TileSize, TileSize);
            }
            var closed = Pixels(entry.NativeId);
            var snes = Pixels(entry.SnesId);
            if (closed == null || snes == null) return false;
            result = new Il2CppReferenceArray<TileMapTileAnimData>(frames.Length);
            bool changed = false;
            for (int i = 0; i < frames.Length; i++)
            {
                int id = frames[i] == null ? entry.NativeId : frames[i].tileid;
                int duration = frames[i] == null ? 100 : frames[i].duration;
                if (id == entry.NativeId || id == entry.SnesId)
                {
                    result[i] = new TileMapTileAnimData { duration = duration, tileid = entry.SnesId };
                    continue;
                }
                var original = Pixels(id);
                if (original == null) return false;
                int slot = id - 1;
                doorOriginals[(texture.GetInstanceID(), slot)] = original;
                // Keep the opening transparent so a character can pass through the foreground tile.
                var picture = new Color[TileSize * TileSize];
                for (int p = 0; p < picture.Length; p++)
                {
                    if (original[p] == closed[p]) { picture[p] = snes[p]; continue; }
                    picture[p] = original[p];
                    if (original[p].a <= .125f) exposesBacking = true;
                }
                texture.SetPixels(slot % columns * TileSize, slot / columns * TileSize, TileSize, TileSize, picture);
                changed = true;
                result[i] = new TileMapTileAnimData { duration = duration, tileid = id };
            }
            if (changed) texture.Apply(false, false);
            return true;
        }

        static readonly string[] LayerOrder = { "BottomLayer", "BottomWater", "GroundLayer", "GroundWater", "UpperLayer", "UpperWater", "CeilLayer" };

        static int LayerRank(IntPtr data)
        {
            foreach (var (key, pointer) in layerData)
                if (pointer == data) return Array.IndexOf(LayerOrder, key.Layer);
            return -1;
        }

        // The replacement texture a layer's tile data is drawn from.
        static Texture2D TextureFor(IntPtr data)
        {
            foreach (var (key, pointer) in layerData)
                if (pointer == data)
                    foreach (var binding in bindings.Values)
                        if (binding.Patch == key.Atlas && binding.Replacement != null) return binding.Replacement;
            return null;
        }

        // How many cells a row of this tile data has (the map's, from the atlas its layer was redirected for).
        static int CellsWide(IntPtr data)
        {
            foreach (var (key, pointer) in layerData)
                if (pointer == data) return key.Atlas.CellsWide;
            return 0;
        }

        // The SNES tile id for a scene cell's tile that stands on a frame of its animation (the game puts a
        // scene's tiles on their last frame when the map is entered after the scene); -1 if it is not one.
        static int SceneId(MapTileUVData tile, Dictionary<int, int[]> sceneFrames, int cell)
        {
            if (tile == null || sceneFrames == null || !tile.IsExistAnimation || !sceneFrames.TryGetValue(cell, out var ids)) return -1;
            var frames = tile.tileAnimDatas;
            if (frames == null || frames.Length != ids.Length) return -1;
            for (int k = 0; k < frames.Length; k++)
                if (frames[k] != null && frames[k].tileid == tile.TileId) return ids[k];
            return -1;
        }

        // A scene cell's frames with the table's SNES tile ids (SnesTileRom.Atlas.Frames), the PR's timing kept.
        static Il2CppReferenceArray<TileMapTileAnimData> Scene(Il2CppReferenceArray<TileMapTileAnimData> frames, int[] ids)
        {
            var result = new Il2CppReferenceArray<TileMapTileAnimData>(frames.Length);
            for (int i = 0; i < frames.Length; i++)
                result[i] = new TileMapTileAnimData { duration = frames[i] == null ? 100 : frames[i].duration, tileid = ids[i] };
            return result;
        }

        // The frames of a cell the PR animates, all showing one tile: the cell keeps its timing and the
        // game's own code path, and the SNES picture stays up.
        static Il2CppReferenceArray<TileMapTileAnimData> Still(Il2CppReferenceArray<TileMapTileAnimData> frames, int id)
        {
            var key = (frames.Pointer, id);
            if (stills.TryGetValue(key, out var still)) return still;
            still = new Il2CppReferenceArray<TileMapTileAnimData>(frames.Length);
            for (int i = 0; i < frames.Length; i++)
                still[i] = new TileMapTileAnimData { duration = frames[i] == null ? 100 : frames[i].duration, tileid = id };
            return stills[key] = still;
        }

        // The game's own redraw of the cells in view (it runs this whenever the view moves). A layer that is
        // still being set up, or is on its way out with its map, has no view to redraw and throws: it draws
        // its cells itself when it is ready, and the other layers must still get their turn.
        static void Refresh(MapLayerMesh layer)
        {
            try
            {
                var cells = layer.cellList;
                if (cells != null) layer.UpdateScroll(cells);
            }
            catch (Exception e)
            {
                Kit.Info($"[snes tiles] a layer was not redrawn ({e.GetType().Name}); it redraws itself when the view moves");
            }
        }

        static void RestoreCells()
        {
            RestoreStepDepth();
            if (redirectedMeshes.Count == 0) return;
            foreach (var entry in redirected) RestoreCell(entry);
            redirected.Clear();
            writeCheckIndex = 0;
            played.Clear();
            doorBackings.Clear();
            stills.Clear();
            foreach (int id in redirectedMeshes.Keys)
                if (layers.TryGetValue(id, out var layer) && layer != null)
                    Refresh(layer);
            redirectedLayerData.Clear();
            redirectedMeshes.Clear();
            layerData.Clear();
            held.Clear();
        }

        static Texture2D MakeTexture(Texture source, SnesTileRom.Atlas patch)
        {
            var result = new Texture2D(patch.Width, patch.Height, TextureFormat.RGBA32, false)
            {
                name = source.name + ".snes",
                filterMode = source.filterMode,
                wrapModeU = source.wrapModeU,
                wrapModeV = source.wrapModeV,
                hideFlags = HideFlags.HideAndDontSave
            };
            try
            {
                var original = source.TryCast<Texture2D>();
                var repainted = SnesRepaint.Base(source);
                if (repainted != null && repainted.width == patch.Width && repainted.height == patch.Height)
                    result.SetPixels32(repainted.GetPixels32());
                else if (original != null && original.isReadable) result.SetPixels32(original.GetPixels32());
                else
                {
                    var previous = RenderTexture.active;
                    var copy = RenderTexture.GetTemporary(patch.Width, patch.Height, 0, RenderTextureFormat.ARGB32);
                    try
                    {
                        Graphics.Blit(source, copy);
                        RenderTexture.active = copy;
                        result.ReadPixels(new Rect(0, 0, patch.Width, patch.Height), 0, 0, false);
                    }
                    finally
                    {
                        RenderTexture.active = previous;
                        RenderTexture.ReleaseTemporary(copy);
                    }
                }
                var pixels = result.GetPixels32();
                int columns = patch.Width / TileSize;
                // The map renderer's tile coordinates use the texture's stored row order: a tile's
                // first row of pixels is its lowest stored row.
                // The PR's own tiles that pictures take something from (an outline, or the pixels the SNES
                // picture has none for), read before any slot is drawn over.
                var natives = new Dictionary<int, byte[]>();
                foreach (var picture in patch.Pictures)
                    foreach (int slot in picture.Slots)
                    {
                        if (natives.ContainsKey(slot)) continue;
                        int x = slot % columns * TileSize, y = slot / columns * TileSize;
                        if (y + TileSize > patch.Height) { natives[slot] = null; continue; }
                        var native = new byte[TileSize * TileSize * 4];
                        for (int row = 0; row < TileSize; row++)
                            for (int col = 0; col < TileSize; col++)
                            {
                                var pixel = pixels[(y + row) * patch.Width + x + col];
                                int offset = (row * TileSize + col) * 4;
                                native[offset] = pixel.r;
                                native[offset + 1] = pixel.g;
                                native[offset + 2] = pixel.b;
                                native[offset + 3] = pixel.a;
                            }
                        natives[slot] = native;
                    }
                byte[] Native(int slot) => natives.TryGetValue(slot, out var native) ? native : null;
                // The PR tiles the cells had, by their main colour (read before any slot is drawn over).
                var fromColour = new Dictionary<int, int>();
                foreach (var edits in patch.Cells.Values)
                    for (int i = 1; i < edits.Length; i += 3)
                        if (!fromColour.ContainsKey(edits[i])) fromColour[edits[i]] = Flat(pixels, patch.Width, columns, edits[i], true);
                foreach (var picture in patch.Pictures)
                {
                    var tile = SnesTileRom.Compose(picture.Kind == SnesTileRom.Blank ? null : LookFor(picture.Look), picture, Native);
                    int x = picture.Slot % columns * TileSize, y = picture.Slot / columns * TileSize;
                    if (picture.Slot == 0 || y + TileSize > patch.Height) continue;
                    for (int row = 0; row < TileSize; row++)
                        for (int col = 0; col < TileSize; col++)
                        {
                            int offset = (row * TileSize + col) * 4;
                            pixels[(y + row) * patch.Width + x + col] =
                                new Color32(tile[offset], tile[offset + 1], tile[offset + 2], tile[offset + 3]);
                        }
                }
                result.SetPixels32(pixels);
                {
                    var toColour = new Dictionary<int, int>();
                    var votes = new Dictionary<(int From, int To), int>();
                    foreach (var (layerName, edits) in patch.Cells)
                        for (int i = 1; i + 1 < edits.Length; i += 3)
                        {
                            int from = fromColour[edits[i]];
                            // (a clear PR cell shows the camera only on the bottom layer)
                            if (from == -2 || (from == -1 && layerName != LayerOrder[0])) continue;
                            if (!toColour.TryGetValue(edits[i + 1], out int to))
                                toColour[edits[i + 1]] = to = Flat(pixels, patch.Width, columns, edits[i + 1], true);
                            // (the void is dark: a flat SNES field of grass under the remaster's black is a world map's)
                            if (to < 0 || (to >> 16) > VoidLevel || (to >> 8 & 255) > VoidLevel || (to & 255) > VoidLevel) continue;
                            votes.TryGetValue((from, to), out int n);
                            votes[(from, to)] = n + 1;
                        }
                    var best = new Dictionary<int, (int To, int Cells)>();
                    foreach (var (pair, n) in votes)
                        if (n >= BackdropCells && (!best.TryGetValue(pair.From, out var held) || n > held.Cells)) best[pair.From] = (pair.To, n);
                    if (best.Count > 0)
                    {
                        var colours = new Dictionary<int, Color32>();
                        foreach (var (from, (to, _)) in best) colours[from] = new Color32((byte)(to >> 16), (byte)(to >> 8), (byte)to, 255);
                        backdrops[result.GetInstanceID()] = colours;
                    }
                }
                var motion = MakeMotion(patch, columns, Native);
                result.Apply(false, false);         // kept readable: moving pictures and open doors are written into it later
                if (motion != null) motions[result] = motion;
                copies[result.GetInstanceID()] = source;
                if (repainted != null)
                {
                    var taken = new HashSet<int>();
                    foreach (var picture in patch.Pictures) taken.Add(picture.Slot);
                    SnesRepaint.Follow(result, source, taken);
                }
                return result;
            }
            catch
            {
                Object.Destroy(result);
                throw;
            }
        }

        // Every frame of the pictures whose SNES tiles move, ready to be written over their slots.
        static Motion MakeMotion(SnesTileRom.Atlas patch, int columns, Func<int, byte[]> native)
        {
            var pictures = new List<SnesTileRom.Picture>();
            foreach (var picture in patch.Pictures)
            {
                if (picture.Kind == SnesTileRom.Blank || picture.Slot == 0 ||
                    picture.Slot / columns * TileSize + TileSize > patch.Height) continue;
                if (SnesTileRom.Moves(LookFor(picture.Look), picture)) pictures.Add(picture);
            }
            if (pictures.Count == 0) return null;
            int ticks = 0;
            foreach (var picture in pictures) ticks = Math.Max(ticks, LookFor(picture.Look).Ticks.Length);
            var motion = new Motion
            {
                Ticks = ticks, TickSeconds = LookFor(pictures[0].Look).TickSeconds,
                X = new int[pictures.Count], Y = new int[pictures.Count], FrameOfTick = new byte[pictures.Count][],
                Frames = new Il2CppStructArray<Color32>[pictures.Count][]
            };
            for (int k = 0; k < pictures.Count; k++)
            {
                var picture = pictures[k];
                var look = LookFor(picture.Look);
                motion.X[k] = picture.Slot % columns * TileSize;
                motion.Y[k] = picture.Slot / columns * TileSize;
                motion.FrameOfTick[k] = new byte[ticks];
                var frames = new List<byte[]>();
                for (int tick = 0; tick < ticks; tick++)
                {
                    var frame = SnesTileRom.Compose(look.Ticks[tick % look.Ticks.Length], picture, native);
                    int at = frames.FindIndex(other => ((ReadOnlySpan<byte>)other).SequenceEqual(frame));
                    if (at < 0)
                    {
                        at = frames.Count;
                        frames.Add(frame);
                    }
                    motion.FrameOfTick[k][tick] = (byte)at;
                }
                motion.Frames[k] = new Il2CppStructArray<Color32>[frames.Count];
                for (int f = 0; f < frames.Count; f++)
                {
                    // the same order as the replacement texture: a tile's first row is its lowest stored row
                    var block = new Il2CppStructArray<Color32>(TileSize * TileSize);
                    for (int i = 0; i < TileSize * TileSize; i++)
                        block[i] = new Color32(frames[f][i * 4], frames[f][i * 4 + 1], frames[f][i * 4 + 2], frames[f][i * 4 + 3]);
                    motion.Frames[k][f] = block;
                }
            }
            return motion;
        }

        // Step the moving pictures: the SNES's clock, from the game's.
        static void Animate()
        {
            foreach (var (texture, motion) in motions)
                if (texture != null) Show(texture, motion, (int)(Time.time / motion.TickSeconds) % motion.Ticks);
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

        // The PR's dressing for the tiles now replaced: no highlights from its water shader over SNES
        // water, and no flame object over a torch whose SNES tile has its own flame.
        static void Dress()
        {
            DropStaleWater();
            var places = new HashSet<(int X, int Y)>();
            foreach (var (id, binding) in bindings)
            {
                var patch = binding.Patch;
                for (int i = 0; i + 1 < patch.Effects.Length; i += 2) places.Add((patch.Effects[i], patch.Effects[i + 1]));
                var material = binding.Material;
                if (!patch.PlainWater || material == null) continue;
                var shader = material.shader;
                if (shader == null || shader.name != WaterShader) continue;
                if (plain == null) plain = FindPlainShader();
                if (plain == null) continue;
                plained[id] = (material, shader, binding.Source);
                material.shader = plain;
            }
            if (places.Count == 0)
            {
                ShowEffects();
                HideHaze();
                return;
            }
            HideHaze();
            // (effect objects, and plain objects such as the castles the NES games' remasters stand on their
            // world maps: the table lists the places, never a character's)
            foreach (var effect in Object.FindObjectsOfType<Last.Entity.Field.FieldEntity>())
            {
                var property = effect == null ? null : effect.Property;
                if (property == null || !Dressing(effect, property.ObjectType)) continue;
                var at = property.TilePosition;
                if (!places.Contains((Mathf.RoundToInt(at.x), Mathf.RoundToInt(at.y)))) continue;
                bool hidden = false;
                foreach (var renderer in effect.gameObject.GetComponentsInChildren<Renderer>(true))
                {
                    if (renderer == null || !renderer.enabled) continue;
                    renderer.enabled = false;
                    hiddenRenderers.Add(renderer);
                    hidden = true;
                }
                if (hidden) hiddenEffects.Add(effect.GetInstanceID());
            }
        }

        // The haze the PR draws over a cave (its NearBGLayer picture, slid across the whole view): the NES had one
        // background layer and nothing over it, so a room in NES tiles goes without (FF III's Altar Cave,
        // 2026-12-31). ShowEffects brings it back.
        static void HideHaze()
        {
            if (!GameFeatures.HasNesArt || bindings.Count == 0) return;
            foreach (var view in Object.FindObjectsOfType<Last.Map.Renderer.MainViewMapRenderer>())
            {
                var haze = view == null ? null : view.nearBGLayer;
                if (haze == null) continue;
                foreach (var renderer in haze.GetComponentsInChildren<Renderer>(true))
                {
                    if (renderer == null || !renderer.enabled) continue;
                    renderer.enabled = false;
                    hiddenRenderers.Add(renderer);
                }
            }
        }

        // The SNES games: the PR's effect objects. The NES games: any effect, and the plain objects.
        static bool Dressing(Last.Entity.Field.FieldEntity entity, int type) => GameFeatures.HasNesArt
            ? type == (int)MapConstants.ObjectType.EffectEntity || type == (int)MapConstants.ObjectType.Entity
            : entity.TryCast<Last.Entity.Field.FieldEffectBoardEntity>() != null;

        // The shader the PR draws a layer with on a map that has no water: any layer in view that uses it.
        static Shader FindPlainShader()
        {
            foreach (var layer in layers.Values)
            {
                var shader = layer == null ? null : layer.meshRenderer?.sharedMaterial?.shader;
                if (shader != null && shader.name == PlainShader) return shader;
            }
            return null;
        }

        static void ShowEffects()
        {
            foreach (var renderer in hiddenRenderers)
                if (renderer != null) renderer.enabled = true;
            hiddenRenderers.Clear();
            hiddenEffects.Clear();
        }

        // Water layers whose map has gone, or that no longer show a SNES picture: forgotten, with their
        // own shader back if they are still there.
        static void DropStaleWater()
        {
            List<int> stale = null;
            foreach (var (id, water) in plained)
                if (water.Material == null || !bindings.ContainsKey(id)) (stale ??= new List<int>()).Add(id);
            if (stale == null) return;
            foreach (int id in stale)
            {
                var water = plained[id];
                Unplain(water, water.Material == null ? null : water.Material.mainTexture);
                plained.Remove(id);
            }
        }

        // A layer's water shader back on it, but only while the layer still shows the map the shader was taken
        // on. The game uses a layer's material again for the next map and gives it that map's shader; a water
        // shader put back after that lands on a map that has no water, and draws water across it (FFVI's
        // Thamasa after a town with a river: a band of water down the middle of the town).
        static void Unplain((Material Material, Shader Shader, Texture Source) water, Texture shown)
        {
            if (water.Material != null && water.Shader != null && shown != null && shown == water.Source &&
                water.Material.shader == plain)
                water.Material.shader = water.Shader;
        }

        static void Restore(int id)
        {
            bindings.Remove(id, out var b);
            bool ours = b != null && b.Material != null && b.Material.mainTexture == b.Replacement;
            if (plained.Remove(id, out var water))
                Unplain(water, ours ? b.Source : water.Material == null ? null : water.Material.mainTexture);
            if (ours) b.Material.mainTexture = b.Source;
        }

        static void RestoreAll()
        {
            RestoreCells();
            ShowEffects();
            foreach (int id in new List<int>(bindings.Keys)) Restore(id);
            DropStaleWater();
            foreach (var t in replacements.Values) Discard(t);
            replacements.Clear();
            SyncBackdrop();
        }

        // A copy made here (SnesRepaint leaves the material showing it alone), and the PR texture it was made from.
        internal static bool Owns(Texture texture) => texture != null && copies.ContainsKey(texture.GetInstanceID());
        internal static Texture SourceOf(Texture texture) =>
            texture != null && copies.TryGetValue(texture.GetInstanceID(), out var source) ? source : null;
        internal static string Summary() =>
            $"redirect: {status}; enabled {enabled}; {bindings.Count} materials, {redirected.Count} cells redirected{mods.Describe()}";

        internal static string Harness(string[] args)
        {
            if (args.Length > 1)
            {
                if (args[1] == "pr") showPr = true;
                if (args[1] == "snes") showPr = false;
                if (args[1] == "redo") dirty = true;
                // test: bo snesmap remake N: the game's own rebuild of a layer, played over frames: N redirected
                // cells a frame go back to the PR's tile ids in place (as on the Deck, where the game remade the
                // World of Ruin's layer while the watcher scanned it).
                if (args[1] == "remake")
                {
                    remakeQueue = new List<Redirected>(redirected);
                    remakeRate = args.Length > 2 && int.TryParse(args[2], out int rate) && rate > 0 ? rate : remakeQueue.Count;
                    return $"remaking {remakeQueue.Count} cells, {remakeRate} a frame";
                }
                if (args[1] == "dump" && args.Length > 2) return Dump(args[2]);
                if (args[1] == "mesh") return DescribeMeshes();
                if (args[1] == "drawn") return CheckMeshes();
                if (args[1] == "anim") return DescribeAnimations();
                if (args[1] == "played") return DescribePlayed();
                if (args[1] == "effects") return DescribeEffects();
            }
            var names = new HashSet<string>();
            foreach (var layer in layers.Values)
            {
                if (layer == null) continue;
                var texture = layer.meshRenderer?.sharedMaterial?.mainTexture;
                if (texture != null) names.Add(texture.name);
            }
            int moving = 0, still = 0;
            foreach (var motion in motions.Values) moving += motion.X.Length;
            foreach (var entry in redirected) if (entry.Frames != null) still++;
            return $"SNES tiles: {status}; enabled {enabled}; map {MapScripts.MapId}; {bindings.Count} materials replaced; " +
                   $"{redirected.Count} cells redirected ({still} the PR animates); {held.Count} held; {moving} moving pictures; " +
                   $"{hiddenEffects.Count} PR effects hidden; {plained.Count} layers without water highlights; " +
                   $"{recoloured.Count} cameras on the SNES backdrop{Backdrops()}; " +
                   $"{(enabled && mismatched.Count > 0 ? "layout differs from the table's; " : "")}textures [{string.Join(", ", names)}]{mods.Describe()}";
        }

        // What the map is drawing right now: every layer's tile id per cell, and each texture in use
        // as a PNG. tools/snes_tile_ingame.py compares it with what the table should have produced.
        static string Dump(string folder)
        {
            Directory.CreateDirectory(folder);
            foreach (var (texture, motion) in motions)       // moving pictures at the start of their cycle
                if (texture != null) Show(texture, motion, 0);
            var text = new System.Text.StringBuilder();
            text.Append("{\"map\":").Append(MapScripts.MapId).Append(",\"enabled\":").Append(enabled ? "true" : "false")
                .Append(",\"effects_hidden\":").Append(hiddenEffects.Count).Append(",\"plain_water\":").Append(plained.Count)
                .Append(",\"layout_differs\":").Append(enabled && mismatched.Count > 0 ? "true" : "false")
                .Append(",\"held\":[").Append(string.Join(",", held)).Append("],\"layers\":[");
            var saved = new HashSet<int>();
            int count = 0;
            foreach (var layer in layers.Values)
            {
                if (layer == null) continue;
                var tiles = layer.LayerData?.MapTileUvDatas;
                var texture = layer.meshRenderer?.sharedMaterial?.mainTexture;
                if (tiles == null || texture == null) continue;
                string file = $"texture_{texture.GetInstanceID():x8}.png";
                if (saved.Add(texture.GetInstanceID())) File.WriteAllBytes(Path.Combine(folder, file), Png(texture));
                if (count++ > 0) text.Append(',');
                text.Append("{\"name\":\"").Append(layer.LayerData.LayerName).Append("\",\"texture\":\"").Append(texture.name)
                    .Append("\",\"file\":\"").Append(file).Append("\",\"ids\":[");
                for (int i = 0; i < tiles.Length; i++)
                {
                    if (i > 0) text.Append(',');
                    var tile = tiles[i];
                    text.Append(tile == null ? 0 : tile.TileId);
                }
                text.Append("]}");
            }
            text.Append("]}");
            File.WriteAllText(Path.Combine(folder, "state.json"), text.ToString());
            return $"SNES tiles: dumped {count} layers and {saved.Count} textures of map {MapScripts.MapId} to {folder}";
        }

        // How each layer mesh is drawing: its view cells, its UVs and the game's UV table, with one
        // redirected and one untouched cell as samples.
        static string DescribeMeshes()
        {
            var moved = new HashSet<IntPtr>();
            foreach (var entry in redirected) moved.Add(entry.Tile.Pointer);
            var text = new System.Text.StringBuilder();
            foreach (var layer in layers.Values)
            {
                if (layer == null) continue;
                var tiles = layer.LayerData?.MapTileUvDatas;
                var uvTable = layer.mapTileGroupData?.TexUVTable;
                var cells = layer.cellList;
                var uv = layer.newUvArray;
                var mesh = layer.mesh;
                var drawn = mesh == null ? null : mesh.uv;
                text.Append($"{layer.gameObject.name}: duplicated {layer.duplicated}; active {layer.gameObject.activeInHierarchy}; " +
                    $"renderer {layer.meshRenderer?.enabled}; cells {(cells == null ? -1 : cells.Length)}; uv {(uv == null ? -1 : uv.Length)}; " +
                    $"mesh uv {(drawn == null ? -1 : drawn.Length)}; table {(uvTable == null ? -1 : uvTable.Length)}; tiles {(tiles == null ? -1 : tiles.Length)}");
                if (cells != null && tiles != null && uvTable != null)
                {
                    bool one = false, other = false;
                    for (int i = 0; i < cells.Length && !(one && other); i++)
                    {
                        int cell = cells[i];
                        var tile = cell >= 0 && cell < tiles.Length ? tiles[cell] : null;
                        if (tile == null || tile.TileId == 0) continue;
                        bool isMoved = moved.Contains(tile.Pointer);
                        if (isMoved ? one : other) continue;
                        if (isMoved) one = true; else other = true;
                        int id = tile.TileId;
                        text.Append($" | {(isMoved ? "redirected" : "untouched")} quad {i} cell {cell} id {id} animated {tile.IsExistAnimation}: table ");
                        var entry = id < uvTable.Length ? uvTable[id] : null;
                        if (entry == null) text.Append("none");
                        else for (int k = 0; k < entry.Length; k++) text.Append($"({entry[k].x:0.####},{entry[k].y:0.####})");
                        text.Append("; drawn ");
                        if (drawn == null || drawn.Length < 4 * i + 4) text.Append("none");
                        else for (int k = 0; k < 4; k++) text.Append($"({drawn[4 * i + k].x:0.####},{drawn[4 * i + k].y:0.####})");
                    }
                }
                text.Append(" || ");
            }
            return text.ToString();
        }

        // Is every layer mesh drawing the tile its cell holds now? Per map renderer of the game and per layer:
        // the quads whose UVs are not the game's own for the tile in the view cell the renderer has there
        // (cells the game animates are passed over: their frame is the clock's). A mesh drawn from another
        // list of view cells than its renderer's shows up here, and on screen as a jumble of tiles.
        static string CheckMeshes()
        {
            var text = new System.Text.StringBuilder();
            int total = 0, off = 0;
            foreach (var renderer in Object.FindObjectsOfType<Last.Map.Renderer.BaseMapRenderer>())
            {
#if FF6_BUILD
                var view = renderer == null ? null : renderer.cellArray;
#else
                var view = renderer == null ? null : renderer.cellList;
#endif
                var meshes = renderer == null ? null : renderer.mainBGLayerMeshList;
                if (view == null || meshes == null) continue;
                for (int n = 0; n < meshes.Count; n++)
                {
                    var layer = meshes[n];
                    if (layer == null || !layer.gameObject.activeInHierarchy) continue;
                    var tiles = layer.LayerData?.MapTileUvDatas;
                    var uvTable = layer.mapTileGroupData?.TexUVTable;
                    var drawn = layer.mesh == null ? null : layer.mesh.uv;
                    var own = layer.cellList;
                    if (tiles == null || uvTable == null || drawn == null) continue;
                    int quads = Math.Min(view.Length, drawn.Length / 4), wrong = 0, otherCells = 0;
                    for (int i = 0; i < quads; i++)
                    {
                        int cell = view[i];
                        if (own != null && i < own.Length && own[i] != cell) otherCells++;
                        var tile = cell >= 0 && cell < tiles.Length ? tiles[cell] : null;
                        if (tile == null || tile.TileId <= 0 || tile.IsExistAnimation) continue;
                        var entry = tile.TileId < uvTable.Length ? uvTable[tile.TileId] : null;
                        if (entry == null) continue;
                        for (int k = 0; k < 4 && k < entry.Length; k++)
                            if (Mathf.Abs(drawn[4 * i + k].x - entry[k].x) > 1e-4f || Mathf.Abs(drawn[4 * i + k].y - entry[k].y) > 1e-4f)
                            {
                                wrong++;
                                break;
                            }
                    }
                    total++;
                    if (wrong > 0) off++;
                    text.Append($" | {renderer.gameObject.name}/{layer.gameObject.name}: {wrong} of {quads} quads off; view cells {view.Length}, " +
                                $"the mesh's own {(own == null ? -1 : own.Length)} ({otherCells} others), uv {drawn.Length}");
                }
            }
            // and do the cells still hold the tiles they were redirected to?
            var looked = new HashSet<IntPtr>();
            foreach (var layer in layers.Values)
            {
                if (layer == null) continue;
                var material = layer.meshRenderer?.sharedMaterial;
                var data = layer.LayerData;
                var tiles = data?.MapTileUvDatas;
                if (material == null || tiles == null || !bindings.TryGetValue(material.GetInstanceID(), out var binding) ||
                    !binding.Patch.Cells.TryGetValue(data.LayerName ?? "", out var edits) || !looked.Add(tiles.Pointer)) continue;
                var (ours, native) = Standing(tiles, edits, 1);
                total++;
                if (native > 0) off++;
                text.Append($" | {data.LayerName}: {ours} cells hold their SNES tile, {native} the PR's again");
            }
            return $"SNES tiles drawn: {off} of {total} layers off{text}";
        }

        // Of every step-th cell the table redirects on a layer (the held ones aside): how many hold the
        // SNES picture's tile, and how many the PR's own.
        static (int Ours, int Native) Standing(Il2CppReferenceArray<MapTileUVData> tiles, int[] edits, int step)
        {
            int ours = 0, native = 0;
            for (int i = 0; i + 2 < edits.Length; i += 3 * step)
            {
                if (edits[i] >= tiles.Length || held.Contains(edits[i]) || edits[i + 1] == edits[i + 2]) continue;
                var tile = tiles[edits[i]];
                int id = tile == null ? 0 : tile.TileId;
                if (id == edits[i + 2]) ours++;
                else if (id == edits[i + 1]) native++;
            }
            return (ours, native);
        }

        // How the game holds each layer's cells: empty ones, animated ones (how many frames, how long,
        // looping or played by an event) and what draws the layer.
        // The cells showing the SNES picture of a tile an event plays, and the ones handed back: each cell's
        // tile, the ids the plugin knows it by and where the game's playing of it stands.
        static string Frames(MapTileUVData tile)
        {
            var frames = tile.tileAnimDatas;
            if (frames == null) return "none";
            var ids = new List<string>();
            for (int i = 0; i < frames.Length; i++) ids.Add(frames[i] == null ? "-" : frames[i].tileid.ToString());
            return string.Join("/", ids);
        }

        static string DescribePlayed()
        {
            var text = new System.Text.StringBuilder();
            text.Append($"watched {played.Count}, held {held.Count}:");
            foreach (var entry in redirected)
            {
                var tile = entry.Tile;
                bool watched = played.Contains(entry);
                if (!watched && !(tile.IsExistAnimation && tile.isTrigger)) continue;
                text.Append($" [cell {entry.Cell} {(watched ? "watched" : "redirected")} id {tile.TileId} snes {entry.SnesId} pr {entry.NativeId} " +
                            $"can {tile.canAnimation} elapsed {tile.elapsedMilliSecond:0} now {tile.GetCurrentTileId(tile.elapsedMilliSecond)} frames {Frames(tile)}]");
            }
            text.Append(" held cells:");
            foreach (int cell in held) text.Append(' ').Append(cell);
            return text.ToString();
        }

        static string DescribeAnimations()
        {
            var text = new System.Text.StringBuilder();
            text.Append($"copy texture support {SystemInfo.copyTextureSupport}; ");
            var seen = new HashSet<IntPtr>();
            foreach (var layer in layers.Values)
            {
                if (layer == null) continue;
                var tiles = layer.LayerData?.MapTileUvDatas;
                if (tiles == null || !seen.Add(tiles.Pointer)) continue;
                var material = layer.meshRenderer?.sharedMaterial;
                int none = 0, empty = 0;
                var kinds = new Dictionary<string, int>();
                string sample = null;
                for (int i = 0; i < tiles.Length; i++)
                {
                    var tile = tiles[i];
                    if (tile == null) { none++; continue; }
                    if (tile.TileId == 0) empty++;
                    if (!tile.IsExistAnimation) continue;
                    var frames = tile.tileAnimDatas;
                    string kind = $"{(frames == null ? -1 : frames.Length)} frames of {(frames == null || frames.Length == 0 ? -1 : frames[0].duration)} ms, " +
                                  $"loop {tile.isLoop}, trigger {tile.isTrigger}, can {tile.canAnimation}";
                    kinds[kind] = kinds.TryGetValue(kind, out int n) ? n + 1 : 1;
                    if (sample == null && frames != null && frames.Length > 0)
                    {
                        sample = $"cell {i} id {tile.TileId} now {tile.GetCurrentTileId(0f)} frames";
                        for (int k = 0; k < frames.Length && k < 6; k++) sample += $" {frames[k].tileid}";
                    }
                }
                text.Append($"{layer.LayerData.LayerName}: shader {material?.shader?.name}, queue {material?.renderQueue}, {tiles.Length} cells, " +
                            $"{none} null, {empty} with id 0");
                foreach (var (kind, n) in kinds) text.Append($"; {n} x [{kind}]");
                if (sample != null) text.Append($"; sample {sample}");
                text.Append(" || ");
            }
            return text.ToString();
        }

        // The PR's effect objects on this map (fire, sparkles) and every renderer that is not a tile layer.
        static string DescribeEffects()
        {
            var text = new System.Text.StringBuilder();
            foreach (var effect in Object.FindObjectsOfType<Last.Entity.Field.FieldEntity>())
            {
                var property = effect.Property;
                if (property == null || !Dressing(effect, property.ObjectType)) continue;
                var renderer = effect.gameObject.GetComponentInChildren<Renderer>(true);
                text.Append($"effect {effect.gameObject.name} [{effect.GetIl2CppType().Name}] entity {property.EntityId} type {property.ObjectType} name {property.Name} " +
                            $"tile ({property.TilePosition.x:0.#},{property.TilePosition.y:0.#}) shown {renderer != null && renderer.enabled} | ");
            }
            var shaders = new Dictionary<string, int>();
            foreach (var renderer in Object.FindObjectsOfType<Renderer>())
            {
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                var material = renderer.sharedMaterial;
                string key = $"{renderer.GetIl2CppType().Name} {material?.shader?.name}";
                shaders[key] = shaders.TryGetValue(key, out int n) ? n + 1 : 1;
            }
            foreach (var (key, n) in shaders) text.Append($"{n} x {key} | ");
            return text.ToString();
        }

        static byte[] Png(Texture texture)
        {
            var previous = RenderTexture.active;
            var copy = RenderTexture.GetTemporary(texture.width, texture.height, 0, RenderTextureFormat.ARGB32,
                RenderTextureReadWrite.Linear);
            var readable = new Texture2D(texture.width, texture.height, TextureFormat.RGBA32, false, true);
            try
            {
                Graphics.Blit(texture, copy);
                RenderTexture.active = copy;
                readable.ReadPixels(new Rect(0, 0, texture.width, texture.height), 0, 0, false);
                readable.Apply(false, false);
                return ImageConversion.EncodeToPNG(readable);
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(copy);
                Object.Destroy(readable);
            }
        }
    }
}
